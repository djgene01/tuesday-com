using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Tuesday.Web;

public sealed record AnalyticsFeed(Guid Owner, Guid Campaign, string Stream, string Account, string Filter,
    string Credential, string Status = "Waiting for first collection", DateOnly? Alert = null, SearchSnapshot? Keywords = null, string? GoogleSubject = null)
{
    public string Source => "Auto " + Stream + " " + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Account + "\n" + Filter)))[..12];
}

public sealed partial class AnalyticsReader(HttpClient http)
{
    private async Task<JsonElement> Fetch(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(null, null, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    public async Task<string> GoogleToken(string credential, CancellationToken ct)
    {
        const string endpoint = "https://oauth2.googleapis.com/token";
        var key = JsonSerializer.Deserialize<JsonElement>(credential);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(key.GetProperty("private_key").GetString());
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        static string Encode(object value) => WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(value));
        var body = Encode(new { alg = "RS256", typ = "JWT" }) + "." + Encode(new
        {
            iss = key.GetProperty("client_email").GetString(), aud = endpoint, iat = now, exp = now + 3600,
            scope = "https://www.googleapis.com/auth/analytics.readonly https://www.googleapis.com/auth/webmasters.readonly"
        });
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(body), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string,string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = body + "." + WebEncoders.Base64UrlEncode(signature)
            })
        };
        return (await Fetch(req, ct)).GetProperty("access_token").GetString()!;
    }

    public async Task<SearchSnapshot> Keywords(AnalyticsFeed feed, DateOnly start, DateOnly end, string token, CancellationToken ct)
    {
        if (feed.Stream != "Search" || end < start) throw new ArgumentException("Invalid search window.");
        var id = Uri.EscapeDataString(feed.Account);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://www.googleapis.com/webmasters/v3/sites/{id}/searchAnalytics/query");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",token);
        request.Content = JsonContent.Create(new {
            startDate = start.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            endDate = end.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            dataState = "final", dimensions = new[] { "query" }, rowLimit = 1000,
            dimensionFilterGroups = new[] { new { filters = new[] {
                new { dimension = "page", @operator = "equals", expression = feed.Filter } } } }
        });
        var json = await Fetch(request,ct);
        if (!json.TryGetProperty("rows",out var rows)) return new(start,end,[]);
        var terms = new List<SearchTerm>();
        foreach (var row in rows.EnumerateArray())
        {
            var query = row.GetProperty("keys")[0].GetString()?.Trim();
            var views = row.GetProperty("impressions").GetInt64();
            var clicks = row.GetProperty("clicks").GetInt64();
            var position = row.GetProperty("position").GetDecimal();
            if (string.IsNullOrEmpty(query) || query.Length > 160 || query.Any(char.IsControl) ||
                views <= 0 || clicks < 0 || clicks > views || position < 1) continue;
            terms.Add(new(query,views,clicks,Math.Round(position,1)));
        }
        return new(start,end,terms.OrderByDescending(x => x.Views).Take(100).ToArray());
    }

    public async Task<(int Volume, int Responses)?> Read(AnalyticsFeed feed, DateOnly day,
        string token, string version, CancellationToken ct)
    {
        var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var id = Uri.EscapeDataString(feed.Account);
        async Task<JsonElement> Query(string url, object? payload = null)
        {
            using var req = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, url);
            if (payload != null) req.Content = JsonContent.Create(payload);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (feed.Stream == "LinkedIn")
            {
                req.Headers.Add("LinkedIn-Version", version);
                req.Headers.Add("X-Restli-Protocol-Version", "2.0.0");
            }
            return await Fetch(req, ct);
        }
        if (feed.Stream == "Website")
        {
            async Task<int?> Count(string metric, bool leads)
            {
                var filters = new List<object>();
                void Filter(string fieldName, string value) => filters.Add(new { filter = new
                    { fieldName, stringFilter = new { matchType = "EXACT", value, caseSensitive = true } } });
                Filter("sessionCampaignName", feed.Filter);
                if (leads) Filter("eventName", "generate_lead");
                var json = await Query($"https://analyticsdata.googleapis.com/v1beta/properties/{id}:runReport",
                    new { dateRanges = new[] { new { startDate = date, endDate = date } },
                        metrics = new[] { new { name = metric } }, dimensionFilter = new { andGroup = new { expressions = filters } } });
                if (json.TryGetProperty("metadata", out var meta) && meta.TryGetProperty("subjectToThresholding", out var threshold)
                    && threshold.GetBoolean()) throw new InvalidDataException();
                if (!json.TryGetProperty("rows", out var rows) || rows.GetArrayLength() == 0) return null;
                return int.Parse(rows[0].GetProperty("metricValues")[0].GetProperty("value").GetString()!, CultureInfo.InvariantCulture);
            }
            var sessions = await Count("sessions", false);
            if (!sessions.HasValue) return null;
            return (sessions.Value, await Count("eventCount", true) ?? 0);
        }
        if (feed.Stream == "Search")
        {
            var json = await Query($"https://www.googleapis.com/webmasters/v3/sites/{id}/searchAnalytics/query",
                new { startDate = date, endDate = date, dataState = "final",
                    dimensionFilterGroups = new[] { new { filters = new[] { new { dimension = "page", @operator = "equals", expression = feed.Filter } } } } });
            if (!json.TryGetProperty("rows", out var rows) || rows.GetArrayLength() == 0) return null;
            return (rows[0].GetProperty("impressions").GetInt32(), rows[0].GetProperty("clicks").GetInt32());
        }
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        if (feed.Stream == "LinkedIn")
        {
            var json = await Query($"https://api.linkedin.com/rest/organizationalEntityShareStatistics?q=organizationalEntity&organizationalEntity={id}&timeIntervals=(timeRange:(start:{start*1000},end:{(start+86400)*1000}),timeGranularityType:DAY)");
            var rows = json.GetProperty("elements");
            if (rows.GetArrayLength() != 1) return null;
            var counts = rows[0].GetProperty("totalShareStatistics");
            int Value(string name) => counts.GetProperty(name).GetInt32();
            return (Value("impressionCount"), checked(Value("clickCount")+Value("likeCount")+Value("commentCount")+Value("shareCount")));
        }
        var instagram = feed.Stream == "Instagram";
        var metrics = instagram ? "views,total_interactions&metric_type=total_value" : "page_media_view,page_post_engagements";
        var result = await Query($"https://graph.facebook.com/{version}/{id}/insights?period=day&since={start}&until={start+86400}&metric={metrics}");
        int? Metric(string name)
        {
            var entry = result.GetProperty("data").EnumerateArray().SingleOrDefault(x => x.GetProperty("name").GetString() == name);
            if (entry.ValueKind == JsonValueKind.Undefined) return null;
            if (instagram) return entry.GetProperty("total_value").GetProperty("value").GetInt32();
            var values = entry.GetProperty("values");
            return values.GetArrayLength() == 1 ? values[0].GetProperty("value").GetInt32() : null;
        }
        return Metric(instagram ? "views" : "page_media_view") is int v &&
            Metric(instagram ? "total_interactions" : "page_post_engagements") is int r ? (v,r) : null;
    }
}
