using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Infrastructure.Queries;

public sealed class MarketingDesk(TuesdayDbContext db, ITenantContext tenant)
{
    public static readonly string[] Channels = ["Instagram", "LinkedIn", "Email", "Website", "Facebook", "TikTok", "Other"];
    public static readonly string[] DeliveryChannels = ["LinkedIn", "Facebook", "Instagram"];
    public IQueryable<Guid> ManualPublications => db.Set<CreativeReview>()
        .Where(r => Team && r.Note == "Publication confirmed manually" && r.State == CreativeState.Published &&
            db.Set<Creative>().Any(c => c.Id == r.CreativeId && c.State == CreativeState.Published &&
                c.Revision == r.Revision && DeliveryChannels.Contains(c.Channel)))
        .Select(r => r.CreativeId);

    public bool Team => tenant.IsResolved && tenant.Role is TenantRole.Member or TenantRole.Admin;
    public bool Guest => tenant.IsResolved && tenant.Role == TenantRole.Guest;

    public IQueryable<Creative> Visible => db.Set<Creative>().Where(c => Team ||
        (Guest && c.State == CreativeState.Review && c.ReviewerId == tenant.UserId));

    public async Task<CreativeImage?> ImageAsync(Guid id)
    {
        // Gate the bytes in the same query as the assignment. Only staff can view retired images.
        return await db.Set<CreativeImage>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id &&
            (Visible.Any(c => c.AssetId == a.Id) ||
             (Team && db.Set<CreativeReview>().Any(r => r.AssetId == a.Id))));
    }

    public async Task<Dictionary<Guid, string>> PartnersAsync()
    {
        if (!Team) return [];
        return await (from m in db.Memberships join u in db.Users on m.UserId equals u.Id
                      where m.Role == TenantRole.Guest orderby u.Email
                      select new { u.Id, u.Email }).ToDictionaryAsync(x => x.Id, x => x.Email ?? "");
    }

    public async Task<string?> CampaignAsync(Guid? id, Campaign input)
    {
        if (!Team) return "Access denied.";
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 140 || input.Brief?.Length > 3000 ||
            input.Start == default || input.End < input.Start || input.Budget < 0 || input.Spend < 0 ||
            input.Budget > 999999999999 || input.Spend > 999999999999 || input.Impressions < 0 ||
            input.Clicks < 0 || input.Leads < 0 || input.Clicks > input.Impressions)
            return "Check the name, dates, amounts and metrics. Clicks cannot exceed impressions.";
        var campaign = id == null ? new Campaign { TenantId = tenant.TenantId!.Value }
            : await db.Set<Campaign>().SingleOrDefaultAsync(x => x.Id == id);
        if (campaign == null || campaign.Revision != input.Revision) return "Campaign changed or unavailable. Reload to continue.";
        if (id != null && await db.Set<Creative>().AnyAsync(x => x.CampaignId == id && (x.Day < input.Start || x.Day > input.End)))
            return "The dates must cover the campaign’s scheduled content.";
        campaign.Name = input.Name.Trim();
        campaign.Brief = input.Brief?.Trim() ?? "";
        campaign.Start = input.Start;
        campaign.End = input.End;
        campaign.Budget = input.Budget;
        campaign.Spend = input.Spend;
        campaign.Impressions = input.Impressions;
        campaign.Clicks = input.Clicks;
        campaign.Leads = input.Leads;
        campaign.Revision++;
        if (id == null) db.Add(campaign);
        return await CommitAsync();
    }

    public async Task<string?> SaveAsync(Guid? id, Creative input, byte[]? image, bool remove)
    {
        if (!Team) return "Access denied.";
        var c = id == null ? new Creative { TenantId = tenant.TenantId!.Value, CampaignId = input.CampaignId }
            : await Visible.SingleOrDefaultAsync(x => x.Id == id);
        if (c == null || c.Revision != input.Revision || c.State is not (CreativeState.Draft or CreativeState.Changes or CreativeState.Approved))
            return "Item changed or locked. Refresh to continue.";
        if (id != null && await db.Set<Delivery>().AnyAsync(d => d.CreativeId == id &&
            (d.State == DeliveryState.Scheduled || d.State == DeliveryState.Paused)))
            return "Cancel the schedule in the outbox before editing this post.";
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 140 || string.IsNullOrWhiteSpace(input.Copy) ||
            input.Copy.Length > 6000 || !Channels.Contains(input.Channel)) return "Check the title, channel and copy.";
        if (!await db.Set<Campaign>().AnyAsync(x => x.Id == c.CampaignId && x.Start <= input.Day && x.End >= input.Day))
            return "Choose a date inside the selected campaign.";
        if (image != null || remove)
        {
            if (image != null && (image.Length > 3 * 1024 * 1024 || Mime(image) == null)) return "Use a PNG or JPEG up to 3 MB.";
            // Existing images may be referenced by an earlier revision.
            c.AssetId = null;
            if (image != null)
            {
                var asset = new CreativeImage { TenantId = c.TenantId, Mime = Mime(image)!, Bytes = image };
                db.Add(asset);
                c.AssetId = asset.Id;
            }
        }
        c.Title = input.Title.Trim();
        c.Copy = input.Copy.Trim();
        c.Channel = input.Channel;
        c.Day = input.Day;
        c.Time = input.Time;
        c.ReviewerId = null;
        c.RequestedBy = null;
        c.Feedback = "";
        c.State = CreativeState.Draft;
        if (id == null) db.Add(c);
        return await RecordAsync(c, "Draft saved");
    }

    private static string? Mime(byte[] bytes) =>
        bytes.AsSpan().StartsWith(new byte[] {137,80,78,71,13,10,26,10}) ? "image/png" :
        bytes.AsSpan().StartsWith(new byte[] {255,216,255}) ? "image/jpeg" : null;

    public async Task<string?> ActAsync(Guid id, int revision, string action, Guid? reviewer, string? note)
    {
        var c = await Visible.SingleOrDefaultAsync(x => x.Id == id);
        if (c == null || c.Revision != revision) return "Review changed or unavailable. Reload to continue.";
        note = note?.Trim() ?? "";
        if (note.Length > 1500) return "Shorten your feedback.";
        switch (action)
        {
            case "submit" when Team && c.State == CreativeState.Draft:
                if (reviewer != null && !await db.Memberships.AnyAsync(m => m.UserId == reviewer && m.Role == TenantRole.Guest))
                    return "Choose a current guest.";
                c.ReviewerId = reviewer;
                c.RequestedBy = tenant.UserId;
                c.State = CreativeState.Review;
                if (reviewer is Guid recipient)
                    Notify(c, recipient, NotificationKind.Assigned, "Creative review requested",
                        "Open the assigned content to approve it or request changes.");
                return await RecordAsync(c, reviewer == null ? "Internal review requested" : "Partner review requested");
            case "withdraw" when Team && c.State == CreativeState.Review:
                await CloseRequestAsync(c);
                c.ReviewerId = null;
                c.RequestedBy = null;
                c.State = CreativeState.Draft;
                return await RecordAsync(c, "Review withdrawn");
            case "approve" or "changes" when c.State == CreativeState.Review &&
                (Guest || (Team && c.ReviewerId == null)):
                if (action == "changes" && note.Length == 0) return "Describe the changes needed.";
                await CloseRequestAsync(c);
                c.State = action == "approve" ? CreativeState.Approved : CreativeState.Changes;
                c.Feedback = note;
                if (c.RequestedBy is Guid requester && requester != tenant.UserId)
                    Notify(c, requester, NotificationKind.Reply,
                        action == "approve" ? "Creative approved" : "Changes requested",
                        "Open the review history to see the decision and feedback.");
                return await RecordAsync(c, note);
            case "restore" when tenant.Role == TenantRole.Admin && c.State == CreativeState.Published:
                if (!await ManualPublications.ContainsAsync(c.Id) ||
                    await db.Set<Delivery>().AnyAsync(d => d.CreativeId == c.Id &&
                        d.State != DeliveryState.Cancelled && d.State != DeliveryState.Rejected) ||
                    !await db.Set<CreativeReview>().AnyAsync(r => r.CreativeId == c.Id &&
                        r.Revision == c.Revision - 1 && r.State == CreativeState.Approved &&
                        r.Channel == c.Channel && r.Copy == c.Copy && r.AssetId == c.AssetId && r.Title == c.Title))
                    return "Check the outbox and approved revision before restoring this post.";
                c.State = CreativeState.Approved;
                return await RecordAsync(c, "Manual status corrected. Original approval restored. No post sent.");
            case "published" when Team && c.State == CreativeState.Approved && !DeliveryChannels.Contains(c.Channel):
                c.State = CreativeState.Published;
                return await RecordAsync(c, "Publication confirmed manually");
            default: return "This action is not available.";
        }
    }

    private static string ReviewLink(Creative c) => $"/marketing?view=edit&id={c.Id}";

    private void Notify(Creative c, Guid user, NotificationKind kind, string title, string message)
    {
        // Keep the inbox free of creative details. Opening the link checks access again.
        db.Notifications.Add(Notification.Create(c.TenantId, user, kind, title, message, ReviewLink(c)));
    }

    private async Task CloseRequestAsync(Creative c)
    {
        if (c.ReviewerId is not Guid reviewer) return;
        var link = ReviewLink(c);
        var requests = await db.Notifications.Where(n => n.UserId == reviewer &&
            n.Kind == NotificationKind.Assigned && n.LinkUrl == link).ToListAsync();
        db.Notifications.RemoveRange(requests);
    }

    // Persist these changes together with the outbox claim or receipt in the caller's SaveChanges.
    public void RecordDelivery(Creative c, Delivery job)
    {
        if (tenant.Role != TenantRole.Admin || job.Reviewer != tenant.UserId || job.CreativeId != c.Id ||
            c.TenantId != tenant.TenantId || job.TenantId != c.TenantId || job.Channel.ToString() != c.Channel ||
            job.Body != c.Copy || !DeliveryChannels.Contains(c.Channel))
            throw new InvalidOperationException("Invalid social delivery.");
        c.State = (c.State, job.State) switch
        {
            (CreativeState.Approved, DeliveryState.Sending) when c.Revision == job.SourceRevision => CreativeState.Publishing,
            (CreativeState.Publishing, DeliveryState.Accepted) => CreativeState.Published,
            (CreativeState.Publishing, DeliveryState.Rejected) => CreativeState.Approved,
            (CreativeState.Publishing, DeliveryState.Uncertain) => CreativeState.Uncertain,
            _ => throw new InvalidOperationException("Invalid delivery transition.")
        };
        Snapshot(c, job.State == DeliveryState.Sending ? $"Approved for delivery through Tuesday to {job.Channel}." : job.Result);
    }

    public void StageLaunchDraft(Creative draft)
    {
        if (tenant.Role != TenantRole.Admin || draft.TenantId != tenant.TenantId ||
            draft.Revision != 0 || draft.State != CreativeState.Draft)
            throw new InvalidOperationException("Invalid launch draft.");
        db.Add(draft);
        Snapshot(draft,"Product launch draft");
    }

    private void Snapshot(Creative c, string note)
    {
        db.Add(new CreativeReview
        {
            TenantId = c.TenantId, CreativeId = c.Id, ActorId = tenant.UserId!.Value,
            State = c.State, Revision = ++c.Revision, Note = note,
            Title = c.Title, Copy = c.Copy, Channel = c.Channel, Day = c.Day, Time = c.Time,
            ReviewerId = c.ReviewerId, AssetId = c.AssetId
        });
    }

    private Task<string?> RecordAsync(Creative c, string note)
    {
        Snapshot(c, note);
        return CommitAsync();
    }

    private async Task<string?> CommitAsync()
    {
        try { await db.SaveChangesAsync(); return null; }
        catch (DbUpdateConcurrencyException) { return "Another user saved first. Reload to continue."; }
    }
}
