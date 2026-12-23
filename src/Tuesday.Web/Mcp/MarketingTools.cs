using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web.Mcp;

public sealed partial class MainAgent
{
    private void MarketingTools()
    {
        Add("list_campaigns", "Find marketing campaigns, dates, spend, metrics and revisions. Pass id for the full brief.", false, async a =>
        {
            var term = a.Term;
            var id = a.Optional("id");
            return a.Page(await db.Set<Campaign>().AsNoTracking().Where(x => (id == null || x.Id == id) && x.Name.ToLower().Contains(term))
                .OrderByDescending(x => x.Start).ThenBy(x => x.Id).Skip(a.Skip).Take(a.Limit + 1)
                .Select(x => new
                {
                    x.Id,
                    x.Name,
                    x.Start,
                    x.End,
                    x.Spend,
                    x.Budget,
                    x.Impressions,
                    x.Clicks,
                    x.Leads,
                    x.Revision,
                    brief = id == null ? null : x.Brief
                }).ToListAsync(ct));
        }, Search, Id("id", false), Take, Offset);
        Add("save_campaign", "Create with name, start and end or patch by id and revision. Metrics are cumulative totals. Shared campaign names and dates are visible to partners.", true, async a =>
        {
            var id = a.Optional("id");
            var input = id == null ? new Campaign() : await db.Set<Campaign>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ToolException("Campaign unavailable.");
            input.Name = a.Text("name", input.Name);
            input.Brief = a.Text("brief", input.Brief);
            input.Revision = a.Int("revision");
            input.Start = a.Day("start") ?? input.Start;
            input.End = a.Day("end") ?? input.End;
            input.Budget = a.Amount("budget") ?? input.Budget;
            input.Spend = a.Amount("spend") ?? input.Spend;
            input.Impressions = a.Int("impressions", input.Impressions);
            input.Clicks = a.Int("clicks", input.Clicks);
            input.Leads = a.Int("leads", input.Leads);
            Saved(await Get<MarketingDesk>().CampaignAsync(id, input));
            var saved = Tracked<Campaign>();
            return new { saved.Id, saved.Name, saved.Revision, link = "/marketing?view=campaign&id=" + saved.Id };
        }, Revision, Id("id", false), S("name", 140), Date("start"), Date("end"), S("brief", 3000), Money("budget"), Money("spend"),
            N("impressions"), N("clicks"), N("leads"));
        Add("list_content", "Find scheduled content and reviews. Pass id to include full copy.", false, async a =>
        {
            var term = a.Term;
            var id = a.Optional("id");
            var q = Get<MarketingDesk>().Visible.AsNoTracking().Where(x => (id == null || x.Id == id) && x.Title.ToLower().Contains(term));
            if (a.Optional("campaign_id") is Guid campaign) q = q.Where(x => x.CampaignId == campaign);
            if (a.Has("state"))
            {
                var state = Enum.Parse<CreativeState>(a.Text("state"));
                q = q.Where(x => x.State == state);
            }
            return a.Page(await q.OrderByDescending(x => x.Day).ThenBy(x => x.Id).Skip(a.Skip).Take(a.Limit + 1)
                .Select(x => new
                {
                    x.Id,
                    x.Title,
                    x.CampaignId,
                    x.State,
                    x.Revision,
                    x.Day,
                    x.Time,
                    x.Channel,
                    x.Feedback,
                    copy = id == null ? null : x.Copy
                }).ToListAsync(ct));
        }, Search, Id("id", false), Id("campaign_id", false), Choice("state", Enum.GetNames<CreativeState>()), Take, Offset);
        Add("save_content", "Create a marketing draft with campaign_id, title, copy, day and channel. Patch by id and revision. Editing resets approval. Never publishes.", true, async a =>
        {
            var id = a.Optional("id");
            var input = id == null ? new Creative { CampaignId = a.Key("campaign_id"), Time = new TimeOnly(9, 0) } :
                await Get<MarketingDesk>().Visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ToolException("Creative unavailable.");
            Check(a.Optional("campaign_id") == null || input.CampaignId == a.Key("campaign_id"), "Cannot change campaign.");
            input.Title = a.Text("title", input.Title);
            input.Copy = a.Text("copy", input.Copy);
            input.Channel = a.Text("channel", input.Channel);
            input.Day = a.Day("day") ?? input.Day;
            input.Revision = a.Int("revision");
            if (a.Has("time")) input.Time = TimeOnly.ParseExact(a.Text("time"), "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            Saved(await Get<MarketingDesk>().SaveAsync(id, input, null, false));
            var saved = Tracked<Creative>();
            return new { saved.Id, saved.State, saved.Revision, link = "/marketing?view=edit&id=" + saved.Id };
        }, Revision, Id("id", false), Id("campaign_id", false), S("title", 140), S("copy", 6000), Date("day"), Time,
            Choice("channel", MarketingDesk.Channels));
        Add("request_review", "Submit a draft for internal review in Marketing. No guest notification or external delivery.", true, async a =>
        {
            Saved(await Get<MarketingDesk>().ActAsync(a.Key(), a.Int("revision"), "submit", null, null));
            var saved = Tracked<Creative>();
            return new { saved.Id, saved.State, saved.Revision, link = "/marketing?view=reviews" };
        }, Id(), Revision);
    }
}
