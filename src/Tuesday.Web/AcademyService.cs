using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class AcademyService(TuesdayDbContext db, ITenantContext tenant)
{
    public AcademyLesson[] Lessons => AcademyCatalog.For(tenant.Role);
    public IQueryable<AcademyProgress> Mine => db.AcademyProgress.AsNoTracking()
        .Where(p => p.TenantId == tenant.TenantId && p.UserId == tenant.UserId);

    public async Task SaveAsync(string lesson, int? seconds, CancellationToken token)
    {
        if (!tenant.IsResolved || (lesson != "intro" && !Lessons.Any(x => x.Id == lesson))
            || (seconds.HasValue && (lesson != "welcome" || seconds is < 0 or > 385)))
            throw new InvalidOperationException("Unavailable lesson.");
        // The player and a quiz can finish together. Only change the field this request owns.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO academy_progress ("TenantId","UserId","Lesson","Completed","Seconds")
            VALUES ({tenant.TenantId!.Value},{tenant.UserId!.Value},{lesson},{!seconds.HasValue},{seconds ?? 0})
            ON CONFLICT ("TenantId","UserId","Lesson") DO UPDATE SET
              "Completed" = academy_progress."Completed" OR excluded."Completed",
              "Seconds" = CASE WHEN excluded."Completed" THEN academy_progress."Seconds" ELSE excluded."Seconds" END
            """, token);
    }
}

public static class AcademyEndpoints
{
    public static void MapAcademy(this WebApplication app)
    {
        var group = app.MapGroup("/academy").RequireAuthorization("capability:ViewWorkspace").ExcludeFromDescription();
        group.MapGet("/media/{file}", (string file, ITenantContext tenant, HttpContext context) =>
        {
            if (tenant.Role is not (TenantRole.Member or TenantRole.Admin)) return Results.Forbid();
            var mime = file switch
            {
                "welcome.mp4" => "video/mp4", "cover.jpg" => "image/jpeg",
                "english.vtt" => "text/vtt", _ => null
            };
            if (mime is null) return Results.NotFound();
            context.Response.Headers.CacheControl = "private, no-cache";
            return Results.File(Path.Combine(AppContext.BaseDirectory, "TrainingMedia", file), mime, enableRangeProcessing: true);
        });

        group.MapPost("/learn/{action}", async (string action, HttpContext context, IAntiforgery csrf,
            AcademyService academy, HermesExperts hermes, CancellationToken token) =>
        {
            if (!context.Request.HasFormContentType || !await csrf.IsRequestValidAsync(context))
                return Results.BadRequest();
            var form = await context.Request.ReadFormAsync(token);
            if (action == "dismiss")
            {
                await academy.SaveAsync("intro", null, token);
                return Results.Ok();
            }
            var lesson = academy.Lessons.SingleOrDefault(x => x.Id == form["lesson"].ToString());
            if (lesson == null) return Results.NotFound();
            if (action == "resume" && lesson.Id == "welcome" &&
                int.TryParse(form["seconds"], out var seconds) && seconds is >= 0 and <= 385)
            {
                await academy.SaveAsync(lesson.Id, seconds, token);
                return Results.Ok();
            }
            if (action == "answer" && int.TryParse(form["answer"], out var answer) &&
                answer >= 0 && answer < lesson.Options.Length)
            {
                var correct = answer == lesson.Correct;
                if (correct) await academy.SaveAsync(lesson.Id, null, token);
                return Results.Ok(new { correct, lesson.Explanation });
            }
            var question = form["question"].ToString().Trim();
            if (action != "coach" || question.Length is < 3 or > 500) return Results.BadRequest();
            if (!hermes.Ready) return Results.Forbid();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try
            {
                var reply = await hermes.DraftAsync("Academy coach", question, [], timeout.Token,
                    new { lesson.Title, lesson.Summary, lesson.Steps, lesson.Action, lesson.Explanation });
                return Results.Ok(new { reply });
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException
                or System.Text.Json.JsonException or OperationCanceledException)
            {
                return Results.StatusCode(503);
            }
        }).RequireRateLimiting("academy");
    }
}
