using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class OperationsChecksTests : IDisposable
{
    private readonly Guid company = Guid.NewGuid(), admin = Guid.NewGuid();
    private readonly TenantContext tenant = new();
    private readonly IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection().Build();
    private readonly TuesdayDbContext db;
    private readonly ConnectionStore store;
    private readonly FakeIdentity transport = new();
    private readonly HttpClient http;
    private readonly OperationsChecks checks;
    private string Prefix(string name) => $"Integrations:Tenants:{company}:{name}:";

    public OperationsChecksTests()
    {
        tenant.Resolve(company, admin, TenantRole.Admin);
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
        store = new(db, tenant, new EphemeralDataProtectionProvider(), config);
        http = new(transport);
        checks = new(http, tenant, store, new AnalyticsReader(http), new HermesExperts(http, config, tenant, store));
    }

    private void Configure(string channel, string account)
    {
        var key = Prefix(channel);
        config[key + "Account"] = account;
        config[key + "Token"] = "fixture";
        config[key + "Version"] = channel == "LinkedIn" ? LinkedInApi.Recommended : "v25.0";
    }

    [Theory]
    [InlineData("Gmail", "demo@example.org", "openidconnect.googleapis.com/v1/userinfo")]
    [InlineData("Outlook", "demo@example.org", "graph.microsoft.com/v1.0/me")]
    [InlineData("LinkedIn", "urn:li:person:member", "api.linkedin.com/v2/userinfo")]
    [InlineData("Facebook", "123456", "graph.facebook.com/v25.0/me")]
    [InlineData("Instagram", "123456", "graph.facebook.com/v25.0/123456")]
    [InlineData("WhatsApp", "123456", "graph.facebook.com/v25.0/123456")]
    public async Task ChecksUseReadOnlyRoutesAndDoNotEnableSending(string channel, string account, string destination)
    {
        Configure(channel, account);
        var result = await checks.Check(channel, default, false);
        Assert.Equal("Verified", result.State);
        Assert.DoesNotContain(account, result.Detail);
        Assert.DoesNotContain("fixture", result.Detail);
        Assert.Equal(destination, Assert.Single(transport.Routes));
        Assert.False(store.Read(channel).Enabled);
        Assert.Empty(db.IntegrationSettings);
    }

    [Fact]
    public async Task MismatchedIdentitiesAndLimitedPermissionsNeverReportVerified()
    {
        Configure("Facebook", "654321");
        Assert.Equal("Failed", (await checks.Check("Facebook", default)).State);
        Configure("LinkedIn", "urn:li:organization:123456");
        Assert.Equal("Limited", (await checks.Check("LinkedIn", default)).State);
        Configure("Gmail", "demo@example.org");
        transport.Status = HttpStatusCode.Forbidden;
        var limited = await checks.Check("Gmail", default);
        Assert.Equal("Limited", limited.State);
        Assert.DoesNotContain("private", limited.Detail);
        transport.Status = HttpStatusCode.Unauthorized;
        Assert.Equal("Failed", (await checks.Check("Gmail", default)).State);
        transport.Status = HttpStatusCode.Redirect;
        Assert.Equal("Failed", (await checks.Check("Gmail", default)).State);
    }

    [Fact]
    public async Task TemporaryProviderErrorsGetOneEarlyConfirmationAndSafeStatus()
    {
        Configure("LinkedIn", "urn:li:person:member");
        transport.Status = HttpStatusCode.ServiceUnavailable;
        var failed = await checks.Check("LinkedIn", default);
        Assert.Contains("HTTP 503", failed.Detail);
        Assert.DoesNotContain("private", failed.Detail);
        Assert.False(failed.Due(failed.Checked.AddMinutes(1)));
        Assert.True(failed.Due(failed.Checked.AddMinutes(2)));
        transport.Status = HttpStatusCode.Unauthorized;
        var denied = await checks.Check("LinkedIn", default);
        Assert.False(denied.Due(denied.Checked.AddMinutes(2)));
        Assert.True(denied.Due(denied.Checked.AddHours(6)));
    }

    [Fact]
    public async Task FacebookCanConfirmOnlyPageIdentityWhenCategoryLookupFails()
    {
        Configure("Facebook", "123456");
        transport.FailCategory = true;
        var result = await checks.Check("Facebook", default);
        Assert.Equal("Limited", result.State);
        Assert.Contains("HTTP 500", result.Detail);
        Assert.Equal(2, transport.Routes.Count);
        Configure("Facebook", "654321");
        Assert.Equal("Failed", (await checks.Check("Facebook", default)).State);
        Assert.False(store.Read("Facebook").Enabled);
    }

    [Fact]
    public async Task ManualMailCheckPreservesProviderRotationButAutomaticCheckNeverRotates()
    {
        Assert.Null(await store.LinkAsync("Outlook", 0, new()
        {
            Account = "demo@example.org", ClientId = "app", ClientSecret = "test", RefreshToken = "original"
        }, default));
        Assert.Equal("Skipped", (await checks.Check("Outlook", default, false)).State);
        Assert.Empty(transport.Routes);
        Assert.Equal("original", store.Read("Outlook").RefreshToken);
        transport.Status = HttpStatusCode.Forbidden;
        Assert.Equal("Failed", (await checks.Check("Outlook", default)).State);
        transport.Status = HttpStatusCode.OK;
        Assert.Equal("Verified", (await checks.Check("Outlook", default)).State);
        Assert.Equal("replacement", store.Read("Outlook").RefreshToken);
        Assert.False(store.Read("Outlook").Enabled);
    }

    [Fact]
    public async Task ReportingUsesOwnersGrantAndVerifiesGoogleSubject()
    {
        var key = Prefix($"reports:{admin:N}");
        config[key + "SignedIn"] = "true";
        config[key + "Account"] = "demo@example.org";
        config[key + "Owner"] = "member";
        config[key + "RefreshToken"] = "original";
        config[key + "ClientId"] = "app";
        config[Prefix("OAuth.GoogleReports") + "ClientId"] = "app";
        config[Prefix("OAuth.GoogleReports") + "ClientSecret"] = "test";
        Assert.Equal("Verified", (await checks.Check("Google reporting", default, false)).State);
        config[key + "Owner"] = "other";
        Assert.Equal("Failed", (await checks.Check("Google reporting", default)).State);
        tenant.Resolve(company, Guid.NewGuid(), TenantRole.Admin);
        Assert.Equal("Skipped", (await checks.Check("Google reporting", default)).State);
        Assert.Empty(db.IntegrationSettings);
    }

    [Fact]
    public async Task HermesChecksToolPolicyWithoutInvokingModels()
    {
        config[$"Hermes:Tenants:{company}:Endpoint"] = "http://localhost:8642/v1/chat/completions";
        config[$"Hermes:Tenants:{company}:ApiKey"] = "fixture";
        Assert.Equal("Verified", (await checks.Check("Hermes", default)).State);
        transport.ToolsEnabled = true;
        Assert.Equal("Failed", (await checks.Check("Hermes", default)).State);
        Assert.All(transport.Routes, path => Assert.Equal("localhost/v1/toolsets", path));
    }

    [Fact]
    public async Task AdminTenantAndProviderBoundariesCheckedBeforeNetwork()
    {
        Configure("Facebook", "123456");
        await Assert.ThrowsAsync<ArgumentException>(() => checks.Check("4", default));
        await Assert.ThrowsAsync<ArgumentException>(() => checks.Check("https://example.org", default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checks.Check("Facebook", new CancellationToken(true)));
        tenant.Resolve(company, admin, TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => checks.Check("Facebook", default));
        tenant.Resolve(Guid.NewGuid(), admin, TenantRole.Admin);
        Assert.Equal("Skipped", (await checks.Check("Facebook", default)).State);
        tenant.Resolve(company, admin, TenantRole.Admin);
        config[Prefix("Facebook") + "Expires"] = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
        Assert.Equal("Failed", (await checks.Check("Facebook", default)).State);
        Assert.Empty(transport.Routes);
    }

    private sealed class FakeIdentity : HttpMessageHandler
    {
        public List<string> Routes { get; } = [];
        public HttpStatusCode Status = HttpStatusCode.OK;
        public bool ToolsEnabled;
        public bool FailCategory;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var path = uri.Host + uri.AbsolutePath;
            Routes.Add(path);
            if (path is "oauth2.googleapis.com/token" or "login.microsoftonline.com/common/oauth2/v2.0/token")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                return Task.FromResult(new HttpResponseMessage(Status)
                    { Content = JsonContent.Create(new { access_token = "fixture", refresh_token = "replacement" }) });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (FailCategory && uri.Query.Contains("category"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            Assert.Equal("Bearer fixture", request.Headers.Authorization?.ToString());
            Assert.DoesNotContain("fixture", uri.Query);
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = JsonContent.Create(new
                {
                    email = "demo@example.org", email_verified = true, userPrincipalName = "demo@example.org",
                    sub = "member", id = "123456", category = "private", data = new[] { new { enabled = ToolsEnabled } }
                })
            });
        }
    }

    public void Dispose()
    {
        http.Dispose();
        db.Dispose();
    }
}
