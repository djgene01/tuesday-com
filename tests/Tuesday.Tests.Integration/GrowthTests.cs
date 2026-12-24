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
