using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record FreedomPlan(decimal Income,decimal Payroll,decimal Systems,decimal Marketing,decimal Other,
    decimal Growth,decimal Reserve,int Revision)
{
    public decimal Expenses => Payroll + Systems + Marketing + Other;
    public decimal Required => Expenses + Income + Reserve;
    public bool Valid => Income > 0 && Revision >= 0 &&
        new[] { Income, Payroll, Systems, Marketing, Other, Growth, Reserve }
            .All(x => x is >= 0 and <= 999999999999m && x == decimal.Round(x,2));
}

public record FreedomForecast(decimal Revenue,FreedomPlan Plan)
{
    public decimal Available => Revenue - Plan.Expenses - Plan.Reserve;
    public decimal Gap => Math.Max(0,Plan.Income - Available);
    public decimal Progress => Math.Clamp(100 * Available / Plan.Income,0,100);
    public decimal? Months => Gap == 0 ? 0 : Plan.Growth == 0 ? null : decimal.Ceiling(Gap / Plan.Growth);
    public decimal At(int months) => Available + Plan.Growth * months;
}

public record Acquisition(Guid Id,string Campaign,decimal Spend,int Customers)
{
    public decimal? Cost => Spend > 0 && Customers > 0 ? Spend / Customers : null;
}

public record FreedomData(DateOnly Today,CustomerReport Revenue,decimal Exposed,Acquisition[] Acquisition,
    int Unattributed,FreedomPlan? Plan)
{
    public int Customers => Acquisition.Sum(x => x.Customers);
    public decimal Spend => Acquisition.Sum(x => x.Spend);
    public decimal? Cost => Customers > 0 && Spend > 0 ? Spend / Customers : null;
}

public sealed class FreedomDesk(TuesdayDbContext db,ITenantContext tenant,CustomerDesk customers)
{
    private Guid Admin => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid id
        ? id : throw new UnauthorizedAccessException();
    private string Key => $"freedom:{Admin:N}";

    public async Task<FreedomData> Read(CancellationToken ct)
    {
        var key = Key;
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key,ct);
        var plan = row == null ? null : JsonSerializer.Deserialize<FreedomPlan>(row.ProtectedData)! with { Revision = row.Revision };
        var revenue = await customers.Report(ct);
        var today = SalesBook.Today;
        var campaigns = await db.Set<Campaign>().AsNoTracking().Select(x => new { x.Id,x.Name,x.Spend }).ToListAsync(ct);
        // The first recorded subscription owns the acquisition even after cancellation or renewal.
        var first = revenue.Plans.Where(x => x.Plan.Start <= today).GroupBy(x => x.Plan.CompanyId)
            .Select(g => g.OrderBy(x => x.Plan.Start).ThenBy(x => x.Plan.Id).First().Plan).ToArray();
        var counts = first.Where(x => x.CampaignId.HasValue).GroupBy(x => x.CampaignId!.Value)
            .ToDictionary(g => g.Key,g => g.Count());
        var costs = campaigns.Select(x => new Acquisition(x.Id,x.Name,x.Spend,counts.GetValueOrDefault(x.Id)))
            .Where(x => x.Spend > 0 || x.Customers > 0).OrderByDescending(x => x.Spend).ToArray();
        return new(today,revenue,decimal.Round(revenue.Plans.Where(x => x.Health == "At risk").Sum(x => x.Mrr),2),
            costs,first.Length - costs.Sum(x => x.Customers),plan);
    }

    public async Task<string?> Save(FreedomPlan plan,CancellationToken ct)
    {
        var key = Key;
        if (!plan.Valid) return "Enter a positive income target and non-negative amounts with up to two decimal places.";
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key,ct);
        const string conflict = "Your plan changed in another tab. Reload before saving.";
        if ((row?.Revision ?? 0) != plan.Revision) return conflict;
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        row.ProtectedData = JsonSerializer.Serialize(plan with { Revision = row.Revision });
        db.Add(AuditEntry.Record(row.TenantId,Admin,"freedom.save","Integration",key,$"revision={row.Revision}"));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return conflict; }
        return null;
    }
}
