using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public sealed class ExecutiveLayout : ITenantOwned
{
    public Guid TenantId { get; init; }
    public Guid OwnerId { get; init; }
    public int Days { get; set; } = 30;
    public decimal? Target { get; set; }
    public string Widgets { get; set; } = "performance,forecast,actions,brief,health,campaigns,partners,alerts";
    public TimeOnly? DailyTime { get; set; }
    public DateTimeOffset? NextDue { get; set; }
    public int Revision { get; set; }

    public void Advance(DateTimeOffset now)
    {
        NextDue = null;
        if (DailyTime is not TimeOnly time) return;
        var local = now.ToOffset(TimeSpan.FromHours(2));
        var next = new DateTimeOffset(local.Date + time.ToTimeSpan(), local.Offset);
        NextDue = (next <= now ? next.AddDays(1) : next).ToUniversalTime();
    }
}

public sealed class ExecutiveBrief : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid OwnerId { get; init; }
    public int Days { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public required string Body { get; init; }
    public required string Figures { get; init; }
    public bool Scheduled { get; init; }
}
