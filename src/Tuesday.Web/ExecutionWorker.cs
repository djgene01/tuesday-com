using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class ExecutionWorker(IServiceScopeFactory factory, ILogger<ExecutionWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var pulse = pulses.Register("Execution & managers", timer.Period);
        while (await timer.WaitForNextTickAsync(ct))
        {
            pulse.Tick();
            try
            {
                await using var batch = factory.CreateAsyncScope();
                var rows = await batch.ServiceProvider.GetRequiredService<TuesdayDbContext>().IntegrationSettings
                    .IgnoreQueryFilters().AsNoTracking().Where(x => x.Provider.StartsWith(ExecutionDesk.Prefix)).ToListAsync(ct);
                foreach (var row in rows)
                {
                    try
                    {
                        if (ExecutionDesk.OwnerOf(row) is not Guid owner) continue;
                        await using var scope = factory.CreateAsyncScope();
                        var services = scope.ServiceProvider;
                        var db = services.GetRequiredService<TuesdayDbContext>();
                        if (!await db.Memberships.IgnoreQueryFilters().AnyAsync(x => x.TenantId == row.TenantId &&
                            x.UserId == owner && x.Role == TenantRole.Admin,ct)) continue;
                        services.GetRequiredService<ITenantContextSetter>().Resolve(row.TenantId,owner,TenantRole.Admin);
                        var desk = services.GetRequiredService<ExecutionDesk>();
                        if ((await desk.Read(ct)).Enabled)
                        {
                            var policy = await services.GetRequiredService<BusinessOrchestrator>().Settings(ct);
                            await desk.ImportReady(policy.Runs,ct);
                        }
                        await desk.Escalate(ct);
                        await services.GetRequiredService<DepartmentManagers>().Run(ct);
                    }
                    catch (DbUpdateConcurrencyException) { }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    { log.LogWarning("Execution interrupted ({Kind})",ex.GetType().Name); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { log.LogWarning("Execution queue unavailable ({Kind})",ex.GetType().Name); }
        }
    }
}
