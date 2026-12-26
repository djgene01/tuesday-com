using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed partial class OperationsDesk
{
    internal const string Automatic = "AutoRecovery";
    internal const string RateLimited = "Hermes declined this draft due to a rate limit (HTTP 429).";
    private sealed record Reservations(DateOnly Day, int Used);
    private static string CounterKey(Guid owner) => $"ops:r:{owner:N}";

    private static int Used(IntegrationSetting? row, DateOnly day)
    {
        if (row == null) return 0;
        var count = JsonSerializer.Deserialize<Reservations>(row.ProtectedData)!;
        return count.Day == day ? count.Used : 0;
    }

    public static async Task<int> RecoveriesToday(TuesdayDbContext db, Guid owner, CancellationToken ct)
    {
        var key = CounterKey(owner);
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key, ct);
        return Used(row, SalesBook.Today);
    }

    internal static async Task<bool> CanDispatchAutomatic(TuesdayDbContext db, ExpertTurn turn, CancellationToken ct)
    {
        var policy = await OperationsMonitor.RecoveryPolicy(db, turn.OwnerId, ct);
        if (policy.Limit is < 1 or > 3 || policy.EnabledSince > turn.Created ||
            turn.Created < DateTimeOffset.UtcNow.AddMinutes(-30) || turn.ParentId != null || turn.PlanId == null)
            return false;
        var used = await RecoveriesToday(db, turn.OwnerId, ct);
        if (used < 1 || used > policy.Limit ||
            DateOnly.FromDateTime(turn.Created.ToOffset(TimeSpan.FromHours(2)).DateTime) != SalesBook.Today)
            return false;
        return await db.Set<AgentPlan>().AnyAsync(p => p.Id == turn.PlanId && p.OwnerId == turn.OwnerId &&
            p.Revision == turn.PlanRevision && !p.Paused && p.Handoff == "" && p.Expert == turn.Expert &&
            (p.Frequency == Frequency.Daily || p.Frequency == Frequency.Weekly), ct);
    }

    // One new private draft per sweep. No publishing, images, handoffs or retry chains.
    public async Task<int> RecoverAsync(int dailyLimit, CancellationToken ct)
    {
        var owner = Owner;
        if (dailyLimit is < 1 or > 3 || !await db.Memberships.AsNoTracking()
            .AnyAsync(x => x.UserId == owner && x.Role == TenantRole.Admin, ct)) return 0;
        var policy = await OperationsMonitor.RecoveryPolicy(db, owner, ct);
        if (policy.Limit is < 1 or > 3) return 0;
        var today = SalesBook.Today;
        var key = CounterKey(owner);
        var counter = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key, ct);
        var used = Used(counter, today);
        if (used >= Math.Min(dailyLimit, policy.Limit)) return 0;
        var now = DateTimeOffset.UtcNow;
        var cooldown = now.AddMinutes(-5);
        if (await db.Set<ExpertTurn>().AnyAsync(x => x.OwnerId == owner && x.Trigger == Automatic &&
            (x.State == DraftState.Scheduled || x.State == DraftState.Running || x.Created > cooldown), ct))
            return 0;

        var eligible = await Failed(owner, now.AddHours(-2)).Where(x =>
            x.Created >= policy.EnabledSince && x.Started <= cooldown && x.Outcome == RateLimited &&
            x.PlanId != null && x.ParentId == null && x.Answer == null &&
            db.Set<AgentPlan>().Any(p => p.Id == x.PlanId && p.OwnerId == owner && !p.Paused &&
                p.Revision == x.PlanRevision && p.Expert == x.Expert && p.Handoff == "" &&
                (p.Frequency == Frequency.Daily && x.Trigger == "Daily" ||
                 p.Frequency == Frequency.Weekly && x.Trigger == "Weekly")))
            .OrderBy(x => x.Started).ThenBy(x => x.Id).ToListAsync(ct);
        if (eligible.Count == 0) return 0;
        var controls = await CompanyControls.ReadAsync(db);
        var cost = controls.Budget == null ? null : (await executive.UsageAsync(controls, MonthStart(today), now)).Cost;
        foreach (var job in eligible)
        {
            if (await Blocked(job, controls, cost, ct) != null) continue;
            // Save both concurrency tokens, the notification and audit event in the queue insert's transaction.
            var next = QueueRetry(job, now, true);
            if (counter == null)
            {
                counter = new IntegrationSetting { TenantId = job.TenantId, Provider = key, ProtectedData = "" };
                db.Add(counter);
            }
            counter.Revision++;
            counter.Updated = now;
            counter.ProtectedData = JsonSerializer.Serialize(new Reservations(today, used + 1));
            db.Notifications.Add(Notification.Create(job.TenantId, owner, NotificationKind.Automation,
                "Automatic draft recovery queued", "Hermes rate-limited a scheduled draft. One retry is queued for private review.",
                ExpertDesk.ReviewLink(next)));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return 0; }
            catch (DbUpdateException ex) when (ex.Entries.Any(e => e.Entity == counter && e.State == EntityState.Added))
            {
                db.ChangeTracker.Clear();
                if (!await db.IntegrationSettings.AnyAsync(x => x.Provider == key, ct)) throw;
                return 0;
            }
            return 1;
        }
        return 0;
    }
}
