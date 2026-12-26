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
        Assert.Single((await Task.WhenAll(contenders)).Where(x=>x));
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
}
