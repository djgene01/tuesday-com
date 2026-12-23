using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Infrastructure.Queries;

public sealed record PartnerOption(Guid Id, string Label, bool Shared);

public sealed class PartnerAccess(TuesdayDbContext db, ITenantContext tenant)
{
    private bool Admin => tenant.IsResolved && tenant.Role == TenantRole.Admin;
    private bool Team => tenant.IsResolved && tenant.Role is TenantRole.Admin or TenantRole.Member;

    private IQueryable<PartnerCompany> Visible()
    {
        var companies = db.Set<PartnerCompany>().AsNoTracking();
        if (Team) return companies;
        if (!tenant.IsResolved || tenant.Role != TenantRole.Guest || tenant.UserId is not Guid user)
            return companies.Where(_ => false);

        return companies.Where(c => db.Set<PartnerMember>()
            .Any(m => m.PartnerId == c.Id && m.UserId == user));
    }

    public Task<List<PartnerCompany>> CompaniesAsync() => Visible().OrderBy(c => c.Name).ToListAsync();

    public Task<bool> CanAccessAsync(Guid partnerId) => Visible().AnyAsync(c => c.Id == partnerId);

    public Task<bool> CanEditAsync(Guid partnerId) =>
        Team ? CanAccessAsync(partnerId) : Task.FromResult(false);

    public async Task<List<PartnerOption>> GuestsAsync(Guid partnerId)
    {
        if (!Admin || !await CanAccessAsync(partnerId)) return [];
        return await (from member in db.Memberships
                      join user in db.Users on member.UserId equals user.Id
                      where member.Role == TenantRole.Guest
                      orderby user.Email
                      select new PartnerOption(user.Id, user.Email ?? user.DisplayName,
                          db.Set<PartnerMember>().Any(p => p.PartnerId == partnerId && p.UserId == user.Id)))
            .ToListAsync();
    }

    public async Task<List<PartnerOption>> CampaignsAsync(Guid partnerId)
    {
        if (!Admin || !await CanAccessAsync(partnerId)) return [];
        return await db.Set<Campaign>().OrderByDescending(c => c.Start)
            .Select(c => new PartnerOption(c.Id, c.Name,
                db.Set<PartnerCampaign>().Any(p => p.PartnerId == partnerId && p.CampaignId == c.Id)))
            .ToListAsync();
    }

    private Task<bool> NameAvailableAsync(string name, Guid? excluding)
    {
        var key = name.ToUpperInvariant();
        return db.Set<PartnerCompany>().AllAsync(p => p.Id == excluding || p.Name.ToUpper() != key);
    }

    public async Task<Guid?> CreateAsync(string name)
    {
        if (!Admin || string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
            !await NameAvailableAsync(name.Trim(), null)) return null;

        var company = new PartnerCompany
        {
            TenantId = tenant.TenantId!.Value, Name = name.Trim()
        };
        db.Add(company);
        return await CommitAsync(company.Id, "partner.created") ? company.Id : null;
    }

    public async Task<bool> RenameAsync(Guid partnerId, string name)
    {
        if (!Admin || string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
            !await NameAvailableAsync(name.Trim(), partnerId)) return false;
        var company = await db.Set<PartnerCompany>().SingleOrDefaultAsync(p => p.Id == partnerId);
        if (company == null) return false;
        company.Name = name.Trim();
        return await CommitAsync(partnerId, "partner.renamed");
    }

    public async Task<bool> SetGuestAsync(Guid partnerId, Guid userId, bool allow)
    {
        if (!Admin || !await CanAccessAsync(partnerId)) return false;
        var row = await db.Set<PartnerMember>().SingleOrDefaultAsync(m =>
            m.PartnerId == partnerId && m.UserId == userId);
        if (allow)
        {
            if (row != null || !await db.Memberships.AnyAsync(m => m.UserId == userId && m.Role == TenantRole.Guest))
                return false;
            db.Add(new PartnerMember { TenantId = tenant.TenantId!.Value, PartnerId = partnerId, UserId = userId });
        }
        else
        {
            if (row == null) return false;
            db.Remove(row);
        }
        return await CommitAsync(partnerId, allow ? "partner.member.added" : "partner.member.removed", userId);
    }

    public async Task<bool> SetCampaignAsync(Guid partnerId, Guid campaignId, bool allow)
    {
        if (!Admin || !await CanAccessAsync(partnerId)) return false;
        var row = await db.Set<PartnerCampaign>().SingleOrDefaultAsync(m =>
            m.PartnerId == partnerId && m.CampaignId == campaignId);
        if (allow)
        {
            if (row != null || !await db.Set<Campaign>().AnyAsync(c => c.Id == campaignId)) return false;
            db.Add(new PartnerCampaign { TenantId = tenant.TenantId!.Value, PartnerId = partnerId, CampaignId = campaignId });
        }
        else
        {
            if (row == null) return false;
            db.Remove(row);
        }
        return await CommitAsync(partnerId, allow ? "partner.campaign.shared" : "partner.campaign.removed", campaignId);
    }

    private async Task<bool> CommitAsync(Guid partnerId, string action, Guid? subject = null)
    {
        db.Add(AuditEntry.Record(tenant.TenantId!.Value, tenant.UserId, action,
            nameof(PartnerCompany), partnerId.ToString(), subject?.ToString()));
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return false; }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            return false;
        }
        return true;
    }
}
