using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Infrastructure.Queries;

public sealed class DealInput
{
    public Guid Id { get; set; }
    public Guid Company { get; set; }
    public Guid? Campaign { get; set; }
    public Guid? Partner { get; set; }
    public decimal? DirectCost { get; set; }
    public Guid? Contact { get; set; }
    public int Revision { get; set; }
    public string Name { get; set; } = "";
    public decimal? Value { get; set; }
    public SalesStage Stage { get; set; }
    public DateOnly Close { get; set; }
    public DateOnly? Follow { get; set; }
    public string? Step { get; set; }
}

public sealed class SalesBook(TuesdayDbContext db, ITenantContext tenant)
{
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));

    public async Task<string?> SaveAsync(DealInput input, bool move)
    {
        if (tenant.Role is not (TenantRole.Admin or TenantRole.Member) || tenant.UserId is not Guid actor ||
            tenant.TenantId is not Guid tenantId || !Enum.IsDefined(input.Stage)) return "Access or stage unavailable.";

        var create = input.Id == Guid.Empty;
        if (create && move) return "Select an existing deal.";
        var deal = create ? new Deal { TenantId = tenantId, CompanyId = input.Company }
            : await db.Set<Deal>().SingleOrDefaultAsync(d => d.Id == input.Id);
        if (deal == null || deal.Revision != input.Revision) return "This deal changed. Refresh before saving.";
        var previous = deal.Stage;
        if (!move)
        {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 160 || input.Value is null or < 0 or > 999999999999m ||
                decimal.Round(input.Value.Value, 2) != input.Value || input.Close == default || input.Step?.Length > 400)
                return "Check the deal name, amount, date and next step.";
            if (input.Company != deal.CompanyId || !await db.Set<Company>().AnyAsync(c => c.Id == input.Company))
                return "Choose a company.";
            if (input.Contact != null && !await db.Set<Contact>().AnyAsync(c => c.Id == input.Contact && c.CompanyId == deal.CompanyId))
                return "Choose a contact at this company.";
            if (input.Campaign != null && !await db.Set<Campaign>().AnyAsync(c => c.Id == input.Campaign))
                return "Choose an existing campaign.";
            if (input.Partner != null && !await db.Set<PartnerCompany>().AnyAsync(p => p.Id == input.Partner))
                return "Choose an existing partner.";
            if (input.DirectCost is decimal cost && (cost < 0 || cost > 999999999999m || decimal.Round(cost, 2) != cost))
                return "Enter the direct cost in rand with up to two decimal places.";
            deal.CampaignId = input.Campaign;
            deal.PartnerId = input.Partner;
            deal.DirectCost = input.DirectCost;
            deal.Name = input.Name.Trim();
            deal.ContactId = input.Contact;
            deal.Value = input.Value.Value;
            deal.CloseDate = input.Close;
            deal.FollowUp = input.Follow;
            deal.NextStep = input.Step?.Trim() ?? "";
        }
        deal.SaveStage(input.Stage, Today);
        if (create) db.Add(deal);
        var action = create ? $"Created in {deal.Stage}" : previous == deal.Stage ? "Updated" : $"{previous} → {deal.Stage}";
        db.Add(new DealEvent
        {
            TenantId = tenantId, DealId = deal.Id, ActorId = actor,
            Summary = $"{action} · R{deal.Value.ToString("N2", System.Globalization.CultureInfo.InvariantCulture)}" + (deal.Open && deal.FollowUp is DateOnly date ? $" · Follow up {date:dd MMM yyyy}" : "")
                + (move || deal.NextStep.Length == 0 ? "" : $" · {deal.NextStep}")
        });
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return "Another user saved first. Refresh before saving."; }
        return null;
    }
}
