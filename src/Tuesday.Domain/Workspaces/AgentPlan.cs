using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public enum Frequency { Manual, Daily, Weekly }

public sealed class AgentPlan : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid OwnerId { get; init; }
    public required string Expert { get; init; }
    public string Mission { get; set; } = "";
    public string Knowledge { get; set; } = "";
    public Frequency Frequency { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly Time { get; set; }
    public bool Campaigns { get; set; }
    public bool Pipeline { get; set; }
    public bool Copy { get; set; }
    public string Handoff { get; set; } = "";
    public bool Paused { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset? NextDue { get; private set; }

    public void Advance(DateTimeOffset now)
    {
        NextDue = null;
        if (Paused || Frequency == Frequency.Manual) return;
        var local = now.ToOffset(TimeSpan.FromHours(2));
        var candidate = new DateTimeOffset(local.Date + Time.ToTimeSpan(), local.Offset);
        if (Frequency == Frequency.Weekly)
            candidate = candidate.AddDays(((int)Day - (int)local.DayOfWeek + 7) % 7);
        if (candidate <= local) candidate = candidate.AddDays(Frequency == Frequency.Weekly ? 7 : 1);
        NextDue = candidate.ToUniversalTime();
    }
}
