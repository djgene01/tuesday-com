using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class OperationsProbes(TuesdayDbContext db, ITenantContext tenant, OperationsChecks checks,
    ConnectionStore store)
{
    public static readonly string[] Names = ["Hermes", "Google reporting", ..Enum.GetNames<Channel>()];
    private sealed record SavedCheck(int Version, int AppVersion, ProbeResult? Result);
    private Guid Owner => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid user
        ? user : throw new UnauthorizedAccessException();
    private string Prefix => $"ops:c:{Owner:N}:";
    private string Key(string name) => Prefix + (name == "Google reporting" ? "Google" : name);
    private Task<bool> Authorized(CancellationToken ct)
    {
        var owner = Owner;
        return db.Memberships.AsNoTracking().AnyAsync(m => m.UserId == owner && m.Role == TenantRole.Admin, ct);
    }

    private SavedCheck Version(string name) => name == "Google reporting"
        ? new(store.ReportsGrant().Revision, store.OAuthApp(ChannelOAuth.Reports).Revision, null)
        : new(store.Read(name).Revision, 0, null);

    public async Task<List<OpsConnection>> WithResults(List<OpsConnection> rows, CancellationToken ct)
    {
        var prefix = Prefix;
        var saved = await db.IntegrationSettings.AsNoTracking().Where(x => x.Provider.StartsWith(prefix))
            .ToDictionaryAsync(x => x.Provider, ct);
        return rows.Select(row =>
        {
            if (!saved.TryGetValue(Key(row.Name), out var item)) return row;
            var last = JsonSerializer.Deserialize<SavedCheck>(item.ProtectedData);
            if (last?.Result is not { } result || result.Name != row.Name || (last with { Result = null }) != Version(row.Name))
                return row;
            return row with { Probe = result, Attention = row.Attention || result.State == "Failed" };
        }).ToList();
    }

    public async Task<(ProbeResult? Result, string? Error)> Check(string name, bool manual, CancellationToken ct)
    {
        if (!Names.Contains(name)) return (null, "Select a supported service.");
        if (!await Authorized(ct)) throw new UnauthorizedAccessException();
        var key = Key(name);
        var now = DateTimeOffset.UtcNow;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key, ct);
        var version = Version(name);
        var last = row == null ? null : JsonSerializer.Deserialize<SavedCheck>(row.ProtectedData);
        if (last != null && (last with { Result = null }) != version) last = null;
        if (row != null && row.Updated > now.AddMinutes(-1))
            return (null, "A check just ran or is in progress. Refresh in a minute.");
        if (!manual)
        {
            if (last?.Result?.Due(now) == false) return (null, null);
            if (Enum.TryParse<Channel>(name, out var channel) && !ChannelGateway.Describe(channel, store.Read(name)).Enabled)
                return (null, null);
            if ((name is "Gmail" or "Outlook") && string.IsNullOrWhiteSpace(store.Read(name).Token) &&
                last?.Result != null) return (null, null);
        }
        // Short lease before any network request. A stopped replica cannot block future checks.
        if (row == null)
        {
            row = new IntegrationSetting { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        row.Updated = now;
        row.Revision++;
        row.ProtectedData = JsonSerializer.Serialize(last ?? version);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return (null, "Check unavailable. Refresh and try again."); }

        var result = await checks.Check(name, ct, allowRefresh: manual);
        if (result.State == "Failed" && last?.Result?.State == "Failed")
            result = result with { NextCheck = result.Checked.AddHours(6) };
        if (!await Authorized(ct)) throw new UnauthorizedAccessException();
        var current = Version(name);
        // Mail checks can themselves save a rotated token. Any unrelated edit invalidates the result.
        var rotated = manual && (name is "Gmail" or "Outlook") && current.Version == version.Version + 1 &&
            db.IntegrationSettings.Local.Any(x => x.Provider == name && x.Revision == current.Version);
        if (current != version && !rotated)
        {
            db.ChangeTracker.Clear();
            return (null, "Connection changed. Refresh and check again.");
        }
        row.Updated = DateTimeOffset.UtcNow;
        row.Revision++;
        row.ProtectedData = JsonSerializer.Serialize(current with { Result = result });
        if (manual) db.Add(AuditEntry.Record(row.TenantId, Owner, "operations.check", "Integration", name, result.State));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return (null, "Another check ran. Refresh to see its result."); }
        db.Entry(row).State = EntityState.Detached;
        return (result, null);
    }
}
