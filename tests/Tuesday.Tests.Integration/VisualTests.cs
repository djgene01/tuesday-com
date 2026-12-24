using System.Net;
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

public sealed class VisualTests : IDisposable
{
    private readonly Guid company = Guid.NewGuid(), admin = Guid.NewGuid();
    private readonly TenantContext tenant = new();
    private readonly TuesdayDbContext db;
    private readonly Gateway gateway = new();
    private readonly VisualDesk desk;
    private readonly HttpClient client;
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

    public VisualTests()
    {
        tenant.Resolve(company, admin, TenantRole.Admin);
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var section = config.GetSection($"Hermes:Tenants:{company}");
        section["Endpoint"] = "http://127.0.0.1:18642/v1/chat/completions";
        section["ApiKey"] = "test";
        section["ManagedProfiles"] = "true";
        client = gateway.CreateClient("catalog");
        desk = new(db, tenant, new HermesExperts(client, config, tenant), gateway);
    }

    private sealed class Gateway : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        public int Requests;
        public bool Connected = true;
        public string Data = Png;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bearer test", request.Headers.Authorization?.ToString());
            Assert.Equal("personal", request.Headers.GetValues("X-Tuesday-Codex").Single());
            Assert.Equal(64, request.Headers.GetValues("X-Tuesday-Owner").Single().Length);
            if (request.RequestUri!.AbsolutePath == "/v1/agents")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    models = new[] { "openai-codex/demo" }, defaultModel = "openai-codex/demo",
                    codexConnected = Connected, agents = Array.Empty<object>()
                }) };
            Assert.Equal("/v1/images", request.RequestUri.AbsolutePath);
            Assert.Equal(HttpMethod.Post, request.Method);
            Requests++;
            var data = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Contains("Social strategist", data.GetProperty("prompt").GetString());
            Assert.Equal("portrait", data.GetProperty("shape").GetString());
            Assert.Equal("medium", data.GetProperty("quality").GetString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { mime = "image/png", data = Data }) };
        }
    }

    private async Task<MarketingVisual> Queue()
    {
        var (job, error) = await desk.QueueAsync("Social strategist", "Office scene", "portrait", "medium", null, null, default);
        Assert.Null(error);
        Assert.NotNull(job);
        Assert.Equal(VisualState.Queued, job.State);
        return job;
    }

    [Fact]
    public async Task PrivateGenerationRunsOnceAndAttachesANewDraftCopy()
    {
        var job = await Queue();
        await desk.RunAsync(job.Id, default);
        await desk.RunAsync(job.Id, default);
        Assert.Equal(1, gateway.Requests);
        Assert.Equal(VisualState.Ready, job.State);
        var file = await desk.FileAsync(job.Id, default);
        Assert.NotNull(file);
        var marketing = new MarketingDesk(db, tenant);
        Assert.Null(await marketing.ImageAsync(job.Id));
        var day = new DateOnly(2027, 1, 1);
        var campaign = new Campaign { TenantId = company, Start = day, End = day, Name = "Launch" };
        var post = new Creative { TenantId = company, Title = "Launch", Copy = "Welcome",
            CampaignId = campaign.Id, Day = day, Channel = "LinkedIn", State = CreativeState.Approved };
        db.AddRange(campaign, post);
        await db.SaveChangesAsync();
        Assert.Null(await marketing.SaveAsync(post.Id, post, file.Bytes, false));
        Assert.Equal(CreativeState.Draft, post.State);
        Assert.NotEqual(job.Id, post.AssetId);
        Assert.NotNull(await marketing.ImageAsync(post.AssetId!.Value));
        foreach (var (companyId, user, role) in new[] { (company, Guid.NewGuid(), TenantRole.Admin),
            (Guid.NewGuid(), admin, TenantRole.Admin), (company, admin, TenantRole.Member) })
        {
            tenant.Clear();
            tenant.Resolve(companyId, user, role);
            Assert.Empty(await desk.Mine.ToListAsync());
            Assert.Null(await desk.FileAsync(job.Id, default));
        }
    }

    [Fact]
    public async Task RejectsUnknownSourcesInvalidSettingsAndDisconnectedOwners()
    {
        Assert.Null((await desk.QueueAsync("Unknown", "Test", "square", "medium", null, null, default)).Job);
        Assert.Null((await desk.QueueAsync("Brand Guardian", "Test", "invalid", "medium", null, null, default)).Job);
        Assert.Null((await desk.QueueAsync("Brand Guardian", "Test", "square", "medium", Guid.NewGuid(), null, default)).Job);
        gateway.Connected = false;
        Assert.Null((await desk.QueueAsync("Brand Guardian", "Test", "square", "medium", null, null, default)).Job);
        Assert.Empty(await desk.Mine.ToListAsync());
        Assert.Equal(0, gateway.Requests);
    }

    [Fact]
    public async Task RechecksAdminBeforeGeneration()
    {
        var job = await Queue();
        tenant.Clear();
        tenant.Resolve(company, admin, TenantRole.Member);
        await desk.RunAsync(job.Id, default);
        Assert.Equal(VisualState.Failed, job.State);
        Assert.Equal(0, gateway.Requests);
    }

    [Fact]
    public async Task RefusesInvalidBytesAndNeverReplaysInterruptedJobs()
    {
        var job = await Queue();
        gateway.Data = Convert.ToBase64String(new byte[60]);
        await desk.RunAsync(job.Id, default);
        Assert.Equal(VisualState.Failed, job.State);
        Assert.Null(await desk.FileAsync(job.Id, default));
        var stale = await Queue();
        stale.State = VisualState.Generating;
        stale.Started = DateTimeOffset.UtcNow.AddHours(-1);
        await db.SaveChangesAsync();
        await desk.RunAsync(stale.Id, default);
        Assert.Equal(VisualState.Failed, stale.State);
        Assert.Equal(1, gateway.Requests);
    }

    public void Dispose()
    {
        db.Dispose();
        client.Dispose();
        gateway.Dispose();
    }
}
