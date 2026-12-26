using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class VisualDesk(TuesdayDbContext db, ITenantContext tenant, HermesExperts hermes, IHttpClientFactory clients)
{
    public static readonly string[] Shapes = ["square", "landscape", "portrait"];
    public static readonly string[] Qualities = ["low", "medium", "high"];
    public static readonly Dictionary<string, string> Directions = new()
    {
        ["Social Media Manager"] = "Use a strong focal point and clear mobile composition.",
        ["Marketing Director"] = "Create a polished campaign hero with a distinct visual concept.",
        ["Brand Guardian"] = "Keep brand colours and visual identity consistent with the brief.",
        ["Content editor"] = "Use an editorial illustration suitable for printed or digital documents.",
        ["SEO specialist"] = "Design a relevant article cover with a clear subject at thumbnail size.",
        ["Campaign strategist"] = "Illustrate the campaign benefit for the intended audience.",
        ["Social strategist"] = "Create a striking social graphic with room for overlay copy.",
        ["Executive Assistant"] = "Design a clean report or presentation visual. Never invent figures."
    };
    public IQueryable<MarketingVisual> Mine => db.Set<MarketingVisual>()
        .Where(v => tenant.Role == TenantRole.Admin && v.OwnerId == tenant.UserId);

    public Task<CreativeImage?> FileAsync(Guid id, CancellationToken ct) =>
        db.Set<CreativeImage>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id &&
            Mine.Any(v => v.Id == a.Id && v.State == VisualState.Ready), ct);

    public static IEnumerable<string> Agents(HermesCatalog? catalog) => Directions.Keys.Concat(
        catalog?.Agents.Where(a => !HermesExperts.Roles.ContainsKey(a.Name)).Select(a => a.Name) ?? []);

    public async Task<(MarketingVisual? Job, string? Error)> QueueAsync(string agent, string prompt, string shape,
        string quality, Guid? post, Guid? turn, CancellationToken ct)
    {
        if (!hermes.CanConnect || !hermes.Ready) return (null, "Check your ChatGPT connection and company Hermes settings.");
        if (!Shapes.Contains(shape) || !Qualities.Contains(quality) || string.IsNullOrWhiteSpace(prompt) ||
            prompt.Length > 3000 || string.IsNullOrWhiteSpace(agent) || agent.Length > 60) return (null, "Choose a format and enter a brief of up to 3,000 characters.");
        if (post != null && !await db.Set<Creative>().AnyAsync(x => x.Id == post, ct) ||
            turn != null && !await db.Set<ExpertTurn>().AnyAsync(x => x.Id == turn && x.OwnerId == tenant.UserId, ct))
            return (null, "The source is unavailable.");
        var catalog = await hermes.CatalogAsync(ct);
        if (catalog?.CodexConnected != true) return (null, "Connect your ChatGPT subscription before generating images.");
        if (!Agents(catalog).Contains(agent)) return (null, "Choose a marketing expert or one of your custom agents.");
        var job = new MarketingVisual
        {
            TenantId = tenant.TenantId!.Value, OwnerId = tenant.UserId!.Value, Agent = agent, Prompt = prompt.Trim(),
            Shape = shape, Quality = quality, PostId = post, TurnId = turn
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        return (job, null);
    }

    public async Task RunAsync(Guid id, CancellationToken ct)
    {
        var job = await db.Set<MarketingVisual>().SingleOrDefaultAsync(v => v.Id == id && v.OwnerId == tenant.UserId, ct);
        if (job == null) return;
        if (job.State == VisualState.Generating && job.Started < DateTimeOffset.UtcNow.AddMinutes(-10))
        {
            job.State = VisualState.Failed;
            job.Error = "Generation was interrupted. Check usage before requesting another image.";
            await db.SaveChangesAsync(ct);
            return;
        }
        if (job.State != VisualState.Queued) return;
        job.State = VisualState.Generating;
        job.Started = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        try
        {
            if (!hermes.CanConnect || !hermes.Ready) throw new InvalidOperationException();
            var catalog = await hermes.CatalogAsync(ct);
            if (catalog?.CodexConnected != true || !Agents(catalog).Contains(job.Agent)) throw new InvalidOperationException();
            var direction = Directions.GetValueOrDefault(job.Agent) ??
                catalog.Agents.Single(x => x.Name == job.Agent).Instructions;
            var brief = $"Art direction by {job.Agent}. {direction} Create one finished image. " +
                $"Use a {job.Shape} layout. No added lettering or logos unless requested. Visual brief: {job.Prompt}";
            using var client = clients.CreateClient("codex-images");
            var image = await hermes.RenderAsync(client, brief, job.Shape, job.Quality, ct);
            db.Add(new CreativeImage { Id = job.Id, TenantId = job.TenantId, Mime = image.Mime, Bytes = image.Bytes });
            job.State = VisualState.Ready;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException
            or System.Text.Json.JsonException or KeyNotFoundException or FormatException)
        {
            job.State = VisualState.Failed;
            job.Error = "Codex could not finish this image. Check your account, model access and usage limits. If another run is active, wait for it to finish.";
        }
        await db.SaveChangesAsync(ct);
    }
}

// Independent from the text queue. A slow generation must not block scheduled reports.
public sealed class VisualWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<VisualWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(6));
        var pulse = pulses.Register("Image generation", timer.Period);
        while (await timer.WaitForNextTickAsync(token))
        {
            pulse.Tick();
            foreach (var section in config.GetSection("Hermes:Tenants").GetChildren())
            {
                if (!Guid.TryParse(section.Key, out var tenant)) continue;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var services = scope.ServiceProvider;
                    var db = services.GetRequiredService<TuesdayDbContext>();
                    var stale = DateTimeOffset.UtcNow.AddMinutes(-10);
                    var next = await db.Set<MarketingVisual>().IgnoreQueryFilters().AsNoTracking()
                        .Where(v => v.TenantId == tenant && (v.State == VisualState.Queued ||
                            v.State == VisualState.Generating && v.Started < stale))
                        .OrderBy(v => v.Created).Select(v => new { v.Id, v.OwnerId }).FirstOrDefaultAsync(token);
                    if (next == null) continue;
                    var role = await db.Memberships.AsNoTracking().IgnoreQueryFilters()
                        .Where(m => m.TenantId == tenant && m.UserId == next.OwnerId)
                        .Select(m => (TenantRole?)m.Role).SingleOrDefaultAsync(token);
                    services.GetRequiredService<ITenantContextSetter>().Resolve(tenant, next.OwnerId, role ?? TenantRole.Guest);
                    await services.GetRequiredService<VisualDesk>().RunAsync(next.Id, token);
                }
                catch (DbUpdateConcurrencyException) { /* Another worker claimed this job. */ }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    log.LogWarning("Image queue check failed for {Tenant}: {Kind}", tenant, ex.GetType().Name);
                }
            }
        }
    }
}
