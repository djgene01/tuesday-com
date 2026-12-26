using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Automations;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web.Mcp;
using Tuesday.Web;
using Microsoft.Extensions.Configuration;

namespace Tuesday.Tests.Integration;

public sealed class MainAgentTests : IDbContextFactory<TuesdayDbContext>
{
    private readonly Guid company = Guid.NewGuid(), owner = Guid.NewGuid();
    private readonly TenantContext tenant = new();
    private readonly DbContextOptions<TuesdayDbContext> options = new DbContextOptionsBuilder<TuesdayDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private ApiTokenService Tokens => new(this);
    public TuesdayDbContext CreateDbContext() => new(options, tenant);

    private async Task<string> Issue(bool manage)
    {
        tenant.Resolve(company, owner, TenantRole.Admin);
        await using var db = CreateDbContext();
        db.Add(Membership.Create(company, owner, TenantRole.Admin));
        await db.SaveChangesAsync();
        return await Tokens.IssueMcpAsync(company, owner, "Test", manage);
    }

    private async Task<JsonElement> Rpc(string token, string method, object args, int expected = 200, string? origin = null)
    {
        tenant.Clear();
        await using var provider = new ServiceCollection().AddLogging().AddScoped(_ => CreateDbContext())
            .AddSingleton<ITenantContext>(tenant)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Integrations:Tenants:{company}:LinkedIn:Account"] = "urn:li:person:test",
                [$"Integrations:Tenants:{company}:LinkedIn:Version"] = "202606",
                [$"Integrations:Tenants:{company}:LinkedIn:Token"] = "fixture",
                [$"Integrations:Tenants:{company}:LinkedIn:Enabled"] = "true"
            }).Build())
            .AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider())
            .AddScoped<OperationsMonitor>().AddScoped<OperationsProbes>().AddScoped<OperationsChecks>().AddScoped<AnalyticsReader>()
            .AddScoped<ConnectionStore>().AddSingleton<WorkerPulses>().AddScoped<OperationsDesk>()
            .AddScoped<BusinessOrchestrator>().AddScoped<FinancialDirector>().AddScoped<FreedomDesk>()
            .AddScoped<DepartmentManagers>().AddScoped<ExecutionActions>().AddScoped<SalesBook>()
            .AddScoped<ExecutionDesk>().AddScoped<KnowledgeDesk>().AddScoped<KnowledgeImports>().AddScoped<ProductLaunches>().AddScoped<GrowthDesk>().AddScoped<CustomerDesk>().AddScoped<ExecutiveDesk>().AddScoped<MarketingDesk>().AddScoped<IntegrationDesk>().AddScoped<ChannelGateway>()
            .AddHttpClient().AddScoped(_ => new HttpClient(new MockPublisher(this))).AddScoped<HermesExperts>().AddScoped<VisualDesk>().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Authorization = "Bearer " + token;
        if (origin != null) http.Request.Headers.Origin = origin;
        http.Request.ContentType = "application/json";
        http.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id = 9, method, @params = args }));
        http.Response.Body = new MemoryStream();
        var result = await MainAgent.HandleAsync(http, Tokens, tenant);
        await result.ExecuteAsync(http);
        Assert.Equal(expected, http.Response.StatusCode);
        if (expected != 200) return default;
        http.Response.Body.Position = 0;
        return await JsonSerializer.DeserializeAsync<JsonElement>(http.Response.Body);
    }

    [Fact]
    public async Task ExecutionToolsProtectHandoffsAndRejectStaleUpdates()
    {
        var token = await Issue(true);
        await using var db = CreateDbContext();
        var desk = new ExecutionDesk(db,tenant);
        Assert.Null(await desk.Import(new(SalesBook.Today,"Ready",1,[new("Sales Director","Private question")]),default));
        var item = Assert.Single((await desk.Read(default)).Items);
        var list = await Rpc(token,"tools/call",new { name = "tuesday_list_execution", arguments = new {} });
        Assert.Contains(item.Id.ToString(),list.ToString());
        Assert.DoesNotContain("Private question",list.ToString());
        var call = new { name = "tuesday_update_execution", arguments = new { id = item.Id, revision = item.Revision, action = "start" } };
        await Rpc(token,"tools/call",call);
        Assert.Equal("Doing",Assert.Single((await desk.Read(default)).Items).State);
        Assert.True((await Rpc(token,"tools/call",call)).GetProperty("result").GetProperty("isError").GetBoolean());
    }

    [Fact]
    public async Task CatalogueTracksVersionAndTokenScope()
    {
        var read = await Issue(false);
        var init = (await Rpc(read,"initialize",new {})).GetProperty("result");
        Assert.True(init.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
        var first = (await Rpc(read,"tools/list",new {})).GetProperty("result");
        Assert.Equal(init.GetProperty("serverInfo").GetProperty("version").GetString(),
            first.GetProperty("_meta").GetProperty("version").GetString());
        Assert.DoesNotContain("tuesday_check_integration",first.ToString());
        Assert.DoesNotContain("tuesday_update_execution",first.ToString());
        Assert.Equal(32,first.GetProperty("tools").GetArrayLength());
        Assert.Contains("tuesday_knowledge_files",first.ToString());
        Assert.DoesNotContain("tuesday_approve_knowledge",first.ToString());
        var manage = (await Rpc(await Tokens.IssueMcpAsync(company,owner,"Manage",true),"tools/list",new {})).GetProperty("result");
        Assert.Contains("tuesday_approve_knowledge",manage.ToString());
        Assert.Equal(66,manage.GetProperty("tools").GetArrayLength());
        Assert.Contains("tuesday_check_integration",manage.ToString());
        Assert.Contains("tuesday_save_subscription",manage.ToString());
        Assert.NotEqual(first.GetProperty("_meta").GetProperty("catalog").GetString(),
            manage.GetProperty("_meta").GetProperty("catalog").GetString());
    }

    [Fact]
    public async Task CatalogueStreamInvalidatesOnlyChangedVersions()
    {
        var token = await Issue(false);
        using var host = new Microsoft.Extensions.Hosting.HostBuilder().Build();
        await using var provider = new ServiceCollection().AddLogging().AddScoped(_ => CreateDbContext())
            .AddSingleton(host.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>())
            .BuildServiceProvider();
        async Task<(string,string)> Stream(string last)
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            http.Request.Method = "GET";
            http.Request.Headers.Authorization = "Bearer " + token;
            http.Request.Headers.Accept = "text/event-stream";
            http.Request.Headers["Last-Event-ID"] = last;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            http.RequestAborted = stop.Token;
            using var body = new MemoryStream();
            http.Response.Body = body;
            var running = MainAgent.HandleAsync(http,Tokens,tenant);
            for (int n=0; n<150 && body.Length==0 && !running.IsCompleted; n++) await Task.Delay(20);
            await stop.CancelAsync();
            await running;
            return (http.Response.Headers["X-Tuesday-Catalog"].ToString(),System.Text.Encoding.UTF8.GetString(body.ToArray()));
        }
        var (catalog,initial) = await Stream("old");
        Assert.Contains("notifications/tools/list_changed",initial);
        Assert.DoesNotContain("notifications/tools/list_changed",(await Stream(catalog)).Item2);
    }

    [Fact]
    public async Task ReadOnlyGrowthReportDoesNotEnableAutomation()
    {
        var token = await Issue(false);
        var report = await Rpc(token,"tools/call",new { name = "tuesday_growth_report", arguments = new {} });
        Assert.Contains("No active campaign",report.ToString());
        await using var db = CreateDbContext();
        Assert.Empty(db.IntegrationSettings);
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task LaunchToolsRequireApprovedRevisionAndRejectDuplicates()
    {
        var token = await Issue(true);
        async Task<JsonElement> Call(string name, object args) => (await Rpc(token,"tools/call",
            new { name = "tuesday_" + name, arguments = args })).GetProperty("result");
        await using var db = CreateDbContext();
        var source = new KnowledgeEntry { TenantId = company, AuthorId = owner, Product = "Demo",
            Title = "Timekeeping", Kind = "Feature", Body = "Check hours.", AgentUse = true, Revision = 1 };
        db.Add(source);
        await db.SaveChangesAsync();
        var args = new { id = source.Id, revision = 1 };
        Assert.True((await Call("prepare_launch",args)).GetProperty("isError").GetBoolean());
        source.State = KnowledgeState.Approved;
        await db.SaveChangesAsync();
        Assert.Contains("Queued",(await Call("prepare_launch",args)).ToString());
        Assert.Contains("Timekeeping",(await Call("list_launches",new {})).ToString());
        Assert.True((await Call("prepare_launch",args)).GetProperty("isError").GetBoolean());
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task ImportToolIsIdempotentAndListsSources()
    {
        var token = await Issue(true);
        async Task<JsonElement> Call(string name, object args) => (await Rpc(token,"tools/call",
            new { name = "tuesday_" + name, arguments = args })).GetProperty("result");
        var input = new { product = "Sample", source = "Guide", document = "## Payroll\nCalculate payroll weekly." };
        Assert.Contains("1 new drafts",(await Call("import_knowledge",input)).ToString());
        Assert.Contains("0 new drafts",(await Call("import_knowledge",input)).ToString());
        Assert.Contains("Guide",(await Call("list_knowledge_sources",new {})).ToString());
        await using var db = CreateDbContext();
        var drafts = await db.Set<KnowledgeEntry>().ToListAsync();
        Assert.Equal(2,drafts.Count);
        Assert.Contains(drafts,x => x.Kind == "Campaign idea");
        Assert.All(drafts,x => Assert.True(x.State == KnowledgeState.Draft && !x.AgentUse && x.PartnerId == null));
    }

    [Fact]
    public async Task RecheckRetainsApprovedFactsButWithholdsOutdatedReferences()
    {
        tenant.Resolve(company,owner,TenantRole.Admin);
        await using var db = CreateDbContext();
        var imports = new KnowledgeImports(db,tenant);
        var library = new KnowledgeDesk(db,tenant);
        await imports.Scan("Studio","Sheet","Core | R175 | per month\n- **Useful** Check payroll quickly.");
        var entry = await db.Set<KnowledgeEntry>().SingleAsync(x => x.Kind == "Pricing");
        entry.AgentUse = true;
        entry.State = KnowledgeState.Approved;
        await db.SaveChangesAsync();
        Assert.Single(await library.ContextAsync("Studio",default));
        await Assert.ThrowsAsync<InvalidDataException>(() => imports.Scan("Studio","Sheet","empty"));
        var scan = await imports.Scan("Studio","Sheet","Core | R180 | per month");
        Assert.Equal(2,scan.Outdated.Length);
        Assert.Single(scan.Facts);
        Assert.Empty(await library.ContextAsync("Studio",default));
        Assert.Equal(KnowledgeState.Approved,entry.State);
        Assert.Equal(175m,entry.Price);
        tenant.Clear();
        tenant.Resolve(Guid.NewGuid(),owner,TenantRole.Admin);
        Assert.Empty(await imports.List());
        tenant.Clear();
        tenant.Resolve(company,owner,TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => imports.Scan("Studio","Sheet","Core | R1 | monthly"));
    }

    [Fact]
    public void WebsiteUsesUnitRatesAndIgnoresExecutableOrTemplatedContent()
    {
        var html = """
            <script><h3>Ignore</h3><p>Hidden feature.</p></script>
            <h3>Core</h3><div class="pcmp-price"><strong>R175</strong><span>per user per month</span></div>
            <p>R6,125 for 35 users</p> All prices exclude VAT.
            <h3>Time &amp; attendance</h3><p>See all hours worked.</p>
            <h3>Templates</h3><p>{{price:Complete}}</p>
            """;
        var price = Assert.Single(KnowledgeExtractor.Parse(html,true));
        Assert.Equal(175m,price.Price);
        Assert.Equal("per user per month",price.Unit);
        Assert.Contains("Excludes VAT",price.Body);
        var facts = KnowledgeExtractor.Parse(html);
        Assert.Equal(2,facts.Length);
        Assert.Contains(facts,x => x.Title == "Time & attendance");
    }

    [Fact]
    public async Task KnowledgeMcpProposalsStayInternalUntilReviewed()
    {
        var token = await Issue(true);
        async Task<JsonElement> Call(string name, object args) => (await Rpc(token,"tools/call",
            new { name = "tuesday_" + name, arguments = args })).GetProperty("result");
        var result = await Call("propose_knowledge",new { kind = "Feature", title = "Studio", body = "Example" });
        var id = result.GetProperty("structuredContent").GetProperty("id").GetGuid();
        Assert.DoesNotContain("Studio",(await Call("list_knowledge",new {})).ToString());
        Assert.Contains("Example",(await Call("list_knowledge",new { id, state = "Draft" })).ToString());
        Assert.True((await Call("get_knowledge_asset",new { id })).GetProperty("isError").GetBoolean());
        await using var db = CreateDbContext();
        var entry = await db.Set<KnowledgeEntry>().SingleAsync();
        Assert.Null(entry.PartnerId);
        Assert.False(entry.AgentUse);
    }

    [Fact]
    public async Task OperationsReportProtectsPrivateDataAndRecoveryRequiresManagement()
    {
        var read = await Issue(false);
        await using var db = CreateDbContext();
        var job = new ExpertTurn { TenantId = company, OwnerId = owner, Expert = "Sales Director",
            Brief = "Private draft", State = DraftState.Failed, Started = DateTimeOffset.UtcNow };
        db.Add(new ExpertTurn { TenantId = company, OwnerId = Guid.NewGuid(), Expert = "Private name",
            Brief = "Private brief", State = DraftState.Running, Started = DateTimeOffset.UtcNow.AddMinutes(-12) });
        db.AddRange(job, new ExpertTurn { TenantId = company, OwnerId = Guid.NewGuid(), Expert = "Private custom name",
            Brief = "Other draft", State = DraftState.Failed, Started = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var report = (await Rpc(read,"tools/call",new { name = "tuesday_operations", arguments = new {} })).GetProperty("result");
        Assert.False(report.GetProperty("isError").GetBoolean(), report.ToString());
        Assert.DoesNotContain("Private", report.ToString());
        Assert.DoesNotContain("fixture", report.ToString());
        Assert.Equal(1, report.GetProperty("structuredContent").GetProperty("failedDrafts").GetInt32());
        Assert.Equal(1, report.GetProperty("structuredContent").GetProperty("late").GetInt32());
        Assert.Contains("Custom experts",report.ToString());
        Assert.Equal(0, report.GetProperty("structuredContent").GetProperty("monitor").GetProperty("used").GetInt32());
        Assert.False(await db.IntegrationSettings.AnyAsync());
        var check = new { name = "tuesday_check_integration", arguments = new { provider = "Facebook" } };
        Assert.True((await Rpc(read,"tools/call",check)).TryGetProperty("error", out _));
        var manage = await Tokens.IssueMcpAsync(company, owner, "Manage", true);
        var response = (await Rpc(manage,"tools/call",check)).GetProperty("result");
        Assert.Contains("Skipped",response.ToString());
        Assert.True((await Rpc(manage,"tools/call",check)).GetProperty("result").GetProperty("isError").GetBoolean());
        var command = new { name = "tuesday_retry_draft", arguments = new { id = job.Id, confirm = true } };
        Assert.True((await Rpc(read,"tools/call",command)).TryGetProperty("error",out _));
    }

    [Fact]
    public async Task ReadOnlyAgentCanReviewCeoOverview()
    {
        var read = await Issue(false);
        var result = await Rpc(read,"tools/call",new { name = "tuesday_ceo_overview", arguments = new {} });
        var content = result.GetProperty("result").GetProperty("structuredContent");
        Assert.Equal("/executive/ceo",content.GetProperty("link").GetString());
        Assert.Equal(0,content.GetProperty("pending").GetInt32());
    }

    [Fact]
    public async Task SalesDirectorMcpReportsButCannotDraftForClosedDeals()
    {
        var token = await Issue(true);
        await using var db = CreateDbContext();
        var closed = new Deal { TenantId = company, Name = "Closed" };
        closed.SaveStage(SalesStage.Won,SalesBook.Today);
        db.AddRange(closed,new Deal { TenantId = company, Name = "Open", CloseDate = SalesBook.Today });
        await db.SaveChangesAsync();
        async Task<JsonElement> Call(string name, object args) => (await Rpc(token, "tools/call",
            new { name = "tuesday_" + name, arguments = args })).GetProperty("result");
        var report = await Call("sales_director",new {});
        Assert.Equal(1,report.GetProperty("structuredContent").GetProperty("open").GetInt32());
        var blocked = await Call("draft_sales_email",new { id = closed.Id, revision = 1, channel = "Gmail" });
        Assert.True(blocked.GetProperty("isError").GetBoolean());
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task DirectorMcpRejectsStaleFollowUpBeforeCallingHermes()
    {
        var token = await Issue(true);
        await using var db = CreateDbContext();
        var campaign = new Campaign { TenantId = company, Name = "Launch", Start = SalesBook.Today, End = SalesBook.Today.AddDays(7) };
        db.Add(campaign);
        await db.SaveChangesAsync();
        async Task<JsonElement> Call(string name, object args) => (await Rpc(token, "tools/call",
            new { name = "tuesday_" + name, arguments = args })).GetProperty("result");
        var report = await Call("director_plan",new { campaign_id = campaign.Id });
        Assert.Equal(3,report.GetProperty("structuredContent").GetProperty("ideas").GetArrayLength());
        var result = await Call("prepare_followup",new { campaign_id = campaign.Id, revision = 1,
            channel = "Facebook", proposed = "2020-01-01T09:00" });
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Empty(db.Set<Creative>());
        Assert.Equal(0,sends);
    }

    [Fact]
    public async Task CampaignPerformanceRequiresRealCampaignAndVersionedCompletedDays()
    {
        var token = await Issue(true);
        await using var db = CreateDbContext();
        var campaign = new Campaign { TenantId = company, Name = "Launch" };
        db.Add(campaign);
        await db.SaveChangesAsync();
        async Task<JsonElement> Call(string name, object args) => (await Rpc(token, "tools/call",
            new { name = "tuesday_" + name, arguments = args })).GetProperty("result");
        var day = SalesBook.Today.AddDays(-1);
        var args = new { campaign_id = campaign.Id, day, stream = "Search", source = "Search Console",
            volume = 100, responses = 4, revision = 0 };
        async Task<bool> Failed(object input) => (await Call("record_performance", input)).GetProperty("isError").GetBoolean();
        Assert.True(await Failed(args with { campaign_id = Guid.NewGuid() }));
        Assert.True(await Failed(args with { responses = 101 }));
        Assert.True(await Failed(args with { day = SalesBook.Today }));
        Assert.False(await Failed(args));
        Assert.False(await Failed(args));
        Assert.True(await Failed(args with { responses = 5 }));
        Assert.False(await Failed(args with { responses = 5, revision = 1 }));
        var report = (await Call("campaign_performance", new { campaign_id = campaign.Id })).GetProperty("structuredContent");
        Assert.Equal(2, Assert.Single(report.GetProperty("days").EnumerateArray()).GetProperty("revision").GetInt32());
        var search = report.GetProperty("report").GetProperty("signals").EnumerateArray()
            .Single(x => x.GetProperty("stream").GetString() == "Search");
        Assert.Equal(5m, search.GetProperty("recent").GetProperty("ratePercent").GetDecimal());
    }

    [Fact]
    public void WeeklyRecommendationsRequireComparableData()
    {
        var end = SalesBook.Today.AddDays(-1);
        var days = Enumerable.Range(0, 14).Select(n => new CampaignDay { Day = end.AddDays(-n),
            Stream = "Website", Source = "Site", Volume = 200, Responses = n < 7 ? 4 : 10 }).ToArray();
        var report = CampaignIntelligence.Compare("Website", days, end);
        Assert.Equal(2m, report.Recent.RatePercent);
        Assert.Equal(5m, report.Previous.RatePercent);
        Assert.Contains("shorter", report.Recommendation);
        Assert.Contains("Complete", CampaignIntelligence.Compare("Website", days.Skip(1), end).Recommendation);
        Assert.Null(CampaignIntelligence.Compare("Search", days, end).Recent.RatePercent);
        days[1].Source = "Other";
        Assert.Contains("sources", CampaignIntelligence.Compare("Website", days, end).Recommendation);
    }

    [Fact]
    public async Task ReadOnlyDiscoveryAndInvocationHaveTheSameBoundary()
    {
        var read = await Issue(false);
        Assert.Null(await Tokens.AuthenticateAsync(read));
        var init = await Rpc(read, "initialize", new { protocolVersion = "2025-06-18" });
        Assert.Equal("2025-06-18", init.GetProperty("result").GetProperty("protocolVersion").GetString());
        var list = await Rpc(read, "tools/list", new { });
        var tools = list.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Contains(tools, x => x.GetProperty("name").GetString() == "tuesday_list_agents");
        Assert.Contains(tools, x => x.GetProperty("name").GetString() == "tuesday_get_image");
        Assert.DoesNotContain(tools, x => x.GetProperty("name").GetString() == "tuesday_generate_image");
        Assert.DoesNotContain(tools, x => x.GetProperty("name").GetString() == "tuesday_repair_facebook");
        Assert.All(tools, x => Assert.True(x.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()));
        var blocked = await Rpc(read, "tools/call", new { name = "tuesday_save_company", arguments = new { name = "Blocked" } });
        Assert.Equal(-32602, blocked.GetProperty("error").GetProperty("code").GetInt32());
        await using var db = CreateDbContext();
        Assert.Empty(db.Set<Company>());
    }

    [Fact]
    public async Task ReturnsReadyArtworkAsMcpImageContent()
    {
        var token = await Issue(false);
        await using var db = CreateDbContext();
        var job = new MarketingVisual { Agent = "Social strategist", OwnerId = owner, TenantId = company,
            Prompt = "Test", Shape = "square", Quality = "medium", State = VisualState.Ready };
        db.Add(job);
        db.Add(new CreativeImage { Id = job.Id, TenantId = company, Mime = "image/png", Bytes = [1, 2, 3] });
        await db.SaveChangesAsync();
        var result = (await Rpc(token, "tools/call", new { name = "tuesday_get_image", arguments = new { id = job.Id } }))
            .GetProperty("result");
        var image = result.GetProperty("content")[0];
        Assert.Equal("image", image.GetProperty("type").GetString());
        Assert.Equal("image/png", image.GetProperty("mimeType").GetString());
        Assert.Equal("AQID", image.GetProperty("data").GetString());
    }

    [Fact]
    public async Task AgentDistinguishesManualStatusFromDeliveryAndCanOnlyQueueApprovedContent()
    {
        var token = await Issue(true);
        await using var db = CreateDbContext();
        var post = new Creative { TenantId = company, Channel = "LinkedIn", Copy = "Example", Revision = 4,
            State = CreativeState.Published };
        db.Add(post);
        db.Add(new CreativeReview { TenantId = company, CreativeId = post.Id, State = CreativeState.Published,
            Revision = 4, Note = "Publication confirmed manually" });
        await db.SaveChangesAsync();

        async Task<JsonElement> Call(string tool, object args) => (await Rpc(token, "tools/call",
            new { name = "tuesday_" + tool, arguments = args })).GetProperty("result");
        var manual = await Call("list_content", new { state = "Unverified" });
        Assert.Equal("Unverified", manual.GetProperty("structuredContent").GetProperty("items")[0].GetProperty("state").GetString());
        var published = await Call("list_content", new { state = "Published" });
        Assert.Equal(0, published.GetProperty("structuredContent").GetProperty("items").GetArrayLength());

        tenant.Resolve(company, owner, TenantRole.Admin);
        var approved = new Creative { TenantId = company, Channel = "LinkedIn", Copy = "Approved", Revision = 3,
            State = CreativeState.Approved };
        db.Add(approved);
        await db.SaveChangesAsync();
        var queued = await Call("queue_delivery", new { channel = "LinkedIn", creative_id = approved.Id, revision = 3 });
        var data = queued.GetProperty("structuredContent");
        Assert.Equal("Review", data.GetProperty("status").GetString());
        Assert.EndsWith(data.GetProperty("id").GetString()!, data.GetProperty("link").GetString());
        var outbox = (await Call("list_outbox", new { })).GetProperty("structuredContent").GetProperty("items");
        Assert.Equal("Review", outbox[0].GetProperty("state").GetString());
        Assert.Equal(3, outbox[0].GetProperty("sourceRevision").GetInt32());
    }

    private int sends;
    private sealed class MockPublisher(MainAgentTests tests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.linkedin.com/rest/posts", request.RequestUri!.ToString());
            tests.sends++;
            var result = new HttpResponseMessage(System.Net.HttpStatusCode.Created);
            result.Headers.Add("x-restli-id", "urn:li:share:12345");
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task ScheduledPostChecksDelegationAgainAtDispatch()
    {
        var main = await Issue(true);
        var tokenId = (await Tokens.ListAsync(owner)).Single().Id;
        await using var db = CreateDbContext();
        var policy = new PublishingAccess(db, tenant);
        var post = new Creative { TenantId = company, Channel = "LinkedIn", Copy = "Launch", CampaignId = Guid.NewGuid(), Revision = 7,
            State = CreativeState.Approved };
        db.Add(post);
        await db.SaveChangesAsync();
        async Task<JsonElement> Call(string tool, object args) => (await Rpc(main, "tools/call",
            new { name = "tuesday_" + tool, arguments = args })).GetProperty("result");
        var queued = await Call("queue_delivery", new { channel = "LinkedIn", creative_id = post.Id, revision = 7 });
        var id = queued.GetProperty("structuredContent").GetProperty("id").GetGuid();
        var args = new { id, channel = "LinkedIn", creative_id = post.Id, revision = 7, schedule_revision = 0,
            action = "schedule", publish_at = "2099-09-20T08:30", confirm = true };
        Assert.True((await Call("schedule_delivery", args)).GetProperty("isError").GetBoolean());
        Assert.True(await policy.SaveAsync(tokenId, 0, new(SocialAccess.Draft, SocialAccess.Publish, SocialAccess.Queue)));
        Assert.False((await Call("schedule_delivery", args)).GetProperty("isError").GetBoolean());
        var upcoming = await Call("list_outbox", new { campaign_id = post.CampaignId, state = "Scheduled" });
        Assert.Contains(id.ToString(), upcoming.GetProperty("structuredContent").ToString());
        Assert.True(await Tokens.RevokeAsync(owner, tokenId));
        var job = await db.Set<Delivery>().SingleAsync(x => x.Id == id);
        job.ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        using var client = new HttpClient(new MockPublisher(this));
        var desk = new IntegrationDesk(db, tenant, new ChannelGateway(client, new ConfigurationBuilder().Build(), tenant));
        await desk.RunScheduledAsync(id);
        Assert.Equal(DeliveryState.Paused, job.State);
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task DelegatedPublishingIsBoundToOneTokenChannelAndReviewedRevision()
    {
        var main = await Issue(true);
        var tokenId = (await Tokens.ListAsync(owner)).Single().Id;
        var other = await Tokens.IssueMcpAsync(company, owner, "Other", true);
        await using var db = CreateDbContext();
        var policy = new PublishingAccess(db, tenant);
        var post = new Creative { TenantId = company, Channel = "LinkedIn", Copy = "Launch", Revision = 2,
            State = CreativeState.Review };
        db.Add(post);
        await db.SaveChangesAsync();
        async Task<JsonElement> Call(string token, string tool, object args) => (await Rpc(token, "tools/call",
            new { name = "tuesday_" + tool, arguments = args })).GetProperty("result");
        var approve = new { id = post.Id, revision = 2, channel = "LinkedIn" };
        Assert.True((await Call(main, "approve_content", approve)).GetProperty("isError").GetBoolean());
        Assert.True(await policy.SaveAsync(tokenId, 0, new(SocialAccess.Draft, SocialAccess.Publish, SocialAccess.Queue)));
        Assert.False(await policy.AllowedAsync(tokenId, Channel.Facebook, SocialAccess.Queue));
        Assert.False(await policy.AllowedAsync(tokenId, Channel.Instagram, SocialAccess.Publish));
        Assert.False(await policy.AllowedAsync(tokenId, Channel.Gmail, SocialAccess.Publish));
        Assert.True((await Call(other, "approve_content", approve)).GetProperty("isError").GetBoolean());
        var ok = await Call(main, "approve_content", approve);
        Assert.Equal(3, ok.GetProperty("structuredContent").GetProperty("revision").GetInt32());
        var queued = await Call(main, "queue_delivery", new { channel = "LinkedIn", creative_id = post.Id, revision = 3 });
        var id = queued.GetProperty("structuredContent").GetProperty("id").GetGuid();
        var send = new { id, channel = "LinkedIn", creative_id = post.Id, revision = 3, confirm = true };
        async Task<bool> Blocked(string token, object args) => (await Call(token, "publish_delivery", args)).GetProperty("isError").GetBoolean();
        Assert.True(await Blocked(main, send with { confirm = false }));
        Assert.True(await Blocked(main, send with { revision = 2 }));
        Assert.True(await Blocked(other, send));
        Assert.True(await policy.SaveAsync(null, 0, null, true));
        Assert.True(await Blocked(main, send));
        Assert.True(await policy.SaveAsync(null, 1, null, false));
        Assert.Equal(0, sends);
        Assert.False(await Blocked(main, send));
        Assert.True(await Blocked(main, send));
        Assert.Equal(1, sends);
        Assert.Equal(DeliveryState.Accepted, (await db.Set<Delivery>().SingleAsync()).State);
        Assert.True(await db.AuditEntries.AnyAsync(a => a.Action == "mcp.delivery_approval" && a.Detail == tokenId.ToString()));
    }

    [Fact]
    public async Task TokensAreSeparatedRevocableAndRecheckMembership()
    {
        var manage = await Issue(true);
        var (api, _) = await Tokens.IssueAsync(company, owner, "Old integration");
        await Rpc(api, "tools/list", new { }, 401);
        await Rpc(manage, "tools/list", new { }, 403, "https://untrusted.invalid");
        await using var db = CreateDbContext();
        var member = await db.Memberships.IgnoreQueryFilters().SingleAsync();
        member.ChangeRole(TenantRole.Member);
        await db.SaveChangesAsync();
        await Rpc(manage, "tools/list", new { }, 403);
        tenant.Resolve(company, owner, TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Tokens.IssueMcpAsync(company, owner, "Denied", true));
        member.ChangeRole(TenantRole.Admin);
        await db.SaveChangesAsync();
        await Rpc(manage, "tools/list", new { });
        var row = (await Tokens.ListAsync(owner)).Single(x => x.Name == "Test");
        Assert.True(await Tokens.RevokeAsync(owner, row.Id));
        await Rpc(manage, "tools/list", new { }, 401);
    }

    [Fact]
    public async Task WritesAreValidatedScopedAndAudited()
    {
        var token = await Issue(true);
        var invalid = await Rpc(token, "tools/call", new { name = "tuesday_save_company", arguments = new { name = "X", tenant_id = Guid.NewGuid() } });
        Assert.True(invalid.GetProperty("result").GetProperty("isError").GetBoolean());
        var ok = await Rpc(token, "tools/call", new { name = "tuesday_save_company", arguments = new { name = "North" } });
        Assert.False(ok.GetProperty("result").GetProperty("isError").GetBoolean());
        var id = ok.GetProperty("result").GetProperty("structuredContent").GetProperty("id").GetGuid();
        await using var db = CreateDbContext();
        var record = await db.Set<Company>().SingleAsync();
        Assert.Equal(company, record.TenantId);
        Assert.Equal(id, record.Id);
        Assert.Equal("tuesday_save_company", (await db.AuditEntries.SingleAsync()).EntityId);
        var other = Guid.NewGuid();
        var second = Guid.NewGuid();
        tenant.Resolve(other, second, TenantRole.Admin);
        db.Add(Membership.Create(other, second, TenantRole.Admin));
        await db.SaveChangesAsync();
        var foreign = await Tokens.IssueMcpAsync(other, second, "Other company", true);
        var denied = await Rpc(foreign, "tools/call", new { name = "tuesday_save_company", arguments = new { id, name = "Wrong company" } });
        Assert.True(denied.GetProperty("result").GetProperty("isError").GetBoolean());
        var result = await Rpc(foreign, "tools/call", new { name = "tuesday_list_companies" });
        Assert.DoesNotContain("North", result.ToString());
    }
}
