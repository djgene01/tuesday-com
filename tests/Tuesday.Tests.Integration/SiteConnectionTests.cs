using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.WebUtilities;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public class SiteConnectionTests : IDisposable
{
    private readonly Guid company = Guid.NewGuid(), admin = Guid.NewGuid();
    private readonly TenantContext tenant = new();
    private readonly TuesdayDbContext db;
    private readonly ConnectionStore store;
    private readonly IConfigurationRoot config;
    private const string Key = "sample-test-only-not-a-real-key-123456789";

    public SiteConnectionTests()
    {
        tenant.Resolve(company, admin, TenantRole.Admin);
        config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
        store = new(db, tenant, new EphemeralDataProtectionProvider(), config);
    }

    private static IFormCollection Form(params (string Key, string Value)[] fields) =>
        new FormCollection(fields.ToDictionary(x => x.Key, x => new StringValues(x.Value)));

    [Fact]
    public async Task OverrideChangesRuntimePreservesSecretsAndFailsClosed()
    {
        var prefix = $"Integrations:Tenants:{company}:Gmail:";
        config[prefix + "Account"] = "previous@example.com";
        config[prefix + "Token"] = "old";
        config[prefix + "Enabled"] = "true";
        using var http = new HttpClient();
        var gateway = new ChannelGateway(http, config, tenant, store);
        Assert.True(gateway.Describe(Channel.Gmail).Enabled);
        var form = Form(("account","new@example.com"),("token",Key),("enabled","yes"),("expert","Sales coach"));
        Assert.Null(await store.UpdateAsync("Gmail", 0, form, "check", default));
        Assert.False(await db.IntegrationSettings.AnyAsync());
        Assert.Null(await store.UpdateAsync("Gmail", 0, form, "save", default));
        var row = await db.IntegrationSettings.SingleAsync();
        Assert.DoesNotContain(Key, row.ProtectedData);
        Assert.DoesNotContain(Key, (await db.AuditEntries.SingleAsync()).Detail!);
        Assert.Equal("Sales coach", gateway.Describe(Channel.Gmail).Expert);
        Assert.NotNull(await store.UpdateAsync("Gmail", 0, form, "save", default));
        Assert.NotNull(await store.UpdateAsync("Gmail", 1, Form(("account","other@example.com")), "save", default));
        Assert.Null(await store.UpdateAsync("Gmail", 1, Form(("account","new@example.com")), "save", default));
        Assert.False(gateway.Describe(Channel.Gmail).Enabled);
        Assert.Equal(Key, store.Read("Gmail").Token);
        row.ProtectedData = "unreadable";
        await db.SaveChangesAsync();
        Assert.True(store.Read("Gmail").Locked);
        Assert.False(gateway.Describe(Channel.Gmail).Enabled);
        Assert.Null(await store.UpdateAsync("Gmail", 2, Form(("confirmClear","yes")), "clear", default));
        Assert.Empty(gateway.Describe(Channel.Gmail).Account);
        Assert.False(store.Read("Gmail").HasCredential);
    }

    [Theory]
    [InlineData("tmw_")]
    [InlineData("tmr_")]
    [InlineData("tue_")]
    [InlineData("Bearer ")]
    public async Task MisplacedCredentialsGetGuidanceWithoutSavingOrEchoing(string prefix)
    {
        var credential = prefix + new string('x', 43);
        var form = Form(("account", "sales@example.com"), ("token", credential), ("enabled", "yes"));
        foreach (var action in new[] { "check", "save" })
        {
            var message = await store.UpdateAsync("Gmail", 0, form, action, default);
            Assert.Contains(prefix == "Bearer " ? "Remove the word Bearer" : "Tuesday key", message);
            Assert.DoesNotContain(credential, message);
        }
        Assert.Empty(db.IntegrationSettings);
        Assert.Empty(db.AuditEntries);
    }

    [Fact]
    public async Task AdminOnlyAndScopedToCurrentCompany()
    {
        var valid = Form(("account","123456"),("token",Key),("version","v25.0"),("enabled","yes"));
        foreach (var role in new[] {TenantRole.Guest, TenantRole.Viewer, TenantRole.Member})
        {
            tenant.Resolve(company, Guid.NewGuid(), role);
            Assert.NotNull(await store.UpdateAsync("WhatsApp", 0, valid, "save", default));
            Assert.NotNull(await store.UpdateAsync("Hermes", 0, Form(), "pause", default));
        }
        tenant.Resolve(company, admin, TenantRole.Admin);
        Assert.Null(await store.UpdateAsync("WhatsApp", 0, valid, "save", default));
        Assert.True(store.Read("WhatsApp").Enabled);
        tenant.Resolve(Guid.NewGuid(), admin, TenantRole.Admin);
        Assert.False(store.Read("WhatsApp").HasCredential);
        Assert.Empty(await db.IntegrationSettings.ToListAsync());
    }

    [Fact]
    public async Task LeadCaptureRequiresAnAdminAndHermesCanBePaused()
    {
        var lead = Form(("key",Key), ("owner",admin.ToString()),("enabled","yes"));
        Assert.NotNull(await store.UpdateAsync("Leads", 0, lead, "save", default));
        db.Memberships.Add(Membership.Create(company, admin, TenantRole.Admin));
        await db.SaveChangesAsync();
        Assert.Null(await store.UpdateAsync("Leads", 0, lead, "save", default));
        Assert.True(store.Read("Leads").Enabled);
        config[$"Hermes:Tenants:{company}:ApiKey"] = Key;
        config[$"Hermes:Tenants:{company}:Endpoint"] = "http://localhost:8642/v1/chat/completions";
        using var http = new HttpClient();
        var hermes = new HermesExperts(http, config, tenant, store);
        Assert.True(hermes.Ready);
        Assert.Null(await store.UpdateAsync("Hermes", 0, Form(), "save", default));
        Assert.False(hermes.Ready);
        Assert.Null(await store.UpdateAsync("Hermes", 1, Form(("enabled","yes")), "save", default));
        Assert.True(hermes.Ready);
    }

    [Fact]
    public async Task SignedSummaryUsesLocalRouteAndOnlyCounts()
    {
        Assert.NotNull(await store.UpdateAsync("Webhook", 0, Form(("account","../path"),("key", Key)), "save", default));
        Assert.Null(await store.UpdateAsync("Webhook", 0, Form(("account","test-queue"),("key",Key),("enabled","yes")), "save", default));
        db.Add(new Delivery { TenantId = company, Body = "confidential", State = DeliveryState.Review });
        await db.SaveChangesAsync();
        using var http = new HttpClient(new Route());
        var hook = new HermesWebhook(http, store, tenant, db);
        Assert.False(await hook.SendSummaryAsync(0, default));
        Assert.True(await hook.SendSummaryAsync(1, default));
        tenant.Resolve(company, Guid.NewGuid(), TenantRole.Member);
        Assert.False(await hook.SendSummaryAsync(1, default));
    }

    [Theory]
    [InlineData("Gmail", "sales@example.com", "accounts.google.com")]
    [InlineData("Outlook", "sales@example.com", "login.microsoftonline.com")]
    [InlineData("LinkedIn", "urn:li:person:xyz", "www.linkedin.com")]
    [InlineData("Instagram", "2021", "www.facebook.com")]
    [InlineData("Facebook", "1234", "www.facebook.com")]
    [InlineData("WhatsApp", "7777", "www.facebook.com")]
    public async Task BrowserGrantRequiresSameBrowserAndAdminThenReview(string provider, string account, string host)
    {
        using var sessions = new OAuthSessions();
        var options = new ConnectionValues
        {
            ClientId = "1234567", ClientSecret = Key, BusinessId = provider == "WhatsApp" ? "998877" : "",
            Version = provider == "LinkedIn" ? "202606" : ChannelOAuth.Meta(provider) ? "v25.0" : ""
        };
        Assert.Null(await store.RegisterAsync(provider, 0, options, default));
        Assert.NotNull(await store.RegisterAsync(provider, 0, options, default));
        var app = store.OAuthApp(provider);
        Assert.Equal(Key, app.ClientSecret);
        Assert.DoesNotContain(Key, db.IntegrationSettings.Single().ProtectedData);
        static DefaultHttpContext Request(string? cookie = null)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Scheme = "https";
            ctx.Request.Host = new HostString("portal.example");
            if (cookie != null) ctx.Request.Headers.Cookie = cookie;
            return ctx;
        }
        var start = Request();
        var location = new Uri(sessions.Begin(start, tenant, provider, app, 0));
        Assert.Equal(host, location.Host);
        Assert.DoesNotContain(Key, location.ToString());
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal($"https://portal.example/integrations/oauth/{provider}/callback", query["redirect_uri"]);
        if (provider is "Gmail" or "Outlook") Assert.Equal("S256", query["code_challenge_method"]);
        var cookie = start.Response.Headers.SetCookie.Single()!.Split(';')[0];
        var callback = Request(cookie);
        callback.Request.QueryString = new QueryString("?code=sample&state=" + query["state"]);
        var env = WebApplication.CreateBuilder().Environment;
        var handler = new SimulatedProvider(provider);
        using var client = new HttpClient(handler);
        var oauth = new ChannelOAuth(client);
        async Task Visit(DefaultHttpContext ctx) =>
            await OAuthSessions.CallbackAsync(provider, ctx, tenant, store, oauth, sessions, env);
        var other = Request();
        other.Request.QueryString = callback.Request.QueryString;
        await Visit(other);
        tenant.Resolve(company, Guid.NewGuid(), TenantRole.Admin);
        await Visit(callback);
        tenant.Resolve(Guid.NewGuid(), admin, TenantRole.Admin);
        await Visit(callback);
        tenant.Resolve(company, admin, TenantRole.Member);
        await Visit(callback);
        Assert.Throws<UnauthorizedAccessException>(() => store.OAuthApp(provider));
        tenant.Resolve(company, admin, TenantRole.Admin);
        var mismatch = Request(cookie);
        mismatch.Request.QueryString = new QueryString("?state=wrong&code=sample");
        await Visit(mismatch);
        Assert.Equal(0, handler.Calls);
        await Visit(callback);
        var calls = handler.Calls;
        Assert.Equal(ChannelOAuth.Meta(provider) ? 3 : 2, calls);
        await Visit(callback);
        Assert.Equal(calls, handler.Calls);
        Assert.False(store.Read(provider).HasCredential);
        var review = Request(callback.Response.Headers.SetCookie.Last()!.Split(';')[0]);
        var pending = sessions.Review(review, tenant, provider);
        Assert.NotNull(pending);
        Assert.Null(sessions.Review(review, tenant, provider, "wrong"));
        var approval = sessions.Review(review, tenant, provider, pending.State);
        Assert.Null(sessions.Review(review, tenant, provider, pending.State));
        var grant = Assert.Single(approval!.Choices!).Grant;
        Assert.Equal(account, grant.Account);
        Assert.Null(await store.LinkAsync(provider, approval.Revision, grant, default));
        var linked = store.Read(provider);
        Assert.True(linked.SignedIn);
        Assert.False(linked.Enabled);
        Assert.NotNull(await store.LinkAsync(provider, 0, grant, default));
        var form = Form(("account", account), ("version", linked.Version), ("clientId", linked.ClientId),
            ("mode", linked.ClientId.Length > 0 ? "oauth" : "token"), ("enabled", "yes"));
        Assert.Null(await store.UpdateAsync(provider, 1, form, "save", default));
        var enabled = store.Read(provider);
        Assert.True(enabled.SignedIn && enabled.Enabled);
        if (provider == "Facebook") Assert.Equal("page-token", enabled.Token);
        if (provider is "Gmail" or "Outlook") Assert.Equal("refresh-fixture", enabled.RefreshToken);
        if (ChannelOAuth.Meta(provider)) Assert.True(enabled.Expires > DateTimeOffset.UtcNow.AddDays(1));
        Assert.Null(await store.RemoveAppAsync(provider, 1, default));
        Assert.Empty(store.OAuthApp(provider).ClientSecret);
        Assert.True(store.Read(provider).HasCredential);
    }

    [Theory]
    [InlineData(Channel.Gmail)]
    [InlineData(Channel.Outlook)]
    public async Task SignedInMailboxRotatesGrantOnlyAfterApproval(Channel channel)
    {
        var provider = channel.ToString();
        var grant = new ConnectionValues { Account = "sales@example.com", ClientId = "demo-client",
            ClientSecret = Key, RefreshToken = "initial-refresh" };
        Assert.Null(await store.LinkAsync(provider, 0, grant, default));
        var handler = new MailProvider(channel);
        using var client = new HttpClient(handler);
        var desk = new IntegrationDesk(db, tenant, new ChannelGateway(client, config, tenant, store));
        Assert.Null(await desk.QueueAsync(channel, new DraftInput
            { Subject = "Test", Body = "Hello", Recipient = "demo@example.com" }, null, null));
        var job = await desk.Outbox.SingleAsync();
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", true));
        var values = Form(("mode", "oauth"), ("account", grant.Account), ("clientId", grant.ClientId), ("enabled", "yes"));
        Assert.Null(await store.UpdateAsync(provider, 1, values, "save", default));
        Assert.NotNull(await desk.DecideAsync(job.Id, "send", false));
        Assert.Equal(0, handler.Calls);
        Assert.Null(await desk.DecideAsync(job.Id, "send", true));
        Assert.Equal(2, handler.Calls);
        Assert.Equal(DeliveryState.Accepted, job.State);
        Assert.Equal("replacement-refresh", store.Read(provider).RefreshToken);
        Assert.DoesNotContain("replacement-refresh", db.IntegrationSettings.Single().ProtectedData);
    }

    private sealed class MailProvider(Channel channel) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (++Calls == 1)
            {
                var body = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal("initial-refresh", body["refresh_token"]);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = System.Net.Http.Json.JsonContent.Create(new
                        { access_token = "temporary-access", refresh_token = "replacement-refresh" })
                };
            }
            Assert.Equal("Bearer temporary-access", request.Headers.Authorization!.ToString());
            Assert.EndsWith(channel == Channel.Gmail ? "/messages/send" : "/me/sendMail", request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }

    [Fact]
    public async Task LinkedInVersionChangesPreserveTheOAuthGrantAndRejectUnreleasedMonths()
    {
        var values = new ConnectionValues { Account = "urn:li:person:123", Version = "202606", Token = Key,
            Expires = DateTimeOffset.UtcNow.AddDays(10) };
        Assert.Null(await store.LinkAsync("LinkedIn", 0, values, default));
        IFormCollection Fields(string month) => Form(("account", values.Account), ("version", month), ("enabled", "yes"));
        foreach (var month in new[] { "202612", "202511", "202613", "999912" })
        {
            Assert.Equal(LinkedInApi.Advice, await store.UpdateAsync("LinkedIn", 1, Fields(month), "save", default));
            var app = new ConnectionValues { ClientId = "example", ClientSecret = Key, Version = month };
            Assert.Equal(LinkedInApi.Advice, await store.RegisterAsync("LinkedIn", 0, app, default));
        }
        Assert.Null(await store.UpdateAsync("LinkedIn", 1, Fields("202611"), "save", default));
        var next = store.Read("LinkedIn");
        Assert.True(next.Enabled && next.SignedIn);
        Assert.Equal(Key, next.Token);
        Assert.Equal("202611", next.Version);
        Assert.Equal(values.Expires, next.Expires);
        Assert.Equal("202611", LinkedInApi.ReadSettings("OAuth.LinkedIn", new() { Version = "202612" }).Version);
        Assert.Equal("v25.0", LinkedInApi.ReadSettings("OAuth.Facebook", new() { Version = "v25.0" }).Version);
    }

    [Fact]
    public async Task LinkedInOrganisationUsesCompanyPermissionAndConfiguredPageOnly()
    {
        var app = new ConnectionValues { ClientId = "abc", ClientSecret = Key, Version = "202606", BusinessId = "998877" };
        var url = new Uri(ChannelOAuth.Authorize("LinkedIn", app, "https://example.com", "state", "code"));
        var scope = QueryHelpers.ParseQuery(url.Query)["scope"].ToString();
        Assert.Contains("w_organization_social", scope);
        Assert.DoesNotContain("w_member_social", scope);
        using var client = new HttpClient(new SimulatedProvider("LinkedIn", true));
        var choices = await new ChannelOAuth(client).ExchangeAsync("LinkedIn", app, "https://example.com", "code", "", default);
        Assert.Equal("urn:li:organization:998877", Assert.Single(choices).Grant.Account);
        app.BusinessId = "https://example.com";
        Assert.NotNull(ChannelOAuth.Validate("LinkedIn", app));
    }

    [Fact]
    public async Task AgentCanOnlyEnableAnExplicitlyDelegatedVerifiedPage()
    {
        using var handler = new PageCheck();
        using var client = new HttpClient(handler);
        var gateway = new ChannelGateway(client, config, tenant, store);
        Assert.Null(await store.RegisterAsync("Facebook", 0, new ConnectionValues
            { ClientId = "12345", ClientSecret = Key, Version = "v25.0" }, default));
        var status = JsonSerializer.Serialize(gateway.FacebookStatus());
        Assert.Contains("ChoosePage", status);
        Assert.DoesNotContain(Key, status);
        Assert.NotNull(await gateway.RepairFacebookAsync(0, default));
        var page = new ConnectionValues { Account = "1234", Token = Key, Version = "v25.0" };
        Assert.Null(await store.LinkAsync("Facebook", 0, page, default));
        Assert.NotNull(await gateway.RepairFacebookAsync(1, default));
        Assert.Null(await store.UpdateAsync("Facebook", 1,
            Form(("account","1234"), ("version","v25.0"), ("delegate","yes")), "save", default));
        Assert.NotNull(await gateway.RepairFacebookAsync(1, default));
        Assert.Equal(0, handler.Calls);
        Assert.NotNull(await gateway.RepairFacebookAsync(2, default));
        Assert.False(store.Read("Facebook").Enabled);
        handler.Id = "1234";
        Assert.Null(await gateway.RepairFacebookAsync(2, default));
        Assert.True(store.Read("Facebook").Enabled);
        Assert.DoesNotContain(Key, JsonSerializer.Serialize(gateway.FacebookStatus()));
        Assert.Null(await store.UpdateAsync("Facebook", 3, Form(), "pause", default));
        Assert.NotNull(await gateway.RepairFacebookAsync(4, default));
        Assert.Equal(2, handler.Calls);
    }

    private sealed class PageCheck : HttpMessageHandler
    {
        public int Calls;
        public string Id = "9999";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://graph.facebook.com/v25.0/me?fields=id,category", request.RequestUri!.ToString());
            Assert.Equal(Key, request.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content =
                System.Net.Http.Json.JsonContent.Create(new { id = Id, category = "Business" }) });
        }
    }

    private sealed class SimulatedProvider(string provider, bool organisation = false) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var url = request.RequestUri!;
            Assert.Equal("https", url.Scheme);
            if (ChannelOAuth.Meta(provider) && Calls <= 2)
            {
                Assert.Equal("/v25.0/oauth/access_token", url.AbsolutePath);
                var q = QueryHelpers.ParseQuery(url.Query);
                Assert.Equal(Key, q["client_secret"]);
                if (Calls == 2) Assert.Equal("fixture-token", q["fb_exchange_token"]);
                return Reply(new { access_token = "fixture-token", expires_in = Calls == 1 ? 3600 : 5000000 });
            }
            if (Calls == 1)
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.DoesNotContain(Key, url.ToString());
                var fields = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                if (provider != "LinkedIn") Assert.True(fields.ContainsKey("code_verifier"));
                return Reply(new { access_token = "fixture-token", refresh_token = "refresh-fixture",
                    scope = ChannelOAuth.Scopes(provider, organisation), expires_in = 3600 });
            }
            Assert.Equal("Bearer fixture-token", request.Headers.Authorization!.ToString());
            return provider switch
            {
                ChannelOAuth.Reports => Reply(new { email = "reports@example.com", sub = "person", email_verified = true }),
                "Gmail" => Reply(new { email = "sales@example.com", email_verified = true }),
                "Outlook" => Reply(new { mail = "sales@example.com" }),
                "LinkedIn" => Reply(new { name = "Example", sub = "xyz" }),
                "WhatsApp" => Reply(new { data = new[] { new { id = "7777", display_phone_number = "12345" } } }),
                _ => Reply(new { data = new[] { new { id = "1234", name = "Page", access_token = "page-token",
                    instagram_business_account = new { id = "2021", username = "demo" } } } })
            };
        }

        private static HttpResponseMessage Reply(object data) => new(HttpStatusCode.OK)
        {
            Content = System.Net.Http.Json.JsonContent.Create(data)
        };
    }

    [Fact]
    public async Task ReportsCallbackBindsAdminAndRefreshesOnlyForOriginalAccount()
    {
        const string p = ChannelOAuth.Reports;
        using var sessions = new OAuthSessions();
        Assert.Null(await store.RegisterAsync(p,0,new() { ClientId = "demo.apps.googleusercontent.com", ClientSecret = Key },default));
        var start = new DefaultHttpContext();
        start.Request.Scheme = "https";
        start.Request.Host = new HostString("portal.example");
        var url = sessions.Begin(start,tenant,p,store.OAuthApp(p),0);
        var q = QueryHelpers.ParseQuery(new Uri(url).Query);
        Assert.Equal("offline",q["access_type"]);
        Assert.Equal("S256",q["code_challenge_method"]);
        Assert.DoesNotContain("gmail",url);
        var callback = new DefaultHttpContext();
        callback.Request.Scheme = "https";
        callback.Request.Host = start.Request.Host;
        callback.Request.Headers.Cookie = start.Response.Headers.SetCookie.Single()!.Split(';')[0];
        callback.Request.QueryString = new QueryString("?state=" + q["state"] + "&code=demo");
        var handler = new SimulatedProvider(p);
        using var client = new HttpClient(handler);
        var env = WebApplication.CreateBuilder().Environment;
        for (var i = 0; i < 2; i++)
            await OAuthSessions.CallbackAsync(p,callback,tenant,store,new ChannelOAuth(client),sessions,env);
        Assert.Equal(2,handler.Calls);
        var grant = store.ReportsGrant();
        Assert.Equal("person",grant.Owner);
        Assert.All(db.IntegrationSettings,x => Assert.DoesNotContain("refresh-fixture",x.ProtectedData));
        using var api = new HttpClient(new ReportingApi());
        var reader = new AnalyticsReader(api);
        Assert.Equal("123",Assert.Single((await reader.Properties(store,"person","Website",default)).Properties).Id);
        Assert.Single((await reader.Properties(store,"person","Search",default)).Properties);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReportsToken(store,"different",default));
        var campaign = new Campaign { TenantId = company, Start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-20),
            End = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5) };
        db.Add(campaign);
        await db.SaveChangesAsync();
        var collector = new AnalyticsCollection(db,tenant,store,new EphemeralDataProtectionProvider(),reader);
        Assert.NotNull(await collector.Configure(campaign.Id,"Website",0,"999","launch","",false,false,grant.Revision));
        Assert.Null(await collector.Configure(campaign.Id,"Website",0,"123","launch","",false,false,grant.Revision));
        await collector.Collect(AnalyticsCollection.Key(campaign.Id,"Website"),1,default);
        Assert.Equal(14,await db.Set<CampaignDay>().CountAsync());
        tenant.Clear();
        tenant.Resolve(company,Guid.NewGuid(),TenantRole.Admin);
        Assert.False(store.ReportsGrant().SignedIn);
        tenant.Clear();
        tenant.Resolve(company,admin,TenantRole.Admin);
        Assert.Null(await store.DisconnectReports(grant.Revision,default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReportsToken(store,"person",default));
    }

    [Fact]
    public void SearchPropertyMustContainThePage()
    {
        Assert.True(AnalyticsCollection.MatchesSite("sc-domain:example.org","https://www.example.org/demo"));
        Assert.False(AnalyticsCollection.MatchesSite("sc-domain:example.org","https://badexample.org/demo"));
        Assert.False(AnalyticsCollection.MatchesSite("https://example.org/one/","https://example.org/two/"));
    }

    private sealed class ReportingApi : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            static HttpResponseMessage Reply(object value) => new() { Content = System.Net.Http.Json.JsonContent.Create(value) };
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                Assert.Contains("refresh_token=refresh-fixture",await request.Content!.ReadAsStringAsync(ct));
                return Reply(new { access_token = "fresh" });
            }
            Assert.Equal("Bearer fresh",request.Headers.Authorization!.ToString());
            if (request.RequestUri.Host == "analyticsadmin.googleapis.com")
                return Reply(new { accountSummaries = new[] { new { propertySummaries = new[] {
                    new { property = "properties/123", displayName = "Demo" } } } } });
            if (request.RequestUri.Host == "analyticsdata.googleapis.com")
                return Reply(new { rows = new[] { new { metricValues = new[] { new { value = "10" } } } } });
            return Reply(new { siteEntry = new[] { new { siteUrl = "sc-domain:example.org", permissionLevel = "siteOwner" },
                new { siteUrl = "sc-domain:other.org", permissionLevel = "siteUnverifiedUser" } } });
        }
    }

    private sealed class Route : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("http://127.0.0.1:8644/webhooks/test-queue", request.RequestUri!.AbsoluteUri);
            var text = await request.Content!.ReadAsStringAsync(ct);
            Assert.DoesNotContain("confidential", text);
            Assert.DoesNotContain(Key, text);
            using var doc = JsonDocument.Parse(text);
            Assert.Equal(4, doc.RootElement.EnumerateObject().Count());
            Assert.Equal(1, doc.RootElement.GetProperty("awaitingApproval").GetInt32());
            var timestamp = request.Headers.GetValues("X-Webhook-Timestamp").Single();
            var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Key), Encoding.UTF8.GetBytes(timestamp + "." + text));
            Assert.Equal(Convert.ToHexStringLower(mac), request.Headers.GetValues("X-Webhook-Signature-V2").Single());
            return new(HttpStatusCode.Accepted);
        }
    }
    public void Dispose() => db.Dispose();
}
