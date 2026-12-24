using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record SalesAssumptions(DateOnly Deadline, decimal Price, decimal Cost, decimal Loss,
    decimal Qualification, decimal Close, bool Share, int Revision)
{
    public bool Valid => Deadline.Day == 1 && Price > Cost && Close is > 0 and <= 100 &&
        Qualification is > 0 and <= 100 && Revision >= 0 &&
        new[] { Price,Cost,Loss,Qualification,Close }.All(x =>
            x is >= 0 and <= 999999999999m && x == decimal.Round(x,2));
}

public record MonthlyObjectives(int Months, decimal Customers, decimal Wins, decimal Opportunities, decimal Leads);
public record SalesPath(MonthlyObjectives Targets, decimal Contribution, decimal RequiredGrowth, decimal ExpectedGrowth)
{
    public static SalesPath? Calculate(FreedomData data,SalesAssumptions input)
    {
        if (data.Plan == null || !input.Valid) return null;
        var months = (input.Deadline.Year - data.Today.Year)*12 + input.Deadline.Month - data.Today.Month;
        if (months is < 1 or > 120) return null;
        var income = new FreedomForecast(data.Revenue.Mrr,data.Plan);
        var shortfall = Math.Max(0,data.Plan.Income - income.Available + input.Loss * months);
        var contribution = input.Price - input.Cost;
        var customers = decimal.Ceiling(shortfall / contribution);
        var wins = decimal.Ceiling(customers / months);
        var opportunities = decimal.Ceiling(wins * 100 / input.Close);
        var leads = decimal.Ceiling(opportunities * 100 / input.Qualification);
        return new(new(months,customers,wins,opportunities,leads),contribution,
            decimal.Ceiling(shortfall * 100 / months) / 100,wins * contribution - input.Loss);
    }
}

public sealed class FinancialDirector(TuesdayDbContext db,ITenantContext tenant,FreedomDesk freedom)
{
    public const string Role = "Financial Director";
    public const string Mission = "Build a monthly sales and marketing action plan from the supplied monthlyObjectives counts. " +
        "Use the supplied lead, qualified opportunity and new paying company targets exactly. " +
        "Customers is the total new companies needed across the full horizon. Wins is the monthly target. " +
        "Give weekly actions for Sales and Marketing, one conversion experiment and a review checkpoint. " +
        "If targets are absent, ask the admin to set and share objectives in Financial freedom. " +
        "Never infer private financial amounts or promise results. Take no external action.";

    private Guid Owner => tenant.Role == TenantRole.Admin && tenant.IsResolved && tenant.UserId is Guid id
        ? id : throw new UnauthorizedAccessException();
    private string Key => $"funnel:{Owner:N}";

    public async Task<SalesAssumptions?> Read(CancellationToken ct)
    {
        var key = Key;
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key,ct);
        return row == null ? null : JsonSerializer.Deserialize<SalesAssumptions>(row.ProtectedData)! with { Revision = row.Revision };
    }

    public async Task<MonthlyObjectives?> Shared(CancellationToken ct)
    {
        if (tenant.Role != TenantRole.Admin || await Read(ct) is not { Share:true } input) return null;
        return SalesPath.Calculate(await freedom.Read(ct),input)?.Targets;
    }

    public async Task<string?> Save(SalesAssumptions input,CancellationToken ct)
    {
        var key = Key;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key,ct);
        if ((row?.Revision ?? 0) != input.Revision) return "Settings changed. Reload this page.";
        if (SalesPath.Calculate(await freedom.Read(ct),input) == null)
            return "Check your saved income plan, future target month and conversion rates.";
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value,Provider = key,ProtectedData = "" };
            db.Add(row);
        }
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        row.ProtectedData = JsonSerializer.Serialize(input with { Revision = row.Revision });
        db.Add(AuditEntry.Record(row.TenantId,Owner,"financial.objectives","Integration",key,
            $"revision={row.Revision}, shareCounts={input.Share}"));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return "Could not save the plan. Refresh and retry."; }
        return null;
    }
}
