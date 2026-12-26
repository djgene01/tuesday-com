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
        LinkedInApi.ReadSettings(channel.ToString(), config.GetSection($"Integrations:Tenants:{tenant.TenantId}:{channel}").Get<ConnectionValues>() ?? new());

    public object FacebookStatus()
    {
        var page = Section(Channel.Facebook);
        var connection = Describe(Channel.Facebook, page);
        var appReady = tenant.Role == TenantRole.Admin && store != null &&
            ChannelOAuth.Validate("Facebook", store.OAuthApp("Facebook")) == null;
        var state = page.Locked ? "Locked" : page.Expires <= DateTimeOffset.UtcNow ? "Reconnect" :
            !connection.Configured ? appReady ? "ChoosePage" : "SetupNeeded" :
            connection.Enabled ? "Enabled" : "DeliveryOff";
        return new
        {
            state, appReady, page.Revision, page.SignedIn, connection.Configured, connection.Enabled,
            canEnable = state == "DeliveryOff" && page.SignedIn && page.AgentMayEnable,
            link = "/integrations/settings?provider=Facebook",
            next = state switch
            {
                "ChoosePage" => "Sign in, choose a Facebook Page and click Use this account. App registration alone does not connect a Page.",
                "Enabled" => "Queue approved content in Tuesday for admin review.",
                "DeliveryOff" when page.AgentMayEnable => "Use tuesday_repair_facebook with the current revision to verify and enable the selected Page.",
                "DeliveryOff" => "An admin must enable approved deliveries or delegate activation in Facebook settings.",
                "Reconnect" => "Reconnect Facebook and confirm the Page in Tuesday.",
                "Locked" => "Ask the server administrator to restore access to saved credentials.",
                _ => "Configure Facebook in Tuesday and choose a Page."
            }
        };
    }

    public async Task<string?> RepairFacebookAsync(int revision, CancellationToken ct)
    {
        if (store == null || tenant.Role != TenantRole.Admin) return "Administrator access required.";
        var page = store.Read("Facebook");
        if (page.Revision != revision) return "Settings changed. Check list_integrations again.";
        if (!page.SignedIn || !Describe(Channel.Facebook, page).Configured || page.Expires <= DateTimeOffset.UtcNow)
            return "Sign in to Facebook in Tuesday, select a Page and click Use this account.";
        if (page.Enabled) return "Delivery is already enabled.";
        if (!page.AgentMayEnable) return "An admin must delegate activation for this Page in Tuesday.";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{page.Version}/me?fields=id,category");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", page.Token);
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var me = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (me.GetProperty("id").GetString() != page.Account || !me.TryGetProperty("category", out var category) ||
                string.IsNullOrWhiteSpace(category.GetString())) return "Facebook did not confirm the saved Page. Reconnect it in Tuesday.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return "Facebook Page verification failed. Check the connection in Tuesday.";
        }
        return await store.EnableVerifiedPageAsync(page, ct);
    }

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
                LinkedInApi.Usable(s.Version),
            _ => Regex.IsMatch(account, @"^[0-9]{3,30}\z") &&
                Regex.IsMatch(s.Version, @"^v[0-9]{1,3}\.0\z")
        };
        var configured = valid && (!string.IsNullOrWhiteSpace(s.Token) ||
            (Mail(channel) && new[] { s.RefreshToken, s.ClientId, s.ClientSecret }.All(k => !string.IsNullOrWhiteSpace(k))));
        return new(channel, valid ? account : "", configured, configured && s.Enabled && !(s.Expires <= DateTimeOffset.UtcNow), s.Expert);
    }

    internal static async Task<string> TokenAsync(HttpClient http, ConnectionStore? store,
        Channel channel, ConnectionValues s, CancellationToken ct)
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

    private static DispatchResult VersionRejected(string version) => new(DeliveryState.Rejected,
        $"LinkedIn rejected API month {version} (HTTP 426). No post sent. Update the API month in LinkedIn settings, then queue the approved post again.");

    private static string Commentary(string text)
    {
        const string special = @"\|{}@[]()<>#*_~";
        return string.Concat(text.Select(c => special.Contains(c) ? "\\" + c : c.ToString()));
    }

    internal async Task<DispatchResult> SendAsync(Delivery job, CreativeImage? image = null)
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
            var token = await TokenAsync(http, store, channel, s, ct);
            async Task<HttpResponseMessage> Call(string url, object? data)
            {
                using var req = new HttpRequestMessage(data == null ? HttpMethod.Get : HttpMethod.Post, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (data is CreativeImage photo)
                {
                    var form = new MultipartFormDataContent();
                    req.Content = form;
                    form.Add(new StringContent(job.Body), "caption");
                    var file = new ByteArrayContent(photo.Bytes);
                    file.Headers.ContentType = new(photo.Mime);
                    form.Add(file, "source", photo.Mime == "image/png" ? "post.png" : "post.jpg");
                }
                else if (data != null) req.Content = JsonContent.Create(data);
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
                    if (job.Image != (image?.Id.ToString() ?? "") ||
                        image != null && (image.TenantId != job.TenantId || image.Mime is not ("image/png" or "image/jpeg")
                            || image.Bytes.Length is 0 or > 3145728))
                        return new(DeliveryState.Rejected, "Facebook attachment unavailable. No post sent.");
                    if (image != null)
                    {
                        endpoint = $"{graph}/{account}/photos";
                        payload = image;
                        break;
                    }
                    endpoint = $"{graph}/{account}/feed";
                    payload = new { message = job.Body };
                    break;
                case Channel.LinkedIn:
                    endpoint = "https://api.linkedin.com/rest/posts";
                    var post = new Dictionary<string, object>
                    {
                        ["author"] = account, ["commentary"] = Commentary(job.Body), ["visibility"] = "PUBLIC",
                        ["distribution"] = new { feedDistribution = "MAIN_FEED", targetEntities = Array.Empty<string>(),
                            thirdPartyDistributionChannels = Array.Empty<string>() },
                        ["lifecycleState"] = "PUBLISHED"
                    };
                    if (job.Image != (image?.Id.ToString() ?? ""))
                        return new(DeliveryState.Rejected, "LinkedIn attachment unavailable. No post sent.");
                    if (image != null)
                    {
                        if (image.TenantId != job.TenantId || image.Mime is not ("image/png" or "image/jpeg") ||
                            image.Bytes.Length is 0 or > 3145728)
                            return new(DeliveryState.Rejected, "Invalid LinkedIn image. No post sent.");
                        using var init = await Call("https://api.linkedin.com/rest/images?action=initializeUpload",
                            new { initializeUploadRequest = new { owner = account } });
                        if ((int)init.StatusCode == 426) return VersionRejected(s.Version);
                        if (!init.IsSuccessStatusCode)
                            return new(DeliveryState.Rejected, $"LinkedIn could not start the image upload (HTTP {(int)init.StatusCode}). Check posting permissions and API version. No post sent.");
                        var info = (await init.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("value");
                        var urn = info.GetProperty("image").GetString() ?? "";
                        if (!Regex.IsMatch(urn, @"\Aurn:li:image:[A-Za-z0-9_-]{1,200}\z") ||
                            !Uri.TryCreate(info.GetProperty("uploadUrl").GetString(), UriKind.Absolute, out var upload) ||
                            upload.Scheme != "https" || upload.IdnHost != "www.linkedin.com" || !upload.IsDefaultPort ||
                            upload.UserInfo != "" || upload.Fragment != "" ||
                            !upload.AbsolutePath.StartsWith("/dms-uploads/", StringComparison.Ordinal))
                            return new(DeliveryState.Rejected, "LinkedIn returned an invalid upload destination. No post sent.");
                        using var put = new HttpRequestMessage(HttpMethod.Put, upload);
                        put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        put.Content = new ByteArrayContent(image.Bytes);
                        put.Content.Headers.ContentType = new(image.Mime);
                        using var uploaded = await http.SendAsync(put, ct);
                        if (!uploaded.IsSuccessStatusCode)
                            return new(DeliveryState.Rejected, $"LinkedIn image upload failed (HTTP {(int)uploaded.StatusCode}). No post sent.");
                        post["content"] = new { media = new { id = urn } };
                    }
                    payload = post;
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
            if (result.IsSuccessStatusCode && channel == Channel.LinkedIn)
            {
                if (result.StatusCode == System.Net.HttpStatusCode.Created &&
                    result.Headers.TryGetValues("x-restli-id", out var ids) && ids.ToArray() is [var id] &&
                    Regex.IsMatch(id, @"\Aurn:li:(share|ugcPost):[0-9]{1,30}\z"))
                    return new(DeliveryState.Accepted, $"LinkedIn created the post (HTTP 201). Post ID {id}");
                return new(DeliveryState.Uncertain, $"LinkedIn returned HTTP {(int)result.StatusCode} without a verified creation receipt. Do not resend.");
            }
            if (result.IsSuccessStatusCode && Social(channel))
            {
                var id = await Field(result, channel == Channel.Facebook && image != null ? "post_id" : "id", ct);
                var format = channel == Channel.Facebook ? @"\A[0-9]+(?:_[0-9]+)?\z" : @"\A[0-9]+\z";
                if (id.Length > 80 || !Regex.IsMatch(id, format)) throw new JsonException();
                return new(DeliveryState.Accepted, $"{channel} created the post. Post ID {id}");
            }
            if (result.IsSuccessStatusCode)
                return new(DeliveryState.Accepted, $"Provider accepted the request (HTTP {(int)result.StatusCode}).");
            if (channel == Channel.LinkedIn && (int)result.StatusCode is >= 400 and < 500 and not 408)
            {
                if ((int)result.StatusCode == 426) return VersionRejected(s.Version);
                var advice = (int)result.StatusCode switch
                {
                    401 => "Reconnect LinkedIn in Setup guide.",
                    403 => "Check the publishing permission and author account.",
                    429 => "Wait for the account rate limit to reset.",
                    _ => "Check the approved copy, attachment and author. Check for duplicates before queuing again."
                };
                return new(DeliveryState.Rejected, $"LinkedIn declined the post (HTTP {(int)result.StatusCode}). {advice}");
            }
            return (int)result.StatusCode is >= 400 and < 500 and not 408
                ? new(DeliveryState.Rejected, $"Provider declined the request (HTTP {(int)result.StatusCode}).")
                : new(DeliveryState.Uncertain, "Check the provider before taking further action.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return publishing ? new(DeliveryState.Uncertain, "No reliable confirmation. Check the provider before taking further action.")
                : new(DeliveryState.Rejected, "Preparation failed. Check credentials and media settings.");
        }
    }
}
