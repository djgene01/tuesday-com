using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public enum KnowledgeState { Draft, Approved, Archived }
public sealed class KnowledgeEntry : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid AuthorId { get; init; }
    public Guid? PartnerId { get; set; }
    public string Kind { get; set; } = "";
    public string Product { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Source { get; set; } = "";
    public decimal? Price { get; set; }
    public string Unit { get; set; } = "";
    public string Mime { get; set; } = "";
    public byte[]? Bytes { get; set; }
    public bool AgentUse { get; set; }
    public KnowledgeState State { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset Updated { get; set; }
}
