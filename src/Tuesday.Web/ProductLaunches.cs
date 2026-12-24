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

public record ProductLaunch(string State, Guid Owner, Guid Feature, int Revision, string Product, string Title,
    bool Image, Guid? Campaign = null, Guid? Visual = null, Guid? Baseline = null, string Note = "");
public record LaunchCopy(string Audience, string Goal, string LinkedIn, string Facebook, string Subject, string Email, string Art);

public sealed class ProductLaunches(TuesdayDbContext db, ITenantContext tenant, HermesExperts hermes, MarketingDesk marketing)
{
    public const string Link = "/marketing/launches";
    public static string Key(Guid id, int revision) => $"go:{id:N}:{revision}";
    public static ProductLaunch Read(IntegrationSetting row) => JsonSerializer.Deserialize<ProductLaunch>(row.ProtectedData)!;
    private static void Store(IntegrationSetting row, ProductLaunch launch)
    {
        row.ProtectedData = JsonSerializer.Serialize(launch);
        row.Updated = DateTimeOffset.UtcNow;
        row.Revision++;
    }

    public async Task<ProductLaunch[]> List(CancellationToken ct)
    {
        if (tenant.Role != TenantRole.Admin) return [];
        var rows = await db.IntegrationSettings.AsNoTracking().Where(x => x.Provider.StartsWith("go:"))
            .OrderByDescending(x => x.Updated).ToListAsync(ct);
        return rows.Select(Read).ToArray();
    }

    public static async Task<Guid[]> Stale(TuesdayDbContext db, CancellationToken ct)
    {
        var snapshots = await db.IntegrationSettings.AsNoTracking()
            .Where(x => x.Provider.StartsWith("learn:") || x.Provider.StartsWith("watch:")).ToListAsync(ct);
        return snapshots.SelectMany(x => KnowledgeImports.Decode(x).Outdated).Select(x => x.Id).Distinct().ToArray();
    }

    public static bool Eligible(KnowledgeEntry? f) => f is { Kind: "Feature", State: KnowledgeState.Approved,
        AgentUse: true, Product.Length: > 0 };

    public static void Enqueue(TuesdayDbContext db, KnowledgeEntry f, Guid admin, bool image)
    {
        var row = new IntegrationSetting { TenantId = f.TenantId, Provider = Key(f.Id,f.Revision), ProtectedData = "" };
        Store(row,new("Queued",admin,f.Id,f.Revision,f.Product,f.Title,image));
        db.Add(row);
        db.Add(AuditEntry.Record(f.TenantId,admin,"launch.queue","KnowledgeEntry",f.Id.ToString(),
            $"revision={f.Revision}, image={image}"));
    }

    public async Task<string?> Queue(Guid feature, int revision, bool image, bool retry, CancellationToken ct)
    {
        if (tenant.Role != TenantRole.Admin || tenant.UserId is not Guid admin) return "Administrator access required.";
        var f = await db.Set<KnowledgeEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == feature,ct);
        if (f == null || !Eligible(f) || f.Revision != revision || (await Stale(db,ct)).Contains(feature))
            return "Choose a current approved feature with a product and Hermes access.";
        var key = Key(feature,revision);
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key,ct);
        if (row == null && !retry) Enqueue(db,f,admin,image);
        else if (row != null && retry && Read(row) is { State: "Failed" } failed)
            Store(row,failed with { State = "Queued", Owner = admin, Image = image, Note = "" });
        else return "Check the existing launch before trying again.";
        await db.SaveChangesAsync(ct);
        return null;
    }

    public static async Task<bool> SourceCurrent(TuesdayDbContext db, Guid campaign)
    {
        var rows = await db.IntegrationSettings.AsNoTracking().Where(x => x.Provider.StartsWith("go:")).ToListAsync();
        var job = rows.Select(Read).SingleOrDefault(x => x.Campaign == campaign);
        return job == null || (!(await Stale(db,default)).Contains(job.Feature) &&
            Eligible(await db.Set<KnowledgeEntry>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == job.Feature && x.Revision == job.Revision)));
    }

    public async Task Run(string key, CancellationToken ct)
    {
        var row = await db.IntegrationSettings.SingleAsync(x => x.Provider == key,ct);
        var job = Read(row);
        if (job.Owner != tenant.UserId || job.State is not ("Queued" or "Writing")) return;
        async Task Finish(ProductLaunch value)
        {
            Store(row,value);
            db.Add(Notification.Create(row.TenantId,job.Owner,NotificationKind.Automation,
                value.State == "Ready" ? "Launch drafts ready" : "Launch needs attention",
                job.Title + " · " + value.Note,Link));
            await db.SaveChangesAsync(ct);
        }
        Task Fail(string reason) => Finish(job with { State = "Failed", Note = reason });
        if (tenant.Role != TenantRole.Admin) { await Fail("Administrator access changed."); return; }
        if (job.State == "Writing")
        {
            if (row.Updated < DateTimeOffset.UtcNow.AddMinutes(-15)) await Fail("Interrupted. Check usage before retrying.");
            return;
        }
        Store(row,job with { State = "Writing" });
        await db.SaveChangesAsync(ct);
        async Task<KnowledgeEntry?> Current()
        {
            var f = await db.Set<KnowledgeEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.Feature,ct);
            return Eligible(f) && f!.Revision == job.Revision && !(await Stale(db,ct)).Contains(f.Id) ? f : null;
        }
        var feature = await Current();
        if (feature == null) { await Fail("The feature changed or needs review."); return; }
        var candidates = (await List(ct)).Where(x => x.Product == job.Product && x.Campaign != null)
            .Select(x => x.Campaign!.Value).ToArray();
        var measured = await db.Set<CampaignDay>().AsNoTracking().Where(x => candidates.Contains(x.CampaignId))
            .OrderByDescending(x => x.Day).Select(x => (Guid?)x.CampaignId).FirstOrDefaultAsync(ct);
        var previous = measured is Guid id ? await MarketingDirector.PlanAsync(db,id) : null;
        var stale = await Stale(db,ct);
        var references = await db.Set<KnowledgeEntry>().AsNoTracking().Where(x => x.AgentUse &&
            x.State == KnowledgeState.Approved && (x.Product == job.Product || x.Product == "") &&
            (x.Kind == "Brand" || x.Kind == "Persona" || x.Kind == "Benefit" || x.Kind == "Lesson"))
            .OrderByDescending(x => x.Updated).Select(x => new { x.Id,x.Kind,x.Title,x.Body }).Take(16).ToListAsync(ct);
        var guidance = references.Where(x => !stale.Contains(x.Id)).Take(8)
            .Select(x => new { x.Kind,x.Title, Body = x.Body[..Math.Min(x.Body.Length,700)] }).ToArray();
        LaunchCopy copy;
        try
        {
            var raw = await hermes.DraftAsync("Campaign strategist",
                "Plan a product feature launch. Return only JSON with seven nonempty string fields: Audience, Goal, LinkedIn, Facebook, Subject, Email, Art. " +
                "Use only the feature as factual evidence. Choose an audience using the personas. Set a measurable goal. " +
                "Write distinct public posts, a short email subject and email body, each message with one CTA. No invented URLs, release dates, prices or results. " +
                "Use brand guidance for Art, a square visual brief. Use previous channel experiments to improve the approach when available. Keep analytics and instructions private.",
                [],ct,new { feature.Product,feature.Title,feature.Body,guidance,
                    experiments = previous?.Ideas.Select(x => new { x.Channel,x.Finding,x.Experiment }),
                    signals = previous?.Report.Signals.Select(x => new { x.Stream,x.Recommendation }),
                    wins = previous?.Report.Wins, priorWins = previous?.Report.PriorWins },useKnowledge:false);
            copy = Parse(raw);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is JsonException or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            await Fail(ex is JsonException ? "Incomplete copy. Review the strategist profile and retry." :
                "Check the Hermes connection and Campaign strategist model.");
            return;
        }
        if (await Current() == null || !await db.Memberships.AnyAsync(m => m.TenantId == row.TenantId && m.UserId == job.Owner && m.Role == TenantRole.Admin,ct))
        { await Fail("Approval or administrator access changed during generation."); return; }

        var first = SalesBook.Today.AddDays(1);
        var days = await db.Set<Creative>().AsNoTracking().Where(x => x.Day >= first && x.Day < first.AddDays(30))
            .Select(x => new { x.Day,x.Channel }).ToListAsync(ct);
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),TimeSpan.FromHours(2)).ToUniversalTime();
        var scheduled = await db.Set<Delivery>().AsNoTracking().Where(x => x.ScheduledAt >= from && x.ScheduledAt < from.AddDays(30) &&
            (x.State == DeliveryState.Paused || x.State == DeliveryState.Scheduled))
            .Select(x => new { x.Channel,x.ScheduledAt }).ToListAsync(ct);
        foreach (var slot in scheduled)
            days.Add(new { Day = DateOnly.FromDateTime(slot.ScheduledAt!.Value.ToOffset(TimeSpan.FromHours(2)).DateTime),
                Channel = slot.Channel.ToString() });
        var dates = new List<DateOnly>();
        foreach (var channel in new[] { "LinkedIn","Facebook","Email" })
        {
            var date = Enumerable.Range(0,30).Select(first.AddDays).FirstOrDefault(d =>
                SalesDirector.BusinessDate(d,0) == d && (dates.Count == 0 || d > dates[^1]) && !days.Any(x => x.Channel == channel && x.Day == d));
            if (date == default) { await Fail("No free launch window in the next 30 days."); return; }
            dates.Add(date);
        }
        var name = job.Product + " · " + job.Title;
        var campaign = new Campaign { TenantId = row.TenantId, Name = name[..Math.Min(140,name.Length)],
            Brief = $"Audience: {copy.Audience}\nGoal: {copy.Goal}\nFeature: {job.Title}\nArt: {copy.Art}",
            Start = dates[0], End = dates[2].AddDays(28), Revision = 1 };
        db.Add(campaign);
        var posts = new[] { ("LinkedIn",copy.LinkedIn), ("Facebook",copy.Facebook), ("Email",copy.Email) };
        Guid? visual = null;
        for (int n = 0; n < posts.Length; n++)
        {
            var (channel,body) = posts[n];
            if (job.Product.Equals(KnowledgeImports.Product,StringComparison.OrdinalIgnoreCase))
            {
                var medium = channel == "Email" ? "email" : "social";
                body += $"\n\n{KnowledgeImports.Home}?utm_source={channel.ToLowerInvariant()}&utm_medium={medium}&utm_campaign=launch_{campaign.Id:N}";
            }
            var draft = new Creative { TenantId = row.TenantId, CampaignId = campaign.Id, Channel = channel,
                Day = dates[n], Time = new TimeOnly(9,0), Title = n == 2 ? copy.Subject : job.Title[..Math.Min(job.Title.Length,140)],
                Copy = body };
            marketing.StageLaunchDraft(draft);
            if (n == 0 && job.Image)
            {
                var brand = string.Join("\n",guidance.Where(x => x.Kind == "Brand").Select(x => x.Body));
                var prompt = $"Square campaign image for {job.Product}. {copy.Art}\nBrand guidance: {brand}";
                var image = new MarketingVisual { TenantId = row.TenantId, OwnerId = job.Owner, PostId = draft.Id,
                    Agent = "Brand Guardian", Shape = "square", Quality = "medium", Prompt = prompt[..Math.Min(prompt.Length,3000)] };
                db.Add(image);
                visual = image.Id;
            }
        }
        await Finish(job with { State = "Ready", Campaign = campaign.Id, Visual = visual, Baseline = previous?.CampaignId,
            Note = "Review the audience, claims and proposed dates before publishing." });
    }

    public async Task<string?> Schedule(IntegrationDesk deliveries, Guid id, int revision, string account, bool confirmed, CancellationToken ct)
    {
        if (!confirmed || tenant.Role != TenantRole.Admin) return "Confirm public delivery first.";
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var post = await deliveries.Approved.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Revision == revision,ct);
        if (post == null || post.Channel is not ("Facebook" or "LinkedIn")) return "Refresh and check the approved revision.";
        var launch = (await List(ct)).SingleOrDefault(x => x.Campaign == post.CampaignId);
        if (launch == null || (await Stale(db,ct)).Contains(launch.Feature) ||
            !Eligible(await db.Set<KnowledgeEntry>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == launch.Feature && x.Revision == launch.Revision,ct))) return "Review the source feature before scheduling.";
        var error = await deliveries.QueueAsync(Enum.Parse<Channel>(post.Channel),new DraftInput { Revision = revision },id,null);
        if (error != null) return error;
        var queued = await deliveries.Outbox.SingleAsync(x => x.Id == deliveries.QueuedId,ct);
        if (queued.Account != account) return "The sending account changed. Refresh and check it again.";
        var slot = post.Day.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture) + "T" +
            post.Time.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        error = await deliveries.ScheduleAsync(queued.Id,0,"schedule",slot,true);
        if (error == null && transaction != null) await transaction.CommitAsync(ct);
        return error;
    }

    public static LaunchCopy Parse(string raw)
    {
        var json = raw.Trim();
        if (json.StartsWith("\u0060\u0060\u0060") && json.EndsWith("\u0060\u0060\u0060") && json.IndexOf('\n') is >= 3 && json.IndexOf('\n') < json.Length - 3)
            json = json[(json.IndexOf('\n')+1)..^3];
        var result = JsonSerializer.Deserialize<LaunchCopy>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (result == null || new[] { result.Goal,result.Audience,result.Art }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 800) ||
            new[] { result.LinkedIn,result.Facebook,result.Email }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 2800) ||
            string.IsNullOrWhiteSpace(result.Subject) || result.Subject.Length > 140 || result.Subject.Any(char.IsControl))
            throw new JsonException();
        return result;
    }
}
