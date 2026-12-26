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

public record GrowthSettings(string Mode,int Limit,int Used,int Revision,string Status,DateOnly? LastRun);
internal record GrowthPolicy(Guid Owner, GrowthSettings Settings);

public sealed class GrowthDesk(TuesdayDbContext db, ITenantContext tenant, ExecutiveDesk executive,
    MarketingDesk marketing, HermesExperts hermes, VisualDesk visuals, SeoDirector? seo = null)
{
    internal const string Key = "Growth.Director";
    internal static GrowthPolicy Decode(IntegrationSetting row) =>
        JsonSerializer.Deserialize<GrowthPolicy>(row.ProtectedData)!;
    private Guid Admin() => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid id
        ? id : throw new UnauthorizedAccessException();

    public Task<GrowthReport> Report(CancellationToken ct)
    {
        Admin();
        return GrowthAnalysis.Build(db,ct);
    }

    public async Task<GrowthSettings> Settings(CancellationToken ct)
    {
        Admin();
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == Key,ct);
        if (row == null) return new("Off",0,0,0,"No scheduled checks yet.",null);
        var settings = Decode(row).Settings;
        return settings with { Used = settings.LastRun == SalesBook.Today ? settings.Used : 0 };
    }

    private static void Store(IntegrationSetting row,Guid owner,GrowthSettings settings)
    {
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        row.ProtectedData = JsonSerializer.Serialize(new GrowthPolicy(owner,settings with { Revision = row.Revision }));
    }

    public async Task<string?> Configure(string mode,int limit,int revision,CancellationToken ct)
    {
        var owner = Admin();
        if (mode is not ("Off" or "Brief" or "Draft") || limit is < 0 or > 5 || mode == "Draft" && limit == 0)
            return "Choose a mode and allow one to five daily attempts for automatic drafts.";
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == Key,ct);
        if ((row?.Revision ?? 0) != revision) return "Settings changed. Refresh before saving.";
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value, Provider = Key, ProtectedData = "" };
            db.Add(row);
        }
        var settings = revision == 0 ? new GrowthSettings(mode,limit,0,0,"No scheduled checks yet.",null) : Decode(row).Settings;
        Store(row,owner,settings with { Mode = mode,Limit = mode == "Draft" ? limit : 0 });
        db.Add(AuditEntry.Record(row.TenantId,owner,"growth.settings","Integration",Key,$"mode={mode}, limit={limit}"));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return "Another update was saved. Refresh before trying again."; }
        return null;
    }

    public async Task Run(DateTimeOffset now,CancellationToken ct)
    {
        var local = now.ToOffset(TimeSpan.FromHours(2));
        var today = DateOnly.FromDateTime(local.DateTime);
        if (local.Hour < 7 || today != SalesBook.Today) return;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == Key,ct);
        if (row == null) return;
        var (owner,settings) = Decode(row);
        if (settings.Mode == "Off" || settings.LastRun >= today || owner != tenant.UserId || owner != Admin()) return;
        async Task<bool> Authorized() => await db.Memberships.AsNoTracking().AnyAsync(x =>
            x.TenantId == row.TenantId && x.UserId == owner && x.Role == TenantRole.Admin,ct);
        if (!await Authorized()) return;
        var report = await Report(ct);
        var controls = await CompanyControls.ReadAsync(db);
        var notify = !controls.HoldBriefs;
        var priorities = seo != null && notify && !controls.HoldPlans ? await seo.Record(ct) : 0;
        if (notify) db.Add(Notification.Create(row.TenantId,owner,NotificationKind.Automation,
            $"Growth report · {today:dd MMM}",priorities == 0 ? report.Brief : $"{priorities} SEO priorities. {report.Brief}",priorities == 0 ? "/growth" : "/growth/seo"));
        settings = settings with { LastRun = today, Used = 0, Status = notify ? "Daily report delivered." : "Briefings paused by CEO controls." };
        Store(row,owner,settings);
        await db.SaveChangesAsync(ct);
        if (settings.Mode != "Draft") return;

        var completed = 0;
        string? reason = null;
        foreach (var item in report.Items.Where(x => x.CampaignId != null && x.Channel != null)
                     .DistinctBy(x => (x.CampaignId,x.Channel)))
        {
            if (settings.Used >= settings.Limit || !await Authorized()) break;
            controls = await CompanyControls.ReadAsync(db);
            if (controls.HoldPlans || controls.HoldFollowUps) { reason = "CEO controls paused drafts."; break; }
            var id = item.CampaignId!.Value;
            var channel = item.Channel!;
            if (!await ProductLaunches.SourceCurrent(db,id) || await db.Set<Creative>().AnyAsync(x =>
                x.CampaignId == id && x.Channel == channel && x.State != CreativeState.Published,ct)) continue;
            var plan = await MarketingDirector.PlanAsync(db,id);
            var idea = plan?.Ideas.SingleOrDefault(x => x.Channel == channel);
            if (idea?.PublishAt == null || idea.Finding != "Decline ≥20%") continue;
            if (controls.Budget is decimal budget)
            {
                var estimate = (await executive.CeoAsync(await executive.ReportAsync(30))).EstimatedCost;
                if (controls.TextRate is not decimal rate || estimate == null || estimate + rate > budget)
                { reason = "Check monthly budget and cost estimates in CEO controls."; break; }
            }
            settings = settings with { Used = settings.Used + 1, Status = "Draft attempt reserved. Check Marketing before retrying." };
            Store(row,owner,settings);
            db.Add(AuditEntry.Record(row.TenantId,owner,"growth.attempt","Campaign",id.ToString(),channel));
            await db.SaveChangesAsync(ct);
            var (draft,error) = await MarketingDirector.PrepareAsync(db,marketing,hermes,visuals,id,plan!.Revision,channel,idea.PublishAt,false,ct);
            if (draft == null) { reason = error; break; }
            completed++;
            db.Add(Notification.Create(row.TenantId,owner,NotificationKind.Automation,
                $"{channel} draft ready",plan.Name,draft.Link));
            await db.SaveChangesAsync(ct);
        }
        Store(row,owner,settings with { Status = $"{(notify ? "Report delivered." : "Report paused.")} {completed} drafts created. {reason}".Trim() });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class GrowthWorker(IServiceScopeFactory factory, ILogger<GrowthWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var pulse = pulses.Register("Growth Director", timer.Period);
        while (await timer.WaitForNextTickAsync(ct))
        {
            pulse.Tick();
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (now.ToOffset(TimeSpan.FromHours(2)).Hour < 7) continue;
                await using var batch = factory.CreateAsyncScope();
                var rows = await batch.ServiceProvider.GetRequiredService<TuesdayDbContext>().IntegrationSettings
                    .IgnoreQueryFilters().AsNoTracking().Where(x => x.Provider == GrowthDesk.Key).ToListAsync(ct);
                foreach (var row in rows)
                {
                    try
                    {
                        var policy = GrowthDesk.Decode(row);
                        if (policy.Settings.Mode == "Off" || policy.Settings.LastRun >= SalesBook.Today) continue;
                        await using var scope = factory.CreateAsyncScope();
                        var services = scope.ServiceProvider;
                        var db = services.GetRequiredService<TuesdayDbContext>();
                        if (!await db.Memberships.IgnoreQueryFilters().AnyAsync(x => x.TenantId == row.TenantId &&
                            x.UserId == policy.Owner && x.Role == TenantRole.Admin,ct)) continue;
                        services.GetRequiredService<ITenantContextSetter>().Resolve(row.TenantId,policy.Owner,TenantRole.Admin);
                        await services.GetRequiredService<GrowthDesk>().Run(now,ct);
                    }
                    catch (DbUpdateConcurrencyException) { }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    { log.LogWarning("Growth check interrupted ({Kind})",ex.GetType().Name); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { log.LogWarning("Growth queue unavailable ({Kind})",ex.GetType().Name); }
        }
    }
}
