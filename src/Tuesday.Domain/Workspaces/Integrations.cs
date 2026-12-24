using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public enum Channel { Gmail, Outlook, WhatsApp, LinkedIn, Facebook, Instagram }
public enum DeliveryState { Review, Sending, Accepted, Cancelled, Rejected, Uncertain, Scheduled, Paused }

public sealed class Delivery : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid Creator { get; init; }
    public Guid? Reviewer { get; set; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Decided { get; set; }
    public Channel Channel { get; init; }
    public string Account { get; init; } = "";
    public string Recipient { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public string Image { get; init; } = "";
    public Guid? DealId { get; init; }
    public Guid? CreativeId { get; init; }
    public int? SourceRevision { get; init; }
    public string? Origin { get; set; }
    public DateTimeOffset? ScheduledAt { get; set; }
    public Guid? ScheduleTokenId { get; set; }
    public int ScheduleRevision { get; set; }
    public DeliveryState State { get; set; }
    public string Result { get; set; } = "";
}

public sealed class LeadReceipt : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public required string EventId { get; init; }
    public Guid DealId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class FollowRule : ITenantOwned
{
    public Guid TenantId { get; init; }
    public Guid Owner { get; set; }
    public bool Enabled { get; set; }
    public Channel Channel { get; set; }
    public string Subject { get; set; } = "";
    public string Template { get; set; } = "";
    public int Revision { get; set; }
}
