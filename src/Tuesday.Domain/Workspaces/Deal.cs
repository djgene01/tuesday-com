using System.ComponentModel.DataAnnotations.Schema;
using Tuesday.Domain.Tenancy;

namespace Tuesday.Domain.Workspaces;

public enum SalesStage { Discovery, Qualified, Proposal, Negotiation, Won, Lost }

public sealed class Deal : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid CompanyId { get; init; }
    public Guid? CampaignId { get; set; }
    public Guid? PartnerId { get; set; }
    public decimal? DirectCost { get; set; }
    public Guid? ContactId { get; set; }
    public string Name { get; set; } = "";
    public decimal Value { get; set; }
    public DateOnly CloseDate { get; set; }
    public DateOnly? FollowUp { get; set; }
    public string NextStep { get; set; } = "";
    public SalesStage Stage { get; private set; }
    public int Revision { get; private set; }
    public DateOnly? Closed { get; private set; }

    [NotMapped] public bool Open => Stage is not (SalesStage.Won or SalesStage.Lost);
    [NotMapped] public decimal Forecast => Open ? Value * Probability(Stage) / 100m : 0m;
    public static int Probability(SalesStage stage) => stage switch
    {
        SalesStage.Discovery => 10, SalesStage.Qualified => 30, SalesStage.Proposal => 60,
        SalesStage.Negotiation => 80, SalesStage.Won => 100, SalesStage.Lost => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    public void SaveStage(SalesStage stage, DateOnly today)
    {
        if (!Enum.IsDefined(stage)) throw new ArgumentOutOfRangeException(nameof(stage));
        if (Stage != stage)
        {
            Stage = stage;
            Closed = Open ? null : today;
        }
        Revision++;
    }
}

public sealed class DealEvent : ITenantOwned
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TenantId { get; init; }
    public Guid DealId { get; init; }
    public Guid ActorId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public required string Summary { get; init; }
}
