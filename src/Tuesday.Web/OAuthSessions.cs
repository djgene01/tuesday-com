using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;

namespace Tuesday.Web;

// Short-lived grants stay on this server until the same admin reviews and confirms.
// No token, secret, verifier or account list is serialized into the browser.
public sealed class OAuthSessions : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 256 });
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public sealed record Pending(Guid Company, Guid Admin, string Provider, int AppRevision, int Revision,
        string Callback, string State, string Verifier, List<ChannelOAuth.Choice>? Choices = null, Guid? Campaign = null);
    private static string Key() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string ReturnUrl(HttpContext http, string provider) =>
        $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/integrations/oauth/{provider}/callback";
    private static string Cookie(string provider) => "tuesday.oauth." + provider;
    private static CookieOptions Options(HttpContext http) => new()
    {
        Path = "/integrations", HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, MaxAge = Lifetime
    };

    private void Put(HttpContext http, Pending pending)
    {
        var key = Key();
        cache.Set(key, pending, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime, Size = 1 });
        http.Response.Cookies.Append(Cookie(pending.Provider), key, Options(http));
    }

    public string Begin(HttpContext http, ITenantContext tenant, string provider, ConnectionValues app, int revision, Guid? campaign = null)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin || tenant.UserId == null || !ChannelOAuth.Supports(provider))
            throw new UnauthorizedAccessException();
        var pending = new Pending(tenant.TenantId!.Value, tenant.UserId.Value, provider, app.Revision, revision,
            ReturnUrl(http, provider), Key(), Key(), Campaign: campaign);
        var url = ChannelOAuth.Authorize(provider, app, pending.Callback, pending.State, pending.Verifier);
        Put(http, pending);
        return url;
    }

    private Pending? Find(HttpContext http, ITenantContext tenant, string provider, bool consume, string? state)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin ||
            http.Request.Cookies[Cookie(provider)] is not { Length: 43 } key) return null;
        lock (cache)
        {
            if (!cache.TryGetValue<Pending>(key, out var pending) || pending == null ||
                pending.Company != tenant.TenantId || pending.Admin != tenant.UserId || pending.Provider != provider ||
                pending.Callback != ReturnUrl(http, provider) || (state != null && state != pending.State)) return null;
            if (consume)
            {
                cache.Remove(key);
                http.Response.Cookies.Delete(Cookie(provider), Options(http));
            }
            return pending;
        }
    }

    public Pending? Review(HttpContext http, ITenantContext tenant, string provider, string? confirmation = null)
    {
        var pending = Find(http, tenant, provider, confirmation != null, confirmation);
        return pending?.Choices != null ? pending : null;
    }

    public static async Task<IResult> CallbackAsync(string provider, HttpContext http, ITenantContext tenant,
        ConnectionStore store, ChannelOAuth oauth, OAuthSessions sessions, IWebHostEnvironment env)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        if (!ChannelOAuth.Supports(provider) || (!http.Request.IsHttps && !env.IsDevelopment()))
            return Results.BadRequest();
        var reports = provider == ChannelOAuth.Reports;
        var q = http.Request.Query;
        var pending = sessions.Find(http, tenant, provider, true, q["state"].ToString());
        IResult Finish(string status) => Results.LocalRedirect(reports
            ? $"/integrations/google?oauth={status}" + (pending?.Campaign is Guid id ? $"&id={id}" : "")
            : $"/integrations/settings?provider={provider}&oauth={status}");
        if (pending == null || pending.Choices != null) return Finish("expired");
        if (q.ContainsKey("error")) return Finish("declined");
        if (q["code"].Count != 1 || q["code"].ToString() is not { Length: > 0 and <= 8192 } code)
            return Finish("failed");
        var app = store.OAuthApp(provider);
        if (app.Revision != pending.AppRevision || (reports ? store.ReportsGrant() : store.Read(provider)).Revision != pending.Revision)
            return Finish("changed");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            var choices = await oauth.ExchangeAsync(provider, app, pending.Callback, code, pending.Verifier, timeout.Token);
            if (choices.Count == 0) return Finish("empty");
            if (reports)
            {
                if (store.OAuthApp(provider).Revision != pending.AppRevision) return Finish("changed");
                var issue = await store.SaveReports(pending.Revision,choices.Single().Grant,timeout.Token);
                return Finish(issue == null ? "connected" : "changed");
            }
            sessions.Put(http, pending with { Choices = choices, State = Key(), Verifier = "" });
            return Finish("review");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException
            or InvalidOperationException or KeyNotFoundException or FormatException or IOException)
        {
            return Finish("failed");
        }
    }
    public void Dispose() => cache.Dispose();
}
