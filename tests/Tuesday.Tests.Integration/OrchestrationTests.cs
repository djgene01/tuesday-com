using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class OrchestrationTests
{
    private sealed class Model : HttpMessageHandler
    {
        public int Calls;
        public List<string> Requests = [];
        public bool Broken = false;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/v1/toolsets")
                return new() { Content = JsonContent.Create(new { data = Array.Empty<object>() }) };
            Assert.Equal("/v1/chat/completions",request.RequestUri!.AbsolutePath);
            Calls++;
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            var content = Broken ? "" : "Director note " + Calls;
            return new() { Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } }) };
        }
    }

    private readonly TenantContext tenant = new();
    private readonly Guid company = Guid.NewGuid(), user = Guid.NewGuid();
    private readonly Model model = new();
    private readonly TuesdayDbContext db;
    private readonly BusinessOrchestrator desk;
    private readonly FinancialDirector finance;
    private readonly FreedomDesk freedom;
    private readonly ExecutiveDesk exec;

    public OrchestrationTests()
    {
        tenant.Resolve(company,user,TenantRole.Admin);
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,tenant);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            [$"Hermes:Tenants:{company}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{company}:ApiKey"] = "test",
            [$"Integrations:Tenants:{company}:Facebook:Account"] = "12345",
            [$"Integrations:Tenants:{company}:Facebook:Token"] = "test",
            [$"Integrations:Tenants:{company}:Facebook:Version"] = "v23.0",
            [$"Integrations:Tenants:{company}:Facebook:Enabled"] = "true"
        }).Build();
        var client = new HttpClient(model);

        var hermes = new HermesExperts(client,cfg,tenant);
        exec = new ExecutiveDesk(db,tenant,hermes);
        freedom = new FreedomDesk(db,tenant,new CustomerDesk(db,tenant));
        finance = new FinancialDirector(db,tenant,freedom);
        desk = new BusinessOrchestrator(db,tenant,finance,exec,hermes);
        db.Add(Membership.Create(company,user,TenantRole.Admin));
    }


    private static DateTimeOffset Now => new(SalesBook.Today.ToDateTime(new TimeOnly(8,5)),TimeSpan.FromHours(2));

    [Fact]
    public async Task CoordinateSharedTargetsAndPassNotesForwardOnce()
    {
        Assert.Null(await freedom.Save(new(17321,0,0,0,0,0,0,0),default));
        var next = SalesBook.Today.AddMonths(6);
        Assert.Null(await finance.Save(new(new DateOnly(next.Year,next.Month,1),500,100,0,20,25,true,0),default));
        Assert.Null(await desk.Configure(0,"Daily",false,true,default));
        await desk.Run(Now.AddMinutes(-10),default);
        Assert.Empty(model.Requests);
        await desk.Run(Now,default);
        await desk.Run(Now,default);
        var run = Assert.Single((await desk.Settings(default)).Runs);
        Assert.Equal("Ready",run.State);
        Assert.Equal(4,run.Attempts);
        Assert.Equal(new[] { "Financial Director","Marketing Director","Sales Director","Growth Director","Executive Assistant" },
            run.Notes.Select(x => x.Role));
        Assert.Contains("Director note 1",model.Requests[1]);
        Assert.Contains("Director note 2",model.Requests[2]);
        Assert.Contains("Director note 3",model.Requests[3]);
        Assert.Contains("Growth Director",model.Requests[3]);
        Assert.All(model.Requests,x => Assert.DoesNotContain("17321",x));
        Assert.Empty(db.Set<Delivery>());
        Assert.Empty(db.Set<Creative>());
    }

    [Fact]
    public async Task ManualQueueRequiresConfirmationAndSkipsPrivateTargets()
    {
        Assert.NotNull(await desk.Configure(0,"Manual",true,false,default));
        Assert.Null(await desk.Configure(0,"Manual",true,true,default));
        Assert.NotNull(await desk.Configure(0,"Daily",false,true,default));
        await desk.Run(Now,default);
        Assert.Equal(3,model.Calls);
        Assert.DoesNotContain("Financial Director",model.Requests[0]);
        var settings = await desk.Settings(default);
        Assert.NotNull(await desk.Configure(settings.Revision,"Manual",true,true,default));
        tenant.Clear();
        tenant.Resolve(company,Guid.NewGuid(),TenantRole.Admin);
        Assert.Empty((await desk.Settings(default)).Runs);
        tenant.Clear();
        tenant.Resolve(company,user,TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => desk.Settings(default));
    }

    [Fact]
    public async Task PauseAndBudgetAreAppliedBeforeEachAttempt()
    {
        Assert.True(await exec.SetControlsAsync(new CompanyControls(TextRate:2,Budget:3,HoldPlans:true)));
        Assert.Null(await desk.Configure(0,"Daily",false,true,default));
        await desk.Run(Now,default);
        Assert.Empty(model.Requests);
        Assert.True(await exec.SetControlsAsync(new CompanyControls(TextRate:2,Budget:3,Revision:1)));
        await desk.Run(Now,default);
        Assert.Single(model.Requests);
        var result = Assert.Single((await desk.Settings(default)).Runs);
        Assert.Equal("Stopped",result.State);
        Assert.Contains("budget",result.Issue);
        Assert.Equal(2m,(await exec.CeoAsync(await exec.ReportAsync(30))).EstimatedCost);
    }

    [Fact]
    public async Task RevokedAdminCannotRunQueuedReview()
    {
        Assert.Null(await desk.Configure(0,"Manual",true,true,default));
        db.Remove(await db.Memberships.SingleAsync());
        await db.SaveChangesAsync();
        await desk.Run(Now,default);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task FailedGenerationDoesNotReplayOrRunDownstream()
    {
        model.Broken = true;
        Assert.Null(await desk.Configure(0,"Manual",true,true,default));
        await desk.Run(Now,default);
        await desk.Run(Now,default);
        Assert.Single(model.Requests);
        var run = Assert.Single((await desk.Settings(default)).Runs);
        Assert.Equal("Stopped",run.State);
        Assert.Empty(run.Notes);
    }
}
