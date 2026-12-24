using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web.Mcp;

public sealed partial class MainAgent
{
    private void SalesTools()
    {
        Add("customer_revenue", "Read subscription MRR, ARR, health, renewals, and paying customer attribution in ZAR. Figures are recurring run rates, not received payments. Optional company_id filters plans only.",false,async a =>
        {
            var report = await Get<CustomerDesk>().Report(ct);
            var id = a.Optional("company_id");
            return new { report.Mrr,report.Arr,report.Paying,report.Renewing,report.AtRisk,report.Sources,
                plans = a.Page(report.Plans.Where(x => id == null || x.Plan.CompanyId == id).Skip(a.Skip).Take(a.Limit+1)) };
        },Id("company_id",false),Take,Offset);
        Add("customer_history","Read up to 100 recent interactions, deal events, accepted deal deliveries and subscription changes for a CRM company.",false,
            async a => a.Page((await Get<CustomerDesk>().History(a.Key("company_id"),ct)).Skip(a.Skip).Take(a.Limit+1)),Id("company_id"),Take,Offset);
        Add("save_subscription","Record a verified subscription. Check customer_revenue first. Use revision 0 without id to create. For updates supply the full plan including campaign_id to retain attribution. Amount is ZAR per cycle. Does not charge customers.",true,async a =>
        {
            var desk = Get<CustomerDesk>();
            Saved(await desk.Save(new CustomerPlan(a.Optional("id") ?? Guid.Empty,a.Key("company_id"),a.Text("product"),
                a.Amount("amount")!.Value,a.Text("cycle"),a.Day("start")!.Value,a.Day("renewal")!.Value,
                a.Text("status"),a.Optional("campaign_id"),a.Int("revision")),ct));
            return new { id = desk.SavedId,revision = a.Int("revision")+1 };
        },Id("id",false),Revision,Id("company_id"),S("product",100,true),Money("amount") with { Required = true },
            Choice("cycle",["Monthly","Annual"],true),Date("start") with { Required = true },Date("renewal") with { Required = true },
            Choice("status",["Active","PastDue","Cancelled"],true),Id("campaign_id",false));
        Add("sales_director", "Rank open opportunities by urgency and explain qualification, inactivity and suggested follow-up dates in SAST. Includes cumulative 30/60/90-day forecast and linked campaign results in ZAR. Use save_deal with current revision to set an authorised date.", false, async a =>
        {
            var report = await SalesDirector.Report(db);
            return new { report.Today,report.Open,report.Due,report.Stalled,report.Pipeline,report.Weighted,
                report.PastClose,report.Forecast,campaigns = report.Campaigns.Take(20),
                priorities = a.Page(report.Priorities.Skip(a.Skip).Take(a.Limit+1)) };
        }, Take, Offset);
        Add("draft_sales_email", "Use Hermes to personalise an email for an open deal's linked contact. Uses model allowance and queues for human approval only. Does not send.", true, async a =>
        {
            var desk = Get<IntegrationDesk>();
            Saved(await desk.SalesDraftAsync(a.Key(),a.Int("revision"),Enum.Parse<Channel>(a.Text("channel")),Hermes,ct));
            return new { id = desk.QueuedId, state = "Review", link = "/integrations?view=outbox&id=" + desk.QueuedId };
        }, Id(),Revision,Choice("channel",["Gmail","Outlook"],true));
        Add("list_companies", "Find CRM companies by name, contact or email. Pass id for contacts, recent interactions and deals.", false, async a =>
        {
            var term = a.Term;
            var companies = db.Set<Company>().AsNoTracking();
            var contacts = db.Set<Contact>().AsNoTracking();
            if (a.Optional("id") is Guid id)
            {
                var record = await companies.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ToolException("Company unavailable.");
                var people = contacts.Where(x => x.CompanyId == id);
                return new
                {
                    record.Id,
                    record.Name,
                    record.Summary,
                    link = "/crm?company=" + id,
                    contacts = await people.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip(a.Skip).Take(a.Limit)
                        .Select(x => new { x.Id, x.Name, x.Email }).ToListAsync(ct),
                    history = await db.Set<Interaction>().Where(x => people.Any(p => p.Id == x.ContactId))
                        .OrderByDescending(x => x.Created).Take(10).Select(x => new { x.ContactId, x.Note, x.Channel, x.Created }).ToListAsync(ct),
                    deals = await db.Set<Deal>().Where(x => x.CompanyId == id).OrderBy(x => x.CloseDate).Take(20)
                        .Select(x => new { x.Id, x.Name, x.Value, x.Stage, x.Revision }).ToListAsync(ct)
                };
            }
            return a.Page(await companies.Where(x => x.Name.ToLower().Contains(term) || contacts.Any(p => p.CompanyId == x.Id &&
                (p.Name.ToLower().Contains(term) || p.Email.ToLower().Contains(term))))
                .OrderBy(x => x.Name).ThenBy(x => x.Id).Skip(a.Skip).Take(a.Limit + 1).Select(x => new { x.Id, x.Name, x.Summary }).ToListAsync(ct));
        }, Search, Id("id", false), Take, Offset);
        Add("save_company", "Create a company by name or edit by id. Look it up before creating.", true, async a =>
        {
            var name = a.Text("name");
            var id = a.Optional("id");
            Check(!await db.Set<Company>().AnyAsync(x => x.Id != id && x.Name.ToLower() == name.ToLower(), ct), "Name already used. Use list_companies.");
            var item = id == null ? new Company { TenantId = company, Name = name } :
                await db.Set<Company>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ToolException("Company unavailable.");
            if (id == null) db.Add(item);
            item.Name = name;
            item.Summary = a.Text("summary", item.Summary);
            await db.SaveChangesAsync(ct);
            return new { item.Id, item.Name, link = "/crm?company=" + item.Id };
        }, S("name", 160, true), Id("id", false), S("summary", 2000));
        Add("add_contact", "Add a contact with a unique email at the selected company.", true, async a =>
        {
            var id = a.Key("company_id");
            var email = a.Text("email");
            Check(new EmailAddressAttribute().IsValid(email) && await db.Set<Company>().AnyAsync(x => x.Id == id, ct),
                "Check the company and email.");
            Check(!await db.Set<Contact>().AnyAsync(x => x.CompanyId == id && x.Email.ToLower() == email.ToLower(), ct),
                "Email already registered at this company.");
            var contact = new Contact { TenantId = company, CompanyId = id, Name = a.Text("name"), Email = email };
            db.Add(contact);
            await db.SaveChangesAsync(ct);
            return new { contact.Id, contact.CompanyId, contact.Name };
        }, Id("company_id"), S("name", 160, true), S("email", 254, true));
        Add("log_interaction", "Record a completed CRM interaction. Does not contact the customer.", true, async a =>
        {
            var id = a.Key("contact_id");
            Check(await db.Set<Contact>().AnyAsync(x => x.Id == id, ct), "Contact unavailable.");
            var entry = new Interaction { TenantId = company, ContactId = id, AuthorId = owner, Channel = a.Text("channel", "Note"), Note = a.Text("note") };
            db.Add(entry);
            await db.SaveChangesAsync(ct);
            return new { entry.Id, entry.Created };
        }, Id("contact_id"), S("note", 3000, true), Choice("channel", ["Call", "Email", "Meeting", "Note"]));
        Add("list_deals", "Search the pipeline, including closed deals. due_only returns open follow-ups due today or earlier.", false, async a =>
        {
            var q = db.Set<Deal>().AsNoTracking();
            var term = a.Term;
            if (term != "") q = q.Where(x => x.Name.ToLower().Contains(term));
            if (a.Optional("company_id") is Guid id) q = q.Where(x => x.CompanyId == id);
            if (a.Optional("id") is Guid deal) q = q.Where(x => x.Id == deal);
            if (a.Bool("due_only")) q = q.Where(x => x.Stage != SalesStage.Won && x.Stage != SalesStage.Lost && x.FollowUp <= SalesBook.Today);
            if (a.Has("stage"))
            {
                var stage = Enum.Parse<SalesStage>(a.Text("stage"));
                q = q.Where(x => x.Stage == stage);
            }
            var rows = await q.OrderBy(x => x.FollowUp ?? x.CloseDate).ThenBy(x => x.Id).Skip(a.Skip).Take(a.Limit + 1).ToListAsync(ct);
            return a.Page(rows.Select(x => new
            {
                x.Id,
                x.Name,
                x.CompanyId,
                x.ContactId,
                x.Stage,
                x.Value,
                x.Forecast,
                x.CloseDate,
                x.FollowUp,
                x.NextStep,
                x.CampaignId,
                x.PartnerId,
                x.DirectCost,
                x.Revision
            }));
        }, Search, Id("company_id", false), Id("id", false), Choice("stage", Enum.GetNames<SalesStage>()), Flag("due_only"), Take, Offset);
        Add("save_deal", "Create with company_id, name, value and close_date, or patch a deal by id and revision. Omitted fields are preserved. Closing as Won or Lost updates reporting.", true, async a =>
        {
            var id = a.Optional("id");
            var d = id == null ? null : await db.Set<Deal>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ??
                throw new ToolException("Deal unavailable.");
            Saved(await Get<SalesBook>().SaveAsync(new DealInput
            {
                Id = id ?? Guid.Empty,
                Company = a.Optional("company_id") ?? d?.CompanyId ?? Guid.Empty,
                Revision = a.Int("revision"),
                Name = a.Text("name", d?.Name ?? ""),
                Value = a.Amount("value") ?? d?.Value,
                Stage = Enum.Parse<SalesStage>(a.Text("stage", d?.Stage.ToString() ?? "Discovery")),
                Close = a.Day("close_date") ?? d?.CloseDate ?? default,
                Follow = a.Day("follow_up") ?? d?.FollowUp,
                Step = a.Text("next_step", d?.NextStep ?? ""),
                Contact = a.Optional("contact_id") ?? d?.ContactId,
                Campaign = a.Optional("campaign_id") ?? d?.CampaignId,
                Partner = a.Optional("partner_id") ?? d?.PartnerId,
                DirectCost = a.Amount("direct_cost") ?? d?.DirectCost
            }, false));
            var saved = Tracked<Deal>();
            return new { saved.Id, saved.Revision, saved.Stage, saved.Value, link = "/sales?id=" + saved.Id };
        }, Revision, Id("id", false), Id("company_id", false), S("name", 160), Money("value"), Choice("stage", Enum.GetNames<SalesStage>()),
            Date("close_date"), Date("follow_up"), S("next_step", 400), Id("contact_id", false), Id("campaign_id", false), Id("partner_id", false), Money("direct_cost"));
    }
}
