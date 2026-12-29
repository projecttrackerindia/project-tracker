using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record AiSwitch(bool Enabled, bool Understood = false);
public record DraftRequest(Guid? ProjectId, string? Text, DateOnly? FinishDate);
public record RiskRequest(Guid? ProjectId);
public record HoursRequest(DateOnly? WeekStart);
public record QuestionRequest(string? Question, List<PastQuestion>? Before);

/// <summary>
/// The assistant. Every route here only suggests: tasks, steps, comments and descriptions are saved by the normal routes
/// after a person has looked at them.
/// </summary>
public static class AiEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/ai").RequireAuthorization("member");

        g.MapGet("/status", async (CurrentMember me, AiMeter meter, CancellationToken ct) => Results.Ok(await meter.StatusAsync(me.WorkspaceId, ct)));

        // What would help this person now, by simple rules. It asks nothing of the model and doesn't count as a request.
        g.MapGet("/suggestions", async (CurrentMember me, AiMeter meter, AiAssistant ai, CancellationToken ct) =>
            me.Can(Perm.UseAi) && await meter.StatusAsync(me.WorkspaceId, ct) is { Available: true, Enabled: true, Paused: false, ShareUsed: false } ? Results.Ok(await ai.HintsAsync(ct)) : Results.Ok(Array.Empty<AiHint>()));

        // Off until an owner or admin has read what is sent and agreed to it.
        g.MapPut("/enabled", async (AiSwitch req, CurrentMember me, AppDbContext db, AiMeter meter, AiOptions options, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Settings) is { } no) return no;
            if (req.Enabled && !options.Configured) return Results.Problem("The assistant isn't set up yet.", statusCode: 409, title: "AI_NOT_SET_UP");
            if (req.Enabled && !req.Understood) return Refs.Invalid("understood", "Please confirm that you have read what is sent.");
            var w = await db.Workspaces.FirstAsync(x => x.Id == me.WorkspaceId, ct);
            if (req.Enabled != (w.AiEnabledAt is not null))
            {
                w.AiEnabledAt = req.Enabled ? DateTimeOffset.UtcNow : null;
                audit.Log(me.UserId, req.Enabled ? "assistant.turned_on" : "assistant.turned_off", "Workspace", w.Id, req.Enabled ? "agreed that task data is sent to Anthropic, outside India" : "");
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(await meter.StatusAsync(me.WorkspaceId, ct));
        });

        var ask = g.MapGroup("").RequireRateLimiting("ai").AddEndpointFilter(async (ctx, next) =>
        {
            if (ctx.HttpContext.RequestServices.GetRequiredService<CurrentMember>().Refuse(Perm.UseAi) is { } no) return no;
            try { return await next(ctx); }
            catch (AiException ex) { return Results.Problem(ex.Message, statusCode: ex.Status, title: ex.Code); }
        });

        ask.MapPost("/plan", (DraftRequest req, AiAssistant ai, CancellationToken ct) => DraftAsync(req, false, 3000, ai, ct));
        ask.MapPost("/notes", (DraftRequest req, AiAssistant ai, CancellationToken ct) => DraftAsync(req, true, 20_000, ai, ct));
        ask.MapPost("/day", async (AiAssistant ai, CancellationToken ct) => Results.Ok(await ai.DayAsync(ct)));

        ask.MapPost("/risks", async (RiskRequest req, AiAssistant ai, CancellationToken ct) => await ai.RisksAsync(req.ProjectId, ct) is { } r ? Results.Ok(r) : Results.NotFound());
        ask.MapPost("/hours", async (HoursRequest req, AiAssistant ai, AiFacts facts, CancellationToken ct) =>
        {
            var today = await facts.TodayAsync(ct);
            return Results.Ok(await ai.HoursAsync(WorkCalendar.WeekStart(req.WeekStart is { } w && w <= today && w >= today.AddYears(-1) ? w : today), ct));
        });

        ask.MapPost("/ask", async (QuestionRequest req, AiAssistant ai, CancellationToken ct) =>
        {
            if (Validation.Required(req.Question, "question", "Type a question.") is { } bad) return bad;
            return Results.Ok(await ai.AskAsync(Validation.Clean(req.Question, 1000), [.. (req.Before ?? []).TakeLast(3)], ct));
        });

        ask.MapPost("/week", async (DateOnly? weekStart, CurrentMember me, AiAssistant ai, AiFacts facts, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.SeeReport) is { } no) return no;
            if (!me.IsLeadOrAbove) return Results.Problem("The weekly summary is for leads and admins.", statusCode: 403);
            var today = await facts.TodayAsync(ct);
            var week = WorkCalendar.WeekStart(weekStart is { } w && w <= today && w >= today.AddYears(-2) ? w : today);
            return Results.Ok(await ai.WeekAsync(week, ct));
        });

        ask.MapPost("/tasks/{id:guid}/checklist", (Guid id, CurrentMember me, AppDbContext db, AiAssistant ai, CancellationToken ct) => OnTaskAsync(id, true, me, db, async () => new { steps = await ai.ChecklistAsync(id, ct) }, ct));
        ask.MapPost("/tasks/{id:guid}/description", (Guid id, CurrentMember me, AppDbContext db, AiAssistant ai, CancellationToken ct) => OnTaskAsync(id, true, me, db, async () => new { description = await ai.DescriptionAsync(id, ct) }, ct));
        ask.MapPost("/tasks/{id:guid}/summary", (Guid id, CurrentMember me, AppDbContext db, AiAssistant ai, CancellationToken ct) => OnTaskAsync(id, false, me, db, async () =>
            await db.Comments.AnyAsync(c => c.TaskId == id, ct) ? await ai.ThreadAsync(id, ct) : throw new AiException("There are no comments to summarise yet.", 409), ct));
    }

    private static async Task<IResult> DraftAsync(DraftRequest req, bool notes, int max, AiAssistant ai, CancellationToken ct)
    {
        if (req.ProjectId is not { } project) return Refs.Invalid("projectId", "Pick a project.");
        if (Validation.Required(req.Text, "text", notes ? "Paste your notes first." : "Say what you want to achieve.") is { } bad) return bad;
        if (req.Text!.Length > max) return Refs.Invalid("text", $"That is too long. Please keep it under {max:N0} characters.");
        return await ai.DraftAsync(project, Validation.Clean(req.Text, max), req.FinishDate, notes, ct) is { } d ? Results.Ok(d) : Results.NotFound();
    }

    /// <summary>The task must be one this person can open and, when the suggestion is an edit, change.</summary>
    private static async Task<IResult> OnTaskAsync<T>(Guid id, bool edits, CurrentMember me, AppDbContext db, Func<Task<T>> work, CancellationToken ct)
    {
        var t = await db.Tasks.AsNoTracking().Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return Results.NotFound();
        if (edits && !WorkEndpoints.CanEdit(me, t, t.Project!)) return Results.Problem("Only the assignee, the creator, the project lead or a lead can change this task.", statusCode: 403);
        return Results.Ok(await work());
    }
}
