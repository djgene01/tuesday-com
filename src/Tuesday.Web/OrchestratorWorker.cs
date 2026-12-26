using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed class OrchestratorWorker(IServiceScopeFactory factory, ILogger<OrchestratorWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var pulse = pulses.Register("Orchestrator", timer.Period);
        while (await timer.WaitForNextTickAsync(ct))
        {
            pulse.Tick();
            try
            {
                var now = DateTimeOffset.UtcNow;
                await using var batch = factory.CreateAsyncScope();
                var rows = await batch.ServiceProvider.GetRequiredService<TuesdayDbContext>().IntegrationSettings
                    .IgnoreQueryFilters().AsNoTracking().Where(x => x.Provider.StartsWith(BusinessOrchestrator.Prefix)).ToListAsync(ct);
                foreach (var row in rows)
                {
                    try
                    {
                        var policy = BusinessOrchestrator.Decode(row);
                        if (!BusinessOrchestrator.Due(policy,now) && policy.Runs.FirstOrDefault()?.State != "Running") continue;
                        await using var scope = factory.CreateAsyncScope();
                        var services = scope.ServiceProvider;
                        var db = services.GetRequiredService<TuesdayDbContext>();
                        if (!await db.Memberships.IgnoreQueryFilters().AnyAsync(x => x.TenantId == row.TenantId &&
                            x.UserId == policy.Owner && x.Role == TenantRole.Admin,ct)) continue;
                        services.GetRequiredService<ITenantContextSetter>().Resolve(row.TenantId,policy.Owner,TenantRole.Admin);
                        await services.GetRequiredService<BusinessOrchestrator>().Run(now,ct);
                    }
                    catch (DbUpdateConcurrencyException) { }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    { log.LogWarning("Orchestration interrupted ({Kind})",ex.GetType().Name); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { log.LogWarning("Orchestration queue unavailable ({Kind})",ex.GetType().Name); }
        }
    }
}
