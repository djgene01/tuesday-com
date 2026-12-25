using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed class ExecutionActions(TuesdayDbContext db, ITenantContext tenant, ExecutionDesk desk,
    HermesExperts hermes, ExecutiveDesk executive, MarketingDesk marketing, SalesBook sales)
{
    private const string Refresh = "This task has changed or already has an output. Refresh and check the task.";
    private async Task<ExecutionItem?> Active(Guid id,int revision,string kind,CancellationToken ct) =>
        (await desk.Read(ct)).Items.SingleOrDefault(x => x.Id == id && x.Revision == revision &&
            x.Kind == kind && x.Output == null && x.State is "Open" or "Doing");

    public async Task<string?> Draft(Guid id,int revision,Guid campaign,string channel,CancellationToken ct,
        Func<Task<bool>>? authorized = null,int? expectedRevision = null)
    {
        var item = await Active(id,revision,"Marketing",ct);
        if (item == null) return Refresh;
        var controls = await CompanyControls.ReadAsync(db);
        if (controls.HoldPlans || controls.HoldFollowUps) return "CEO controls paused drafting.";
        var source = await db.Set<Campaign>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == campaign,ct);
        if (source == null || (expectedRevision.HasValue && source.Revision != expectedRevision) || source.End < SalesBook.Today || string.IsNullOrWhiteSpace(source.Brief) ||
            channel is not ("LinkedIn" or "Facebook" or "Email") || !await ProductLaunches.SourceCurrent(db,campaign))
            return "Select a current campaign with a brief, reviewed product information and a supported channel.";
        if (controls.Budget is decimal budget)
        {
            var cost = (await executive.CeoAsync(await executive.ReportAsync(30))).EstimatedCost;
            if (controls.TextRate is not decimal rate || cost == null || cost + rate > budget)
                return "Check the monthly budget and estimated costs in CEO controls.";
        }
        db.Add(AuditEntry.Record(tenant.TenantId!.Value,tenant.UserId!.Value,"execution.attempt","Campaign",campaign.ToString(),channel));
        await db.SaveChangesAsync(ct);
        string copy;
        try
        {
            copy = await hermes.DraftAsync("Social Media Manager",
                "Write only the public message for the specified channel with one call to action. Use only supplied campaign facts. Omit internal instructions and metrics.",
                [],ct,new { source.Name,source.Brief,channel },useKnowledge:false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        { return "Hermes could not draft the message. Check the Social Media Manager connection."; }

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (authorized != null && (!await authorized() || await db.Set<Creative>().AnyAsync(c => c.CampaignId == campaign &&
            c.Channel == channel && (c.State != CreativeState.Published || c.Day >= SalesBook.Today.AddDays(-6)),ct)))
            return "Permissions or calendar changed during drafting.";
        controls = await CompanyControls.ReadAsync(db);
        if (controls.HoldPlans || controls.HoldFollowUps || !await ProductLaunches.SourceCurrent(db,campaign) ||
            !await db.Set<Campaign>().AnyAsync(c => c.Id == campaign && c.Revision == source.Revision,ct))
            return "Campaign or controls changed. Check before drafting again.";
        var day = item.Due < SalesBook.Today ? SalesBook.Today : item.Due;
        var draft = new Creative { CampaignId = campaign, Channel = channel, Copy = copy,
            Title = $"{channel} · Review {item.Day:dd MMM yyyy}", Time = new(10,0),
            Day = day < source.Start ? source.Start : day > source.End ? source.End : day };
        var before = db.Set<Creative>().Local.Select(x => x.Id).ToHashSet();
        var issue = await marketing.SaveAsync(null,draft,null,false);
        if (issue != null) return issue;
        var output = db.Set<Creative>().Local.Single(x => !before.Contains(x.Id)).Id;
        issue = await desk.Attach(id,revision,output,ct);
        if (issue == null && tx != null) await tx.CommitAsync(ct);
        return issue;
    }

    public async Task<string?> Follow(Guid id,int revision,Guid deal,int dealRevision,CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var item = await Active(id,revision,"Sales",ct);
        if (item == null) return Refresh;
        if (item.Due < SalesBook.Today) return "Move the task deadline to today or later first.";
        var controls = await CompanyControls.ReadAsync(db);
        if (controls.HoldPlans || controls.HoldFollowUps) return "CEO controls paused follow-ups.";
        var d = await db.Set<Deal>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == deal,ct);
        if (d == null || !d.Open || d.FollowUp != null || d.Revision != dealRevision)
            return "Choose an unchanged open deal without a follow-up.";
        var issue = await sales.SaveAsync(new DealInput { Id = deal, Revision = dealRevision, Company = d.CompanyId,
            Contact = d.ContactId, Value = d.Value, Stage = d.Stage, Name = d.Name, Close = d.CloseDate,
            Campaign = d.CampaignId, Partner = d.PartnerId, DirectCost = d.DirectCost, Step = d.NextStep, Follow = item.Due },false);
        issue ??= await desk.Attach(id,revision,deal,ct);
        if (issue == null && tx != null) await tx.CommitAsync(ct);
        return issue;
    }
}
