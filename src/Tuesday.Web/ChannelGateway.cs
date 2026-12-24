using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;

namespace Tuesday.Web;

public record Connection(Channel Channel, string Account, bool Configured, bool Enabled, string Expert = "");
public record DispatchResult(DeliveryState State, string Note);

public sealed class ChannelGateway(HttpClient http, IConfiguration config, ITenantContext tenant, ConnectionStore? store = null)
{
    private ConnectionValues Section(Channel channel) => store?.Read(channel.ToString()) ??
        config.GetSection($"Integrations:Tenants:{tenant.TenantId}:{channel}").Get<ConnectionValues>() ?? new();

    public static bool Mail(Channel c) => c is Channel.Gmail or Channel.Outlook;
    public static bool Social(Channel c) => c is Channel.Facebook or Channel.LinkedIn or Channel.Instagram;
    public static bool Email(string value) => value.Length <= 254 && !value.Any(c => char.IsControl(c) || c > 127) &&
        MailAddress.TryCreate(value, out var address) && address.Address == value && address.Host.Contains('.');
    public static bool SafeImage(string value) => value.Length <= 1500 &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.HostNameType == UriHostNameType.Dns && !uri.IsLoopback && uri.IsDefaultPort &&
        uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "" &&
        Regex.IsMatch(uri.AbsolutePath, @"\.jpe?g$", RegexOptions.IgnoreCase);

    public Connection Describe(Channel channel) => Describe(channel, Section(channel));

    public static Connection Describe(Channel channel, ConnectionValues s)
    {
        var account = s.Account.Trim();
        var valid = channel switch
        {
            Channel.Gmail or Channel.Outlook => Email(account),
            Channel.LinkedIn => Regex.IsMatch(account, @"^urn:li:(organization|person):[A-Za-z0-9_-]+\z") &&
                Regex.IsMatch(s.Version, @"^[0-9]{4}(0[1-9]|1[0-2])\z"),
            _ => Regex.IsMatch(account, @"^[0-9]{3,30}\z") &&
                Regex.IsMatch(s.Version, @"^v[0-9]{1,3}\.0\z")
        };
        var configured = valid && (!string.IsNullOrWhiteSpace(s.Token) ||
            (Mail(channel) && new[] { s.RefreshToken, s.ClientId, s.ClientSecret }.All(k => !string.IsNullOrWhiteSpace(k))));
        return new(channel, valid ? account : "", configured, configured && s.Enabled && !(s.Expires <= DateTimeOffset.UtcNow), s.Expert);
    }

    private async Task<string> TokenAsync(Channel channel, ConnectionValues s, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(s.Token)) return s.Token;
        var endpoint = channel == Channel.Gmail ? "https://oauth2.googleapis.com/token"
            : "https://login.microsoftonline.com/common/oauth2/v2.0/token";
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = s.ClientId, ["client_secret"] = s.ClientSecret,
            ["refresh_token"] = s.RefreshToken, ["grant_type"] = "refresh_token"
        });
        using var response = await http.PostAsync(endpoint, body, ct);
        response.EnsureSuccessStatusCode();
        using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>(ct);
        if (doc == null || !doc.RootElement.TryGetProperty("access_token", out var access)
            || access.GetString() is not { Length: > 0 } token) throw new JsonException();
        if (store != null && doc.RootElement.TryGetProperty("refresh_token", out var next)
            && next.GetString() is { Length: > 0 } refresh)
            await store.RotateAsync(channel, s, refresh, ct);
        return token;
    }

    private static async Task<string> Field(HttpResponseMessage response, string key, CancellationToken ct)
    {
        using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>(ct);
        return doc != null && doc.RootElement.TryGetProperty(key, out var field) &&
            field.GetString() is { Length: > 0 } value ? value : throw new JsonException();
    }

    private static string GmailRaw(Delivery job)
    {
        var subject = new List<string>();
        var part = new StringBuilder();
        foreach (var rune in job.Subject.EnumerateRunes())
        {
            if (part.Length >= 18) { Encode(); }
            part.Append(rune);
        }
        if (part.Length > 0) Encode();
        void Encode()
        {
            subject.Add("=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(part.ToString())) + "?=");
            part.Clear();
        }
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(job.Body), Base64FormattingOptions.InsertLineBreaks);
        var raw = $"From: {job.Account}\r\nTo: {job.Recipient}\r\nSubject: {string.Join("\r\n ", subject)}\r\n" +
            $"MIME-Version: 1.0\r\nContent-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n\r\n{body}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Commentary(string text)
    {
        const string special = @"\|{}@[]()<>#*_~";
        return string.Concat(text.Select(c => special.Contains(c) ? "\\" + c : c.ToString()));
    }

    internal async Task<DispatchResult> SendAsync(Delivery job)
    {
        var channel = job.Channel;
        var s = Section(channel);
        var connection = Describe(channel, s);
        if (tenant.Role != TenantRole.Admin || job.TenantId != tenant.TenantId || job.Reviewer != tenant.UserId ||
            job.State != DeliveryState.Sending || !connection.Enabled || job.Account != connection.Account)
            return new(DeliveryState.Rejected, "Connection or approval changed.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct = deadline.Token;
        var graph = $"https://graph.facebook.com/{s.Version}";
        var account = job.Account;
        var publishing = false;
        try
        {
            var token = await TokenAsync(channel, s, ct);
            async Task<HttpResponseMessage> Call(string url, object? data)
            {
                using var req = new HttpRequestMessage(data == null ? HttpMethod.Get : HttpMethod.Post, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (data != null) req.Content = JsonContent.Create(data);
                if (channel == Channel.LinkedIn)
                {
                    req.Headers.Add("LinkedIn-Version", s.Version);
                    req.Headers.Add("X-Restli-Protocol-Version", "2.0.0");
                }
                return await http.SendAsync(req, ct);
            }

            string endpoint;
            object payload;
            switch (channel)
            {
                case Channel.Gmail:
                    endpoint = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(account)}/messages/send";
                    payload = new { raw = GmailRaw(job) };
                    break;
                case Channel.Outlook:
                    endpoint = s.SignedIn ? "https://graph.microsoft.com/v1.0/me/sendMail"
                        : $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(account)}/sendMail";
                    payload = new { message = new { subject = job.Subject,
                        body = new { contentType = "Text", content = job.Body },
                        toRecipients = new[] { new { emailAddress = new { address = job.Recipient } } } } };
                    break;
                case Channel.WhatsApp:
                    endpoint = $"{graph}/{account}/messages";
                    payload = new { messaging_product = "whatsapp", to = job.Recipient.TrimStart('+'),
                        type = "text", text = new { body = job.Body, preview_url = false } };
                    break;
                case Channel.Facebook:
                    endpoint = $"{graph}/{account}/feed";
                    payload = new { message = job.Body };
                    break;
                case Channel.LinkedIn:
                    endpoint = "https://api.linkedin.com/rest/posts";
                    payload = new { author = account, commentary = Commentary(job.Body), visibility = "PUBLIC",
                        distribution = new { feedDistribution = "MAIN_FEED", targetEntities = Array.Empty<string>(),
                            thirdPartyDistributionChannels = Array.Empty<string>() }, lifecycleState = "PUBLISHED" };
                    break;
                case Channel.Instagram:
                    using (var container = await Call($"{graph}/{account}/media", new { image_url = job.Image, caption = job.Body }))
                    {
                        container.EnsureSuccessStatusCode();
                        var id = await Field(container, "id", ct);
                        if (!Regex.IsMatch(id, @"^[0-9]+\z")) throw new JsonException();
                        for (var attempt = 0; ; attempt++)
                        {
                            using var status = await Call($"{graph}/{id}?fields=status_code", null);
                            status.EnsureSuccessStatusCode();
                            var state = await Field(status, "status_code", ct);
                            if (state == "FINISHED") break;
                            if (state != "IN_PROGRESS" || attempt >= 5)
                                return new(DeliveryState.Rejected, "Instagram media was not ready. Check the public JPEG.");
                            await Task.Delay(TimeSpan.FromSeconds(5), ct);
                        }
                        endpoint = $"{graph}/{account}/media_publish";
                        payload = new { creation_id = id };
                    }
                    break;
                default: throw new InvalidOperationException();
            }

            publishing = true;
            using var result = await Call(endpoint, payload);
            if (result.IsSuccessStatusCode)
                return new(DeliveryState.Accepted, $"Provider accepted the request (HTTP {(int)result.StatusCode}).");
            return (int)result.StatusCode is >= 400 and < 500 and not 408
                ? new(DeliveryState.Rejected, $"Provider declined the request (HTTP {(int)result.StatusCode}).")
                : new(DeliveryState.Uncertain, "Check the provider before taking further action.");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or FormatException or InvalidOperationException)
        {
            return publishing ? new(DeliveryState.Uncertain, "No reliable confirmation. Check the provider before taking further action.")
                : new(DeliveryState.Rejected, "Preparation failed. Check credentials and media settings.");
        }
    }
}
