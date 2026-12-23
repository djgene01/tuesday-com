using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Infrastructure.Queries;

public sealed record SharedPlan(Guid ShareId, Guid CampaignId, string Name, DateOnly Start, DateOnly End, int Notes);
public sealed record SharedMessage(string Author, DateTimeOffset Created, string Body);
public sealed record SharedFile(Guid Id, string Name, DateTimeOffset Created);

public sealed class PartnerSpace(TuesdayDbContext db, ITenantContext tenant, PartnerAccess access)
{
    public static bool IsColor(string? color) => color != null && Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z");

    public async Task<Guid[]> GuestIdsAsync(Guid partner)
    {
        if (!await access.CanAccessAsync(partner)) return [];
        if (tenant.Role == TenantRole.Guest) return [tenant.UserId!.Value];
        return await db.Set<PartnerMember>().Where(x => x.PartnerId == partner).Select(x => x.UserId).ToArrayAsync();
    }

    public async Task<List<SharedPlan>> PlansAsync(Guid partner)
    {
        if (!await access.CanAccessAsync(partner)) return [];
        return await (from link in db.Set<PartnerCampaign>()
                      join plan in db.Set<Campaign>() on link.CampaignId equals plan.Id
                      where link.PartnerId == partner
                      orderby plan.End, plan.Name
                      select new SharedPlan(link.Id, plan.Id, plan.Name, plan.Start, plan.End,
                          db.Set<PartnerNote>().Count(n => n.ShareId == link.Id))).ToListAsync();
    }

    private async Task<bool> HasThreadAsync(Guid partner, Guid share) =>
        await access.CanAccessAsync(partner) &&
        await db.Set<PartnerCampaign>().AnyAsync(x => x.PartnerId == partner && x.Id == share);

    public async Task<List<SharedMessage>> MessagesAsync(Guid partner, Guid share)
    {
        if (!await HasThreadAsync(partner, share)) return [];
        return await (from note in db.Set<PartnerNote>()
                      join user in db.Users on note.AuthorId equals user.Id
                      where note.ShareId == share
                      orderby note.Created descending
                      select new SharedMessage(user.DisplayName, note.Created, note.Body)).ToListAsync();
    }

    public async Task<bool> PostAsync(Guid partner, Guid share, string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > 2000 || !await HasThreadAsync(partner, share)) return false;
        db.Add(new PartnerNote { TenantId = tenant.TenantId!.Value, AuthorId = tenant.UserId!.Value,
            ShareId = share, Body = body.Trim() });
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<List<SharedFile>> RecentAsync(Guid partner)
    {
        if (!await access.CanAccessAsync(partner)) return [];
        return await db.Set<PartnerFile>().Where(x => x.PartnerId == partner)
            .OrderByDescending(x => x.Created).Take(4)
            .Select(x => new SharedFile(x.Id, x.Name, x.Created)).ToListAsync();
    }

    public async Task<PartnerLogo?> LogoAsync(Guid partner)
    {
        if (!await access.CanAccessAsync(partner)) return null;
        return await (from c in db.Set<PartnerCompany>()
                      join logo in db.Set<PartnerLogo>() on c.LogoId equals logo.Id
                      where c.Id == partner select logo).AsNoTracking().FirstOrDefaultAsync();
    }

    public async Task<bool> BrandAsync(Guid partner, string color, byte[]? bytes, bool remove)
    {
        if (tenant.Role != TenantRole.Admin || !IsColor(color) || !await access.CanEditAsync(partner)) return false;
        var company = await db.Set<PartnerCompany>().SingleAsync(c => c.Id == partner);
        if (bytes != null || remove)
        {
            var mime = bytes == null ? null :
                bytes.AsSpan().StartsWith(new byte[] {137,80,78,71,13,10,26,10}) ? "image/png" :
                bytes.AsSpan().StartsWith(new byte[] {255,216,255}) ? "image/jpeg" : null;
            if (bytes != null && (bytes.Length > 1048576 || mime == null)) return false;
            if (company.LogoId != null)
                db.Remove(await db.Set<PartnerLogo>().SingleAsync(x => x.Id == company.LogoId));
            company.LogoId = null;
            if (bytes != null)
            {
                var logo = new PartnerLogo { TenantId = company.TenantId, Bytes = bytes, Mime = mime! };
                db.Add(logo);
                company.LogoId = logo.Id;
            }
        }
        company.Accent = color;
        await db.SaveChangesAsync();
        return true;
    }
}
