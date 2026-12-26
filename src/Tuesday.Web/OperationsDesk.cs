using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record OpsConnection(string Name, string Status, string Link, bool Attention,
    DateTimeOffset? LastDecision = null, string? Outcome = null, int Uncertain = 0, int Paused = 0,
    DateTimeOffset? Expires = null, ProbeResult? Probe = null);
public record OpsQueue(string Role, string Kind, int Running, int Waiting, int Late);
public record OpsAgent(string Name, string Mode, string Status, DateTimeOffset? Next, string Link);
public record OpsFailure(Guid Id, string Expert, DateTimeOffset When, string Reason, string? Blocked, string Link);
public record OpsSnapshot(DateTimeOffset AsOf, decimal? Cost, decimal? Budget, decimal? TextRate, decimal? ImageRate,
    ActivityRow[] Usage, ActivityRow[] ByRole, int ActivePlans, int Running, int Late, int AwaitingReview,
    bool PublishingPaused, WorkerStatus[] Workers, List<OpsConnection> Connections, List<OpsAgent> Agents,
    List<OpsFailure> Failures, int FailedDrafts, int OpenTasks, int Overdue, int FailedImages, int Held, OpsQueue[] Queue)
{
    public OperationsWatch? Monitor { get; init; }
    public DateTimeOffset? LatestFailedImage { get; init; }
    public int DelayedWorkers => Workers.Count(x => x.State == "Delayed");
    public int ConnectionAlerts => Connections.Count(x => x.Attention);
    public bool OverBudget => Budget.HasValue && Cost >= Budget;
}

public sealed partial class OperationsDesk(TuesdayDbContext db, ITenantContext tenant, ExecutiveDesk executive,
    HermesExperts hermes, ConnectionStore store, WorkerPulses pulses, ExecutionDesk execution,
    DepartmentManagers managers, BusinessOrchestrator orchestrator, GrowthDesk growth)
{
    private Guid Owner => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid user
        ? user : throw new UnauthorizedAccessException();
    private IQueryable<ExpertTurn> Failed(Guid owner, DateTimeOffset since) =>
        db.Set<ExpertTurn>().Where(x => x.OwnerId == owner && x.State == DraftState.Failed && x.Started >= since);

    internal static DateTimeOffset MonthStart(DateOnly today) =>
        new DateTimeOffset(today.Year, today.Month, 1, 0, 0, 0, TimeSpan.FromHours(2)).ToUniversalTime();

    public async Task<OpsSnapshot> Read(CancellationToken ct)
    {
        var owner = Owner;
        var now = DateTimeOffset.UtcNow;
        var today = SalesBook.Today;
        var controls = await CompanyControls.ReadAsync(db);
        var (cost, usage, roles) = await executive.UsageAsync(controls, MonthStart(today), now);
        var turns = db.Set<ExpertTurn>().AsNoTracking();
        var images = db.Set<MarketingVisual>().AsNoTracking();
        var stale = now.AddMinutes(-10);
        // Never expose private agent names or brief text through a company-wide queue.
        var textQueue = await turns.Where(x => x.State == DraftState.Scheduled || x.State == DraftState.Running)
            .GroupBy(x => x.Expert).Select(g => new
            {
                Role = g.Key, Kind = "Draft", Running = g.Count(x => x.State == DraftState.Running),
                Waiting = g.Count(x => x.State == DraftState.Scheduled),
                Late = g.Count(x => x.State == DraftState.Running ? x.Started < stale : x.Due < stale)
            }).ToListAsync(ct);
        var imageQueue = await images.Where(x => x.State == VisualState.Queued || x.State == VisualState.Generating)
            .GroupBy(x => x.Agent).Select(g => new
            {
                Role = g.Key, Kind = "Image", Running = g.Count(x => x.State == VisualState.Generating),
                Waiting = g.Count(x => x.State == VisualState.Queued),
                Late = g.Count(x => x.State == VisualState.Generating ? x.Started < stale : x.Created < stale)
            }).ToListAsync(ct);
        var queue = textQueue.Concat(imageQueue)
            .GroupBy(x => new { Role = HermesExperts.Roles.ContainsKey(x.Role) ? x.Role : "Custom experts", x.Kind })
            .Select(g => new OpsQueue(g.Key.Role, g.Key.Kind, g.Sum(x => x.Running), g.Sum(x => x.Waiting), g.Sum(x => x.Late)))
            .OrderByDescending(x => x.Late).ThenBy(x => x.Role).ToArray();
        var running = queue.Sum(x => x.Running);
        var late = queue.Sum(x => x.Late);
        var plans = db.Set<AgentPlan>().AsNoTracking();
        var active = await plans.CountAsync(x => !x.Paused && x.Frequency != Frequency.Manual, ct);
        var myPlans = await plans.Where(x => x.OwnerId == owner).ToListAsync(ct);
        var agents = new List<OpsAgent>();
        foreach (var specialist in ExpertDesk.Team)
        {
            var plan = myPlans.FirstOrDefault(x => x.Expert == specialist.Role);
            var last = plan == null ? null : await turns.Where(x => x.OwnerId == owner && x.PlanId == plan.Id &&
                x.ParentId == null).OrderByDescending(x => x.Created).Select(x => (DraftState?)x.State).FirstOrDefaultAsync(ct);
            var status = plan == null ? "Not set up" : plan.Paused ? "Paused" :
                controls.HoldPlans && plan.Frequency != Frequency.Manual ? "On hold" : last?.ToString() ?? "No runs";
            agents.Add(new(specialist.Role, plan?.Frequency.ToString() ?? "—", status, plan?.NextDue,
                "/agents?role=" + Uri.EscapeDataString(specialist.Role)));
        }
        var business = await orchestrator.Settings(ct);
        var board = await execution.Read(ct);
        var policy = await managers.Read(ct);
        var growthPlan = await growth.Settings(ct);
        var open = board.Items.Where(x => x.State is "Open" or "Doing").ToArray();
        var held = controls.HoldPlans || controls.HoldBriefs;
        agents.Add(new("Business Orchestrator", business.Cadence, held ? "On hold" :
            business.Queued ? "Queued" : business.Runs.FirstOrDefault()?.State ?? "No runs", null, "/executive/orchestrator"));
        agents.Add(new("Execution engine", board.Enabled ? "Auto import" : "Manual import",
            $"{open.Length} open", null, "/executive/execution"));
        foreach (var kind in new[] { "Sales", "Marketing" })
        {
            var enabled = kind == "Sales" ? policy.Sales : policy.Channel != "Off";
            var attempt = policy.History.FirstOrDefault(x => x.Kind == kind && x.Day == today);
            agents.Add(new(kind + " manager", kind == "Sales" ? "Follow-ups" : policy.Channel,
                !enabled ? "Off" : held || controls.HoldFollowUps ? "On hold" : attempt == null ? "Standing by" :
                attempt.Result == "Draft created" || attempt.Result.StartsWith("Follow-up set", StringComparison.Ordinal)
                    ? "Done today" : "Check task", null, "/executive/managers"));
        }
        agents.Add(new("Growth Director", growthPlan.Mode, growthPlan.Mode switch
        {
            "Off" => "Off",
            "Brief" => controls.HoldBriefs ? "On hold" : growthPlan.LastRun == today ? "Checked today" : "Standing by",
            _ => controls.HoldPlans || controls.HoldFollowUps ? "On hold" : $"{growthPlan.Used} / {growthPlan.Limit} today"
        }, null, "/growth"));
        var recent = Failed(owner, now.AddDays(-30)).AsNoTracking();
        var failures = new List<OpsFailure>();
        foreach (var job in await recent.OrderByDescending(x => x.Started).Take(20).ToListAsync(ct))
            failures.Add(new(job.Id, job.Expert, job.Started!.Value, job.Outcome ?? "Draft unavailable.",
                await Blocked(job, controls, cost, ct), ExpertDesk.ReviewLink(job)));
        var failedImages = images.Where(x => x.OwnerId == owner && x.State == VisualState.Failed && x.Started >= now.AddDays(-30));
        return new(now, cost, controls.Budget, controls.TextRate, controls.ImageRate, usage, roles, active, running,
            late, await turns.CountAsync(x => x.OwnerId == owner && x.State == DraftState.Review, ct),
            (await new PublishingAccess(db, tenant).PauseAsync()).Paused, pulses.Read(now),
            await Connections(now, ct), agents, failures, await recent.CountAsync(ct), open.Length,
            open.Count(x => x.Due < today), await failedImages.CountAsync(ct),
            new[] { controls.HoldPlans, controls.HoldFollowUps, controls.HoldBriefs }.Count(x => x), queue)
        {
            LatestFailedImage = await failedImages.OrderByDescending(x => x.Started).Select(x => x.Started).FirstOrDefaultAsync(ct)
        };
    }

    private async Task<List<OpsConnection>> Connections(DateTimeOffset now, CancellationToken ct)
    {
        var rows = new List<OpsConnection>();
        var ready = hermes.Ready;
        rows.Add(new("Hermes", ready ? "Configured" : "Check setup", "/integrations/settings?provider=Hermes", !ready));
        var grant = store.ReportsGrant();
        var app = store.OAuthApp(ChannelOAuth.Reports);
        var linked = grant.SignedIn && grant.RefreshToken.Length > 0 && grant.ClientId == app.ClientId &&
            ChannelOAuth.Validate(ChannelOAuth.Reports, app) == null;
        var reconnect = grant.Locked || grant.SignedIn && !linked;
        rows.Add(new("Google reporting", reconnect ? "Reconnect" : linked ? "Linked" : "Not linked",
            "/integrations/google", reconnect));
        foreach (var channel in Enum.GetValues<Channel>())
        {
            var value = store.Read(channel.ToString());
            var connection = ChannelGateway.Describe(channel, value);
            var state = value.Locked ? "Locked" : value.Expires <= now ? "Expired" :
                !connection.Configured ? value.Enabled || value.HasCredential ? "Check setup" : "Not set up" :
                !connection.Enabled ? "Disabled" : value.Expires <= now.AddDays(14) ? "Expires soon" : "Enabled";
            var jobs = db.Set<Delivery>().AsNoTracking().Where(x => x.Channel == channel);
            var uncertain = await jobs.CountAsync(x => x.State == DeliveryState.Uncertain ||
                x.State == DeliveryState.Sending && x.Decided < now.AddMinutes(-10), ct);
            var paused = await jobs.CountAsync(x => x.State == DeliveryState.Paused, ct);
            var last = await jobs.Where(x => x.Account == connection.Account && (x.State == DeliveryState.Accepted ||
                x.State == DeliveryState.Rejected || x.State == DeliveryState.Uncertain))
                .OrderByDescending(x => x.Decided).Select(x => new { x.State, x.Decided }).FirstOrDefaultAsync(ct);
            var alert = state is "Locked" or "Expired" or "Check setup" or "Expires soon" ||
                uncertain + paused > 0 || last?.State == DeliveryState.Rejected;
            rows.Add(new(channel.ToString(), state, "/integrations/settings?provider=" + channel,
                alert, last?.Decided, last?.State.ToString(), uncertain, paused, value.Expires));
        }
        return rows;
    }

    private async Task<string?> Blocked(ExpertTurn job, CompanyControls controls, decimal? cost, CancellationToken ct)
    {
        if (job.ParentId != null) return "Review the original handoff.";
        if (job.Trigger is "Recovery" or Automatic) return "Already retried. Review the brief before starting another run.";
        if (controls.HoldPlans || controls.HoldBriefs) return "CEO controls have paused recovery.";
        if (!hermes.Ready) return "Check Hermes settings first.";
        var units = 1;
        if (job.PlanId is Guid planId)
        {
            var plan = await db.Set<AgentPlan>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == planId &&
                x.OwnerId == job.OwnerId && x.Expert == job.Expert, ct);
            if (plan == null || plan.Paused || plan.Revision != job.PlanRevision) return "Plan changed or paused.";
            if (plan.Handoff.Length > 0) units++;
            if (await db.Set<ExpertTurn>().AnyAsync(x => x.OwnerId == job.OwnerId && x.PlanId == planId &&
                x.Id != job.Id && (x.Created >= job.Created || x.State == DraftState.Running || x.State == DraftState.Scheduled), ct))
                return "A newer or pending plan run exists.";
        }
        return BudgetIssue(controls, cost, units);
    }

    internal static string? BudgetIssue(CompanyControls controls, decimal? cost, int units)
    {
        return controls.Budget is decimal budget && (controls.TextRate == null || cost == null ||
            cost + units * controls.TextRate > budget) ? "Check estimated budget and rates." : null;
    }

    public async Task<(Guid? Id, string? Error)> Retry(Guid id, bool confirm, CancellationToken ct)
    {
        var owner = Owner;
        if (!confirm) return (null, "Confirm the model usage first.");
        var now = DateTimeOffset.UtcNow;
        var job = await Failed(owner, now.AddDays(-30)).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (job == null) return (null, "This failed run is no longer available.");
        var controls = await CompanyControls.ReadAsync(db);
        var cost = controls.Budget == null ? null : (await executive.UsageAsync(controls, MonthStart(SalesBook.Today), now)).Cost;
        if (await Blocked(job, controls, cost, ct) is string reason) return (null, reason);
        var next = QueueRetry(job, now, false);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return (null, "Another request already claimed this run."); }
        return (next.Id, null);
    }

    private ExpertTurn QueueRetry(ExpertTurn job, DateTimeOffset now, bool automatic)
    {
        // Changing the original state claims it via EF's concurrency token in the same commit as the new job.
        var next = new ExpertTurn
        {
            TenantId = job.TenantId, OwnerId = job.OwnerId, Expert = job.Expert, Brief = job.Brief, Guidance = job.Guidance,
            PlanId = job.PlanId, PlanRevision = job.PlanRevision, Trigger = automatic ? Automatic : "Recovery",
            State = DraftState.Scheduled, Created = now, Due = now
        };
        job.State = DraftState.Retried;
        db.Add(next);
        db.Add(AuditEntry.Record(job.TenantId, job.OwnerId, automatic ? "operations.autoretry" : "operations.retry",
            nameof(ExpertTurn), job.Id.ToString(), next.Id.ToString()));
        return next;
    }
}
