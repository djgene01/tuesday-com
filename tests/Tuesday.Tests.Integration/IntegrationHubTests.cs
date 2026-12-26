using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class IntegrationHubTests : IDisposable
{
    private readonly Guid company = Guid.NewGuid(), admin = Guid.NewGuid();
    private readonly TenantContext caller = new();
    private readonly TuesdayDbContext db;
    private readonly IntegrationDesk desk;
    private readonly Traffic transport = new();
    private readonly HttpClient http;
    private readonly IConfigurationRoot config;
    private readonly DbContextOptions<TuesdayDbContext> options;
    private readonly ChannelGateway gateway;
    private string Prefix(Channel channel) => $"Integrations:Tenants:{company}:{channel}:";
    private static DraftInput Email() => new() { Recipient = "alex@example.com", Subject = "Café meeting", Body = "Hello there" };
    private static IncomingLead Lead() => new("order-12", "Bay Studio", "Sam", "sam@example.com", "Workshop");

    public IntegrationHubTests()
    {
        caller.Resolve(company, admin, TenantRole.Admin);
        options = new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        db = new TuesdayDbContext(options, caller);
        http = new HttpClient(transport);
        config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        foreach (var channel in Enum.GetValues<Channel>())
        {
            var key = Prefix(channel);
            config[key + "Account"] = channel switch
            {
                Channel.LinkedIn => "urn:li:organization:123",
                Channel.Gmail or Channel.Outlook => "sales@example.com",
                _ => "1234567"
            };
            config[key + "Version"] = channel == Channel.LinkedIn ? "202606" : "v25.0";
            config[key + "Token"] = "fixture";
            config[key + "Enabled"] = "true";
        }
        gateway = new ChannelGateway(http, config, caller);
        desk = new IntegrationDesk(db, caller, gateway);
    }

    private sealed class InsightsHandler : HttpMessageHandler
    {
        public int Calls;
        public bool Deny;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            Assert.Equal("Bearer fixture", req.Headers.Authorization!.ToString());
            if (Deny) return new(HttpStatusCode.Forbidden);
            var path = req.RequestUri!.AbsoluteUri;
            var body = req.Content == null ? "" : await req.Content.ReadAsStringAsync(ct);
            var json = path switch
            {
                _ when path.Contains("page_media_view") => """{"data":[{"name":"page_media_view","values":[{"value":200}]},{"name":"page_post_engagements","values":[{"value":8}]}]}""",
                _ when path.Contains("total_interactions") => """{"data":[{"name":"views","total_value":{"value":200}},{"name":"total_interactions","total_value":{"value":8}}]}""",
                _ when path.Contains("searchAnalytics") => """{"rows":[{"impressions":200,"clicks":8}]}""",
                _ when path.Contains("runReport") => body.Contains("generate_lead")
                    ? """{"rows":[{"metricValues":[{"value":"8"}]}]}""" : """{"rows":[{"metricValues":[{"value":"200"}]}]}""",
                _ when path.Contains("organizationalEntity") => """{"elements":[{"totalShareStatistics":{"impressionCount":200,"clickCount":4,"commentCount":1,"likeCount":2,"shareCount":1}}]}""",
                _ => throw new InvalidOperationException()
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Theory]
    [InlineData("LinkedIn")]
    [InlineData("Facebook")]
    [InlineData("Instagram")]
    [InlineData("Search")]
    [InlineData("Website")]
    public async Task AnalyticsUsesProviderMetrics(string stream)
    {
        using var client = new HttpClient(new InsightsHandler());
        var reader = new AnalyticsReader(client);
        var feed = new AnalyticsFeed(admin, Guid.NewGuid(), stream, "12345", "launch", "");
        var pair = await reader.Read(feed, SalesBook.Today.AddDays(-4), "fixture", "202611", default);
        Assert.Equal((200,8), pair!.Value);
    }

    [Theory]
    [InlineData(2026,12,24,28)]
    [InlineData(2026,8,7,11)]
    [InlineData(2027,3,25,30)]
    public void FollowUpDatesSkipSouthAfricanHolidays(int year, int month, int day, int next)
    {
        Assert.Equal(new DateOnly(year,month,next), SalesDirector.BusinessDate(new DateOnly(year,month,day),1));
    }

    [Fact]
    public async Task CompanyPauseBlocksDateAssignmentAndFollowUpDrafts()
    {
        await LeadCapture.CaptureAsync(db,caller,Lead());
        var deal = await desk.Deals.SingleAsync();
        deal.FollowUp = null;
        var controls = new ExecutiveDesk(db,caller,new HermesExperts(http,config,caller));
        Assert.True(await controls.SetControlsAsync(new(HoldFollowUps:true)));
        Assert.True(await desk.SaveRuleAsync(new RuleInput { Enabled = true, FillDates = true }));
        Assert.Equal(0,await desk.PrepareDueAsync());
        Assert.Null(deal.FollowUp);
        deal.FollowUp = SalesBook.Today;
        await db.SaveChangesAsync();
        Assert.Equal(0,await desk.PrepareDueAsync());
        Assert.True(await controls.SetControlsAsync(new(Revision:1)));
        Assert.Equal(1,await desk.PrepareDueAsync());
    }

    [Fact]
    public async Task AutomaticFollowDatesAreOptInAndPreserveExistingDates()
    {
        await LeadCapture.CaptureAsync(db,caller,Lead());
        var deal = await desk.Deals.SingleAsync();
        deal.FollowUp = null;
        var revision = deal.Revision;
        await db.SaveChangesAsync();
        Assert.True(await desk.SaveRuleAsync(new RuleInput { Enabled = true }));
        await desk.PrepareDueAsync();
        Assert.Null(deal.FollowUp);
        Assert.True(await desk.SaveRuleAsync(new RuleInput { Enabled = true, FillDates = true, Revision = 1 }));
        await desk.PrepareDueAsync();
        Assert.True(deal.FollowUp > SalesBook.Today);
        Assert.False(deal.FollowUp.Value.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        var date = deal.FollowUp;
        await desk.PrepareDueAsync();
        Assert.Equal(date,deal.FollowUp);
        Assert.Equal(revision+1,deal.Revision);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task SalesForecastSeparatesWonLostAndOverdueDeals()
    {
        var today = SalesBook.Today;
        var campaign = new Campaign { TenantId = company, Name = "Test", Leads = 11 };
        db.Add(campaign);
        foreach (var stage in new[] { SalesStage.Proposal,SalesStage.Discovery,SalesStage.Won,SalesStage.Lost })
        {
            var deal = new Deal { TenantId = company, Name = stage.ToString(), CampaignId = campaign.Id,
                Value = 1000, CloseDate = stage == SalesStage.Discovery ? today.AddDays(-1) : today.AddDays(10) };
            deal.SaveStage(stage,today);
            db.Add(deal);
        }
        await db.SaveChangesAsync();
        var report = await SalesDirector.Report(db);
        Assert.Equal(2,report.Open);
        Assert.Equal(700m,report.Weighted);
        Assert.Equal(600m,report.Forecast[0].Weighted);
        Assert.Equal(1000m,report.PastClose);
        Assert.Equal(1,report.Stalled);
        var source = Assert.Single(report.Campaigns);
        Assert.Equal(1000m,source.Revenue);
        Assert.Equal(50m,source.WinRate);
        Assert.All(report.Priorities,x => Assert.Equal("Needs contact",x.Qualification));
    }

    [Fact]
    public void InactivityAndMissingHistoryAreDistinct()
    {
        var today = new DateOnly(2026,12,25);
        var deal = new Deal { Name = "Lead", CloseDate = today.AddDays(20), Value = 200, NextStep = "Call" };
        deal.SaveStage(SalesStage.Negotiation,today);
        var old = SalesDirector.Assess(deal,"Company",true,today.AddDays(-20),null,false,today);
        var fresh = SalesDirector.Assess(deal,"Company",true,today,null,false,today);
        Assert.True(old.Stalled);
        Assert.False(fresh.Stalled);
        Assert.Equal(100,fresh.Score);
        Assert.Equal(DayOfWeek.Monday,fresh.Suggested.DayOfWeek);
        Assert.False(SalesDirector.Assess(deal,"Company",true,null,null,false,today).Stalled);
    }

    [Fact]
    public async Task AnalyticsPreservesImportsRetriesGapsAndAlertsOnce()
    {
        var handler = new InsightsHandler { Deny = true };
        using var client = new HttpClient(handler);
        var protection = new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
        var service = new AnalyticsCollection(db, caller, new ConnectionStore(db,caller,protection,config),
            protection, new AnalyticsReader(client));
        var campaign = new Campaign { TenantId = company, Start = SalesBook.Today.AddDays(-20), End = SalesBook.Today };
        db.Add(campaign);
        db.Add(new CampaignDay { TenantId = company, CampaignId = campaign.Id, Day = SalesBook.Today.AddDays(-4),
            Stream = "Facebook", Source = "Manual", Volume = 100, Responses = 2 });
        await db.SaveChangesAsync();
        var key = AnalyticsCollection.Key(campaign.Id,"Facebook");
        Assert.NotNull(await service.Configure(campaign.Id,"Facebook",0,"1234567","","",false,false));
        Assert.Null(await service.Configure(campaign.Id,"Facebook",0,"1234567","","",true,false));
        await service.Collect(key,1,default);
        await service.Collect(key,2,default);
        Assert.Single(db.Set<Tuesday.Domain.Collaboration.Notification>());
        handler.Deny = false;
        await service.Collect(key,3,default);
        await service.Collect(key,4,default);
        Assert.Equal(15,handler.Calls);
        Assert.Equal(14,await db.Set<CampaignDay>().CountAsync());
        Assert.Single(db.Set<CampaignDay>().Where(x => x.Source == "Manual"));
        Assert.Null(await service.Configure(campaign.Id,"Facebook",5,"","","",false,true));
        Assert.Empty(db.IntegrationSettings);
    }

    [Fact]
    public void PerformanceAlertNeedsComparableWeeks()
    {
        var end = SalesBook.Today.AddDays(-4);
        var days = Enumerable.Range(0,14).Select(n => new CampaignDay { Day = end.AddDays(-n), Stream = "Search",
            Volume = 200, Responses = n < 7 ? 8 : 10, Source = "Search Console" }).ToList();
        bool Declined() => AnalyticsCollection.Declined(CampaignIntelligence.Compare("Search",days,end), days);
        Assert.True(Declined());
        days[0].Source = "Changed";
        Assert.False(Declined());
        days.RemoveAt(0);
        Assert.False(Declined());
    }

    [Theory]
    [InlineData(Channel.Gmail, "gmail.googleapis.com", "/messages/send")]
    [InlineData(Channel.Outlook, "graph.microsoft.com", "/sendMail")]
    [InlineData(Channel.Facebook, "graph.facebook.com", "/feed")]
    [InlineData(Channel.LinkedIn, "api.linkedin.com", "/rest/posts")]
    [InlineData(Channel.WhatsApp, "graph.facebook.com", "/messages")]
    [InlineData(Channel.Instagram, "graph.facebook.com", "/media_publish")]
    public async Task ExplicitAdminApprovalUsesCorrectProviderOnce(Channel channel, string host, string path)
    {
        var form = Email();
        Guid? creative = null;
        if (ChannelGateway.Social(channel))
        {
            var post = new Creative { TenantId = company, Channel = channel.ToString(), State = CreativeState.Approved,
                Copy = "Approved copy", Revision = 4 };
            db.Add(post);
            await db.SaveChangesAsync();
            creative = post.Id;
            form.Image = "https://media.example.com/post.jpg";
            form.Revision = 4;
        }
        if (channel == Channel.WhatsApp) form.Recipient = "+27821234567";
        caller.Resolve(company, Guid.NewGuid(), TenantRole.Member);
        Assert.Null(await desk.QueueAsync(channel, form, creative, null));
        var job = await desk.Outbox.SingleAsync();
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        caller.Resolve(company, admin, TenantRole.Admin);
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", false));
        Assert.Empty(transport.Requests);
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(DeliveryState.Accepted, job.State);
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(channel == Channel.Instagram ? 3 : 1, transport.Requests.Count);
        var sent = transport.Requests.Last();
        Assert.Equal(host, sent.Url.Host);
        Assert.EndsWith(path, sent.Url.AbsolutePath);
        Assert.Equal("Bearer fixture", sent.Auth);
        if (channel == Channel.Gmail)
        {
            using var envelope = JsonDocument.Parse(sent.Body);
            var raw = envelope.RootElement.GetProperty("raw").GetString()!.Replace('-', '+').Replace('_', '/');
            var mime = Encoding.UTF8.GetString(Convert.FromBase64String(raw.PadRight((raw.Length + 3) / 4 * 4, '=')));
            Assert.Contains("To: alex@example.com\r\n", mime);
            Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(form.Body)), mime);
        }
        else if (channel == Channel.WhatsApp) Assert.Contains("27821234567", sent.Body);
        else if (channel == Channel.Outlook) Assert.Contains(form.Recipient, sent.Body);
        else
        {
            Assert.Contains("Approved copy", transport.Requests[0].Body);
            Assert.DoesNotContain(form.Body, transport.Requests[0].Body);
            if (channel == Channel.Instagram) Assert.Contains("777", sent.Body);
        }
    }

    [Fact]
    public async Task ScheduleUsesSastAndRequiresFreshConfirmationBeforeResuming()
    {
        var (_, job) = await LinkedInWithImage();
        const string future = "2099-09-20T08:30";
        Assert.NotNull(await desk.ScheduleAsync(job.Id, 0, "schedule", future, false));
        Assert.NotNull(await desk.ScheduleAsync(job.Id, 0, "schedule", "2020-01-01T01:00", true));
        Assert.Null(await desk.ScheduleAsync(job.Id, 0, "schedule", future, true));
        Assert.Equal(new DateTimeOffset(2099, 9, 20, 6, 30, 0, TimeSpan.Zero), job.ScheduledAt);
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        await desk.RunScheduledAsync(job.Id);
        Assert.Null(await desk.ScheduleAsync(job.Id, 1, "pause", null, false));
        job.ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        await desk.RunScheduledAsync(job.Id);
        Assert.Empty(transport.Requests);
        Assert.NotNull(await desk.ScheduleAsync(job.Id, 1, "reschedule", future, true));
        Assert.Null(await desk.ScheduleAsync(job.Id, 2, "reschedule", future, true));
        job.ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        await desk.RunScheduledAsync(job.Id);
        await desk.RunScheduledAsync(job.Id);
        Assert.Equal(3, transport.Requests.Count);
        Assert.Equal(DeliveryState.Accepted, job.State);
    }

    [Theory]
    [InlineData(65)]
    [InlineData(1)]
    public async Task MissedOrDisabledSchedulesPauseAndAlertAdmins(int minutes)
    {
        var (_, job) = await LinkedInWithImage();
        db.Add(Membership.Create(company, admin, TenantRole.Admin));
        await db.SaveChangesAsync();
        Assert.Null(await desk.ScheduleAsync(job.Id, 0, "schedule", "2099-09-20T08:30", true));
        job.ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        if (minutes == 1) config[Prefix(Channel.LinkedIn) + "Enabled"] = "false";
        await db.SaveChangesAsync();
        await desk.RunScheduledAsync(job.Id);
        Assert.Equal(DeliveryState.Paused, job.State);
        Assert.Single(db.Set<Tuesday.Domain.Collaboration.Notification>());
        Assert.Null(await desk.ScheduleAsync(job.Id, 2, "cancel", null, false));
        Assert.Null(job.Origin);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task OAuthRefreshUsesOnlyTokenServiceAndThenSendsWithAccessToken()
    {
        var key = Prefix(Channel.Gmail);
        config[key + "Token"] = null;
        config[key + "RefreshToken"] = "refresh-fixture";
        config[key + "ClientId"] = "app";
        config[key + "ClientSecret"] = "secret-fixture";
        await desk.QueueAsync(Channel.Gmail, Email(), null, null);
        await desk.DecideAsync((await desk.Outbox.SingleAsync()).Id, "send", true);
        Assert.Equal("oauth2.googleapis.com", transport.Requests.First().Url.Host);
        Assert.Equal("Bearer refreshed", transport.Requests.Last().Auth);
        Assert.DoesNotContain("secret-fixture", transport.Requests.Last().Body);
    }

    [Fact]
    public async Task LeadsAndDueWorkAreIdempotentAndChangedContactsBlockSending()
    {
        var id = await LeadCapture.CaptureAsync(db, caller, Lead());
        Assert.NotNull(id);
        Assert.Equal(id, await LeadCapture.CaptureAsync(db, caller, Lead()));
        Assert.Single(await db.Set<Interaction>().ToListAsync());
        var deal = await desk.Deals.SingleAsync();
        Assert.Equal(SalesDirector.BusinessDate(SalesBook.Today,1), deal.FollowUp);
        Assert.True(await desk.SaveRuleAsync(new RuleInput { Enabled = true }));
        Assert.Equal(0, await desk.PrepareDueAsync());
        deal.FollowUp = SalesBook.Today;
        await db.SaveChangesAsync();
        Assert.Equal(1, await desk.PrepareDueAsync());
        Assert.Equal(0, await desk.PrepareDueAsync());
        var job = await desk.Outbox.SingleAsync();
        Assert.Contains("Hi Sam,", job.Body);
        (await desk.Contacts.SingleAsync()).Email = "other@example.com";
        await db.SaveChangesAsync();
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ReviewIsScopedToCreatorAndTenantAdmins()
    {
        Assert.Null(await desk.QueueAsync(Channel.Outlook, Email(), null, null));
        var job = await desk.Outbox.SingleAsync();
        caller.Resolve(Guid.NewGuid(), admin, TenantRole.Admin);
        Assert.Empty(await desk.Outbox.ToListAsync());
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        caller.Resolve(company, Guid.NewGuid(), TenantRole.Member);
        Assert.Empty(await desk.Outbox.ToListAsync());
        Assert.False(await desk.SaveRuleAsync(new RuleInput { Enabled = true }));
        caller.Resolve(company, admin, TenantRole.Guest);
        Assert.Empty(await desk.Outbox.ToListAsync());
        Assert.NotNull(await desk.QueueAsync(Channel.Gmail, Email(), null, null));
        Assert.Null(await LeadCapture.CaptureAsync(db, caller, Lead()));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ConcurrentReviewerCannotReplayAnUncertainSend()
    {
        await desk.QueueAsync(Channel.Gmail, Email(), null, null);
        var job = await desk.Outbox.SingleAsync();
        await using var other = new TuesdayDbContext(options, caller);
        var concurrent = new IntegrationDesk(other, caller, gateway);
        await concurrent.Outbox.LoadAsync();
        transport.Timeout = true;
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(DeliveryState.Uncertain, job.State);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => concurrent.DecideAsync(job.Id, "send", true));
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task RevalidatesAccountSwitchAndApprovedRevision()
    {
        var post = new Creative { TenantId = company, Channel = "Facebook", Copy = "Original", State = CreativeState.Approved };
        db.Add(post);
        await db.SaveChangesAsync();
        Assert.Null(await desk.QueueAsync(Channel.Facebook, Email(), post.Id, null));
        Assert.NotNull(await desk.QueueAsync(Channel.Facebook, Email(), post.Id, null));
        var job = await desk.Outbox.SingleAsync();
        var key = Prefix(Channel.Facebook);
        config[key + "Account"] = "7654321";
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        config[key + "Account"] = job.Account;
        config[key + "Enabled"] = "false";
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        config[key + "Enabled"] = "true";
        post.Revision++;
        await db.SaveChangesAsync();
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        Assert.Null(await desk.DecideAsync(job.Id, "cancel", false));
        Assert.Empty(transport.Requests);
    }

    [Theory]
    [InlineData(401, DeliveryState.Rejected)]
    [InlineData(429, DeliveryState.Rejected)]
    [InlineData(503, DeliveryState.Uncertain)]
    public async Task ProviderErrorsDoNotRetryOrExposeResponseBodies(int code, DeliveryState state)
    {
        transport.Status = (HttpStatusCode)code;
        await desk.QueueAsync(Channel.Outlook, Email(), null, null);
        var job = await desk.Outbox.SingleAsync();
        await desk.DecideAsync(job.Id, "send", true);
        Assert.Equal(state, job.State);
        Assert.DoesNotContain("777", job.Result);
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        Assert.Single(transport.Requests);
    }

    [Fact]
    public void RejectsUnreviewedRecipientsAndPrivateMediaLinks()
    {
        var input = Email();
        input.Subject = "Hello\r\nBcc: extra@example.com";
        Assert.NotNull(IntegrationDesk.Validate(Channel.Gmail, input));
        input.Subject = "OK";
        input.Recipient = "alex@example.com, extra@example.com";
        Assert.NotNull(IntegrationDesk.Validate(Channel.Outlook, input));
        Assert.NotNull(IntegrationDesk.Validate(Channel.WhatsApp, input));
        Assert.False(ChannelGateway.SafeImage("https://localhost/image.jpg"));
        Assert.False(ChannelGateway.SafeImage("https://cdn.example.com/private.jpg?key=abc"));
    }

    private async Task<(Creative Post, Delivery Job)> LinkedInWithImage()
    {
        var asset = new CreativeImage { TenantId = company, Bytes = [255, 216, 255, 217], Mime = "image/jpeg" };
        var post = new Creative { TenantId = company, Channel = "LinkedIn", State = CreativeState.Approved,
            Copy = "Reviewed content", AssetId = asset.Id, Revision = 7 };
        db.AddRange(post, asset);
        await db.SaveChangesAsync();
        var marketing = new MarketingDesk(db, caller);
        Assert.NotNull(await marketing.ActAsync(post.Id, 7, "published", null, null));
        var form = new DraftInput { Revision = 7, Body = "Untrusted", Image = "https://other.example/fake.jpg" };
        Assert.Null(await desk.QueueAsync(Channel.LinkedIn, form, post.Id, null));
        Assert.NotNull(await desk.QueueAsync(Channel.LinkedIn, form, post.Id, null));
        var job = await desk.Outbox.SingleAsync();
        Assert.Equal(asset.Id.ToString(), job.Image);
        Assert.Equal(DeliveryState.Review, job.State);
        Assert.Empty(transport.Requests);
        return (post, job);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedPublicationIsFlaggedOnceWithoutReplaying(bool scheduled)
    {
        var (post, job) = await LinkedInWithImage();
        db.Add(Membership.Create(company, admin, TenantRole.Admin));
        job.Reviewer = admin;
        job.Decided = DateTimeOffset.UtcNow.AddMinutes(-2);
        job.ScheduledAt = scheduled ? job.Decided : null;
        job.State = DeliveryState.Sending;
        new MarketingDesk(db, caller).RecordDelivery(post, job);
        await db.SaveChangesAsync();
        await desk.RunScheduledAsync(job.Id);
        Assert.Equal(DeliveryState.Sending, job.State);
        job.Decided = DateTimeOffset.UtcNow.AddMinutes(-11);
        await db.SaveChangesAsync();
        await desk.RunScheduledAsync(job.Id);
        await desk.RunScheduledAsync(job.Id);
        Assert.Equal(DeliveryState.Uncertain, job.State);
        Assert.Equal(CreativeState.Uncertain, post.State);
        Assert.NotNull(job.Origin);
        Assert.Single(db.Set<Tuesday.Domain.Collaboration.Notification>());
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task InterruptedMailIsFlaggedWithoutResending()
    {
        Assert.Null(await desk.QueueAsync(Channel.Gmail, Email(), null, null));
        var job = await desk.Outbox.SingleAsync();
        job.Reviewer = admin;
        job.Decided = DateTimeOffset.UtcNow.AddMinutes(-12);
        job.State = DeliveryState.Sending;
        await db.SaveChangesAsync();
        await desk.RunScheduledAsync(job.Id);
        Assert.Equal(DeliveryState.Uncertain, job.State);
        Assert.Empty(transport.Requests);
    }

    [Theory]
    [InlineData("___")]
    [InlineData("123__456")]
    [InlineData("123_")]
    public async Task InvalidFacebookReceiptCannotMarkPostPublished(string receipt)
    {
        var post = new Creative { TenantId = company, Channel = "Facebook", State = CreativeState.Approved, Copy = "Demo" };
        db.Add(post);
        await db.SaveChangesAsync();
        Assert.Null(await desk.QueueAsync(Channel.Facebook, Email(), post.Id, null));
        var job = await desk.Outbox.SingleAsync();
        transport.Receipt = receipt;
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(DeliveryState.Uncertain, job.State);
        Assert.Equal(CreativeState.Uncertain, post.State);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task OnlyAConfirmedLinkedInReceiptPublishesTheApprovedImageAndCopy()
    {
        var (post, job) = await LinkedInWithImage();
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(3, transport.Requests.Count);
        Assert.Contains("urn:li:organization:123", transport.Requests[0].Body);
        Assert.Equal("www.linkedin.com", transport.Requests[1].Url.Host);
        Assert.Equal(new byte[] { 255, 216, 255, 217 }, transport.Upload);
        Assert.Contains("urn:li:image:approved", transport.Requests[2].Body);
        Assert.Contains(post.Copy, transport.Requests[2].Body);
        Assert.Contains("urn:li:share:123", job.Result);
        Assert.Equal(CreativeState.Published, post.State);
        Assert.Equal(DeliveryState.Accepted, job.State);
        Assert.Equal(2, await db.Set<CreativeReview>().CountAsync());
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(3, transport.Requests.Count);
    }

    [Theory]
    [InlineData("missing", DeliveryState.Uncertain, CreativeState.Uncertain, 3)]
    [InlineData("server", DeliveryState.Uncertain, CreativeState.Uncertain, 3)]
    [InlineData("denied", DeliveryState.Rejected, CreativeState.Approved, 3)]
    [InlineData("unsafe", DeliveryState.Rejected, CreativeState.Approved, 1)]
    [InlineData("upload", DeliveryState.Rejected, CreativeState.Approved, 2)]
    public async Task LinkedInFailuresPreserveDeliveryEvidence(string failure, DeliveryState result, CreativeState state, int requests)
    {
        var (post, job) = await LinkedInWithImage();
        transport.Failure = failure;
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(state, post.State);
        Assert.Equal(result, job.State);
        Assert.Equal(requests, transport.Requests.Count);
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        if (state == CreativeState.Uncertain)
            Assert.NotNull(await desk.QueueAsync(Channel.LinkedIn, new DraftInput { Revision = post.Revision }, post.Id, null));
        Assert.Equal(requests, transport.Requests.Count);
    }

    [Fact]
    public async Task ManualLinkedInStatusCanBeRestoredOnlyByAdminWithAnIdenticalApprovalAndNoDelivery()
    {
        var post = new Creative { TenantId = company, Channel = "LinkedIn", State = CreativeState.Published,
            Copy = "Caption", Revision = 8 };
        db.Add(post);
        db.Add(new CreativeReview { TenantId = company, CreativeId = post.Id, Channel = "LinkedIn",
            State = CreativeState.Published, Revision = 8, Note = "Publication confirmed manually" });
        await db.SaveChangesAsync();
        var marketing = new MarketingDesk(db, caller);
        Assert.Contains(post.Id, await marketing.ManualPublications.ToListAsync());
        Assert.NotNull(await marketing.ActAsync(post.Id, 8, "restore", null, null));
        db.Add(new CreativeReview { TenantId = company, CreativeId = post.Id, Channel = "LinkedIn",
            Copy = "Caption", State = CreativeState.Approved, Revision = 7 });
        await db.SaveChangesAsync();
        caller.Resolve(company, Guid.NewGuid(), TenantRole.Member);
        Assert.NotNull(await marketing.ActAsync(post.Id, 8, "restore", null, null));
        caller.Resolve(company, admin, TenantRole.Admin);
        Assert.Null(await marketing.ActAsync(post.Id, 8, "restore", null, null));
        Assert.Equal(CreativeState.Approved, post.State);
        Assert.Empty(await marketing.ManualPublications.ToListAsync());
        Assert.Empty(await desk.Outbox.ToListAsync());
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task StoredSkippedMonthUsesAReleasedVersionForBothLinkedInRequests()
    {
        config[Prefix(Channel.LinkedIn) + "Version"] = "202612";
        var (post, job) = await LinkedInWithImage();
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(CreativeState.Published, post.State);
        Assert.Equal(new[] { "202611", "202611" }, transport.ApiMonths);
    }

    [Fact]
    public async Task LinkedInVersionRejectionStopsBeforeUploadAndLeavesThePostApproved()
    {
        transport.Failure = "month";
        var (post, job) = await LinkedInWithImage();
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(CreativeState.Approved, post.State);
        Assert.Equal(DeliveryState.Rejected, job.State);
        Assert.Equal("202606", Assert.Single(transport.ApiMonths));
        Assert.Contains("API month 202606 (HTTP 426)", job.Result);
        Assert.Single(transport.Requests);
        Assert.Null(transport.Upload);
        Assert.Null(await desk.QueueAsync(Channel.LinkedIn, new DraftInput { Revision = post.Revision }, post.Id, null));
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task FacebookPhotoUsesTheApprovedAttachmentAndCaptionOnlyAfterApproval()
    {
        var image = new CreativeImage { TenantId = company, Bytes = [255, 216, 255, 217], Mime = "image/jpeg" };
        var post = new Creative { TenantId = company, Channel = "Facebook", State = CreativeState.Approved,
            Copy = "Approved caption", AssetId = image.Id, Revision = 7 };
        db.AddRange(image, post);
        await db.SaveChangesAsync();
        Assert.Null(await desk.QueueAsync(Channel.Facebook, new DraftInput { Revision = 7, Image = "ignore" }, post.Id, null));
        var job = await desk.Outbox.SingleAsync();
        Assert.Equal(image.Id.ToString(), job.Image);
        Assert.Empty(transport.Requests);
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        var sent = Assert.Single(transport.Requests);
        Assert.EndsWith("/1234567/photos", sent.Url.AbsolutePath);
        Assert.Contains("Approved caption", sent.Body);
        Assert.DoesNotContain("ignore", sent.Body);
        Assert.Equal(image.Bytes, transport.Upload);
        Assert.Contains("1234567_777", job.Result);
        Assert.Equal(CreativeState.Published, post.State);
    }

    private sealed class Traffic : HttpMessageHandler
    {
        public readonly List<(Uri Url, string Body, string? Auth)> Requests = [];
        public readonly List<string> ApiMonths = [];
        public string? Receipt;
        public bool Timeout;
        public byte[]? Upload;
        public string Failure = "";
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!;
            Requests.Add((url, request.Content == null ? "" : await request.Content.ReadAsStringAsync(token), request.Headers.Authorization?.ToString()));
            if (Timeout) throw new TaskCanceledException();
            if (url.AbsolutePath.EndsWith("/photos", StringComparison.Ordinal))
            {
                var form = Assert.IsType<MultipartFormDataContent>(request.Content);
                Upload = await form.Last().ReadAsByteArrayAsync(token);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(
                    new { id = "777", post_id = "1234567_777" }) };
            }
            if (url.Host == "api.linkedin.com") ApiMonths.Add(request.Headers.GetValues("LinkedIn-Version").Single());
            if (url.AbsolutePath == "/rest/images")
            {
                if (Failure == "month") return new HttpResponseMessage(HttpStatusCode.UpgradeRequired);
                var host = Failure == "unsafe" ? "other.example" : "www.linkedin.com";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(
                    new { value = new { uploadUrl = $"https://{host}/dms-uploads/abc", image = "urn:li:image:approved" } }) };
            }
            if (request.Method == HttpMethod.Put)
            {
                Upload = await request.Content!.ReadAsByteArrayAsync(token);
                return new HttpResponseMessage(Failure == "upload" ? HttpStatusCode.Forbidden : HttpStatusCode.Created);
            }
            if (url.AbsolutePath == "/rest/posts")
            {
                var response = new HttpResponseMessage(Failure switch
                {
                    "server" => HttpStatusCode.ServiceUnavailable,
                    "denied" => HttpStatusCode.Forbidden,
                    _ => HttpStatusCode.Created
                });
                if (Failure != "missing") response.Headers.Add("x-restli-id", "urn:li:share:123");
                return response;
            }
            if (Receipt != null)
                return new HttpResponseMessage(Status) { Content = System.Net.Http.Json.JsonContent.Create(new { id = Receipt }) };
            var body = url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
                ? """{"access_token":"refreshed"}""" : """{"id":"777","status_code":"FINISHED"}""";
            return new HttpResponseMessage(Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    public void Dispose()
    {
        http.Dispose();
        db.Dispose();
    }
}
