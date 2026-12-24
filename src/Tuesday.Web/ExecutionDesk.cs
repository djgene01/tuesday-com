using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record ExecutionItem(Guid Id, DateOnly Day, string Kind, string Title, string Detail, string Owner,
    DateOnly Due, string State, int Revision, bool Escalated, Guid? Output = null);
public sealed record ExecutionPlan(bool Enabled, int Revision, ExecutionItem[] Items);

public sealed class ExecutionDesk(TuesdayDbContext db, ITenantContext tenant)
{
    public const string Prefix = "execution:";
    private const string Changed = "Work changed. Refresh before continuing.";
    private sealed record QueueState(bool Enabled, ExecutionItem[] Items, DateOnly[] Imported, DateOnly[] Skip);
    private Guid Owner => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid user
        ? user : throw new UnauthorizedAccessException();
    private string Key => Prefix + Owner.ToString("N");
    public static Guid? OwnerOf(IntegrationSetting row) => row.Provider.StartsWith(Prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(row.Provider[Prefix.Length..], "N", out var id) ? id : null;

    private async Task<IntegrationSetting?> Load(CancellationToken ct, bool tracking = true)
    {
        var key = Key;
        var rows = tracking ? db.IntegrationSettings.AsTracking() : db.IntegrationSettings.AsNoTracking();
        return await rows.SingleOrDefaultAsync(x => x.Provider == key, ct);
    }

    private static QueueState Decode(IntegrationSetting? row) => row == null
        ? new(false, [], [], []) : JsonSerializer.Deserialize<QueueState>(row.ProtectedData)!;

    public async Task<ExecutionPlan> Read(CancellationToken ct)
    {
        var row = await Load(ct, false);
        var state = Decode(row);
        return new(state.Enabled, row?.Revision ?? 0, state.Items);
    }

    private async Task<string?> Save(IntegrationSetting? row, QueueState state, string action, string detail, CancellationToken ct)
    {
        var key = Key;
        var creating = row == null;
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        row.ProtectedData = JsonSerializer.Serialize(state);
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        db.Add(AuditEntry.Record(row.TenantId, Owner, "execution." + action, "Integration", key, detail));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || creating)
        {
            db.ChangeTracker.Clear();
            if (ex is not DbUpdateConcurrencyException && await Load(ct, false) == null) throw;
            return Changed;
        }
        return null;
    }

    public async Task<string?> Configure(bool enabled, int revision, CancellationToken ct)
    {
        var row = await Load(ct);
        if ((row?.Revision ?? 0) != revision) return Changed;
        var state = Decode(row);
        if (state.Enabled == enabled) return null;
        // Existing reviews stay available for manual import, including reviews made while paused.
        var key = BusinessOrchestrator.Prefix + Owner.ToString("N");
        var policy = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key, ct);
        DateOnly[] skip = enabled && policy != null ? BusinessOrchestrator.Decode(policy).Runs
            .Where(x => x.State == "Ready").Select(x => x.Day).ToArray() : [];
        return await Save(row, state with { Enabled = enabled, Skip = skip }, "configure", $"enabled={enabled}", ct);
    }

    private static readonly (string Role, string Kind, string Title, int Delay)[] Routes =
    [
        ("Executive Assistant", "CEO", "Resolve decisions and blockers", 0),
        ("Sales Director", "Sales", "Plan a deal follow-up", 1),
        ("Marketing Director", "Marketing", "Draft a campaign message", 2),
        ("Growth Director", "Growth", "Review channel performance", 3)
    ];

    public Task<string?> Import(BusinessRun run, CancellationToken ct) => ImportCore([run], false, ct);

    public async Task ImportReady(BusinessRun[] runs, CancellationToken ct) => await ImportCore(runs, true, ct);

    private async Task<string?> ImportCore(BusinessRun[] runs, bool automatic, CancellationToken ct)
    {
        var row = await Load(ct);
        var state = Decode(row);
        if (automatic && !state.Enabled) return null;
        var imported = state.Imported.ToHashSet();
        var items = new List<ExecutionItem>();
        var today = SalesBook.Today;
        foreach (var run in runs)
        {
            if (run.State != "Ready") continue;
            if (imported.Contains(run.Day) || automatic && state.Skip.Contains(run.Day))
            {
                if (!automatic) return null;
                continue;
            }
            // Director text is evidence only. It never supplies an action, owner, destination or deadline.
            var before = items.Count;
            foreach (var route in Routes)
            {
                var text = run.Notes.FirstOrDefault(x => x.Role == route.Role)?.Text?.Trim();
                if (string.IsNullOrEmpty(text)) continue;
                items.Add(new(Guid.NewGuid(), run.Day, route.Kind, route.Title, text[..Math.Min(2400, text.Length)],
                    route.Kind == "CEO" ? "CEO" : route.Role, SalesDirector.BusinessDate(today, route.Delay), "Open", 1, false));
            }
            if (items.Count > before) imported.Add(run.Day);
        }
        if (items.Count == 0) return automatic ? null : "Choose a completed review with director handoffs.";
        var controls = await CompanyControls.ReadAsync(db);
        if (controls.HoldPlans || controls.HoldBriefs) return "CEO controls paused review imports.";
        // Retain day keys even after closing and archiving work so a retry cannot resurrect it.
        int added = items.Count;
        items.AddRange(state.Items.Where(x => Active(x) || x.Day >= today.AddDays(-90)));
        return await Save(row, state with { Imported = imported.ToArray(), Items = items.ToArray() }, "import",
            $"automatic={automatic}, added={added}", ct);
    }

    private static bool Active(ExecutionItem item) => item.State is "Open" or "Doing";

    public Task<string?> Update(Guid id, int revision, string action, DateOnly? due, string? owner, CancellationToken ct)
        => Change(id, revision, action, due, owner, null, ct);

    public Task<string?> Attach(Guid id, int revision, Guid output, CancellationToken ct)
        => Change(id, revision, "attach", null, null, output, ct);

    private async Task<string?> Change(Guid id, int revision, string action, DateOnly? due, string? owner, Guid? output, CancellationToken ct)
    {
        var row = await Load(ct);
        var state = Decode(row);
        int index = Array.FindIndex(state.Items, x => x.Id == id);
        if (index < 0 || state.Items[index].Revision != revision) return Changed;
        var item = state.Items[index];
        var today = SalesBook.Today;
        var next = action switch
        {
            "start" when item.State == "Open" => item with { State = "Doing" },
            "complete" when Active(item) => item with { State = "Done" },
            "cancel" when Active(item) => item with { State = "Cancelled" },
            "reopen" when item.State is "Done" or "Cancelled" => item with { State = "Open", Escalated = false },
            "edit" when Active(item) && due is DateOnly date && date >= today && date <= today.AddDays(365)
                && owner is "CEO" or "Marketing Director" or "Growth Director" or "Sales Director" or "Executive Assistant"
                => item with { Due = date, Owner = owner, Escalated = false },
            "attach" when Active(item) && item.Kind is "Marketing" or "Sales" && item.Output == null
                && output.HasValue && output != Guid.Empty => item with { Output = output, State = "Doing" },
            _ => null
        };
        if (next == null) return "Check the task status, owner and due date. Choose today through the next 365 days.";
        state.Items[index] = next with { Revision = revision + 1 };
        return await Save(row, state, action, $"task={id}, revision={revision + 1}, output={next.Output}", ct);
    }

    public async Task Escalate(CancellationToken ct)
    {
        var row = await Load(ct);
        if (row == null) return;
        var state = Decode(row);
        int count = 0;
        var today = SalesBook.Today;
        for (int i = 0; i < state.Items.Length; i++)
        {
            var item = state.Items[i];
            if (!Active(item) || item.Escalated || item.Due >= today) continue;
            state.Items[i] = item with { Escalated = true, Revision = item.Revision + 1 };
            count++;
        }
        if (count == 0) return;
        var controls = await CompanyControls.ReadAsync(db);
        if (controls.HoldPlans || controls.HoldBriefs) return;
        db.Add(Notification.Create(row.TenantId, Owner, NotificationKind.Automation, "Overdue work",
            $"New overdue tasks: {count}. Review deadlines and owners.", "/executive/execution"));
        await Save(row, state, "escalate", $"count={count}", ct);
    }
}
