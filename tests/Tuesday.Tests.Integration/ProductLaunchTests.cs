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

public sealed class ProductLaunchTests
{
    private sealed class Model : HttpMessageHandler
    {
        public int Calls;
        public string Last = "";
        public bool Broken;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/v1/toolsets")
                return new() { Content = JsonContent.Create(new { data = Array.Empty<object>() }) };
            Assert.Equal("/v1/chat/completions",request.RequestUri!.AbsolutePath);
            Calls++;
            Last = await request.Content!.ReadAsStringAsync(ct);
            var content = Broken ? "{}" : JsonSerializer.Serialize(new LaunchCopy("Owners","Measure enquiries","LinkedIn copy",
                "Facebook copy","Demo","Email copy","Payroll desk"));
            return new() { Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } }) };
        }
    }

    private readonly TenantContext tenant = new();
    private readonly Guid company = Guid.NewGuid(), user = Guid.NewGuid();
    private readonly Model model = new();
    private readonly TuesdayDbContext db;
    private readonly ProductLaunches desk;
    private readonly MarketingDesk marketing;
    private readonly IntegrationDesk deliveries;
    private readonly KnowledgeEntry feature;
    public ProductLaunchTests()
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
        deliveries = new IntegrationDesk(db,tenant,new ChannelGateway(client,cfg,tenant));
        desk = new ProductLaunches(db,tenant,new HermesExperts(client,cfg,tenant),marketing);
        feature = new KnowledgeEntry { TenantId = company, AuthorId = user, Kind = "Feature", Title = "Payroll",
            Body = "Review weekly hours.", Product = KnowledgeImports.Product, State = KnowledgeState.Approved,
            AgentUse = true, Revision = 1 };
        db.Add(Membership.Create(company,user,TenantRole.Admin));
        db.Add(feature);
    }

    private async Task Launch(bool image = false)
    {
        await db.SaveChangesAsync();
        Assert.Null(await desk.Queue(feature.Id,feature.Revision,image,false,default));
        await desk.Run(ProductLaunches.Key(feature.Id,feature.Revision),default);
    }

    [Fact]
    public async Task ApprovedVersionProducesOneCampaignThreeDraftsAndOptionalPrivateVisual()
    {
        await Launch(true);
        await desk.Run(ProductLaunches.Key(feature.Id,1),default);
        Assert.NotNull(await desk.Queue(feature.Id,1,true,false,default));
        Assert.Equal(1,model.Calls);
        var job = Assert.Single(await desk.List(default));
        Assert.Equal("Ready",job.State);
        Assert.Equal(job.Campaign,Assert.Single(db.Set<Campaign>()).Id);
        Assert.Equal(job.Visual,Assert.Single(db.Set<MarketingVisual>()).Id);
        var posts = await db.Set<Creative>().ToListAsync();
        Assert.Equal(3,posts.Count);
        Assert.Equal(3,db.Set<CreativeReview>().Count());
        Assert.All(posts,x => {
            Assert.Equal(CreativeState.Draft,x.State);
            Assert.Contains($"utm_campaign=launch_{job.Campaign:N}",x.Copy);
            Assert.Equal(SalesDirector.BusinessDate(x.Day,0),x.Day);
        });
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task ScheduledPostPausesOnFeatureWithdrawal()
    {
        await Launch();
        var post = await db.Set<Creative>().SingleAsync(x => x.Channel == "Facebook");
        Assert.NotNull(await desk.Schedule(deliveries,post.Id,1,"12345",true,default));
        Assert.Null(await marketing.ActAsync(post.Id,1,"submit",null,null));
        Assert.Null(await marketing.ActAsync(post.Id,2,"approve",null,null));
        Assert.NotNull(await desk.Schedule(deliveries,post.Id,3,"12345",false,default));
        Assert.NotNull(await desk.Schedule(deliveries,post.Id,2,"12345",true,default));
        Assert.Empty(db.Set<Delivery>());
        Assert.Null(await desk.Schedule(deliveries,post.Id,3,"12345",true,default));
        var delivery = Assert.Single(db.Set<Delivery>());
        Assert.Equal(DeliveryState.Scheduled,delivery.State);
        feature.AgentUse = false;
        delivery.ScheduledAt = DateTimeOffset.UtcNow.AddSeconds(-2);
        await db.SaveChangesAsync();
        await deliveries.RunScheduledAsync(delivery.Id);
        Assert.Equal(DeliveryState.Paused,delivery.State);
        Assert.Contains("feature",delivery.Result);
    }

    [Fact]
    public async Task FailureRequiresExplicitRetryAndCurrentApproval()
    {
        model.Broken = true;
        await Launch();
        Assert.Equal("Failed",Assert.Single(await desk.List(default)).State);
        Assert.Empty(db.Set<Campaign>());
        Assert.Null(await desk.Queue(feature.Id,1,false,true,default));
        feature.State = KnowledgeState.Archived;
        await db.SaveChangesAsync();
        await desk.Run(ProductLaunches.Key(feature.Id,1),default);
        Assert.Equal(1,model.Calls);
        Assert.Empty(db.Set<Creative>());
    }

    [Fact]
    public async Task MeasuredProductHistoryInformsNextBriefWithoutSharingOtherProducts()
    {
        await Launch();
        var previous = Assert.Single(db.Set<Campaign>());
        db.Add(new CampaignDay { TenantId = company,CampaignId = previous.Id,Day = SalesBook.Today.AddDays(-1),
            Stream = "Website",Volume = 500,Responses = 5,Source = "Test" });
        db.Add(new KnowledgeEntry { TenantId = company, AuthorId = user, Kind = "Brand", Title = "Other",
            Body = "Unrelated guideline", Product = "Other", AgentUse = true,State = KnowledgeState.Approved });
        feature.Revision++;
        await Launch();
        Assert.Equal(previous.Id,(await desk.List(default)).Single(x => x.Revision == 2).Baseline);
        Assert.Contains("Website",model.Last);
        Assert.DoesNotContain("Unrelated guideline",model.Last);
    }

    [Fact]
    public async Task NoAgentAccessOrNonAdminCannotQueue()
    {
        feature.AgentUse = false;
        await db.SaveChangesAsync();
        Assert.NotNull(await desk.Queue(feature.Id,1,false,false,default));
        feature.AgentUse = true;
        await db.SaveChangesAsync();
        tenant.Clear();
        tenant.Resolve(company,user,TenantRole.Member);
        Assert.NotNull(await desk.Queue(feature.Id,1,false,false,default));
        Assert.Empty(db.IntegrationSettings);
    }
}
