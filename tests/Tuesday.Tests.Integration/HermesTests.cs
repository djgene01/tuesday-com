using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class HermesTests
{
    [Fact]
    public async Task DraftUsesTenantKeyAndOnlyStageSummaries()
    {
        var id = Guid.NewGuid();
        var context = new TenantContext();
        context.Resolve(id, Guid.NewGuid(), TenantRole.Member);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Hermes:Tenants:{id}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{id}:ApiKey"] = "test"
        }).Build();
        var board = Guid.NewGuid();
        using var http = new HttpClient(new Handler(board));
        var client = new HermesExperts(http, config, context);
        Assert.Equal("Try this", await client.DraftAsync("Sales coach", "Review", [new(board, "Qualified", 5)], default));
        foreach (var role in new[] { TenantRole.Guest, TenantRole.Viewer, TenantRole.Admin })
        {
            var other = new TenantContext();
            other.Resolve(role == TenantRole.Admin ? Guid.NewGuid() : id, Guid.NewGuid(), role);
            Assert.False(new HermesExperts(http, config, other).Ready);
        }
    }

    [Fact]
    public async Task EnabledToolsBlockTheBrief()
    {
        var id = Guid.NewGuid();
        var context = new TenantContext();
        context.Resolve(id, Guid.NewGuid(), TenantRole.Admin);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Hermes:Tenants:{id}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{id}:ApiKey"] = "test"
        }).Build();
        using var http = new HttpClient(new Handler(Guid.Empty, true));
        var client = new HermesExperts(http, config, context);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.DraftAsync("Sales coach", "Private brief", [], default));
    }

    private sealed class Handler(Guid board, bool enabled = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("Bearer test", request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/v1/toolsets", request.RequestUri!.AbsolutePath);
                return new HttpResponseMessage { Content = System.Net.Http.Json.JsonContent.Create(new { data = new[] { new { enabled } } }) };
            }
            Assert.False(enabled);
            var body = await request.Content!.ReadAsStringAsync(token);
            Assert.Contains("Qualified", body);
            Assert.Contains("Sales coach", body);
            Assert.DoesNotContain(board.ToString(), body);
            return new HttpResponseMessage { Content = new StringContent("""{"choices":[{"message":{"content":"Try this"}}]}""") };
        }
    }
}
