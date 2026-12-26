using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class LaunchWorker(IServiceScopeFactory factory, ILogger<LaunchWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var pulse = pulses.Register("Product launches", timer.Period);
        while (await timer.WaitForNextTickAsync(ct))
        {
            pulse.Tick();
            try
            {
                await using var batch = factory.CreateAsyncScope();
                var db = batch.ServiceProvider.GetRequiredService<TuesdayDbContext>();
                var cutoff = DateTimeOffset.UtcNow.AddMinutes(-15);
                var rows = await db.IntegrationSettings.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Provider.StartsWith("go:") &&
                        (x.ProtectedData.StartsWith("{\"State\":\"Queued\"") ||
                        x.ProtectedData.StartsWith("{\"State\":\"Writing\"") && x.Updated < cutoff))
                    .OrderBy(x => x.Updated).Take(10).ToListAsync(ct);
                foreach (var row in rows)
                {
                    try
                    {
                        await using var scope = factory.CreateAsyncScope();
                        var services = scope.ServiceProvider;
                        var owner = ProductLaunches.Read(row).Owner;
                        var admin = await db.Memberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x =>
                            x.TenantId == row.TenantId && x.UserId == owner && x.Role == TenantRole.Admin,ct);
                        services.GetRequiredService<ITenantContextSetter>().Resolve(row.TenantId,owner,
                            admin ? TenantRole.Admin : TenantRole.Guest);
                        await services.GetRequiredService<ProductLaunches>().Run(row.Provider,ct);
                    }
                    catch (DbUpdateConcurrencyException) { }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    { log.LogWarning("Launch generation interrupted ({Kind})",ex.GetType().Name); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { log.LogWarning("Launch queue unavailable ({Kind})",ex.GetType().Name); }
        }
    }
}
