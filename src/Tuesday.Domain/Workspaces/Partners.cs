using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public sealed class PartnerCompany : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public string Name { get; set; } = "";
    public string Accent { get; set; } = "#176A60";
    public Guid? LogoId { get; set; }
}

public sealed class PartnerLogo : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public required string Mime { get; init; }
    public required byte[] Bytes { get; init; }
}

public sealed class PartnerMember : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid PartnerId { get; init; }
    public Guid UserId { get; init; }
}

public sealed class PartnerCampaign : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid PartnerId { get; init; }
    public Guid CampaignId { get; init; }
}

public sealed class PartnerNote : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid ShareId { get; init; }
    public Guid AuthorId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public required string Body { get; init; }
}

public sealed class PartnerFile : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid PartnerId { get; init; }
    public Guid UploaderId { get; init; }
    public string Name { get; init; } = "";
    public string Mime { get; init; } = "";
    public byte[] Bytes { get; init; } = [];
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
}
