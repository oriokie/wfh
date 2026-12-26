using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Workforce;

/// <summary>
/// The durable receipt orders concurrent callers across instances. Solving never holds
/// a database transaction. The revision token and receipt CAS fence the atomic write.
/// </summary>
public sealed class Store(IDbContextFactory<WorkforceDb> factory, TimeProvider clock, RunMode? mode=null)
{
    private DateTime Utc => clock.GetUtcNow().UtcDateTime;
    public Task<State> ReadAsync(ClaimsPrincipal user) => Read(user.Subject(),null);
    public Task<State> ReadForWorkerAsync(string actorId) => Read(null,actorId);

    public async Task<bool> AccessCurrent(ClaimsPrincipal user, Person actor)
    {
        await using var db=await factory.CreateDbContextAsync();
        var subject=user.Subject();
        return await EmailSignIn.Current(db,user) && await db.People.AnyAsync(p=>p.Active && p.Id==actor.Id && p.Subject==subject &&
            p.Access==actor.Access && p.UnitId==actor.UnitId);
    }

    private async Task<State> Read(string? subject,string? personId)
    {
        await using var db=await factory.CreateDbContextAsync();
        return await Snapshot(db,subject,personId);
    }

    private async Task<State> Snapshot(WorkforceDb db,string? subject,string? personId)
    {
        await using var tx=await db.Database.BeginTransactionAsync(db.ReadIsolation());
        var policy=await db.Policies.SingleAsync();
        var now=Utc;
        var s=new State { Policy=policy,UtcNow=now,Now=TimeZoneInfo.ConvertTimeFromUtc(now,TimeZoneInfo.FindSystemTimeZoneById(policy.Zone)),
            Units=await db.Units.OrderBy(u=>u.Name).ToListAsync(),People=await db.People.OrderBy(p=>p.Name).ToListAsync() };
        if(subject!=null || personId!=null)
            s.Me=s.People.SingleOrDefault(p=>p.Active && (subject!=null ? p.Subject==subject : p.Id==personId))
                ?? throw new RuleException("Your account is not assigned to an active employee. Contact your administrator.");
        s.Changes=await db.Changes.ToListAsync();
        s.Rules=await db.Rules.ToListAsync();
        s.Roles=await db.Roles.ToListAsync();
        s.Duties=await db.Duties.ToListAsync();
        s.Tasks=await db.Tasks.ToListAsync();
        s.Requests=await db.Requests.OrderBy(r=>r.Sequence).ToListAsync();
        s.Accounts=await db.Accounts.ToListAsync();
        s.Notices=await db.Notices.Where(n=>n.PersonId==s.Me.Id).OrderByDescending(n=>n.At).ToListAsync();
        if(s.Me.Admin)s.History=await db.History.OrderByDescending(h=>h.At).Take(500).ToListAsync();
        await tx.CommitAsync();
        return s;
    }

    public Task ExecuteAsync(ClaimsPrincipal user,string key,Action<State> action) =>
        Write(user.Subject(),key,action);

    internal Task RunAsync(string key,Action<State> action) => Write(null,key,action);

    private async Task Write(string? subject,string key,Action<State> action)
    {
        if(mode?.ReadOnly==true)throw new RuleException("The planner is in read-only mode. No changes have been made.");
        if(string.IsNullOrWhiteSpace(key)||key.Length>90)throw new RuleException("Invalid command identifier.");
        string actor=subject??"worker";
        await using var control=await factory.CreateDbContextAsync();
        var receipt=new Command { Actor=actor,Key=key,Expires=Utc.AddMinutes(2) };
        control.Add(receipt);
        try { await control.SaveChangesAsync(); }
        catch(DbUpdateException)
        {
            control.ChangeTracker.Clear();
            var original=await control.Commands.SingleOrDefaultAsync(c=>c.Actor==actor && c.Key==key);
            if(original==null)throw;
            if(original.Result=="Done")return;
            throw new RuleException("This action has already been submitted. Refresh to check the outcome.");
        }
        try
        {
            for(int i=0;await control.Commands.AnyAsync(c=>c.Number<receipt.Number && c.Result=="Waiting" && c.Expires>Utc);i++)
            {
                if(i>=400)throw new RuleException("Another decision is still running. Refresh and try again.");
                await Task.Delay(50);
            }
            for(var attempt=0;attempt<4;attempt++)
            {
                await using var db=await factory.CreateDbContextAsync();
                var s=await Snapshot(db,subject,null);
                var token=await db.Commands.SingleAsync(c=>c.Number==receipt.Number);
                action(s);
                db.ExportJobs.AddRange(s.NewExports);
                Sync(db,s.People); Sync(db,s.Units); Sync(db,s.Roles); Sync(db,s.Rules); Sync(db,s.Accounts);
                Sync(db,s.Changes); Sync(db,s.Requests); Sync(db,s.Tasks); Sync(db,s.Duties); Sync(db,s.Notices);
                db.AddRange(s.History.Where(h=>db.Entry(h).State==EntityState.Detached));
                var claims=StoreClaims.Create(s).ToArray();
                if(claims.GroupBy(c=>(c.PersonId,c.Day)).Any(g=>g.Count()>1) ||
                   claims.Where(c=>c.RemoteWeek!=null).GroupBy(c=>(c.PersonId,c.RemoteWeek)).Any(g=>g.Count()>1))
                    throw new RuleException("A day or weekly WFH slot is already reserved.");
                db.ChangeTracker.DetectChanges();
                bool changed=db.ChangeTracker.Entries().Any(e=>e.State is EntityState.Modified or EntityState.Added or EntityState.Deleted);
                if(changed) s.Policy.Revision++;
                token.Result="Done";
                if(token.Expires<=Utc)throw new RuleException("This decision expired. Refresh before retrying.");
                try
                {
                    await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                    if(db.ChangeTracker.Entries<Request>().Any(e=>e.State!=EntityState.Unchanged))
                    {
                        var touched=db.ChangeTracker.Entries<Request>().Where(e=>e.State!=EntityState.Unchanged).Select(e=>e.Entity.PersonId).Distinct().ToArray();
                        await db.Claims.Where(c=>touched.Contains(c.PersonId)).ExecuteDeleteAsync();
                        db.Claims.AddRange(claims.Where(c=>touched.Contains(c.PersonId)));
                    }
                    await db.SaveChangesAsync();
                    await tx.CommitAsync();
                    return;
                }
                catch(Exception e) when(attempt<3 && (e is DbUpdateConcurrencyException || MariaDb.Deadlocked(e))) { await Task.Delay(20*(attempt+1)); }
            }
        }
        catch
        {
            await control.Commands.Where(c=>c.Number==receipt.Number && c.Result=="Waiting").ExecuteUpdateAsync(x=>x.SetProperty(c=>c.Result,"Failed"));
            throw;
        }
    }

    private static void Sync<T>(WorkforceDb db,List<T> items) where T:Entity
    {
        var current=db.Set<T>().Local.ToArray();
        var desired=items.ToDictionary(x=>x.Id);
        foreach(var row in current)
        {
            if(!desired.Remove(row.Id,out var next))db.Remove(row);
            else if(!ReferenceEquals(next,row))db.Entry(row).CurrentValues.SetValues(next);
        }
        db.AddRange(desired.Values);
    }
}
