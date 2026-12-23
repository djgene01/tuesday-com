using Tuesday.Domain.Tenancy;

namespace Tuesday.Infrastructure.Persistence;

public sealed class AcademyProgress : ITenantOwned
{
    public Guid TenantId { get; init; }
    public Guid UserId { get; init; }
    public required string Lesson { get; init; }
    public bool Completed { get; set; }
    public int Seconds { get; set; }
}
