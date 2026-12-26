using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed class DraftInput
{
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string Image { get; set; } = "";
    public int Revision { get; set; }
}

public sealed class RuleInput
{
    public bool FillDates { get; set; }
    public bool Enabled { get; set; }
    public Channel Channel { get; set; }
    public string Subject { get; set; } = "Following up";
    public string Template { get; set; } = "Hi {name},\n\nWould you like to arrange a quick call to discuss the next steps?";
    public int Revision { get; set; }
}

public sealed partial class IntegrationDesk(TuesdayDbContext db, ITenantContext tenant, ChannelGateway gateway)
{
    public Guid? QueuedId { get; private set; }
    public bool Admin => tenant.IsResolved && tenant.Role == TenantRole.Admin;
    private bool Team => tenant.IsResolved && tenant.Role is TenantRole.Admin or TenantRole.Member;
    public IQueryable<Delivery> Outbox => db.Set<Delivery>().Where(x => Team && (Admin || x.Creator == tenant.UserId));
    public IQueryable<FollowRule> Rules => db.Set<FollowRule>().Where(x => Admin);
    public IQueryable<Deal> Deals => db.Set<Deal>().Where(d => Team && d.Stage != SalesStage.Won && d.Stage != SalesStage.Lost);
    public IQueryable<Creative> Approved => db.Set<Creative>().Where(c => Team && c.State == CreativeState.Approved);
    public IQueryable<Contact> Contacts => db.Set<Contact>().Where(c => Team);
    public IQueryable<LeadReceipt> Leads => db.Set<LeadReceipt>().Where(x => Admin);

    public static string? Validate(Channel channel, DraftInput form)
    {
        if (!Enum.IsDefined(channel) || string.IsNullOrWhiteSpace(form.Body) ||
            form.Body.Length > (channel switch { Channel.LinkedIn => 3000, Channel.Instagram => 2200, Channel.WhatsApp => 4096, _ => 6000 }))
            return "Check the message length for this channel.";
        if (ChannelGateway.Mail(channel) && (string.IsNullOrWhiteSpace(form.Subject) || form.Subject.Length > 160 ||
            form.Subject.Any(char.IsControl) || !ChannelGateway.Email(form.Recipient ?? "")))
            return "Enter one email address and a single-line subject.";
        if (channel == Channel.WhatsApp && !Regex.IsMatch(form.Recipient ?? "", @"^\+[1-9][0-9]{7,14}\z"))
            return "Use a phone number with + and the international dialling code.";
        if (channel == Channel.Instagram && !ChannelGateway.SafeImage(form.Image ?? ""))
            return "Provide a public HTTPS JPEG link without credentials or query parameters.";
        return null;
    }

    public async Task<string?> QueueAsync(Channel channel, DraftInput form, Guid? creative, Guid? deal)
    {
        if (!Team || !Enum.IsDefined(channel)) return "Access denied.";
        var account = gateway.Describe(channel).Account;
        if (account == "") return channel == Channel.Facebook
            ? "No Facebook Page saved. In Tuesday’s Facebook settings, sign in, choose your Page and click Use this account. Then enable approved deliveries."
            : "Configure the sending account first.";
        string? origin = null;
        if (ChannelGateway.Social(channel))
        {
            var source = await Approved.AsNoTracking().SingleOrDefaultAsync(c => c.Id == creative);
            if (source == null || source.Revision != form.Revision || source.Channel != channel.ToString() || deal != null)
                return "Choose approved copy for this channel again.";
            form = new DraftInput { Body = source.Copy, Revision = source.Revision,
                Image = channel is Channel.LinkedIn or Channel.Facebook ? source.AssetId?.ToString() ?? "" : form.Image };
            origin = $"creative/{source.Id}/{source.Revision}";
        }
        else if (creative != null) return "Invalid source.";
        else if (deal != null)
        {
            var source = await Deals.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deal);
            if (source == null || source.Revision != form.Revision || !ChannelGateway.Mail(channel))
                return "The deal changed. Reopen it to continue.";
            var contact = await Contacts.SingleOrDefaultAsync(c => c.Id == source.ContactId && c.CompanyId == source.CompanyId);
            if (contact == null || contact.Email != form.Recipient) return "Confirm the deal contact first.";
            origin = FollowKey(source);
        }
        if (Validate(channel, form) is string error) return error;
        if (origin != null && await db.Set<Delivery>().AnyAsync(x => x.Origin == origin))
            return "This revision is already queued or sent. Check the outbox.";
        Add(channel, account, form, origin, creative, deal);
        await db.SaveChangesAsync();
        return null;
    }

    private static string FollowKey(Deal deal) => $"follow/{deal.Id}/{deal.Revision}";
    private void Add(Channel channel, string account, DraftInput input, string? origin, Guid? creative, Guid? deal)
    {
        var item = new Delivery
        {
            TenantId = tenant.TenantId!.Value, Creator = tenant.UserId!.Value, Origin = origin,
            Channel = channel, Account = account, Body = input.Body,
            Recipient = ChannelGateway.Social(channel) ? "" : input.Recipient,
            Subject = ChannelGateway.Mail(channel) ? input.Subject : "",
            Image = channel is Channel.Instagram or Channel.LinkedIn or Channel.Facebook ? input.Image : "",
            CreativeId = creative, DealId = deal, SourceRevision = origin == null ? null : input.Revision
        };
        db.Add(item);
        QueuedId = item.Id;
        Audit(item, "queued");
    }

    private void Audit(Delivery job, string verb) => db.AuditEntries.Add(AuditEntry.Record(job.TenantId,
        tenant.UserId!.Value, "integration." + verb, nameof(Delivery), job.Id.ToString(), job.Channel.ToString()));

    public async Task<string?> DecideAsync(Guid id, string action, bool confirmed)
    {
        if (!Team) return "Access denied.";
        var job = await Outbox.SingleOrDefaultAsync(x => x.Id == id);
        if (job == null || job.State != DeliveryState.Review) return "This request is no longer waiting for review.";
        if (action == "cancel")
        {
            job.State = DeliveryState.Cancelled;
            job.Origin = null;
            job.Decided = DateTimeOffset.UtcNow;
            job.Reviewer = tenant.UserId;
            Audit(job, "cancelled");
            await db.SaveChangesAsync();
            return null;
        }
        if (!Admin || action != "send" || !confirmed) return "An administrator must confirm this exact delivery.";
        return await SendAsync(job);
    }

    private async Task<string?> SendAsync(Delivery job)
    {
        var settings = gateway.Describe(job.Channel);
        if (!settings.Enabled || settings.Account != job.Account) return "Check the sending account and enable delivery first.";
        Creative? post = null;
        CreativeImage? image = null;
        if (ChannelGateway.Social(job.Channel))
        {
            post = await Approved.SingleOrDefaultAsync(c => c.Id == job.CreativeId &&
                c.Revision == job.SourceRevision && c.Copy == job.Body && c.Channel == job.Channel.ToString());
            if (post == null) return "This creative changed. Cancel and prepare the current approved version.";
            if (!await ProductLaunches.SourceCurrent(db,post.CampaignId))
                return "Launch feature changed. Review its approval and prepare current copy before publication.";
            if (job.Channel is Channel.LinkedIn or Channel.Facebook)
            {
                if (job.Image != (post.AssetId?.ToString() ?? ""))
                    return "The approved attachment differs from this request. Cancel and queue the post again.";
                if (post.AssetId is Guid asset)
                {
                    image = await db.Set<CreativeImage>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == asset);
                    if (image == null) return "The approved image is missing. No post was sent.";
                }
            }
        }
        if (job.DealId != null && !await Deals.AnyAsync(d => d.Id == job.DealId && d.Revision == job.SourceRevision &&
            db.Set<Contact>().Any(c => c.Id == d.ContactId && c.CompanyId == d.CompanyId && c.Email == job.Recipient)))
            return "This deal or recipient changed. Cancel and check the sales pipeline.";

        // Save the claim before any network activity. Never automatically replay an ambiguous delivery.
        job.State = DeliveryState.Sending;
        job.Reviewer = tenant.UserId;
        job.Decided = DateTimeOffset.UtcNow;
        var marketing = new MarketingDesk(db, tenant);
        if (post != null) marketing.RecordDelivery(post, job);
        Audit(job, "approved");
        await db.SaveChangesAsync();
        var result = await gateway.SendAsync(job, image);
        job.State = result.State;
        job.Result = result.Note;
        if (post != null) marketing.RecordDelivery(post, job);
        if (job.State == DeliveryState.Rejected) job.Origin = null;
        Audit(job, result.State.ToString());
        if (job.ScheduledAt != null && result.State != DeliveryState.Accepted)
            await NotifyScheduleAsync(job, result.Note);
        if (job.DealId is Guid deal && job.State == DeliveryState.Accepted)
            db.Add(new DealEvent { TenantId = job.TenantId, DealId = deal, ActorId = job.Reviewer!.Value,
                Summary = $"{job.Channel} accepted a follow-up email." });
        await db.SaveChangesAsync();
        return null;
    }

    public async Task<bool> SaveRuleAsync(RuleInput input)
    {
        if (!Admin || !ChannelGateway.Mail(input.Channel) || string.IsNullOrWhiteSpace(input.Template) ||
            input.Template.Length > 3000 || string.IsNullOrWhiteSpace(input.Subject) ||
            input.Subject.Length > 160 || input.Subject.Any(char.IsControl) ||
            (input.Enabled && gateway.Describe(input.Channel).Account == "")) return false;
        var rule = await Rules.SingleOrDefaultAsync();
        if (input.Revision != (rule?.Revision ?? 0)) return false;
        if (rule == null)
        {
            rule = new FollowRule { TenantId = tenant.TenantId!.Value };
            db.Add(rule);
        }
        rule.Owner = tenant.UserId!.Value;
        rule.Enabled = input.Enabled;
        rule.Subject = input.Subject;
        rule.Template = input.Template;
        rule.Channel = input.Channel;
        rule.Revision++;
        var setting = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == AutoKey);
        if (setting == null && input.FillDates)
        {
            setting = new IntegrationSetting { TenantId = rule.TenantId, Provider = AutoKey, ProtectedData = "" };
            db.Add(setting);
        }
        if (setting != null)
        {
            setting.ProtectedData = input.FillDates ? "on" : "off";
            setting.Revision++;
            setting.Updated = DateTimeOffset.UtcNow;
        }
        db.AuditEntries.Add(AuditEntry.Record(rule.TenantId, rule.Owner, "integration.rule",
            nameof(FollowRule), rule.TenantId.ToString(), rule.Enabled ? input.FillDates ? "Enabled with date assignment" : "Enabled" : "Paused"));
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<int> PrepareDueAsync()
    {
        var rule = await Rules.SingleOrDefaultAsync(r => r.Enabled && r.Owner == tenant.UserId);
        if (rule == null || (await CompanyControls.ReadAsync(db)).HoldFollowUps) return 0;
        var account = gateway.Describe(rule.Channel).Account;
        if (account == "") return 0;
        await FillDatesAsync();
        var today = SalesBook.Today;
        var count = 0;
        var candidates = (from d in Deals
            join c in Contacts on d.ContactId equals c.Id
            where d.FollowUp <= today && c.CompanyId == d.CompanyId &&
                !db.Set<Delivery>().Any(x => x.DealId == d.Id && (x.SourceRevision == d.Revision ||
                    x.State == DeliveryState.Review || x.State == DeliveryState.Sending || x.State == DeliveryState.Uncertain))
            orderby d.FollowUp, d.Id
            select new { Deal = d, c.Name, c.Email }).AsNoTracking().AsAsyncEnumerable();
        await foreach (var row in candidates)
        {
            var input = new DraftInput { Recipient = row.Email, Revision = row.Deal.Revision,
                Subject = rule.Subject, Body = rule.Template.Replace("{name}", row.Name) };
            if (Validate(rule.Channel, input) != null) continue;
            Add(rule.Channel, account, input, FollowKey(row.Deal), null, row.Deal.Id);
            if (++count == 100) break;
        }
        if (count > 0)
        {
            db.Add(Notification.Create(rule.TenantId, rule.Owner, NotificationKind.Automation,
                "Follow-ups ready", $"{count} sales emails need your review.", "/integrations?view=outbox"));
            await db.SaveChangesAsync();
        }
        return count;
    }
}

public sealed class FollowWorker(IServiceScopeFactory factory, ILogger<FollowWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var clock = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var pulse = pulses.Register("Sales follow-ups", clock.Period);
        while (await clock.WaitForNextTickAsync(token))
        {
            pulse.Tick();
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TuesdayDbContext>();
                var active = await db.Set<FollowRule>().IgnoreQueryFilters().Where(x => x.Enabled)
                    .Select(r => new { r.TenantId, r.Owner }).ToListAsync(token);
                foreach (var rule in active)
                {
                    if (!await db.Memberships.IgnoreQueryFilters().AnyAsync(m => m.TenantId == rule.TenantId &&
                        m.UserId == rule.Owner && m.Role == TenantRole.Admin, token)) continue;
                    await using var job = factory.CreateAsyncScope();
                    job.ServiceProvider.GetRequiredService<ITenantContextSetter>().Resolve(rule.TenantId, rule.Owner, TenantRole.Admin);
                    try { await job.ServiceProvider.GetRequiredService<IntegrationDesk>().PrepareDueAsync(); }
                    catch (DbUpdateException) { log.LogWarning("Could not claim follow-ups for {Tenant}", rule.TenantId); }
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            { log.LogWarning("Follow-up poll failed ({Kind})", e.GetType().Name); }
        }
    }
}
