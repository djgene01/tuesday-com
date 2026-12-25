using System.Net.Http.Headers;
using System.Text.Json;

namespace Tuesday.Web;

public record GoogleProperty(string Id,string Label);
public record GoogleOptions(GoogleProperty[] Properties,string? Issue = null);

public sealed partial class AnalyticsReader
{
    public async Task<string> ReportsToken(ConnectionStore store,string subject,CancellationToken ct)
    {
        var grant = store.ReportsGrant();
        var app = store.OAuthApp(ChannelOAuth.Reports);
        if (!grant.SignedIn || grant.Owner != subject || string.IsNullOrEmpty(subject) ||
            grant.ClientId != app.ClientId || ChannelOAuth.Validate(ChannelOAuth.Reports,app) != null)
            throw new InvalidOperationException("Reconnect Google reporting.");
        using var request = new HttpRequestMessage(HttpMethod.Post,"https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string,string>
            {
                ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret,
                ["grant_type"] = "refresh_token", ["refresh_token"] = grant.RefreshToken
            })
        };
        var json = await Fetch(request,ct);
        return json.GetProperty("access_token").GetString() is { Length: > 0 } token ? token : throw new JsonException();
    }

    public async Task<GoogleOptions> Properties(ConnectionStore store,string subject,string stream,CancellationToken ct)
    {
        if (stream is not ("Website" or "Search")) throw new ArgumentException(nameof(stream));
        var website = stream == "Website";
        try
        {
            var token = await ReportsToken(store,subject,ct);
            async Task<JsonElement> Get(string url)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",token);
                return await Fetch(request,ct);
            }
            var list = new List<GoogleProperty>();
            if (website)
            {
                string? cursor = null;
                do
                {
                    var url = "https://analyticsadmin.googleapis.com/v1beta/accountSummaries?pageSize=200";
                    if (cursor != null) url += "&pageToken=" + Uri.EscapeDataString(cursor);
                    var json = await Get(url);
                    if (json.TryGetProperty("accountSummaries",out var accounts))
                        foreach (var account in accounts.EnumerateArray())
                            if (account.TryGetProperty("propertySummaries",out var properties))
                                foreach (var property in properties.EnumerateArray())
                                {
                                    var path = property.GetProperty("property").GetString();
                                    if (path == null || !path.StartsWith("properties/",StringComparison.Ordinal)) continue;
                                    var id = path[11..];
                                    list.Add(new(id,$"{property.GetProperty("displayName").GetString()} · {id}"));
                                }
                    cursor = json.TryGetProperty("nextPageToken",out var next) ? next.GetString() : null;
                } while (!string.IsNullOrEmpty(cursor));
            }
            else
            {
                var json = await Get("https://www.googleapis.com/webmasters/v3/sites");
                if (json.TryGetProperty("siteEntry",out var sites))
                    foreach (var site in sites.EnumerateArray())
                    {
                        if (site.GetProperty("permissionLevel").GetString() is not ("siteOwner" or "siteFullUser" or "siteRestrictedUser")) continue;
                        var id = site.GetProperty("siteUrl").GetString()!;
                        if (id.StartsWith("https://",StringComparison.Ordinal) || id.StartsWith("sc-domain:",StringComparison.Ordinal))
                            list.Add(new(id,id));
                    }
            }
            return new(list.DistinctBy(x => x.Id).OrderBy(x => x.Label).ToArray(),
                list.Count == 0 ? "No accessible properties. Check the selected Google account and property access." : null);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or JsonException or
            InvalidOperationException or KeyNotFoundException or OperationCanceledException or IOException)
        {
            return new([],website ? "Check Analytics Admin API access and reconnect with Analytics permission." :
                "Check Search Console API access and reconnect with Search Console permission.");
        }
    }
}
