using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record KnowledgeFact(string Kind, string Product, string Title, string Body, decimal? PriceZar,
    string Unit, string Source, DateTimeOffset Updated);

public sealed partial class KnowledgeDesk(TuesdayDbContext db, ITenantContext tenant)
{
    public static readonly string[] Kinds = ["Company","Product","Pricing","Feature","Brand","Asset","Competitor","Persona","Lesson","Benefit","Campaign idea"];
    public bool Admin => tenant.IsResolved && tenant.Role == TenantRole.Admin;
    public bool Team => tenant.IsResolved && tenant.Role is TenantRole.Admin or TenantRole.Member;
    public IQueryable<KnowledgeEntry> Visible
    {
        get
        {
            var all = db.Set<KnowledgeEntry>().AsNoTracking();
            if (Team) return all;
            if (!tenant.IsResolved || tenant.Role != TenantRole.Guest || tenant.UserId is not Guid user)
                return all.Where(x => false);
            return all.Where(x => x.State == KnowledgeState.Approved && x.PartnerId != null &&
                db.Set<PartnerMember>().Any(m => m.UserId == user && m.PartnerId == x.PartnerId));
        }
    }

    public IQueryable<KnowledgeEntry> Search(string term)
    {
        var query = term.Trim().ToLowerInvariant();
        return Visible.Where(x => query == "" || x.Title.ToLower().Contains(query) ||
            x.Product.ToLower().Contains(query) || x.Body.ToLower().Contains(query));
    }

    public async Task<CreativeImage?> AssetAsync(Guid id, bool approvedOnly = false)
    {
        var asset = await Visible.Where(x => x.Id == id && x.Bytes != null &&
            (!approvedOnly || x.State == KnowledgeState.Approved))
            .Select(x => new { x.Mime,x.Bytes }).SingleOrDefaultAsync();
        return asset == null ? null : new CreativeImage { Id = id, Mime = asset.Mime, Bytes = asset.Bytes! };
    }

    public async Task<(Guid? Id, string? Error)> SaveAsync(Guid? id, KnowledgeEntry input,
        string action, byte[]? image = null, bool remove = false, bool proposal = false, bool launch = false, bool visual = false,
        KnowledgeFileChanges? files = null)
    {
        if (!Team || tenant.UserId is not Guid user || tenant.TenantId is not Guid company ||
            action is not ("draft" or "approve" or "archive") || (!Admin || proposal) && action != "draft")
            return (null,"Access denied.");
        if (files != null && (!Admin || proposal || action == "archive"))
            return (null,"Only administrators can edit files while saving or approving an entry.");
        if (launch && (action != "approve" || !Admin || !input.AgentUse || input.Kind != "Feature" ||
            string.IsNullOrWhiteSpace(input.Product) || id != null && (await ProductLaunches.Stale(db,default)).Contains(id.Value)))
            return (null,"Choose a current feature, enter the product and enable Hermes references before starting a launch.");
        var entry = id == null ? new KnowledgeEntry { TenantId = company, AuthorId = user } :
            await db.Set<KnowledgeEntry>().SingleOrDefaultAsync(x => x.Id == id);
        if (entry == null || input.Revision != entry.Revision ||
            (!Admin || proposal) && (entry.State != KnowledgeState.Draft || entry.AuthorId != user))
            return (null,"Entry unavailable or changed. Refresh the library.");
        if (action == "archive")
        {
            if (id == null) return (null,"Choose an existing entry.");
            entry.State = KnowledgeState.Archived;
        }
        else
        {
            if (!Kinds.Contains(input.Kind) || string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 160 ||
                string.IsNullOrWhiteSpace(input.Body) || input.Body.Length > 6000 || input.Product.Length > 100 ||
                input.Source.Length > 500 || input.Unit.Length > 100)
                return (null,"Check category, title, details and field lengths.");
            if (input.Price is decimal price && (price < 0 || price > 999999999999m || decimal.Round(price,2) != price ||
                string.IsNullOrWhiteSpace(input.Unit)) || input.Kind == "Pricing" && input.Price == null)
                return (null,"Enter a non-negative rand price and its billing unit.");
            if (action == "approve" && input.PartnerId is Guid partner &&
                !await db.Set<PartnerCompany>().AnyAsync(x => x.Id == partner))
                return (null,"Choose a partner company in this workspace.");
            if (image != null && remove || image?.Length > 3145728) return (null,"Choose one PNG or JPEG up to 3 MB.");
            if (image != null)
            {
                var mime = image.AsSpan().StartsWith(new byte[] {137,80,78,71,13,10,26,10}) ? "image/png" :
                    image.AsSpan().StartsWith(new byte[] {255,216,255}) ? "image/jpeg" : "";
                if (mime == "") return (null,"Choose a PNG or JPEG.");
                entry.Mime = mime;
                entry.Bytes = image;
            }
            if (remove) { entry.Mime = ""; entry.Bytes = null; }
            if (input.Kind == "Asset" && entry.Bytes == null && action == "approve")
                return (null,"Attach a brand image before approving this asset.");
            if (files != null && await StageFiles(entry.Id,files) is string fileError)
                return (null,fileError);
            entry.Kind = input.Kind;
            entry.Title = input.Title.Trim();
            entry.Product = input.Product.Trim();
            entry.Body = input.Body.Trim();
            entry.Source = input.Source.Trim();
            entry.Price = input.Price;
            entry.Unit = input.Price.HasValue ? input.Unit.Trim() : "";
            entry.State = action == "approve" ? KnowledgeState.Approved : KnowledgeState.Draft;
        }
        entry.PartnerId = entry.State == KnowledgeState.Approved ? input.PartnerId : null;
        entry.AgentUse = entry.State == KnowledgeState.Approved && input.AgentUse;
        entry.Updated = DateTimeOffset.UtcNow;
        entry.Revision++;
        if (id == null) db.Add(entry);
        if (launch) ProductLaunches.Enqueue(db,entry,user,visual);
        db.Add(AuditEntry.Record(company,user,"knowledge." + action,"KnowledgeEntry",entry.Id.ToString(),
            $"revision={entry.Revision}, agent={entry.AgentUse}, partner={entry.PartnerId}, filesAdded={files?.Uploads.Length ?? 0}, filesRemoved={files?.Deletions.Length ?? 0}"));
        await db.SaveChangesAsync();
        return (entry.Id,null);
    }

    private static bool Matches(string text, string product)
    {
        if (product.Length == 0) return true;
        for (var start = 0; start <= text.Length - product.Length;)
        {
            var index = text.IndexOf(product,start,StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;
            var end = index + product.Length;
            if ((index == 0 || !char.IsLetterOrDigit(text[index-1])) &&
                (end == text.Length || !char.IsLetterOrDigit(text[end]))) return true;
            start = index + 1;
        }
        return false;
    }

    public async Task<KnowledgeFact[]> ContextAsync(string request, CancellationToken ct)
    {
        if (!Team) return [];
        var query = Visible.Where(x => x.AgentUse && x.State == KnowledgeState.Approved);
        var labels = await query.Select(x => x.Product).Distinct().ToListAsync(ct);
        var matches = labels.Where(x => Matches(request,x)).ToArray();
        if (matches.Length == 0) return [];
        var stale = await ProductLaunches.Stale(db,ct);
        if (stale.Length > 0) query = query.Where(x => !stale.Contains(x.Id));
        var facts = await query.Where(x => matches.Contains(x.Product)).OrderByDescending(x => x.Product != "")
            .ThenByDescending(x => x.Updated).ThenBy(x => x.Id).Take(10)
            .Select(x => new KnowledgeFact(x.Kind,x.Product,x.Title,x.Body,x.Price,x.Unit,x.Source,x.Updated)).ToListAsync(ct);
        var budget = 8500;
        return facts.Where(x =>
        {
            var length = x.Body.Length + x.Title.Length + x.Source.Length + x.Product.Length + x.Unit.Length + 150;
            if (length > budget) return false;
            budget -= length;
            return true;
        }).ToArray();
    }

    public async Task<KnowledgeEntry?> LessonAsync(Guid campaignId)
    {
        if (!Team) return null;
        var campaign = await db.Set<Campaign>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == campaignId);
        if (campaign == null) return null;
        var through = await CampaignIntelligence.Through(db,campaignId);
        var report = (await CampaignIntelligence.ReportsAsync(db,[campaign],through)).Single();
        var evidence = report.Signals.Where(x => x.Latest != null).Select(x =>
            $"{x.Stream} · {x.Metric}: {x.Recent.Responses}/{x.Recent.Volume} ({x.Recent.Days}/7 days), previous {x.Previous.Responses}/{x.Previous.Volume} ({x.Previous.Days}/7 days). {x.Recommendation}");
        return new KnowledgeEntry { Kind = "Lesson", Title = $"{campaign.Name} · {through:dd MMM yyyy}",
            Source = $"Tuesday campaign {campaign.Id} · week ending {through:yyyy-MM-dd}",
            Body = $"Linked wins {report.Wins} · R{report.RevenueZar:N2}. Previous week {report.PriorWins} · R{report.PriorRevenueZar:N2}.\n" +
                string.Join("\n",evidence.DefaultIfEmpty("No channel data available.")) };
    }
}
