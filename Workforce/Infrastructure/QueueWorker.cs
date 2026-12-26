using Microsoft.EntityFrameworkCore;
namespace Workforce;

// Waiting claims and pending reviews are the durable work queue. Replay after downtime
// operates on committed state. Promotion, notices and audit share one atomic write.
public sealed class QueueWorker(Store store,IDbContextFactory<WorkforceDb> factory,ILogger<QueueWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(20));
        do
        {
            try
            {
                await using var db=await factory.CreateDbContextAsync(stop);
                var utc=DateTime.UtcNow;
                await db.Commands.Where(c=>c.Result=="Waiting" && c.Expires<=utc)
                    .ExecuteUpdateAsync(x=>x.SetProperty(c=>c.Result,"Expired"),stop);
                if(await db.Requests.AnyAsync(r=>r.Status=="Waitlisted" || r.Status=="Checking" ||
                    r.Status=="Pending review" || r.Status=="Change requested",stop))
                    await store.RunAsync("queue-"+(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/20), Bookings.Promote);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}
            catch(Exception ex){log.LogError(ex,"Queue pass failed. Pending entries remain eligible for retry.");}
        }while(await timer.WaitForNextTickAsync(stop));
    }
}
