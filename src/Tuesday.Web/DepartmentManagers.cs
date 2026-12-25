using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record ManagerAttempt(DateOnly Day, Guid TaskId, string Kind, Guid Target, string Name, string Reason, string Result);
public record ManagerPolicy(string Channel, bool Sales, int Revision, Guid[] Excluded, ManagerAttempt[] History);
public record ManagerChoice(Guid Id, int Revision, string Name, string Reason);

public sealed class DepartmentManagers(TuesdayDbContext db, ITenantContext tenant, ExecutionDesk desk, ExecutionActions actions)
{
    private Guid Owner => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid user
        ? user : throw new UnauthorizedAccessException();
    private string Key => "managers:" + Owner.ToString("N");
    private const string Changed = "Settings changed. Refresh and try again.";

    public async Task<ManagerPolicy> Read(CancellationToken ct)
    {
        var key = Key;
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == key,ct);
        return row == null ? new("Off",false,0,[],[]) :
            JsonSerializer.Deserialize<ManagerPolicy>(row.ProtectedData)! with { Revision = row.Revision };
    }

    private async Task<bool> Save(ManagerPolicy settings,string action,string detail,CancellationToken ct)
    {
        var key = Key;
        var row = new IntegrationSetting { TenantId = tenant.TenantId!.Value, Provider = key,
            Revision = settings.Revision, ProtectedData = "" };
        if (settings.Revision == 0) db.Add(row);
        else db.Attach(row);
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        row.ProtectedData = JsonSerializer.Serialize(settings);
        db.Add(AuditEntry.Record(row.TenantId,Owner,"managers." + action,"Integration",key,detail));
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException) when (action == "configure") { db.ChangeTracker.Clear(); return false; }
        finally { db.Entry(row).State = EntityState.Detached; }
    }

    public async Task<string?> Configure(string channel,bool sales,int revision,CancellationToken ct)
    {
        if (channel is not ("Off" or "LinkedIn" or "Facebook" or "Email")) return "Select a supported channel.";
        var policy = await Read(ct);
        if (policy.Revision != revision) return Changed;
        var plan = await desk.Read(ct);
        var excluded = plan.Items.Where(x => policy.Excluded.Contains(x.Id) ||
            (x.Kind == "Sales" ? !policy.Sales : policy.Channel != channel)).Select(x => x.Id).ToArray();
        return await Save(policy with { Channel = channel, Sales = sales, Excluded = excluded },
            "configure",$"marketing={channel}, sales={sales}",ct) ? null : Changed;
    }

    public async Task<ManagerChoice?> Select(string kind,string channel,CancellationToken ct)
    {
        _ = Owner;
        if (kind == "Sales")
        {
            var best = (await SalesDirector.Report(db,false)).Priorities
                .Where(x => !x.Blocked && x.FollowUp == null)
                .OrderByDescending(x => x.Score).ThenBy(x => x.CloseDate).ThenBy(x => x.Id).FirstOrDefault();
            return best == null ? null : new(best.Id,best.Revision,best.Name,
                $"Sales score {best.Score} · closes {best.CloseDate:dd MMM} · no follow-up");
        }
        var today = SalesBook.Today;
        var campaigns = await db.Set<Campaign>().AsNoTracking().Where(x => x.Start <= today && x.End >= today &&
            x.Brief.Trim() != "" && !db.Set<Creative>().Any(c => c.CampaignId == x.Id && c.Channel == channel &&
                (c.State != CreativeState.Published || c.Day >= today.AddDays(-6)))).ToListAsync(ct);
        foreach (var c in campaigns.OrderByDescending(x => x.Clicks > 0 ? (decimal)x.Leads/x.Clicks : 0)
            .ThenByDescending(x => x.Leads).ThenBy(x => x.End).ThenBy(x => x.Id))
            if (await ProductLaunches.SourceCurrent(db,c.Id))
                return new(c.Id,c.Revision,c.Name,$"{channel} · {c.Leads} leads from {c.Clicks} clicks · clear calendar");
        return null;
    }

    public async Task Run(CancellationToken ct)
    {
        var today = SalesBook.Today;
        foreach (var kind in new[] { "Sales","Marketing" })
        {
            var policy = await Read(ct);
            if (kind == "Sales" ? !policy.Sales : policy.Channel == "Off") continue;
            if (policy.History.Any(x => x.Kind == kind && x.Day == today)) continue;
            var item = (await desk.Read(ct)).Items.Where(x => x.Kind == kind && x.Owner == kind + " Director" &&
                x.State == "Open" && x.Revision == 1 && x.Output == null && x.Due >= today && !policy.Excluded.Contains(x.Id) &&
                !policy.History.Any(h => h.TaskId == x.Id)).OrderBy(x => x.Due).FirstOrDefault();
            if (item == null) continue;
            var controls = await CompanyControls.ReadAsync(db);
            if (controls.HoldPlans || controls.HoldFollowUps || controls.HoldBriefs) return;
            var target = await Select(kind,policy.Channel,ct);
            if (target == null) continue;
            var attempt = new ManagerAttempt(today,item.Id,kind,target.Id,target.Name,target.Reason,
                "Reserved · check the task before manual retry");
            var reserved = policy with { History = [attempt,..policy.History.Take(59)] };
            if (!await Save(reserved,"reserve",$"{kind} task={item.Id} target={target.Id}",ct)) return;
            async Task<bool> Allowed() => (await Read(ct)).Revision == policy.Revision + 1 &&
                !(await CompanyControls.ReadAsync(db)).HoldBriefs &&
                await db.Memberships.AnyAsync(x => x.UserId == Owner && x.Role == TenantRole.Admin,ct);
            if (!await Allowed()) return;
            var issue = kind == "Sales"
                ? await actions.Follow(item.Id,item.Revision,target.Id,target.Revision,ct)
                : await actions.Draft(item.Id,item.Revision,target.Id,policy.Channel,ct,Allowed,target.Revision);
            db.ChangeTracker.Clear();
            var result = issue ?? (kind == "Sales" ? $"Follow-up set for {item.Due:dd MMM yyyy}" : "Draft created");
            var current = await Read(ct);
            var history = current.History.Select(h => h.TaskId == item.Id ? h with { Result = result } : h).ToArray();
            await Save(current with { History = history },"result",$"task={item.Id} success={issue == null}",ct);
        }
    }
}
