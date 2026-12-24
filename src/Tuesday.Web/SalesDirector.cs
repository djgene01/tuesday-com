using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record SalesPriority(Guid Id, int Revision, string Name, string Company, SalesStage Stage,
    decimal Value, DateOnly CloseDate, DateOnly? FollowUp, DateOnly Suggested, int Score, string Qualification,
    string[] Reasons, int? QuietDays, bool Stalled, bool HasContact, bool Blocked, string Action);
public sealed record SalesWindow(int Days, int Count, decimal Value, decimal Weighted);
public sealed record CampaignSales(Guid Id, string Name, int Leads, int Opportunities, int Won, int Lost,
    decimal Revenue, decimal WeightedPipeline)
{
    public decimal? WinRate => Won + Lost == 0 ? null : Math.Round(100m * Won / (Won + Lost),1);
}
public sealed record SalesReport(DateOnly Today, int Open, int Due, int Stalled, decimal Pipeline,
    decimal Weighted, decimal PastClose, SalesWindow[] Forecast, CampaignSales[] Campaigns, SalesPriority[] Priorities);

public static class SalesDirector
{
    public const string Mission = "Prepare a daily executive sales briefing in ZAR. Lead with today's top three actions, " +
        "stalled deals, qualification gaps, overdue dates and the next 30 days of weighted pipeline. " +
        "Include marketing attribution only if shared. Distinguish estimates from revenue. Never claim an email was sent.";
    // Recurring South African holidays. Exceptional proclamations require a manual override.
    private static bool Fixed(DateOnly day) => (day.Month, day.Day) is
        (1,1) or (3,21) or (4,27) or (5,1) or (6,16) or (8,9) or (9,24) or (12,16) or (12,25) or (12,26);

    private static bool Working(DateOnly day)
    {
        if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || Fixed(day) ||
            day.DayOfWeek == DayOfWeek.Monday && day.DayNumber > 0 && Fixed(day.AddDays(-1))) return false;
        if (day.Month is not (3 or 4)) return true;
        // Gregorian Easter, Meeus/Jones/Butcher algorithm.
        var y = day.Year;
        var a = y % 19;
        var b = y / 100;
        var c = y % 100;
        var h = (19*a + b - b/4 - (b - (b+8)/25 + 1)/3 + 15) % 30;
        var l = (32 + 2*(b%4) + 2*(c/4) - h - c%4) % 7;
        var n = h + l - 7*((a + 11*h + 22*l)/451) + 114;
        var easter = new DateOnly(y,n/31,n%31+1);
        return day != easter.AddDays(-2) && day != easter.AddDays(1);
    }

    public static DateOnly BusinessDate(DateOnly today, int delay)
    {
        var day = today;
        while (delay > 0 || !Working(day))
        {
            day = day.AddDays(1);
            if (Working(day)) delay--;
        }
        return day;
    }

    public static SalesPriority Assess(Deal deal, string company, bool contact, DateOnly? touched,
        DateOnly? created, bool blocked, DateOnly today)
    {
        var reasons = new List<string>();
        var score = 0;
        void Award(int points, string why) { score += points; reasons.Add($"+{points} {why}"); }
        var stage = deal.Stage switch { SalesStage.Negotiation => 35, SalesStage.Proposal => 25,
            SalesStage.Qualified => 15, _ => 0 };
        if (stage > 0) Award(stage,deal.Stage.ToString());
        if (contact) Award(20,"Email contact");
        if (deal.Value > 0) Award(15,"Value recorded");
        if (!string.IsNullOrWhiteSpace(deal.NextStep)) Award(10,"Next step");
        if (touched.HasValue && touched <= today && touched >= today.AddDays(-14)) Award(15,"Recent contact activity");
        if (deal.CloseDate >= today && deal.CloseDate <= today.AddDays(30)) Award(5,"Close within 30 days");
        var last = touched ?? created;
        int? days = last == null ? null : Math.Max(0,today.DayNumber-last.Value.DayNumber);
        var stalled = days >= 14 || deal.CloseDate < today;
        var label = !contact ? "Needs contact" : score >= 70 ? "High priority" : score >= 45 ? "Develop" : "Qualify";
        var delay = stalled || deal.CloseDate <= today ? 0 : deal.Stage switch
        {
            SalesStage.Negotiation => 1, SalesStage.Proposal => 2, SalesStage.Qualified => 3, _ => 1
        };
        var suggested = BusinessDate(today,delay);
        if (deal.CloseDate >= today && suggested > deal.CloseDate)
        {
            var earlier = deal.CloseDate;
            while (earlier > today && !Working(earlier)) earlier = earlier.AddDays(-1);
            if (Working(earlier)) suggested = earlier;
        }
        var action = blocked ? "Review prior delivery in the outbox" : !contact ? "Link a contact with a valid email" :
            deal.CloseDate < today ? "Confirm the close date and next step" :
            days >= 14 ? "Check whether the opportunity is still active" :
            deal.FollowUp <= today ? "Review a follow-up today" :
            deal.FollowUp == null ? "Set the next follow-up" : "Keep the planned follow-up";
        return new(deal.Id,deal.Revision,deal.Name,company,deal.Stage,deal.Value,deal.CloseDate,deal.FollowUp,
            suggested,score,label,reasons.ToArray(),days,stalled,contact,blocked,action);
    }

    public static async Task<SalesReport> Report(TuesdayDbContext db, bool campaigns = true)
    {
        var today = SalesBook.Today;
        var deals = await db.Set<Deal>().AsNoTracking().ToListAsync();
        var open = deals.Where(x => x.Open).ToArray();
        var companies = await db.Set<Company>().AsNoTracking().ToDictionaryAsync(x => x.Id,x => x.Name);
        var contacts = await db.Set<Contact>().AsNoTracking().ToDictionaryAsync(x => x.Id);
        var activity = await db.Set<Interaction>().GroupBy(x => x.ContactId)
            .Select(g => new { Id = g.Key, Time = g.Max(x => x.Created) }).ToDictionaryAsync(x => x.Id,x => x.Time);
        var starts = await db.Set<DealEvent>().GroupBy(x => x.DealId)
            .Select(g => new { Id = g.Key, Time = g.Min(x => x.Created) }).ToDictionaryAsync(x => x.Id,x => x.Time);
        var deliveries = (await db.Set<Delivery>().Where(x => x.DealId != null)
            .Select(x => new { Id = x.DealId!.Value, x.State, x.SourceRevision, x.Decided }).ToListAsync()).ToLookup(x => x.Id);
        static DateOnly? Local(DateTimeOffset? time) => time is null ? null :
            DateOnly.FromDateTime(time.Value.ToOffset(TimeSpan.FromHours(2)).DateTime);
        var rows = open.Select(d =>
        {
            var contact = contacts.GetValueOrDefault(d.ContactId ?? Guid.Empty);
            var linked = contact != null && contact.CompanyId == d.CompanyId;
            var jobs = deliveries[d.Id];
            var last = jobs.Where(j => j.State == DeliveryState.Accepted).Max(j => j.Decided);
            if (linked && activity.TryGetValue(contact!.Id,out var touch) && (last == null || touch > last)) last = touch;
            DateOnly? start = starts.TryGetValue(d.Id,out var first) ? Local(first) : null;
            var touched = Local(last);
            if (touched < start) touched = null;
            var blocked = jobs.Any(j => j.State is DeliveryState.Review or DeliveryState.Sending or DeliveryState.Uncertain ||
                j.State == DeliveryState.Accepted && j.SourceRevision == d.Revision);
            return Assess(d,companies.GetValueOrDefault(d.CompanyId,"Unknown company"),
                linked && ChannelGateway.Email(contact!.Email),touched,start,blocked,today);
        }).OrderByDescending(x => x.FollowUp <= today).ThenByDescending(x => x.Stalled)
            .ThenByDescending(x => x.Score).ThenBy(x => x.CloseDate).ThenBy(x => x.Id).ToArray();
        var windows = new[] { 30,60,90 }.Select(n =>
        {
            var due = open.Where(x => x.CloseDate >= today && x.CloseDate < today.AddDays(n)).ToList();
            return new SalesWindow(n,due.Count,due.Sum(x => x.Value),due.Sum(x => x.Forecast));
        }).ToArray();
        var attribution = new List<CampaignSales>();
        if (campaigns)
        {
            var linked = deals.ToLookup(x => x.CampaignId);
            foreach (var c in await db.Set<Campaign>().OrderByDescending(x => x.Start)
                .Select(x => new { x.Id,x.Name,x.Leads }).ToListAsync())
            {
                var cohort = linked[c.Id];
                var won = cohort.Where(d => d.Stage == SalesStage.Won).ToArray();
                attribution.Add(new(c.Id,c.Name,c.Leads,cohort.Count(),won.Length,cohort.Count(x => x.Stage == SalesStage.Lost),
                    won.Sum(x => x.Value),cohort.Sum(x => x.Forecast)));
            }
        }
        return new(today,open.Length,rows.Count(x => x.FollowUp <= today),rows.Count(x => x.Stalled),
            open.Sum(x => x.Value),open.Sum(x => x.Forecast),open.Where(x => x.CloseDate < today).Sum(x => x.Value),
            windows,attribution.ToArray(),rows);
    }
}

public sealed partial class IntegrationDesk
{
    private const string AutoKey = "Sales.MissingDates";
    public async Task<bool> AutoDatesAsync() => Admin && await db.IntegrationSettings.AnyAsync(x =>
        x.Provider == AutoKey && x.ProtectedData == "on");

    private async Task FillDatesAsync()
    {
        if (!await AutoDatesAsync()) return;
        var deals = await Deals.Where(d => d.FollowUp == null && d.ContactId != null &&
            !db.Set<Delivery>().Any(x => x.DealId == d.Id)).OrderBy(x => x.CloseDate).ThenBy(x => x.Id).Take(100).ToListAsync();
        if (deals.Count == 0) return;
        var priorities = (await SalesDirector.Report(db,false)).Priorities.ToDictionary(x => x.Id);
        foreach (var deal in deals)
        {
            if (!priorities.TryGetValue(deal.Id,out var row) || !row.HasContact || row.Blocked || row.Revision != deal.Revision) continue;
            SetFollowUp(deal,row.Suggested);
        }
        await db.SaveChangesAsync();
    }

    public bool IsSalesTeam => Team;
    internal void SetFollowUp(Deal deal, DateOnly date)
    {
        if (!Team || deal.TenantId != tenant.TenantId || !deal.Open || deal.FollowUp != null)
            throw new InvalidOperationException("Follow-up unavailable.");
        deal.FollowUp = date;
        deal.SaveStage(deal.Stage,SalesBook.Today);
        db.Add(new DealEvent { TenantId = deal.TenantId, DealId = deal.Id, ActorId = tenant.UserId!.Value,
            Summary = $"Sales Director scheduled follow-up · {date:dd MMM yyyy}" });
    }

    public async Task<string?> SalesDraftAsync(Guid id, int revision, Channel channel, HermesExperts hermes, CancellationToken ct)
    {
        if (!Team || !ChannelGateway.Mail(channel)) return "Choose Gmail or Outlook.";
        var deal = await Deals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Revision == revision,ct);
        if (deal == null) return "Refresh the open deal and check its revision.";
        var contact = await Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == deal.ContactId && c.CompanyId == deal.CompanyId,ct);
        if (contact == null || !ChannelGateway.Email(contact.Email)) return "Link an email contact first.";
        if (gateway.Describe(channel).Account == "") return "Configure the sending account first.";
        if (await db.Set<Delivery>().AnyAsync(x => x.DealId == id && (x.State == DeliveryState.Review ||
            x.State == DeliveryState.Sending || x.State == DeliveryState.Uncertain ||
            x.State == DeliveryState.Accepted && x.SourceRevision == revision),ct))
            return "Review the existing delivery first.";
        var company = await db.Set<Company>().Where(x => x.Id == deal.CompanyId).Select(x => x.Name).SingleAsync(ct);
        string body;
        try
        {
            body = await hermes.DraftAsync("Sales Director",
                "Write only a short customer-facing follow-up email body. Greet the contact by name. " +
                "Ask one question suited to the opportunity. Omit internal deal labels, stage, prices, promises and invented facts.",
                [],ct,new { contact = contact.Name, company, opportunity = deal.Name, stage = deal.Stage.ToString() });
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return "Check the Sales Director model and Hermes connection."; }
        return await QueueAsync(channel,new DraftInput { Recipient = contact.Email, Revision = revision,
            Subject = "Following up", Body = body },null,id);
    }
}
