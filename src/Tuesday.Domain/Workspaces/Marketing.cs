using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public sealed class Campaign : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public string Name { get; set; } = "";
    public string Brief { get; set; } = "";
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public decimal Budget { get; set; }
    public decimal Spend { get; set; }
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public int Leads { get; set; }
    public int Revision { get; set; }
}

public enum CreativeState { Draft, Review, Changes, Approved, Published, Publishing, Uncertain }

public sealed class Creative : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid CampaignId { get; set; }
    public string Title { get; set; } = "";
    public string Copy { get; set; } = "";
    public string Channel { get; set; } = "";
    public DateOnly Day { get; set; }
    public TimeOnly Time { get; set; }
    public Guid? AssetId { get; set; }
    public Guid? RequestedBy { get; set; }
    public Guid? ReviewerId { get; set; }
    public CreativeState State { get; set; }
    public string Feedback { get; set; } = "";
    public int Revision { get; set; }
}

public sealed class CreativeImage : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public required string Mime { get; init; }
    public required byte[] Bytes { get; init; }
}

public sealed class CreativeReview : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid CreativeId { get; init; }
    public string Title { get; init; } = "";
    public string Copy { get; init; } = "";
    public string Channel { get; init; } = "";
    public DateOnly Day { get; init; }
    public TimeOnly Time { get; init; }
    public Guid? ReviewerId { get; init; }
    public Guid? AssetId { get; init; }
    public Guid ActorId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public int Revision { get; init; }
    public CreativeState State { get; init; }
    public string Note { get; init; } = "";
}

public enum VisualState { Queued, Generating, Ready, Failed }

public sealed class MarketingVisual : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid OwnerId { get; init; }
    public required string Agent { get; init; }
    public required string Prompt { get; init; }
    public required string Shape { get; init; }
    public required string Quality { get; init; }
    public Guid? PostId { get; init; }
    public Guid? TurnId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Started { get; set; }
    public VisualState State { get; set; }
    public string? Error { get; set; }
}

public sealed class CampaignDay : ITenantOwned
{
    public Guid TenantId { get; init; }
    public Guid CampaignId { get; init; }
    public DateOnly Day { get; init; }
    public string Stream { get; init; } = "";
    public string Source { get; set; } = "";
    public int Volume { get; set; }
    public int Responses { get; set; }
    public int Revision { get; set; }
}
