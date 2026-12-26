using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed partial class IntegrationDesk
{
    public async Task<string?> ScheduleAsync(Guid id, int version, string action, string? local,
        bool confirmed, Guid? tokenId = null)
    {
        if (!Admin) return "Administrator access required.";
        var job = await Outbox.SingleOrDefaultAsync(x => x.Id == id);
        if (job == null || !ChannelGateway.Social(job.Channel) || job.CreativeId == null ||
            job.ScheduleRevision != version) return "Schedule changed or unavailable. Refresh the outbox.";
        var active = job.State is DeliveryState.Scheduled or DeliveryState.Paused;
        if (tokenId is Guid token && (!await new PublishingAccess(db, tenant)
                .AllowedAsync(token, job.Channel, SocialAccess.Publish) ||
                active && job.ScheduleTokenId != token))
            return "Publishing not delegated, paused or scheduled by someone else.";
        if (action == "pause" && job.State == DeliveryState.Scheduled)
            job.State = DeliveryState.Paused;
        else if (action == "cancel" && active)
        {
            job.State = DeliveryState.Cancelled;
            job.Origin = null;
        }
        else if ((action == "schedule" && job.State == DeliveryState.Review) ||
            (action == "reschedule" && active))
        {
            if (!confirmed || !DateTime.TryParseExact(local, "yyyy-MM-dd'T'HH:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return "Confirm publication and choose a future SAST date and time.";
            var due = new DateTimeOffset(date, TimeSpan.FromHours(2)).ToUniversalTime();
            if (due <= DateTimeOffset.UtcNow) return "Choose a future time in South Africa.";
            var connection = gateway.Describe(job.Channel);
            if (!connection.Enabled || connection.Account != job.Account)
                return "Enable the same sending account before scheduling.";
            var source = await Approved.AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.CreativeId);
            if (source == null || source.Revision != job.SourceRevision || source.Copy != job.Body ||
                source.Channel != job.Channel.ToString() ||
                (job.Channel != Channel.Instagram && job.Image != (source.AssetId?.ToString() ?? "")))
                return "The approved post changed. Cancel this request and queue the approved revision.";
            if (!await ProductLaunches.SourceCurrent(db,source.CampaignId))
                return "Review the launch feature before scheduling.";
            job.ScheduledAt = due;
            job.ScheduleTokenId = tokenId;
            job.Reviewer = tenant.UserId;
            job.Decided = DateTimeOffset.UtcNow;
            job.Result = "";
            job.State = DeliveryState.Scheduled;
        }
        else return "Action no longer available. Check the outbox.";
        job.ScheduleRevision++;
        db.Add(AuditEntry.Record(job.TenantId, tenant.UserId, "publishing." + action, "Delivery",
            job.Id.ToString(), $"{job.Channel} · {job.ScheduledAt:O} · {tokenId?.ToString() ?? "portal"}"));
        await db.SaveChangesAsync();
        return null;
    }

    private async Task NotifyScheduleAsync(Delivery job, string reason)
    {
        var admins = await db.Memberships.AsNoTracking().Where(m => m.Role == TenantRole.Admin)
            .Select(m => m.UserId).ToListAsync();
        foreach (var user in admins)
            db.Add(Notification.Create(job.TenantId, user, NotificationKind.Automation,
                $"{job.Channel} {(job.ScheduledAt == null ? "delivery" : "schedule")} · {job.State}", reason, "/integrations?view=outbox&id=" + job.Id));
    }

    public async Task RunScheduledAsync(Guid id)
    {
        var job = await db.Set<Delivery>().SingleOrDefaultAsync(x => x.Id == id && x.Reviewer == tenant.UserId);
        var now = DateTimeOffset.UtcNow;
        if (job == null || job.Reviewer == null) return;
        // A process can stop after the provider receives an immediate or scheduled send.
        // Preserve the claim and report uncertainty. Only due schedules may start a send.
        if (job.State == DeliveryState.Sending && job.Decided < now.AddMinutes(-10))
        {
            job.State = DeliveryState.Uncertain;
            job.Result = "Delivery was interrupted. Check the provider before taking further action.";
            if (Admin && job.CreativeId is Guid creativeId)
            {
                var post = await db.Set<Creative>().SingleOrDefaultAsync(x => x.Id == creativeId);
                if (post?.State == CreativeState.Publishing)
                    new Tuesday.Infrastructure.Queries.MarketingDesk(db, tenant).RecordDelivery(post, job);
            }
        }
        else if (job.State == DeliveryState.Scheduled && job.ScheduledAt <= now && ChannelGateway.Social(job.Channel))
        {
            string? issue;
            if (!Admin) issue = "The scheduler no longer has administrator access.";
            else if (job.ScheduledAt < now.AddHours(-1)) issue = "Missed by over an hour. Choose a new publication time.";
            else if (job.ScheduleTokenId is Guid token && !await new PublishingAccess(db, tenant)
                .AllowedAsync(token, job.Channel, SocialAccess.Publish))
                issue = "Agent publishing paused or permission revoked. Review and reschedule.";
            else issue = await SendAsync(job);
            if (issue == null) return;
            job.State = DeliveryState.Paused;
            job.Result = issue;
        }
        else return;
        job.ScheduleRevision++;
        Audit(job, job.ScheduledAt == null ? "delivery_attention" : "schedule_attention");
        await NotifyScheduleAsync(job, job.Result);
        await db.SaveChangesAsync();
    }
}

public sealed class SocialScheduler(IServiceScopeFactory factory, ILogger<SocialScheduler> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var clock = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var pulse = pulses.Register("Social publishing", clock.Period);
        while (await clock.WaitForNextTickAsync(ct))
        {
            pulse.Tick();
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TuesdayDbContext>();
                var now = DateTimeOffset.UtcNow;
                var stale = now.AddMinutes(-10);
                var jobs = await db.Set<Delivery>().IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Reviewer != null &&
                        (x.State == DeliveryState.Scheduled && x.ScheduledAt <= now ||
                         x.State == DeliveryState.Sending && x.Decided < stale))
                    .OrderBy(x => x.ScheduledAt ?? x.Decided).Select(x => new { x.TenantId, x.Id, User = x.Reviewer!.Value })
                    .Take(50).ToListAsync(ct);
                await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                    async (job, cancel) =>
                    {
                        try
                        {
                            await using var run = factory.CreateAsyncScope();
                            var services = run.ServiceProvider;
                            var role = await services.GetRequiredService<TuesdayDbContext>().Memberships
                                .IgnoreQueryFilters().AsNoTracking().Where(m => m.TenantId == job.TenantId && m.UserId == job.User)
                                .Select(m => (TenantRole?)m.Role).SingleOrDefaultAsync(cancel);
                            services.GetRequiredService<ITenantContextSetter>().Resolve(job.TenantId, job.User, role ?? TenantRole.Guest);
                            await services.GetRequiredService<IntegrationDesk>().RunScheduledAsync(job.Id);
                        }
                        catch (DbUpdateConcurrencyException) { /* Another worker or editor won the claim. */ }
                        catch (Exception e) when (!cancel.IsCancellationRequested)
                        { log.LogWarning("Scheduled delivery {Id} failed ({Kind})", job.Id, e.GetType().Name); }
                    });
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { log.LogWarning("Schedule poll failed ({Kind})", e.GetType().Name); }
        }
    }
}
