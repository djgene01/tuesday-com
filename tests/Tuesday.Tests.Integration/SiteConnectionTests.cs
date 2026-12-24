using System.Net;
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
