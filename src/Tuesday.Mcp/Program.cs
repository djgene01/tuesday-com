using System.Text;
using System.Text.Json.Nodes;
using Tuesday.Mcp;

// MCP stdio server. stdout carries JSON-RPC only; diagnostics go to stderr.
var baseUrl = Environment.GetEnvironmentVariable("TUESDAY_BASE_URL") ?? "http://127.0.0.1:5205";
var token = Environment.GetEnvironmentVariable("TUESDAY_MCP_TOKEN") ?? Environment.GetEnvironmentVariable("TUESDAY_API_TOKEN");
if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var site) || site.UserInfo != "" || site.Query != "" || site.Fragment != "" ||
    !(site.Scheme == "https" || site.Scheme == "http" && site.IsLoopback))
{
    Console.Error.WriteLine("Use an HTTPS TUESDAY_BASE_URL or a loopback HTTP development URL.");
    return 2;
}

if (string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine(
        "Set TUESDAY_MCP_TOKEN for the portal or TUESDAY_API_TOKEN for legacy boards "
        + "in the MCP server's env block.");
    return 2;
}

bool remote = token.StartsWith("tmr_", StringComparison.Ordinal) || token.StartsWith("tmw_", StringComparison.Ordinal);
using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
{
    BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
    Timeout = TimeSpan.FromSeconds(110)
};
client.DefaultRequestHeaders.Authorization = new("Bearer", token);
client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
using var api = new HttpTuesdayApi(baseUrl, token);
var protocol = new McpProtocol(api);

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);

using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
var output = Console.OpenStandardOutput();

while (await input.ReadLineAsync() is { } line)
{
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }

    JsonNode? message;

    try
    {
        message = JsonNode.Parse(line);
    }
    catch (Exception exception)
    {
        await WriteAsync(output, new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = null,
            ["error"] = new JsonObject { ["code"] = -32700, ["message"] = $"Parse error: {exception.Message}" }
        });

        continue;
    }

    var response = remote ? await ForwardAsync(client, message) : await protocol.HandleAsync(message, CancellationToken.None);

    // Notifications have no id and must not be answered.
    if (response is not null)
    {
        await WriteAsync(output, response);
    }
}

return 0;

static async Task WriteAsync(Stream output, JsonNode response)
{
    var bytes = Encoding.UTF8.GetBytes(response.ToJsonString() + "\n");
    await output.WriteAsync(bytes);
    await output.FlushAsync();
}

static async Task<JsonNode?> ForwardAsync(HttpClient client, JsonNode? request)
{
    string failure;
    try
    {
        using var payload = new StringContent(request?.ToJsonString() ?? "null", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("api/v1/mcp", payload);
        if (response.StatusCode == System.Net.HttpStatusCode.Accepted) return null;
        if (response.IsSuccessStatusCode)
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync());
        }
        failure = $"Tuesday HTTP {(int)response.StatusCode}. Check TUESDAY_BASE_URL, MCP token, admin role and rate limit.";
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
    {
        failure = "Tuesday connection failed. Check the server and verify state before retrying a write.";
    }
    if (request is not JsonObject rpc || !rpc.ContainsKey("id")) return null;
    return new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = rpc["id"]?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = -32000, ["message"] = failure }
    };
}
