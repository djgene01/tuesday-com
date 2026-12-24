using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tuesday.Web.Mcp;

public sealed partial class MainAgent
{
    private static readonly string Release = typeof(MainAgent).Assembly.GetName().Version!.ToString(3);
    private static readonly ConcurrentDictionary<bool,string> Catalogs = new();
    private string Catalog => Catalogs.GetOrAdd(manage,_ =>
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { Release,
            schemas = tools.Values.OrderBy(x => x.Name).Select(t => t.Schema()) },Json);
        return Convert.ToHexString(SHA256.HashData(payload))[..24];
    });

    // Deployments replace the process. Reconnecting clients receive one invalidation per catalogue.
    private async Task Events(HttpContext http)
    {
        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        var previous = http.Request.Headers["Last-Event-ID"].ToString();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct,
            http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        stop.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await response.WriteAsync("retry: 5000\n\n",stop.Token);
            if (previous != Catalog)
                await response.WriteAsync($"id: {Catalog}\nevent: message\ndata: {{\"jsonrpc\":\"2.0\",\"method\":\"notifications/tools/list_changed\"}}\n\n",stop.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
            do
            {
                await response.WriteAsync(": keepalive\n\n",stop.Token);
                await response.Body.FlushAsync(stop.Token);
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
