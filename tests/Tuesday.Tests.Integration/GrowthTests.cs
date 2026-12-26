using System.Net.Http.Json;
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

public sealed class GrowthTests
{
    private sealed class Model : HttpMessageHandler
    {
        public int Calls;
        public string Last = "";
        public bool Broken = false;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/v1/toolsets")
                return new() { Content = JsonContent.Create(new { data = Array.Empty<object>() }) };
            Assert.Equal("/v1/chat/completions",request.RequestUri!.AbsolutePath);
            Calls++;
            Last = await request.Content!.ReadAsStringAsync(ct);
            var content = Broken ? "" : "An alternative caption.";
            return new() { Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } }) };
        }
    }

    private readonly TenantContext tenant = new();
    private readonly Guid company = Guid.NewGuid(), user = Guid.NewGuid();
    private readonly Model model = new();
    private readonly TuesdayDbContext db;
    private readonly GrowthDesk desk;
    private readonly MarketingDesk marketing;
    private readonly ExecutiveDesk exec;

    public GrowthTests()
    {
        tenant.Resolve(company,user,TenantRole.Admin);
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,tenant);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            [$"Hermes:Tenants:{company}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{company}:ApiKey"] = "test",
            [$"Integrations:Tenants:{company}:Facebook:Account"] = "12345",
            [$"Integrations:Tenants:{company}:Facebook:Token"] = "test",
            [$"Integrations:Tenants:{company}:Facebook:Version"] = "v23.0",
            [$"Integrations:Tenants:{company}:Facebook:Enabled"] = "true"
        }).Build();
        var client = new HttpClient(model);
        marketing = new MarketingDesk(db,tenant);
        var hermes = new HermesExperts(client,cfg,tenant);
        exec = new ExecutiveDesk(db,tenant,hermes);
        desk = new GrowthDesk(db,tenant,exec,marketing,hermes,new VisualDesk(db,tenant,hermes,null!));
        db.Add(Membership.Create(company,user,TenantRole.Admin));
    }

    private sealed class SearchApi : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
                return new() { Content = JsonContent.Create(new { access_token = "fixture" }) };
            var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            if (!payload.TryGetProperty("dimensions",out var dimensions))
                return new() { Content = JsonContent.Create(new { rows = new[] { new { impressions = 200, clicks = 6 } } }) };
            Assert.Equal("query",dimensions[0].GetString());
            Assert.Contains("https://example.org/demo",payload.ToString());
            return new() { Content = JsonContent.Create(new { rows = new[] {
                new { keys = new[] { "rival pricing" }, impressions = 300, clicks = 6, position = 7.1m },
                new { keys = new[] { "irrelevant" }, impressions = 0, clicks = 0, position = 0m } } }) };
        }
    }

    [Fact]
    public async Task ProtectedQueriesDriveDecisionsWithoutSharingRawText()
    {
        var campaign = new Campaign { TenantId = company, Name = "Demo", Start = SalesBook.Today.AddDays(-30), End = SalesBook.Today };
        db.Add(campaign);
        db.Add(new KnowledgeEntry { TenantId = company, Title = "Rival", Kind = "Competitor", AgentUse = true, State = KnowledgeState.Approved });
        await db.SaveChangesAsync();
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var key = JsonSerializer.Serialize(new { type = "service_account", client_email = "report@example.org", private_key = rsa.ExportPkcs8PrivateKeyPem() });
        using var client = new HttpClient(new SearchApi());
        var collector = new AnalyticsCollection(db,tenant,null!,new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),new AnalyticsReader(client));
        Assert.NotNull(await collector.Configure(campaign.Id,"Search",0,"sc-domain:example.org","https://elsewhere.org/demo",key,false,false));
        Assert.Null(await collector.Configure(campaign.Id,"Search",0,"sc-domain:example.org","https://example.org/demo",key,false,false));
        await collector.Collect(AnalyticsCollection.Key(campaign.Id,"Search"),1,default);
        var director = new SeoDirector(db,tenant,collector,new KnowledgeImports(db,tenant));
        var result = Assert.Single((await director.Inspect(default)).Campaigns);
        Assert.Equal("rival pricing",Assert.Single(result.Rivals));
        Assert.Equal(1,result.Decision.Opportunities);
        Assert.Equal(1,await director.Record(default));
        await db.SaveChangesAsync();
        Assert.Contains((await desk.Report(default)).Items,x => x.Title.Contains("Improve rankings"));
        Assert.All(db.IntegrationSettings,x => Assert.DoesNotContain("rival pricing",x.ProtectedData));
        tenant.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => director.Inspect(default));
    }

    [Fact]
    public void StrategyPrioritizesComparableConversionLossAndIgnoresStaleKeywords()
    {
        var today = SalesBook.Today;
        var days = Enumerable.Range(0,14).Select(i => new CampaignDay { Stream = "Website", Day = today.AddDays(-i),
            Volume = 100, Responses = i < 7 ? 4 : 10, Source = "GA4" }).ToList();
        var snap = new SearchSnapshot(today.AddDays(-13),today,[new("payroll",120,3,5)]);
        SeoDecision Decide(SearchSnapshot s) => SeoDirector.Decide(today,company,days,today,s,0);
        Assert.Equal("Recover conversion",Decide(snap).Priority);
        days[0].Source = "Other";
        Assert.Equal("Improve rankings",Decide(snap).Priority);
        Assert.Equal("Monitor",Decide(snap with { End = today.AddDays(-1) }).Priority);
    }

    private static DateTimeOffset Morning => new(SalesBook.Today.ToDateTime(new TimeOnly(7,1)),TimeSpan.FromHours(2));

    private async Task Seed()
    {
        var campaign = new Campaign { TenantId = company, Name = "Demo", Brief = "Track time",
            Start = SalesBook.Today.AddDays(-30), End = SalesBook.Today.AddDays(20), Revision = 1 };
        db.Add(campaign);
        foreach (var stream in CampaignIntelligence.Streams)
            for (var day = 1; day <= 14; day++)
                db.Add(new CampaignDay { TenantId = company, CampaignId = campaign.Id, Day = SalesBook.Today.AddDays(-day),
                    Stream = stream, Volume = 100, Responses = day <= 7 ? 4 : 10, Source = "Test" });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task DeclinesProduceOneDraftWithinDailyCapAndNoDelivery()
    {
        await Seed();
        var report = await desk.Report(default);
        Assert.Contains(report.Items,x => x.Area == "Website");
        Assert.Contains(report.Items,x => x.Area == "SEO");
        Assert.Null(await desk.Configure("Draft",1,0,default));
        await desk.Run(Morning.AddMinutes(-5),default);
        Assert.Equal(0,model.Calls);
        await desk.Run(Morning,default);
        await desk.Run(Morning,default);
        Assert.Equal(1,model.Calls);
        Assert.Equal(1,(await desk.Settings(default)).Used);
        Assert.Equal(CreativeState.Draft,Assert.Single(db.Set<Creative>()).State);
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task BriefModeUsesNoModelsAndGuardsSettings()
    {
        await Seed();
        Assert.NotNull(await desk.Configure("Draft",6,0,default));
        Assert.Null(await desk.Configure("Brief",0,0,default));
        Assert.NotNull(await desk.Configure("Off",0,0,default));
        await desk.Run(Morning,default);
        Assert.Equal(0,model.Calls);
        Assert.Equal(SalesBook.Today,(await desk.Settings(default)).LastRun);
        tenant.Clear();
        tenant.Resolve(company,user,TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => desk.Settings(default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompanyControlsStopAutomaticWork(bool paused)
    {
        await Seed();
        Assert.True(await exec.SetControlsAsync(new CompanyControls(TextRate:2,Budget:paused ? 100 : 1,HoldPlans:paused)));
        Assert.Null(await desk.Configure("Draft",2,0,default));
        await desk.Run(Morning,default);
        Assert.Equal(0,model.Calls);
        Assert.Empty(db.Set<Creative>());
    }

    [Fact]
    public async Task FailedRequestStillReservesBudget()
    {
        await Seed();
        model.Broken = true;
        Assert.True(await exec.SetControlsAsync(new CompanyControls(TextRate:2,Budget:2)));
        Assert.Null(await desk.Configure("Draft",3,0,default));
        await desk.Run(Morning,default);
        Assert.Equal(1,model.Calls);
        Assert.Equal(2m,(await exec.CeoAsync(await exec.ReportAsync(30))).EstimatedCost);
        Assert.Empty(db.Set<Creative>());
    }
}
