using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public enum KnowledgeGrant { Off, Internal, References }

public sealed class KnowledgeDelegation(TuesdayDbContext db, ITenantContext tenant)
{
    private static string Key(Guid token) => $"Knowledge.{token:N}";

    private async Task<bool> Owns(Guid token) => tenant.IsResolved && tenant.Role == TenantRole.Admin &&
        await db.Memberships.AsNoTracking().AnyAsync(m => m.TenantId == tenant.TenantId &&
            m.UserId == tenant.UserId && m.Role == TenantRole.Admin) &&
        await db.ApiTokens.AsNoTracking().AnyAsync(t => t.Id == token && t.TenantId == tenant.TenantId &&
            t.UserId == tenant.UserId && t.RevokedAt == null && t.Prefix.StartsWith("tmw_"));

    public async Task<(KnowledgeGrant Level,int Revision)> Read(Guid token)
    {
        if (!await Owns(token)) return (KnowledgeGrant.Off,0);
        var key = Key(token);
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key);
        return (row?.ProtectedData switch
        {
            "Internal" => KnowledgeGrant.Internal,
            "References" => KnowledgeGrant.References,
            _ => KnowledgeGrant.Off
        },row?.Revision ?? 0);
    }

    public async Task<bool> Save(Guid token,int revision,KnowledgeGrant level)
    {
        if (!Enum.IsDefined(level) || !await Owns(token)) return false;
        var key = Key(token);
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key);
        if ((row?.Revision ?? 0) != revision) return false;
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value,Provider = key,ProtectedData = "" };
            db.Add(row);
        }
        row.ProtectedData = level.ToString();
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        db.Add(AuditEntry.Record(row.TenantId,tenant.UserId,"knowledge.policy","ApiToken",token.ToString(),level.ToString()));
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<string?> Approve(Guid token,Guid id,int revision,bool agentUse,CancellationToken ct)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct) : null;
        var (level,_) = await Read(token);
        if (level == KnowledgeGrant.Off || agentUse && level != KnowledgeGrant.References)
            return "This approval requires a separate token grant at /integrations/knowledge-access.";
        var item = await db.Set<KnowledgeEntry>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == id && x.State == KnowledgeState.Draft && x.Revision == revision,ct);
        if (item == null || (await ProductLaunches.Stale(db,ct)).Contains(id))
            return "Draft changed, unavailable or outdated. Review the current source.";
        var desk = new KnowledgeDesk(db,tenant);
        if (item.Bytes != null || (await desk.FilesAsync(id)).Length != 0)
            return "Review entries with files or images in the Knowledge Hub.";
        item.PartnerId = null;
        item.AgentUse = agentUse;
        db.Add(AuditEntry.Record(item.TenantId,tenant.UserId,"mcp.knowledge_approval","KnowledgeEntry",id.ToString(),
            $"token={token}, revision={revision}, agent={agentUse}"));
        var result = await desk.SaveAsync(id,item,"approve");
        if (result.Error == null && transaction != null) await transaction.CommitAsync(ct);
        return result.Error;
    }
}
