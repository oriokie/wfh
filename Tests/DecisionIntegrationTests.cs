using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Workforce.Tests;

// Each contender uses a separate Store, receipt and database connection. Assertions use
// fresh contexts so a tracked object from the decision cannot stand in for a commit.
public sealed class DecisionIntegrationTests : IAsyncLifetime
{
    private readonly string name = $"WorkforceTest{Guid.NewGuid():N}";
    private ServiceProvider services = null!;
    private IDbContextFactory<WorkforceDb> factory = null!;
    private Store Store => new(factory, TimeProvider.System);
    private DateOnly tuesday;
    private const string Leave = "Example leave";

    public async Task InitializeAsync()
    {
        var collection = new ServiceCollection();
        collection.AddDbContextFactory<WorkforceDb>(options =>
        {
            if (Environment.GetEnvironmentVariable("WORKFORCE_TEST_SQL") is { Length: > 0 } sql)
            {
                var isolated = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(sql) { InitialCatalog = name };
                options.UseSqlServer(isolated.ConnectionString);
            }
            else if (Environment.GetEnvironmentVariable("WORKFORCE_TEST_MARIADB") is { Length: > 0 } maria)
                options.UseMariaDb(new MySqlConnector.MySqlConnectionStringBuilder(maria) { Database = name }.ConnectionString);
            else
            {
                var path = Path.Combine(Path.GetTempPath(), name + ".db");
                options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    { DataSource = path, Pooling = false }.ConnectionString);
            }
        });
        services = collection.BuildServiceProvider();
        factory = services.GetRequiredService<IDbContextFactory<WorkforceDb>>();
        await using var db = await factory.CreateDbContextAsync();
        await Seed.Initialize(db,true,new ConfigurationBuilder().Build());
        // The seed covers this or next week. Use an ordinary date inside the booking window.
        tuesday = State.Monday((await Read("maya")).Today).AddDays(15);
    }

    public async Task DisposeAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureDeletedAsync();
        await services.DisposeAsync();
    }

    private Task<State> Read(string actor) => Store.ReadAsync(Identity.DemoUser(actor));
    private Task Submit(string actor, string key, PlanInput plan, bool wait = false) =>
        Store.ExecuteAsync(Identity.DemoUser(actor), key, s => Bookings.Submit(s,plan,wait,key));

    private async Task<(string Winner, string Error)> Race(
        string left, Func<Task> first, string right, Func<Task> second)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(string Key, string? Error)> Try(string key, Func<Task> operation)
        {
            await start.Task;
            try { await operation(); return (key,null); }
            catch (RuleException ex) { return (key,ex.Message); }
        }
        var a = Try(left, first);
        var b = Try(right, second);
        start.SetResult();
        var results = await Task.WhenAll(a,b);
        var winner = Assert.Single(results,r=>r.Error is null);
        var rejected = Assert.Single(results,r=>r.Error is not null);
        await using var db = await factory.CreateDbContextAsync();
        var receipts = await db.Commands.Where(c=>c.Key==left || c.Key==right).OrderBy(c=>c.Number).ToListAsync();
        Assert.Collection(receipts, firstReceipt =>
        {
            Assert.Equal(winner.Key,firstReceipt.Key);
            Assert.Equal("Done",firstReceipt.Result);
        }, nextReceipt =>
        {
            Assert.Equal(rejected.Key,nextReceipt.Key);
            Assert.Equal("Failed",nextReceipt.Result);
        });
        return (winner.Key,rejected.Error!);
    }

    [Fact]
    public async Task FirstEligibleReceiptWinsLastUnitSlot()
    {
        var plan = new PlanInput(true,tuesday,tuesday);
        var (winner,error) = await Race("noah",()=>Submit("noah","noah",plan),
            "kim",()=>Submit("kim","kim",plan));
        Assert.Contains("WFH limit",error);
        await using var db = await factory.CreateDbContextAsync();
        var claim = Assert.Single(await db.Claims.Where(c=>c.Day==tuesday).ToListAsync());
        Assert.Equal(winner,claim.PersonId);
        Assert.Equal(State.Monday(tuesday),claim.RemoteWeek);
        var request = Assert.Single(await db.Requests.Where(r=>r.Start==tuesday).ToListAsync());
        Assert.Equal(claim.RequestId,request.Id);
        Assert.Equal("Confirmed",request.Status);
        Assert.Null(Scheduling.Check(await Read("sofia"),tuesday,"items"));
    }

    [Fact]
    public async Task TwoDifferentDatesCannotConsumeTheSameWeeklyEntitlement()
    {
        var wed = tuesday.AddDays(1);
        var (winner,error) = await Race("tue",()=>Submit("maya","tue",new(true,tuesday,tuesday)),
            "wed",()=>Submit("maya","wed",new(true,wed,wed)));
        Assert.Contains("One WFH day per week",error);
        await using var db = await factory.CreateDbContextAsync();
        var week = State.Monday(tuesday);
        var claim = Assert.Single(await db.Claims.Where(x=>x.PersonId=="maya" && x.RemoteWeek==week).ToListAsync());
        Assert.Equal(winner=="tue" ? tuesday : wed,claim.Day);
        var persisted = await db.Requests.SingleAsync(r=>r.Id==claim.RequestId);
        Assert.Equal(winner,persisted.ReceiptId);
        // Retry a lost response, using the same application receipt on a new transport command.
        await Store.ExecuteAsync(Identity.DemoUser("maya"),"retry",s =>
            Assert.Equal(persisted.Id,Bookings.Submit(s,new(true,claim.Day,claim.Day),receiptId:winner).Id));
        Assert.Equal(1,await db.Requests.CountAsync(r=>r.PersonId=="maya" && r.ReceiptId==winner));
    }

    [Fact]
    public async Task LeaveRangeAndOverlappingRemoteDayCommitAllOrNothing()
    {
        var wed = tuesday.AddDays(1);
        var (winner,error) = await Race("leave",()=>Submit("maya","leave",new(false,tuesday,wed,Leave)),
            "remote",()=>Submit("maya","remote",new(true,wed,wed)));
        Assert.Contains("overlap",error);
        var state = await Read("maya");
        var saved = Assert.Single(state.Requests,r=>r.PersonId=="maya" && r.Holds);
        var leaveWon = winner=="leave";
        Assert.Equal(leaveWon ? "Planned" : "Confirmed",saved.Status);
        foreach (var year in new[] { tuesday.Year,wed.Year }.Distinct())
        {
            var used = leaveWon ? new[] { tuesday,wed }.Count(day=>day.Year==year) : 0;
            Assert.Equal(15m-used,Bookings.Available(state,"maya",Leave,year));
        }
        await using var db = await factory.CreateDbContextAsync();
        var days = await db.Claims.Where(c=>c.PersonId=="maya").OrderBy(c=>c.Day).Select(c=>c.Day).ToArrayAsync();
        Assert.Equal(leaveWon ? new[] { tuesday,wed } : new[] { wed },days);
    }

    [Fact]
    public async Task CancellationPromotesOnePersistedCandidateAndDuplicateQueuePassIsHarmless()
    {
        var plan = new PlanInput(true,tuesday,tuesday);
        await Submit("noah","holder",plan);
        await Submit("kim","first",plan,true);
        await Submit("ari","second",plan,true);
        var before = await Read("noah");
        var holder = before.Requests.Single(r=>r.ReceiptId=="holder");
        Assert.Equal(2,before.Requests.Count(r=>r.Start==tuesday && r.Status=="Waitlisted"));
        await Store.ExecuteAsync(Identity.DemoUser("noah"),"cancel",s=>Bookings.Cancel(s,holder.Id));
        var after = await Read("kim");
        var promoted = after.Requests.Single(r=>r.ReceiptId=="first");
        Assert.Equal("Confirmed",promoted.Status);
        Assert.Equal("Cancelled",after.Requests.Single(r=>r.Id==holder.Id).Status);
        Assert.Equal("Waitlisted",after.Requests.Single(r=>r.ReceiptId=="second").Status);
        var manager = Identity.DemoUser("sofia");
        await Store.ExecuteAsync(manager,"queue-pass",Bookings.Promote);
        await Store.ExecuteAsync(manager,"queue-pass",_=>throw new InvalidOperationException("Replayed a committed receipt."));
        await using var db = await factory.CreateDbContextAsync();
        // A restarted worker must not repeat the promotion already committed by cancellation.
        using var worker = new QueueWorker(Store,factory,NullLogger<QueueWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        try
        {
            while (!await db.Commands.AnyAsync(c=>c.Actor=="worker" && c.Result=="Done",timeout.Token))
                await Task.Delay(50,timeout.Token);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
        var claim = Assert.Single(await db.Claims.Where(c=>c.Day==tuesday).ToListAsync());
        Assert.Equal(promoted.Id,claim.RequestId);
        Assert.Equal(1,await db.Notices.CountAsync(n=>n.PersonId=="kim" && n.Text.Contains("Promoted from queue")));
        Assert.Equal(1,await db.History.CountAsync(h=>h.Action=="Request Confirmed" && h.Detail.Contains(promoted.Id)));
        Assert.Equal(1,await db.Commands.CountAsync(c=>c.Key=="queue-pass"));
    }

    [Fact]
    public async Task RevokedReviewerCannotUseAnEarlierPreviewAndApprovalDoesNotChargeTwice()
    {
        var admin=Identity.DemoUser("lee");
        await Store.ExecuteAsync(admin,"enable",s=>
        {
            var policy=Administration.Copy(s.Policy);
            policy.LeaveReview=true;
            Administration.Apply(s,policy,"Exercise the review route",s.Policy.Version);
        });
        await Submit("maya","pending",new(false,tuesday,tuesday,Leave));
        var earlier=await Read("jo");
        var pending=earlier.Requests.Single(r=>r.ReceiptId=="pending");
        Assert.True(Bookings.CanReview(earlier,pending));
        Assert.Equal(14m,Bookings.Available(earlier,"maya",Leave,tuesday.Year));
        await Store.ExecuteAsync(admin,"revoke",s=>
        {
            var employee=Administration.Copy(s.Person("jo"));
            employee.Access="Employee";
            Administration.Apply(s,employee,"Supervisor rotation",s.Policy.Version);
        });
        await Assert.ThrowsAsync<RuleException>(()=>Store.ExecuteAsync(Identity.DemoUser("jo"),"stale",
            s=>Bookings.Review(s,pending.Id,true,"Prior review")));
        Assert.Equal("Pending review",(await Read("maya")).Requests.Single(r=>r.Id==pending.Id).Status);
        await Store.ExecuteAsync(Identity.DemoUser("ali"),"valid",s=>Bookings.Review(s,pending.Id,true,"Coverage rechecked"));
        var final=await Read("maya");
        var decided=final.Requests.Single(r=>r.Id==pending.Id);
        Assert.Equal("ali",decided.DecisionBy);
        Assert.Equal("Confirmed",decided.Status);
        Assert.Equal(14m,Bookings.Available(final,"maya",Leave,tuesday.Year));
        await using var db=await factory.CreateDbContextAsync();
        Assert.Equal(1,await db.Claims.CountAsync(c=>c.RequestId==pending.Id));
    }

    [Fact]
    public async Task PublishingAndBookingTheSameEmployeeCannotBothWin()
    {
        var supervisor = Identity.DemoUser("jo");
        await Store.ExecuteAsync(supervisor,"draft",s=>Scheduling.Draft(s,"clearing",tuesday,1));
        var snapshot = await Read("jo");
        var employee = snapshot.Duties.First(d=>d.Date==tuesday && d.Status=="Draft").PersonId;
        var (winner,_) = await Race("publish",
            ()=>Store.ExecuteAsync(supervisor,"publish",s=>Scheduling.Publish(s,"clearing",tuesday,1)),
            "leave",()=>Submit(employee,"leave",new(false,tuesday,tuesday,Leave)));
        var final = await Read("jo");
        Assert.Equal(winner=="publish",final.Duties.Any(d=>d.Date==tuesday && d.PersonId==employee && d.Status=="Published"));
        Assert.Equal(winner=="leave",final.Requests.Any(r=>r.PersonId==employee && r.Holds && r.Dates.Contains(tuesday)));
        Assert.Null(Scheduling.Check(final,tuesday,"clearing"));
    }
}
