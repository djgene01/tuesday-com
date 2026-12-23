using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Infrastructure.Queries;

public sealed record GuestAccess(string? Email, string Board);
public sealed record Stage(Guid BoardId, string Title, int Count);

public sealed class GrowthPortal(TuesdayDbContext db, ITenantContext tenant)
{
    public async Task<List<Stage>> StagesAsync()
    {
        if (tenant.UserId is not Guid user || tenant.Role is not TenantRole role || tenant.TenantId is null)
            return [];

        var visible = await new WorkspaceQueries(db).GetVisibleBoardsAsync(user, role);
        var ids = visible.Select(b => b.Id).ToArray();
        return await db.ItemGroups.Where(g => ids.Contains(g.BoardId))
            .OrderBy(g => g.Position)
            .Select(g => new Stage(g.BoardId, g.Title,
                db.Items.Count(i => i.BoardId == g.BoardId && i.GroupId == g.Id && i.ParentItemId == null)))
            .ToListAsync();
    }

    public async Task<List<GuestAccess>> GuestViewsAsync()
    {
        if (tenant.Role != TenantRole.Admin || tenant.TenantId is null || tenant.UserId is null)
            return [];

        return await (from grant in db.BoardGrants
                      join board in db.Boards on grant.BoardId equals board.Id
                      join member in db.Memberships on grant.UserId equals member.UserId
                      join user in db.Users on member.UserId equals user.Id
                      where board.Type == BoardType.Shareable && member.Role == TenantRole.Guest
                          && grant.Level == GrantLevel.View
                      orderby board.Name, user.Email
                      select new GuestAccess(user.Email, board.Name)).ToListAsync();
    }

    public async Task<bool> SetAccessAsync(Guid guest, Guid board, bool allow)
    {
        if (tenant.Role != TenantRole.Admin || tenant.UserId is not Guid actor || tenant.TenantId is not Guid id
            || !await db.Memberships.AnyAsync(m => m.UserId == guest && m.Role == TenantRole.Guest)
            || !await db.Boards.AnyAsync(b => b.Id == board && b.Type == BoardType.Shareable))
            return false;

        var grant = await db.BoardGrants.SingleOrDefaultAsync(g => g.UserId == guest && g.BoardId == board);
        if (allow && grant == null)
            db.BoardGrants.Add(BoardGrant.Create(id, board, guest, GrantLevel.View));
        else if (!allow && grant?.Level == GrantLevel.View)
            db.BoardGrants.Remove(grant);
        else
            return false;

        db.AuditEntries.Add(AuditEntry.Record(id, actor, allow ? "guest.granted" : "guest.revoked",
            nameof(Board), board.ToString(), guest.ToString()));
        await db.SaveChangesAsync();
        return true;
    }
}
