using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class HermesProfileTests
{
    private readonly Guid tenantId = Guid.NewGuid();

    private HermesExperts Client(HttpClient http, TenantRole role)
    {
        var ctx = new TenantContext();
        ctx.Resolve(tenantId, Guid.NewGuid(), role);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Hermes:Tenants:{tenantId}:Endpoint"] = "http://127.0.0.1:18642/v1/chat/completions",
            [$"Hermes:Tenants:{tenantId}:ApiKey"] = "fake",
            [$"Hermes:Tenants:{tenantId}:ManagedProfiles"] = "true"
        }).Build();
        return new HermesExperts(http, cfg, ctx);
    }

    [Fact]
    public async Task ProfileNamesAreScopedAndUnavailableToGuestsAndViewers()
    {
        var handler = new Profiles();
        using var http = new HttpClient(handler);
        foreach (var role in new[] { TenantRole.Guest, TenantRole.Viewer })
        {
            var client = Client(http, role);
            Assert.Null(await client.CatalogAsync());
            Assert.False(await client.SaveProfileAsync("Proposal writer", "other", "Test", 0, default));
        }
        Assert.Empty(handler.Owners);
        var owner = Client(http, TenantRole.Member);
        Assert.False(await owner.ConnectAsync("example-placeholder", "other", default));
        Assert.True(await owner.SaveProfileAsync("Proposal writer", "other", "Test", 0, default));
        Assert.Equal("Result", await owner.DraftAsync("Proposal writer", "Write", [], default));
        Assert.Equal("other", handler.LastModel);
        var admin = Client(http, TenantRole.Admin);
        Assert.Empty((await admin.CatalogAsync())!.Agents);
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.DraftAsync("Proposal writer", "Write", [], default));
        Assert.Equal(2, handler.Owners.Count);
    }

    [Fact]
    public async Task ExpertRejectsStaleEditsUnlistedModelsAndSubstitutions()
    {
        var handler = new Profiles();
        using var http = new HttpClient(handler);
        var owner = Client(http, TenantRole.Admin);
        Assert.False(await owner.SaveProfileAsync("Sales coach", "absent", "", 0, default));
        Assert.False(await owner.SaveProfileAsync("../path", "other", "invalid", 0, default));
        Assert.True(await owner.SaveProfileAsync("Sales coach", "other", "", 0, default));
        Assert.False(await owner.SaveProfileAsync("Sales coach", "main", "", 0, default));
        Assert.Equal("Result", await owner.DraftAsync("Sales coach", "Write", [], default));
        Assert.Equal("other", handler.LastModel);
        handler.Substitute = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.DraftAsync("Sales coach", "Write", [], default));
    }

    [Fact]
    public async Task AcademyCoachUsesTheLearnersChosenModel()
    {
        var handler = new Profiles();
        using var http = new HttpClient(handler);
        var owner = Client(http, TenantRole.Member);
        Assert.True(await owner.SaveProfileAsync("Academy coach", "other", "", 0, default));
        Assert.Equal("Result", await owner.DraftAsync("Academy coach", "What is Review?", [], default,
            new { Title = "Run your first board" }));
        Assert.Equal("other", handler.LastModel);
    }

    [Fact]
    public async Task SubscriptionRequiresAdminAndDoesNotUseOrReplaceNous()
    {
        var handler = new Profiles { Personal = true };
        using var http = new HttpClient(handler);
        var member = Client(http, TenantRole.Member);
        var session = new string('e', 64);
        Assert.Null(await member.SubscriptionAsync("start", session, default));
        Assert.Empty(handler.Owners);
        const string model = "openai-codex/test";
        Assert.False(await member.SaveProfileAsync("Sales coach", model, "", 0, default));
        var admin = Client(http, TenantRole.Admin);
        Assert.Null(await admin.SubscriptionAsync("start", "invalid", default));
        Assert.Equal("connected", (await admin.SubscriptionAsync("status", session, default))!.State);
        Assert.False(await admin.ConnectAsync("example-placeholder", model, default));
        Assert.True(await admin.SaveProfileAsync("Sales coach", model, "", 0, default));
        Assert.Equal("Result", await admin.DraftAsync("Sales coach", "Write", [], default));
        Assert.Equal(model, handler.LastModel);
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.DraftAsync("SEO specialist", "Write", [], default));
        handler.Personal = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.DraftAsync("Sales coach", "Write", [], default));
    }

    private sealed class Profiles : HttpMessageHandler
    {
        public Dictionary<string, List<HermesProfile>> Owners { get; } = [];
        public string? LastModel { get; set; }
        public bool Personal { get; set; }
        public bool Substitute { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("Bearer fake", request.Headers.Authorization?.ToString());
            var owner = request.Headers.GetValues("X-Tuesday-Owner").Single();
            Assert.Matches("^[a-f0-9]{64}$", owner);
            if (!Owners.TryGetValue(owner, out var agents)) Owners[owner] = agents = [];
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/codex")
            {
                Assert.Equal("personal", request.Headers.GetValues("X-Tuesday-Codex").Single());
                Assert.Equal(new string('e', 64), request.Headers.GetValues("X-Tuesday-Session").Single());
                return Reply(new { state = "connected" });
            }
            if (path == "/v1/toolsets") return Reply(new { data = Array.Empty<string>() });
            if (path == "/v1/agents" && request.Method == HttpMethod.Get)
                return Reply(new HermesCatalog(Personal ? ["main", "openai-codex/test"] : ["main", "other"], "main", !Personal, agents.ToArray(), Personal));
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            var name = body.GetProperty("name").GetString()!;
            var model = body.GetProperty("model").GetString()!;
            if (path == "/v1/agents")
            {
                agents.Add(new(name, model, "", 1, "test-id"));
                return Reply(new { });
            }
            Assert.Equal("/v1/chat/completions", path);
            Assert.Equal(1, body.GetProperty("revision").GetInt32());
            LastModel = model;
            return Reply(new { model = Substitute ? "wrong" : model,
                choices = new[] { new { message = new { content = "Result" } } } });
        }
        private static HttpResponseMessage Reply(object data) => new() { Content = JsonContent.Create(data) };
    }
}
