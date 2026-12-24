using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public enum SocialAccess { Draft, Queue, Publish }
public sealed record PublishingRights(SocialAccess Facebook, SocialAccess LinkedIn, SocialAccess Instagram)
{
    public static readonly PublishingRights Default = new(SocialAccess.Queue, SocialAccess.Queue, SocialAccess.Queue);
    public SocialAccess For(Channel channel) => channel switch
    {
        Channel.Facebook => Facebook, Channel.LinkedIn => LinkedIn, Channel.Instagram => Instagram,
        _ => SocialAccess.Draft
    };
    public bool Valid => Enum.IsDefined(Facebook) && Enum.IsDefined(LinkedIn) && Enum.IsDefined(Instagram);
}

// Only non-secret permissions are stored here. A replacement token never inherits a grant.
public sealed class PublishingAccess(TuesdayDbContext db, ITenantContext tenant)
{
    private static string Key(Guid id) => "Publishing." + id.ToString("N");
    private const string PauseKey = "Publishing.Pause";
    public async Task<(bool Paused, int Revision)> PauseAsync()
    {
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == PauseKey);
        return (row != null && row.ProtectedData != "off", row?.Revision ?? 0);
    }

    private async Task<bool> OwnsAsync(Guid id) => tenant.Role == TenantRole.Admin &&
        await db.ApiTokens.AsNoTracking().AnyAsync(x => x.Id == id && x.UserId == tenant.UserId &&
            x.TenantId == tenant.TenantId && x.RevokedAt == null && x.Prefix.StartsWith("tmw_"));

    public async Task<(PublishingRights Rights, int Revision)> ReadAsync(Guid id)
    {
        if (!await OwnsAsync(id)) throw new UnauthorizedAccessException();
        var key = Key(id);
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key);
        if (row == null) return (PublishingRights.Default, 0);
        var rights = JsonSerializer.Deserialize<PublishingRights>(row.ProtectedData);
        return rights is { Valid: true } ? (rights, row.Revision) : throw new InvalidOperationException();
    }

    public async Task<bool> AllowedAsync(Guid id, Channel channel, SocialAccess required)
    {
        if (!ChannelGateway.Social(channel) || !await OwnsAsync(id)) return false;
        var rights = (await ReadAsync(id)).Rights;
        return rights.For(channel) >= required && (required != SocialAccess.Publish || !(await PauseAsync()).Paused);
    }

    public async Task<bool> SaveAsync(Guid? id, int revision, PublishingRights? rights, bool pause = false)
    {
        if (tenant.Role != TenantRole.Admin || !await db.Memberships.AsNoTracking()
            .AnyAsync(m => m.UserId == tenant.UserId && m.Role == TenantRole.Admin)) return false;
        if (id.HasValue && (rights?.Valid != true || !await OwnsAsync(id.Value))) return false;
        var key = id.HasValue ? Key(id.Value) : PauseKey;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key);
        if ((row?.Revision ?? 0) != revision) return false;
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        row.ProtectedData = id.HasValue ? JsonSerializer.Serialize(rights) : pause ? "on" : "off";
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        db.Add(AuditEntry.Record(row.TenantId, tenant.UserId, "publishing.policy", "Publishing", key,
            id.HasValue ? rights!.ToString() : pause ? "Paused" : "Resumed"));
        await db.SaveChangesAsync();
        return true;
    }
}
