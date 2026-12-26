using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public sealed class Company : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public required string Name { get; set; }
    public string Summary { get; set; } = "";
}

public sealed class Contact : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid CompanyId { get; init; }
    public required string Name { get; set; }
    public required string Email { get; set; }
}

public sealed class Interaction : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid ContactId { get; init; }
    public Guid AuthorId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public required string Channel { get; init; }
    public required string Note { get; init; }
}

public enum DraftState { Scheduled, Running, Review, Published, Dismissed, Failed, Retried }

public sealed class ExpertTurn : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid OwnerId { get; init; }
    public required string Expert { get; init; }
    public required string Brief { get; init; }
    public string Guidance { get; init; } = "";
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Due { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Started { get; set; }
    public string? Answer { get; set; }
    public DraftState State { get; set; }
    public Guid? PlanId { get; init; }
    public int? PlanRevision { get; init; }
    public Guid? ParentId { get; init; }
    public string? Trigger { get; init; }
    public string? Outcome { get; set; }
    public Guid? PublishedBoard { get; set; }
}
