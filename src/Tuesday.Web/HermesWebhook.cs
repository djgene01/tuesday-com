using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

// Hermes generic V2. Only aggregate counts can leave the outbox through this route.
public sealed class HermesWebhook(HttpClient client, ConnectionStore store, ITenantContext tenant,
    TuesdayDbContext db)
{
    public async Task<bool> SendSummaryAsync(int revision, CancellationToken ct)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin) return false;
        var value = store.Read("Webhook");
        if (!value.Enabled || value.Revision != revision || value.Key.Length < 32 ||
            !Regex.IsMatch(value.Account, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")) return false;
        var jobs = db.Set<Delivery>().AsNoTracking();
        var eventId = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new
        {
            type = "tuesday.outbox.summary", eventId,
            awaitingApproval = await jobs.CountAsync(x => x.State == DeliveryState.Review, ct),
            needsReconciliation = await jobs.CountAsync(x => x.State == DeliveryState.Uncertain, ct)
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(value.Key), Encoding.UTF8.GetBytes(timestamp + "." + json));
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "http://127.0.0.1:8644/webhooks/" + value.Account);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Add("X-Webhook-Timestamp", timestamp);
        request.Headers.Add("X-Webhook-Signature-V2", Convert.ToHexStringLower(mac));
        db.AuditEntries.Add(AuditEntry.Record(tenant.TenantId!.Value, tenant.UserId, "integration.summary.requested",
            "Webhook", eventId.ToString()));
        await db.SaveChangesAsync(ct);
        using var response = await client.SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }
}
