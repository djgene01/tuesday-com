using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class OperationsWorker(IServiceScopeFactory factory, WorkerPulses pulses,
    ILogger<OperationsWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        var pulse = pulses.Register("Operations monitor", timer.Period);
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        do
        {
            pulse.Tick();
            try
            {
                await using var batch = factory.CreateAsyncScope();
                var admins = await batch.ServiceProvider.GetRequiredService<TuesdayDbContext>().Memberships
                    .IgnoreQueryFilters().AsNoTracking().Where(x => x.Role == TenantRole.Admin)
                    .Select(x => new { x.TenantId, x.UserId }).ToListAsync(ct);
                await Parallel.ForEachAsync(admins, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct },
                    async (admin, token) =>
                    {
                        try { await Visit(admin.TenantId, admin.UserId, token); }
                        catch (DbUpdateConcurrencyException) { /* Concurrent settings edit or another replica. */ }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        { log.LogWarning("Operations sweep skipped ({Kind})", ex.GetType().Name); }
                    });
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { log.LogWarning("Operations queue unavailable ({Kind})", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task Visit(Guid company, Guid owner, CancellationToken ct)
    {
        await using var scope = factory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContextSetter>().Resolve(company, owner, TenantRole.Admin);
        var db = services.GetRequiredService<TuesdayDbContext>();
        if (!await db.Memberships.AsNoTracking().AnyAsync(m => m.UserId == owner && m.Role == TenantRole.Admin, ct)) return;
        var monitor = services.GetRequiredService<OperationsMonitor>();
        var policy = await monitor.Policy(ct);
        if (policy.Revision == 0)
        {
            // Start the eligibility window here. Never replay historical failures on first install.
            if (await monitor.Configure(policy, ct) != null) return;
            policy = await monitor.Policy(ct);
        }
        if (policy.DailyLimit > 0)
        {
            try { await services.GetRequiredService<OperationsDesk>().RecoverAsync(policy.DailyLimit, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                db.ChangeTracker.Clear();
                log.LogWarning("Draft recovery deferred ({Kind})", ex.GetType().Name);
            }
        }
        if (!policy.Alerts && !policy.Daily && !policy.ScheduledChecks) return;
        var snapshot = await monitor.Report(ct);
        if (policy.ScheduledChecks)
        {
            var probes = services.GetRequiredService<OperationsProbes>();
            var refreshed = false;
            foreach (var item in snapshot.Connections.Where(x => x.Status is "Enabled" or "Configured" or "Expires soon" or "Linked"))
            {
                if (item.Probe?.Checked > DateTimeOffset.UtcNow.AddHours(-6)) continue;
                if (!(await monitor.Policy(ct)).ScheduledChecks) break;
                try
                {
                    var (result, _) = await probes.Check(item.Name, false, ct);
                    if (result != null) refreshed = true;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    db.ChangeTracker.Clear();
                    log.LogWarning("Operations check deferred for {Provider} ({Kind})", item.Name, ex.GetType().Name);
                }
            }
            if (refreshed) snapshot = await monitor.Report(ct);
        }
        await monitor.Publish(snapshot, DateTimeOffset.UtcNow, ct);
    }
}
