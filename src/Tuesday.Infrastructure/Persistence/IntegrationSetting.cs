using Tuesday.Domain.Tenancy;

namespace Tuesday.Infrastructure.Persistence;

public sealed class IntegrationSetting : ITenantOwned
{
    public Guid TenantId { get; init; }
    public required string Provider { get; init; }
    public required string ProtectedData { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset Updated { get; set; }
}
