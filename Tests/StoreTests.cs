using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;

namespace Workforce.Tests;

public class StoreTests : IAsyncLifetime
{
    readonly string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".db");
    ServiceProvider services=null!;
    IDbContextFactory<WorkforceDb> factory=null!;
    Store store=null!;
    public async Task InitializeAsync()
    {
        var servicesCollection=new ServiceCollection();
        servicesCollection.AddDbContextFactory<WorkforceDb>(o=>{
            if(Environment.GetEnvironmentVariable("WORKFORCE_TEST_SQL") is { Length: > 0 } cs)
            {
                var settings=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(cs);
                settings.InitialCatalog="WorkforceTest"+Path.GetFileNameWithoutExtension(file).Replace("-","");
                o.UseSqlServer(settings.ConnectionString);
            }
            else if(Environment.GetEnvironmentVariable("WORKFORCE_TEST_MARIADB") is { Length: > 0 } maria)
                o.UseMariaDb(new MySqlConnector.MySqlConnectionStringBuilder(maria)
                    { Database="WorkforceTest"+Path.GetFileNameWithoutExtension(file).Replace("-","") }.ConnectionString);
            else o.UseSqlite($"Data Source={file};Pooling=False");
        });
        services=servicesCollection.BuildServiceProvider();
        factory=services.GetRequiredService<IDbContextFactory<WorkforceDb>>();
        await using var db=await factory.CreateDbContextAsync();
        await Seed.Initialize(db,true,new ConfigurationBuilder().Build());
        store=new Store(factory,TimeProvider.System);
    }
    public async Task DisposeAsync()
    {
        await using var db=await factory.CreateDbContextAsync();
        await db.Database.EnsureDeletedAsync();
        await services.DisposeAsync();
    }
    [Fact]
    public async Task SameReceiptDoesNotRepeatAndUnregisteredIdentityCannotRead()
    {
        var user=Identity.DemoUser("maya");
        await store.ExecuteAsync(user,"once", s=>s.Audit("Read","Example"));
        await store.ExecuteAsync(user,"once", s=>throw new Exception("Duplicate ran"));
        await using var db=await factory.CreateDbContextAsync();
        Assert.Equal(1,await db.History.CountAsync(x=>x.Action=="Read"));
        await Assert.ThrowsAsync<RuleException>(()=>store.ReadAsync(Identity.DemoUser("unassigned")));
    }

    [Fact]
    public async Task RaceUsesIndependentConnectionsAndOneWinner()
    {
        var go=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var contenders=new[]{"noah","kim"}.Select(async person=>{
            await go.Task;
            try
            {
                await store.ExecuteAsync(Identity.DemoUser(person),"last-place",s=>{
                    var d=State.Monday(s.Today).AddDays(16);
                    if(s.Requests.Any(r=>r.Holds && r.Dates.Contains(d)))throw new RuleException("Full");
                    s.Requests.Add(new(){PersonId=person,Status="Confirmed",Dates=[d],Start=d,End=d,Sequence=++s.Policy.NextSequence});
                    s.Notify(person,"Booked");
                });
                return true;
            }
            catch(RuleException e) when(e.Message=="Full"){return false;}
        }).ToArray();
        go.SetResult();
        Assert.Single(await Task.WhenAll(contenders),x=>x);
        await using var db=await factory.CreateDbContextAsync();
        Assert.Single(await db.Notices.Where(x=>x.Text=="Booked").ToListAsync());
        Assert.Equal(await db.Claims.CountAsync(),(await db.Requests.ToListAsync()).Where(r=>r.Holds).Sum(x=>x.Dates.Count));
    }

    [Fact]
    public async Task FailedWriteRollsBackEverything()
    {
        await Assert.ThrowsAsync<RuleException>(()=>store.ExecuteAsync(Identity.DemoUser("maya"),"rollback",s=>{
            s.Notify(s.Me.Id,"Do not send");
            s.Requests.AddRange(Enumerable.Range(0,2).Select(i=>new Request{
                PersonId=s.Me.Id,Sequence=++s.Policy.NextSequence,Dates=[State.Monday(s.Today).AddDays(7+i)],Status="Confirmed"}));
        }));
        await using var db=await factory.CreateDbContextAsync();
        Assert.False(await db.Notices.AnyAsync(n=>n.Text=="Do not send"));
    }

    [Fact]
    public async Task FreshCorporateDatabaseRequiresAnExplicitAdministratorAndHasNoExampleEntitlements()
    {
        await using var db=await factory.CreateDbContextAsync();
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Seed.Initialize(db,false,new ConfigurationBuilder().Build()));
        var subject=Guid.NewGuid().ToString();
        var config=new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string,string?>{{"Workforce:FirstAdmin",subject}}).Build();
        await Seed.Initialize(db,false,config);
        await Seed.Initialize(db,false,config);
        var admin=Assert.Single(await db.People.ToListAsync());
        Assert.True(admin.Admin);
        Assert.Equal(subject,admin.Subject);
        var policy=await db.Policies.SingleAsync();
        Assert.False(policy.IsDemo || policy.LeaveReview);
        Assert.Empty(await db.Accounts.ToListAsync());
        Assert.Empty(await db.Requests.ToListAsync());
        Assert.All(await db.Units.ToListAsync(),unit=>Assert.False(unit.Active));
    }

    [Fact]
    public async Task DemoCannotImpersonateCorporateUsersOrViceVersa()
    {
        await using var db=await factory.CreateDbContextAsync();
        var config=new ConfigurationBuilder().Build();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Seed.Initialize(db,false,config));
        var policy=await db.Policies.SingleAsync();
        policy.IsDemo=false;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Seed.Initialize(db,true,config));
    }

    [Fact]
    public async Task PilotFreezeAllowsReadsAndPreventsNewDecisions()
    {
        var frozen=new Store(factory,TimeProvider.System,new RunMode(true,true));
        var user=Identity.DemoUser("maya");
        var current=await frozen.ReadAsync(user);
        await Assert.ThrowsAsync<RuleException>(()=>frozen.ExecuteAsync(user,"blocked",s=>s.Audit("Blocked","Denied")));
        Assert.Equal(current.Revision,(await store.ReadAsync(user)).Revision);
        await using var db=await factory.CreateDbContextAsync();
        Assert.Empty(await db.Commands.ToListAsync());
    }

    [Fact]
    public async Task BurstOfRequestsCreatesOnePlaceAndOneReservationPerPerson()
    {
        var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var date=State.Monday((await store.ReadAsync(Identity.DemoUser("maya"))).Today).AddDays(15);
        var batch=Enumerable.Range(0,12).Select(async i=>{
            var who=new[]{"noah","kim","ari","sofia"}[i%4];
            await start.Task;
            try
            {
                await store.ExecuteAsync(Identity.DemoUser(who),"burst"+i,s=>
                    Bookings.Submit(s,new(true,date,date),true,"burst"+i));
            }
            catch(RuleException) { /* Duplicate submissions are refused. */ }
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(batch);
        var state=await store.ReadAsync(Identity.DemoUser("sofia"));
        var rows=state.Requests.Where(r=>r.Start==date).ToArray();
        Assert.Single(rows,r=>r.Holds);
        Assert.Equal(3,rows.Count(Bookings.Waiting));
        Assert.Equal(4,rows.Select(r=>r.PersonId).Distinct().Count());
        await using var db=await factory.CreateDbContextAsync();
        Assert.Single(await db.Claims.Where(c=>c.Day==date).ToListAsync());
    }
}
