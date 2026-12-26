using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed record OperationsPolicy(bool Alerts = true, bool Daily = true, string Time = "07:00",
    bool ScheduledChecks = true, int DailyLimit = 1, DateTimeOffset EnabledSince = default, int Revision = 0);

public record HealthBrief(DateOnly Day, DateTimeOffset Published, string Summary, string[] Priorities);
public record OperationsWatch(OperationsPolicy Policy, HealthBrief[] Briefs, int Used, bool Held);
internal record MonitorState(string[] Incidents, HealthBrief[] Briefs);
internal record Incident(string Key, string Text);

public sealed class OperationsMonitor(TuesdayDbContext db, ITenantContext tenant, OperationsDesk desk,
    OperationsProbes probes)
{
    private const string Changed = "Settings changed. Refresh Operations and try again.";
    private Guid Owner => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid user
        ? user : throw new UnauthorizedAccessException();
    private static string PolicyKey(Guid owner) => $"ops:p:{owner:N}";
    private string StateKey => $"ops:s:{Owner:N}";

    private Task<bool> Authorized(CancellationToken ct)
    {
        var owner = Owner;
        return db.Memberships.AsNoTracking().AnyAsync(x => x.UserId == owner && x.Role == TenantRole.Admin, ct);
    }

    private static OperationsPolicy Decode(IntegrationSetting? row) => row == null ? new() :
        JsonSerializer.Deserialize<OperationsPolicy>(row.ProtectedData)! with { Revision = row.Revision };
    private static MonitorState State(IntegrationSetting? row) => row == null ? new([], []) :
        JsonSerializer.Deserialize<MonitorState>(row.ProtectedData)!;

    public static async Task<(int Limit, DateTimeOffset EnabledSince)> RecoveryPolicy(
        TuesdayDbContext db, Guid owner, CancellationToken ct)
    {
        var key = PolicyKey(owner);
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key, ct);
        var policy = Decode(row);
        return row != null && policy.DailyLimit is >= 1 and <= 3 && policy.EnabledSince != default
            ? (policy.DailyLimit, policy.EnabledSince) : (0, DateTimeOffset.MaxValue);
    }

    public async Task<OperationsPolicy> Policy(CancellationToken ct)
    {
        var key = PolicyKey(Owner);
        return Decode(await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key, ct));
    }

    public async Task<string?> Configure(OperationsPolicy input, CancellationToken ct)
    {
        var owner = Owner;
        if (!await Authorized(ct)) throw new UnauthorizedAccessException();
        if (input.DailyLimit is < 0 or > 3 || !TimeOnly.TryParseExact(input.Time, "HH:mm",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "Choose a valid SAST time and daily limit.";
        var key = PolicyKey(owner);
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key, ct);
        var prior = Decode(row);
        if (input.Revision != prior.Revision) return Changed;
        var now = DateTimeOffset.UtcNow;
        if (row == null)
        {
            row = new IntegrationSetting { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        var since = input.DailyLimit == 0 ? default :
            prior.EnabledSince == default || prior.DailyLimit == 0 ? now : prior.EnabledSince;
        row.Updated = now;
        row.Revision++;
        row.ProtectedData = JsonSerializer.Serialize(input with { EnabledSince = since, Revision = row.Revision });
        db.Add(AuditEntry.Record(row.TenantId, owner, "operations.policy", "Integration", key,
            $"alerts={input.Alerts}, daily={input.Daily}, time={input.Time}, checks={input.ScheduledChecks}, limit={input.DailyLimit}"));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return Changed; }
        db.Entry(row).State = EntityState.Detached;
        return null;
    }

    public async Task<OpsSnapshot> Report(CancellationToken ct)
    {
        var key = StateKey;
        var state = State(await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key, ct));
        var snapshot = await desk.Read(ct);
        return snapshot with
        {
            Connections = await probes.WithResults(snapshot.Connections, ct),
            Monitor = new(await Policy(ct), state.Briefs, await OperationsDesk.RecoveriesToday(db, Owner, ct),
                (await CompanyControls.ReadAsync(db)).HoldBriefs)
        };
    }

    // No model or external calls here. The notification and its deduplication state commit together.
    public async Task Publish(OpsSnapshot snapshot, DateTimeOffset now, CancellationToken ct)
    {
        if (!await Authorized(ct)) return;
        var key = StateKey;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key, ct);
        var previous = State(row);
        var policy = await Policy(ct);
        var local = now.ToOffset(TimeSpan.FromHours(2));
        var day = DateOnly.FromDateTime(local.DateTime);
        var due = policy.Daily && !previous.Briefs.Any(b => b.Day == day) &&
            TimeOnly.FromDateTime(local.DateTime) >= TimeOnly.ParseExact(policy.Time, "HH:mm", CultureInfo.InvariantCulture) &&
            !(await CompanyControls.ReadAsync(db)).HoldBriefs;
        var issues = Incidents(snapshot, now).ToArray();
        var keys = policy.Alerts ? issues.Select(i => i.Key).Order().ToArray() : [];
        var added = issues.Where(x => !previous.Incidents.Contains(x.Key)).ToArray();
        var briefs = previous.Briefs;
        if (!due && previous.Incidents.SequenceEqual(keys)) return;
        if (row == null)
        {
            row = new IntegrationSetting { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        void Notify(string title, string body) => db.Notifications.Add(Notification.Create(row.TenantId, Owner,
            NotificationKind.Automation, title, body, "/executive/operations#briefing"));
        if (due)
        {
            var brief = Brief(snapshot, day, now, issues);
            Notify($"Operations briefing · {day:dd MMM yyyy}", brief.Summary + " " + brief.Priorities.First());
            briefs = [brief, ..previous.Briefs.Take(6)];
        }
        if (policy.Alerts && added.Length > 0)
        {
            var extra = added.Length > 4 ? $" Plus {added.Length - 4} more." : "";
            Notify("Operations · " + CeoReport.Count(added.Length, "new alert"),
                string.Join(" ", added.Take(4).Select(x => x.Text).Distinct()) + extra);
        }
        row.Updated = now;
        row.Revision++;
        row.ProtectedData = JsonSerializer.Serialize(new MonitorState(keys, briefs));
        await db.SaveChangesAsync(ct);
        db.Entry(row).State = EntityState.Detached;
    }

    internal static string? Renewal(DateTimeOffset? expiry, DateTimeOffset now)
    {
        if (expiry == null || expiry > now.AddDays(14)) return null;
        if (expiry <= now) return "expired";
        if (expiry <= now.AddDays(1)) return "within 24 hours";
        return expiry <= now.AddDays(7) ? "within 7 days" : "within 14 days";
    }

    private static IEnumerable<Incident> Incidents(OpsSnapshot s, DateTimeOffset now)
    {
        foreach (var c in s.Connections)
        {
            if (Renewal(c.Expires, now) is string stage)
                yield return new($"renew:{c.Name}:{c.Expires!.Value.UtcTicks}:{stage}",
                    $"{c.Name} credentials {(stage == "expired" ? stage : "expire " + stage)}. Reconnect in Integrations.");
            else if (c.Status is "Locked" or "Reconnect" or "Check setup")
                yield return new($"setup:{c.Name}:{c.Status}", $"{c.Name} needs attention. Review settings.");
            if (c.Probe?.State == "Failed" && c.Status != "Expired")
                yield return new($"probe:{c.Name}", $"{c.Name} failed its live check. Review the connection.");
            if (c.Uncertain > 0) yield return new("uncertain:" + c.Name, $"{c.Name} needs delivery verification. Check before resending.");
            if (c.Paused > 0) yield return new("paused:" + c.Name, $"Review paused {c.Name} deliveries.");
            if (c.Outcome == "Rejected") yield return new($"declined:{c.Name}:{c.LastDecision?.UtcTicks}",
                $"Check the latest rejected {c.Name} delivery in the outbox.");
        }
        foreach (var worker in s.Workers.Where(x => x.State == "Delayed"))
            yield return new("worker:" + worker.Name, $"{worker.Name} polling is delayed. Check the worker.");
        foreach (var queued in s.Queue.Where(x => x.Late > 0))
            yield return new($"late:{queued.Role}:{queued.Kind}", $"Review delayed {queued.Role} jobs.");
        foreach (var a in s.Agents.Where(x => x.Status is "Stopped" or "Check task"))
            yield return new("agent:" + a.Name, $"Review {a.Name} activity.");
        foreach (var failure in s.Failures.Where(x => x.When >= now.AddDays(-1)))
            yield return new("draft:" + failure.Id, "A private draft failed. Review draft recovery.");
        if (s.LatestFailedImage is { } image && image >= now.AddDays(-1))
            yield return new("image:" + image.UtcTicks, "An image job failed. Check your image jobs.");
        if (s.OverBudget) yield return new("budget", "Estimated monthly activity reached budget. Review CEO controls.");
    }

    internal static HealthBrief Preview(OpsSnapshot s) =>
        Brief(s, DateOnly.FromDateTime(s.AsOf.ToOffset(TimeSpan.FromHours(2)).DateTime),
            s.AsOf, Incidents(s, s.AsOf).ToArray());

    private static HealthBrief Brief(OpsSnapshot s, DateOnly day, DateTimeOffset now, Incident[] issues)
    {
        var spend = s.Cost is decimal cost ? $"Estimated month to date R{cost:N2}" : "Set rates to estimate monthly costs";
        var summary = $"{s.Running} running · {s.Late} delayed · {CeoReport.Count(s.DelayedWorkers, "delayed worker")} · " +
            $"{CeoReport.Count(s.ConnectionAlerts, "integration alert")} · {CeoReport.Count(s.Overdue, "overdue task")} · " +
            $"{CeoReport.Count(s.AwaitingReview, "draft")} to review. {spend}.";
        var actions = issues.Select(i => i.Text).ToList();
        if (s.Overdue > 0) actions.Add("Review overdue tasks in the Execution engine.");
        if (s.AwaitingReview > 0) actions.Add("Open Experts to review waiting drafts.");
        if (s.PublishingPaused) actions.Add("Agent publishing is paused.");
        if (s.Held > 0) actions.Add("Review active CEO pauses.");
        if (actions.Count == 0) actions.Add("No immediate action flagged by the latest checks.");
        return new(day, now, summary, actions.Distinct().Take(10).ToArray());
    }
}
