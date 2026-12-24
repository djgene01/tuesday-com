using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record CustomerPlan(Guid Id,Guid CompanyId,string Product,decimal Amount,string Cycle,DateOnly Start,
    DateOnly Renewal,string Status,Guid? CampaignId,int Revision);
public record CustomerRow(CustomerPlan Plan,string Company,string Health,string Reason,decimal Mrr,
    bool Due,DateOnly? LastContact,string Campaign);
public record CustomerSource(Guid? CampaignId,string Name,int Customers,decimal Mrr);
public record CustomerReport(decimal Mrr,decimal Arr,int Paying,int Renewing,int AtRisk,CustomerRow[] Plans,CustomerSource[] Sources);
public record CustomerEvent(DateTimeOffset When,string Kind,string Description);

public sealed class CustomerDesk(TuesdayDbContext db,ITenantContext tenant)
{
    public Guid? SavedId { get; private set; }
    private const string Prefix = "customer:";
    private Guid Admin() => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid id
        ? id : throw new UnauthorizedAccessException();

    public async Task<string?> Save(CustomerPlan plan,CancellationToken ct)
    {
        SavedId = null;
        var admin = Admin();
        if (string.IsNullOrWhiteSpace(plan.Product) || plan.Product.Length > 100 ||
            plan.Amount is <= 0 or > 999999999999m || decimal.Round(plan.Amount,2) != plan.Amount ||
            plan.Cycle is not ("Monthly" or "Annual") || plan.Status is not ("Active" or "PastDue" or "Cancelled")
            || plan.Start == default || plan.Renewal <= plan.Start)
            return "Check the product, price, billing cycle and dates. Renewal must be after the start date.";
        if (!await db.Set<Company>().AnyAsync(x => x.Id == plan.CompanyId,ct) ||
            plan.CampaignId != null && !await db.Set<Campaign>().AnyAsync(x => x.Id == plan.CampaignId,ct))
            return "Choose a company and source campaign in this workspace.";
        var create = plan.Id == Guid.Empty;
        var id = create ? Guid.CreateVersion7() : plan.Id;
        var key = Prefix + id.ToString("N");
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key,ct);
        if (create != (row == null) || (row?.Revision ?? 0) != plan.Revision)
            return "Subscription changed or unavailable. Refresh before saving.";
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
            db.Add(row);
        }
        else if (Decode(row).CompanyId != plan.CompanyId) return "A subscription cannot move between companies.";
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        row.ProtectedData = JsonSerializer.Serialize(plan with { Id = id,Product = plan.Product.Trim(),Revision = row.Revision });
        db.Add(AuditEntry.Record(row.TenantId,admin,"customer.subscription","Company",plan.CompanyId.ToString(),
            $"{id:N} · {plan.Product.Trim()} · {plan.Status} · R{plan.Amount:0.00} {plan.Cycle} · renewal {plan.Renewal:yyyy-MM-dd} · revision {row.Revision}"));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return "Another administrator saved first. Refresh the subscription."; }
        SavedId = id;
        return null;
    }

    private static CustomerPlan Decode(IntegrationSetting row) =>
        JsonSerializer.Deserialize<CustomerPlan>(row.ProtectedData)!;

    public Task<CustomerReport> Report(CancellationToken ct)
    {
        Admin();
        return Build(db,ct);
    }

    public static async Task<GrowthItem[]> Risks(TuesdayDbContext db,CancellationToken ct)
    {
        var report = await Build(db,ct);
        return report.Plans.Where(x => x.Health == "At risk" || x.Due)
            .Select(x => new GrowthItem("Renewals",$"{x.Company} · {x.Plan.Product}",x.Reason,
                $"/customers?company={x.Plan.CompanyId}&plan={x.Plan.Id}")).ToArray();
    }

    private static async Task<CustomerReport> Build(TuesdayDbContext db,CancellationToken ct)
    {
        var settings = await db.IntegrationSettings.AsNoTracking().Where(x => x.Provider.StartsWith(Prefix)).ToListAsync(ct);
        if (settings.Count == 0) return new(0,0,0,0,0,[],[]);
        var companies = await db.Set<Company>().AsNoTracking().ToDictionaryAsync(x => x.Id,x => x.Name,ct);
        var campaigns = await db.Set<Campaign>().AsNoTracking().ToDictionaryAsync(x => x.Id,x => x.Name,ct);
        var touches = await (from touch in db.Set<Interaction>() join person in db.Set<Contact>() on touch.ContactId equals person.Id
            group touch by person.CompanyId into g select new { Company = g.Key, Last = g.Max(x => x.Created) })
            .ToDictionaryAsync(x => x.Company,x => DateOnly.FromDateTime(x.Last.ToOffset(TimeSpan.FromHours(2)).DateTime),ct);
        var today = SalesBook.Today;
        var plans = settings.Select(Decode).Select(plan =>
        {
            var cancelled = plan.Status == "Cancelled";
            var started = plan.Start <= today && !cancelled;
            var due = started && plan.Renewal <= today.AddDays(30);
            var last = touches.TryGetValue(plan.CompanyId,out var day) ? day : (DateOnly?)null;
            var quiet = (last ?? plan.Start) <= today.AddDays(-45);
            var late = plan.Status == "PastDue" || plan.Renewal < today;
            var health = cancelled ? "Cancelled" : !started ? "Upcoming" : late || quiet ? "At risk" : due ? "Renewing" : "Current";
            var detail = cancelled ? "Subscription cancelled." : !started ? $"Starts {plan.Start:dd MMM yyyy}." :
                (plan.Status == "PastDue" ? "Payment overdue. " : "") +
                (quiet ? "No recorded interaction in 45 days. " : "") +
                (plan.Renewal < today ? "Renewal overdue" : "Renews") + $" {plan.Renewal:dd MMM yyyy}.";
            var mrr = started && !late ? plan.Amount / (plan.Cycle == "Annual" ? 12 : 1) : 0;
            return new CustomerRow(plan,companies.GetValueOrDefault(plan.CompanyId,"Unknown company"),health,detail,mrr,due,last,
                campaigns.GetValueOrDefault(plan.CampaignId ?? Guid.Empty,"Unattributed"));
        }).OrderByDescending(x => x.Health == "At risk").ThenByDescending(x => x.Due).ThenBy(x => x.Plan.Renewal).ToArray();
        var paid = plans.Where(x => x.Mrr > 0).ToArray();
        var sources = paid.GroupBy(x => x.Plan.CampaignId).Select(g => new CustomerSource(g.Key,g.First().Campaign,
            g.Select(x => x.Plan.CompanyId).Distinct().Count(),decimal.Round(g.Sum(x => x.Mrr),2)))
            .OrderByDescending(x => x.Mrr).ToArray();
        var total = paid.Sum(x => x.Mrr);
        return new(decimal.Round(total,2),decimal.Round(total*12,2),paid.Select(x => x.Plan.CompanyId).Distinct().Count(),
            plans.Count(x => x.Due),plans.Count(x => x.Health == "At risk"),plans,sources);
    }

    public async Task<CustomerEvent[]> History(Guid companyId,CancellationToken ct)
    {
        Admin();
        if (!await db.Set<Company>().AnyAsync(x => x.Id == companyId,ct)) return [];
        var notes = await (from entry in db.Set<Interaction>() join person in db.Set<Contact>() on entry.ContactId equals person.Id
            where person.CompanyId == companyId orderby entry.Created descending
            select new CustomerEvent(entry.Created,entry.Channel,person.Name + " · " + entry.Note)).Take(100).ToListAsync(ct);
        notes.AddRange(await (from entry in db.Set<DealEvent>() join deal in db.Set<Deal>() on entry.DealId equals deal.Id
            where deal.CompanyId == companyId orderby entry.Created descending
            select new CustomerEvent(entry.Created,"Deal",deal.Name + " · " + entry.Summary)).Take(100).ToListAsync(ct));
        notes.AddRange(await (from entry in db.Set<Delivery>() join deal in db.Set<Deal>() on entry.DealId equals deal.Id
            where deal.CompanyId == companyId && entry.State == DeliveryState.Accepted && entry.Decided != null
            orderby entry.Decided descending select new CustomerEvent(entry.Decided!.Value,"Delivery",deal.Name + " · " + entry.Subject))
            .Take(100).ToListAsync(ct));
        var key = companyId.ToString();
        notes.AddRange(await db.AuditEntries.AsNoTracking().Where(x => x.EntityId == key && x.Action == "customer.subscription")
            .OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new CustomerEvent(x.CreatedAt,"Subscription",x.Detail ?? "")).ToListAsync(ct));
        return notes.OrderByDescending(x => x.When).Take(100).ToArray();
    }
}
