using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record IncomingLead(string EventId, string Company, string Name, string Email, string? Note);

public static class LeadCapture
{
    public static void MapLeadCapture(this WebApplication app)
    {
        app.MapPost("/integrations/leads/{tenantId:guid}", async (Guid tenantId, HttpContext http,
            ConnectionStore store, TuesdayDbContext db, ITenantContextSetter context, CancellationToken ct) =>
        {
            if (context.IsResolved || (!http.Request.IsHttps && !app.Environment.IsDevelopment()))
                return Results.Unauthorized();
            var settings = store.LeadCredentials(tenantId);
            if (!settings.Enabled || settings.Key is not { Length: >= 32 } key ||
                !Guid.TryParse(settings.Owner, out var owner) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes("Bearer " + key),
                    Encoding.UTF8.GetBytes(http.Request.Headers.Authorization.ToString())) ||
                !await db.Memberships.IgnoreQueryFilters().AnyAsync(m => m.TenantId == tenantId &&
                    m.UserId == owner && m.Role == TenantRole.Admin, ct)) return Results.Unauthorized();
            if (!http.Request.HasJsonContentType() || http.Request.ContentLength is not (> 0 and <= 16384))
                return Results.BadRequest();
            IncomingLead? lead;
            try { lead = await http.Request.ReadFromJsonAsync<IncomingLead>(ct); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException) { return Results.BadRequest(); }
            context.Resolve(tenantId, owner, TenantRole.Admin);
            if (lead == null) return Results.BadRequest();
            try
            {
                var id = await CaptureAsync(db, context, lead);
                return id == null ? Results.BadRequest() : Results.Ok(new { dealId = id });
            }
            catch (DbUpdateException)
            {
                var existing = await db.Set<LeadReceipt>().AsNoTracking().SingleOrDefaultAsync(x => x.EventId == lead.EventId, ct);
                if (existing == null) throw;
                return Results.Ok(new { dealId = existing.DealId });
            }
        }).RequireRateLimiting("lead").ExcludeFromDescription();
    }

    public static async Task<Guid?> CaptureAsync(TuesdayDbContext db, ITenantContext context, IncomingLead input)
    {
        static bool Valid(string? s, int max) => !string.IsNullOrWhiteSpace(s) && s.Length <= max && !s.Any(char.IsControl);
        if (!context.IsResolved || context.Role != TenantRole.Admin ||
            !Valid(input.EventId, 120) || !Valid(input.Name, 100) || !Valid(input.Company, 120) ||
            !ChannelGateway.Email(input.Email ?? "") || input.Note?.Length > 1500) return null;
        var tenant = context.TenantId!.Value;
        var owner = context.UserId!.Value;
        var prior = await db.Set<LeadReceipt>().SingleOrDefaultAsync(x => x.EventId == input.EventId);
        if (prior != null) return prior.DealId;

        var name = input.Company.Trim();
        var company = await db.Set<Company>().Where(x => x.Name == name).OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (company == null)
        {
            company = new Company { TenantId = tenant, Name = name };
            db.Add(company);
        }
        var email = input.Email!.ToLowerInvariant();
        var contact = await db.Set<Contact>().Where(c => c.CompanyId == company.Id && c.Email.ToLower() == email)
            .OrderBy(c => c.Id).FirstOrDefaultAsync();
        if (contact == null)
        {
            contact = new Contact { TenantId = tenant, CompanyId = company.Id, Name = input.Name.Trim(), Email = email };
            db.Add(contact);
        }
        var today = SalesBook.Today;
        var deal = new Deal { TenantId = tenant, CompanyId = company.Id, ContactId = contact.Id, Name = name + " enquiry",
            CloseDate = today.AddDays(30), FollowUp = SalesDirector.BusinessDate(today,1), NextStep = "Confirm the enquiry and qualify the opportunity." };
        deal.SaveStage(SalesStage.Discovery, today);
        db.AddRange(deal,
            new LeadReceipt { TenantId = tenant, EventId = input.EventId, DealId = deal.Id },
            new Interaction { TenantId = tenant, AuthorId = owner, ContactId = contact.Id, Channel = "Web",
                Note = string.IsNullOrWhiteSpace(input.Note) ? "New inbound enquiry" : input.Note },
            new DealEvent { TenantId = tenant, DealId = deal.Id, ActorId = owner, Summary = "Web enquiry received. Follow up tomorrow." },
            Notification.Create(tenant, owner, NotificationKind.Automation, "New lead captured",
                "Review the enquiry and check the next step.", $"/sales?id={deal.Id}"),
            AuditEntry.Record(tenant, owner, "integration.lead", nameof(Deal), deal.Id.ToString(), "Web enquiry"));
        await db.SaveChangesAsync();
        return deal.Id;
    }
}
