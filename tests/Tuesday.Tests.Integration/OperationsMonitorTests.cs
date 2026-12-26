using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class OperationsMonitorTests : IDisposable
{
    private readonly SqliteConnection sql = new("Data Source=:memory:");
    private readonly TenantContext caller = new();
    private readonly Guid tenant = Guid.NewGuid(), user = Guid.NewGuid();
    private readonly TuesdayDbContext db;
    private readonly OperationsMonitor monitor;
    private static readonly DateTimeOffset Morning = new(2026, 12, 26, 5, 0, 0, TimeSpan.Zero);
    private static OpsSnapshot Report => new(Morning, 45, 80, 1, 2, [], [], 2, 0, 0, 0, false,
        [], [], [], [], 0, 2, 0, 0, 0, []);

    public OperationsMonitorTests()
    {
        caller.Resolve(tenant, user, TenantRole.Admin);
        sql.Open();
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>().UseSqlite(sql).Options, caller);
        db.Database.EnsureCreated();
        db.Add(Membership.Create(tenant, user, TenantRole.Admin));
        db.SaveChanges();
        monitor = new(db, caller, null!, null!);
    }

    [Fact]
    public async Task DailyBriefIsLocalOncePerDayAndKeepsSevenEvenAfterRestart()
    {
        await monitor.Publish(Report, Morning.AddSeconds(-1), default);
        Assert.Empty(db.Notifications);
        for (var day = 0; day < 9; day++)
        {
            var now = Morning.AddDays(day);
            await monitor.Publish(Report, now, default);
            db.ChangeTracker.Clear();
            await new OperationsMonitor(db, caller, null!, null!).Publish(Report, now.AddHours(2), default);
        }
        Assert.Equal(9, await db.Notifications.CountAsync());
        Assert.All(db.Notifications, x =>
        {
            Assert.Equal(user, x.UserId);
            Assert.Contains("R45", x.Body);
            Assert.Equal("/executive/operations#briefing", x.LinkUrl);
        });
        var saved = JsonSerializer.Deserialize<JsonElement>((await db.IntegrationSettings.SingleAsync()).ProtectedData);
        Assert.Equal(7, saved.GetProperty("Briefs").GetArrayLength());
    }

    [Fact]
    public async Task AlertsAreIndependentOfBriefingHoldAndResetOnResolution()
    {
        var ceo = new ExecutiveDesk(db, caller, null!);
        Assert.True(await ceo.SetControlsAsync(new(HoldBriefs: true)));
        var problem = Report with { Workers = [new WorkerStatus("Jobs", 30, Morning.AddMinutes(-8), "Delayed")] };
        await monitor.Publish(problem, Morning, default);
        await monitor.Publish(problem, Morning.AddMinutes(5), default);
        Assert.Contains("polling", (await db.Notifications.SingleAsync()).Body);
        await monitor.Publish(Report, Morning.AddMinutes(6), default);
        await monitor.Publish(problem, Morning.AddMinutes(8), default);
        Assert.Equal(2, await db.Notifications.CountAsync());
        Assert.True(await ceo.SetControlsAsync(new(Revision: 1)));
        await monitor.Publish(problem, Morning.AddMinutes(9), default);
        Assert.Equal(3, await db.Notifications.CountAsync());
    }

    [Fact]
    public async Task RenewalStagesAlertOnceEachAndLiveFailureIsIndependent()
    {
        Assert.Null(await monitor.Configure(new(Daily: false), default));
        var expiry = Morning.AddDays(15);
        var channel = new OpsConnection("Facebook", "Enabled", "/integrations", true, Expires: expiry);
        var sample = Report with { Connections = [channel] };
        await monitor.Publish(sample, Morning, default);
        Assert.Empty(db.Notifications);
        foreach (var days in new[] { 14, 7, 1, 0 })
        {
            await monitor.Publish(sample, expiry.AddDays(-days), default);
            await monitor.Publish(sample, expiry.AddDays(-days).AddMinutes(2), default);
        }
        Assert.Equal(4, await db.Notifications.CountAsync());
        await monitor.Publish(sample with { Connections = [channel with
            { Probe = new("Facebook", "Failed", "Check access", expiry) }] }, expiry.AddMinutes(5), default);
        Assert.Equal(5, await db.Notifications.CountAsync());
    }

    [Fact]
    public async Task OnlyAnActiveAdminMayConfigureAndAStaleWriteCannotUndoOptOut()
    {
        Assert.NotNull(await monitor.Configure(new(Time:"25:00"), default));
        Assert.NotNull(await monitor.Configure(new(DailyLimit:4), default));
        Assert.Null(await monitor.Configure(new(DailyLimit: 0), default));
        Assert.NotNull(await monitor.Configure(new(DailyLimit: 1), default));
        Assert.Equal(0, (await OperationsMonitor.RecoveryPolicy(db,user,default)).Limit);
        caller.Resolve(tenant, user, TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => monitor.Configure(new(), default));
        caller.Resolve(tenant, Guid.NewGuid(), TenantRole.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => monitor.Configure(new(), default));
        await monitor.Publish(Report, Morning, default);
        Assert.Empty(db.Notifications);
    }

    [Fact]
    public async Task AlertsNeverIncludePrivateBriefOrProviderData()
    {
        Assert.Null(await monitor.Configure(new(Daily:false), default));
        var report = Report with
        {
            Failures = [new(Guid.NewGuid(), "Secret name", Morning, "Secret outcome", null, "/")],
            Connections = [new("LinkedIn", "Enabled", "/", true, Probe: new("LinkedIn","Failed","Secret detail",Morning))]
        };
        await monitor.Publish(report, Morning, default);
        var alert = await db.Notifications.SingleAsync();
        Assert.Contains("draft failed", alert.Body);
        Assert.Contains("LinkedIn", alert.Body);
        Assert.DoesNotContain("Secret", alert.Body);
    }

    [Fact]
    public async Task DisconnectedOrReplacedCredentialsInvalidateAPreviousCheck()
    {
        var config = new ConfigurationBuilder().Build();
        var store = new ConnectionStore(db, caller, new EphemeralDataProtectionProvider(), config);
        using var http = new HttpClient();
        var checks = new OperationsChecks(http, caller, store, new AnalyticsReader(http), new HermesExperts(http, config, caller));
        var probes = new OperationsProbes(db, caller, checks, store);
        List<OpsConnection> rows = [new("Facebook", "Not set up", "/", false)];
        Assert.Equal("Skipped", (await probes.Check("Facebook", true, default)).Result?.State);
        Assert.NotNull((await probes.Check("Facebook", true, default)).Error);
        Assert.NotNull((await probes.WithResults(rows, default))[0].Probe);
        db.Add(new IntegrationSetting { TenantId = tenant, Provider = "Facebook", ProtectedData = "unavailable", Revision = 1 });
        await db.SaveChangesAsync();
        Assert.Null((await probes.WithResults(rows, default))[0].Probe);
    }

    public void Dispose()
    {
        db.Dispose();
        sql.Dispose();
    }
}
