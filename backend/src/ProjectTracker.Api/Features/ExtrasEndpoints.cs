using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;
using TaskStatus = ProjectTracker.Api.Domain.TaskStatus;

namespace ProjectTracker.Api.Features;

public record ImportRequest(string Csv);

/// <summary>Search in the top bar, a sample project for empty workspaces, CSV export and import.</summary>
public static class ExtrasEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");

        // Every word has to match. What starts with the words comes first, open work before finished work. The totals are for "See all".
        g.MapGet("/search", async (string q, CurrentMember me, AppDbContext db, CancellationToken ct) =>
        {
            q = string.Join(' ', TaskLists.Words(q));
            if (q.Length < 2) return Results.Ok(new { tasks = Array.Empty<object>(), projects = Array.Empty<object>(), people = Array.Empty<object>(), totals = new { tasks = 0, projects = 0, people = 0 } });
            var starts = TaskLists.Like(q)[1..]; var word = "% " + starts;
            var tasks = TaskLists.Search(db.Tasks.AsNoTracking().Where(t => t.Project!.ArchivedAt == null), q);
            var projects = db.Projects.AsNoTracking().Where(p => p.ArchivedAt == null);
            var people = db.Members.AsNoTracking().Where(m => m.Status != MemberStatus.Removed);
            // Guests find only people they work with, by name.
            var known = (await Viewer.KnownPeopleAsync(db, me, ct))?.ToList();
            if (known is not null) people = people.Where(m => known.Contains(m.Id) && (!m.NameHidden || m.Status == MemberStatus.Active));
            foreach (var w in TaskLists.Words(q))
            {
                var like = TaskLists.Like(w);
                projects = projects.Where(p => EF.Functions.ILike(p.Name, like) || EF.Functions.ILike(p.Key, like));
                people = known is not null ? people.Where(m => EF.Functions.ILike((m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name), like)) : people.Where(m => EF.Functions.ILike((m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name), like) || EF.Functions.ILike(m.User.Email, like) || EF.Functions.ILike(m.Title, like));
            }
            var foundTasks = await tasks.OrderByDescending(t => t.Project!.Key + "-" + t.Number.ToString() == q.ToUpper()).ThenBy(t => t.Status == TaskStatus.Done)
                .ThenByDescending(t => EF.Functions.ILike(t.Title, starts)).ThenByDescending(t => EF.Functions.ILike(t.Title, word)).ThenByDescending(t => t.UpdatedAt).Take(8)
                .Select(t => new { t.Id, key = t.Project!.Key + "-" + t.Number, t.Title, status = t.Status.ToString(), color = t.Project.Color }).ToListAsync(ct);
            var foundProjects = await projects.OrderByDescending(p => p.Key == q.ToUpper()).ThenByDescending(p => EF.Functions.ILike(p.Name, starts)).ThenBy(p => p.Name).Take(5)
                .Select(p => new { p.Id, p.Name, p.Key, p.Color }).ToListAsync(ct);
            var foundPeople = await people.OrderByDescending(m => EF.Functions.ILike((m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name), starts)).ThenByDescending(m => EF.Functions.ILike((m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name), word)).ThenBy(m => (m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name)).Take(5)
                .Select(m => new { m.Id, Name = (m.NameHidden && m.Status != MemberStatus.Active ? m.User!.Email : m.User!.Name), m.Title, m.AvatarColor }).ToListAsync(ct);
            return Results.Ok(new
            {
                tasks = foundTasks, projects = foundProjects, people = foundPeople,
                totals = new
                {
                    tasks = foundTasks.Count < 8 ? foundTasks.Count : await tasks.CountAsync(ct), projects = foundProjects.Count < 5 ? foundProjects.Count : await projects.CountAsync(ct),
                    people = foundPeople.Count < 5 ? foundPeople.Count : await people.CountAsync(ct),
                },
            });
        });

        // A ready-made project so a new workspace never starts on a blank screen. Clearly named so it's easy to delete.
        g.MapPost("/sample-project", async (CurrentMember me, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.CreateProjects) is { } no) return no;
            if (await db.Projects.IgnoreQueryFilters(AppDbContext.AlsoHidden).AnyAsync(p => p.Key == "DEMO", ct)) return Results.Conflict(new { message = "The sample project already exists." });
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var today = WorkCalendar.Today(ws, clock);
            var p = new Project
            {
                Name = "Sample: Website launch", Key = "DEMO", Color = "#CDBEFF", LeadMemberId = me.Id,
                Goal = "A sample to explore. Archive it whenever you like.", StartDate = today.AddDays(-7), EndDate = today.AddDays(21), HoursBudget = 80,
                Members = [new ProjectMember { MemberId = me.Id }],
            };
            (string title, TaskStatus status, int due, decimal est, TaskPriority pri)[] seed =
            [
                ("Write the homepage text", TaskStatus.Done, -3, 4, TaskPriority.Normal),
                ("Pick photos for the hero section", TaskStatus.InReview, 1, 2, TaskPriority.Normal),
                ("Build the contact form", TaskStatus.InProgress, 3, 6, TaskPriority.High),
                ("Set up the domain and email", TaskStatus.ToDo, 6, 2, TaskPriority.High),
                ("Test on phones", TaskStatus.ToDo, 12, 3, TaskPriority.Normal),
                ("Launch and tell customers", TaskStatus.ToDo, 20, 1, TaskPriority.High),
            ];
            var i = 0;
            foreach (var s in seed)
            {
                db.Tasks.Add(new TaskItem
                {
                    ProjectId = p.Id, Number = ++i, Title = s.title, Status = s.status, Priority = s.pri,
                    AssigneeMemberId = me.Id, CreatedByMemberId = me.Id, DueDate = today.AddDays(s.due), EstimateHours = s.est, SortOrder = i,
                    Description = i == 1 ? "This is a sample task. Open it, tick the checklist, log time, or drag it on the board." : "",
                });
            }
            p.NextTaskNumber = i + 1;
            db.Projects.Add(p);
            db.Conversations.Add(new Conversation { Kind = ConversationKind.Project, ProjectId = p.Id, Title = p.Name, Members = [new ConversationMember { MemberId = me.Id }] });
            audit.Log(me.UserId, "project.sample_created", "Project", p.Id);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { p.Id });
        }).RequireRateLimiting("heavy");

        // Hours as CSV (opens in Excel and Google Sheets). Privacy rules decide whose rows are included.
        g.MapGet("/time/export.csv", async (DateOnly from, DateOnly to, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.Export) is { } no) return no;
            if (to < from || to.DayNumber - from.DayNumber > 366) return Results.ValidationProblem(new Dictionary<string, string[]> { ["to"] = ["Pick a range of up to one year."] });
            var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == me.WorkspaceId, ct);
            var members = await db.Members.AsNoTracking().Include(m => m.User).ToListAsync(ct);
            var may = HoursPrivacy.Visible(ws, me.Member!, members);
            var visible = members.Where(m => may.Contains(m.Id)).ToDictionary(m => m.Id);
            var ids = visible.Keys.ToList();
            var rows = await db.TimeEntries.AsNoTracking().Where(e => e.Date >= from && e.Date <= to && ids.Contains(e.MemberId))
                .OrderBy(e => e.Date).Select(e => new
                {
                    e.Date, e.MemberId, e.Minutes, e.Note, e.Source, e.ProjectId,
                    Project = db.Projects.Where(p => p.Id == e.ProjectId).Select(p => p.Name).FirstOrDefault(),
                    Task = db.Tasks.Where(t => t.Id == e.TaskId).Select(t => t.Project!.Key + "-" + t.Number + " " + t.Title).FirstOrDefault(),
                }).ToListAsync(ct);
            var sb = new StringBuilder("Date,Person,Email,Project,Task,Hours,Source,Note\r\n");
            foreach (var r in rows)
            {
                var m = visible[r.MemberId];
                var closed = r.ProjectId is { } rp && db.HiddenProjects.Contains(rp); // the hours count, the work stays private
                sb.AppendJoin(',', Csv.Cell(r.Date.ToString("yyyy-MM-dd")), Csv.Cell(m.ShownName), Csv.Cell(m.User!.Email), Csv.Cell(closed ? "Private project" : r.Project),
                    Csv.Cell(r.Task), (r.Minutes / 60m).ToString("0.##", CultureInfo.InvariantCulture), r.Source.ToString(), Csv.Cell(closed && r.MemberId != me.Id ? "" : r.Note)).Append("\r\n");
            }
            audit.Log(me.UserId, "time.exported", "Workspace", ws.Id, $"{from}..{to}");
            await db.SaveChangesAsync(ct);
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8", $"hours-{from:yyyy-MM-dd}-to-{to:yyyy-MM-dd}.csv");
        }).RequireRateLimiting("heavy");

        // Bring tasks in from a spreadsheet (saved from Excel or Google Sheets as CSV).
        // Columns: Title, Assignee email, Due date (YYYY-MM-DD or DD/MM/YYYY), Estimate hours, Priority.
        g.MapPost("/projects/{id:guid}/import", async (Guid id, ImportRequest req, CurrentMember me, AppDbContext db, Notifier notify, Audit audit, CancellationToken ct) =>
        {
            if ((req.Csv ?? "").Length > 1_000_000) return Results.Problem("The file is too big. Import up to 2,000 rows at a time.", statusCode: 413);
            var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id && p.ArchivedAt == null, ct);
            if (project is null) return Results.NotFound();
            if (!me.CanIn(project.LeadMemberId, Perm.CreateTasks)) return Perm.Denied(Perm.CreateTasks);
            if (!me.CanIn(project.LeadMemberId, Perm.EditTasks)) return Perm.Denied(Perm.EditTasks); // it fills other people's lists
            var mayAssign = me.CanIn(project.LeadMemberId, Perm.Assign);
            var levels = WorkStyle.Priorities(me.Workspace!).GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => Enum.Parse<TaskPriority>(g.First().Key), StringComparer.OrdinalIgnoreCase);
            var byEmail = await db.Members.Where(m => m.Status != MemberStatus.Removed).Select(m => new { m.Id, m.User!.Email })
                .ToDictionaryAsync(x => x.Email, x => x.Id, StringComparer.OrdinalIgnoreCase, ct);
            var lines = Csv.Parse(req.Csv ?? "").ToList();
            if (lines.Count > 0 && lines[0].FirstOrDefault()?.Trim().Equals("title", StringComparison.OrdinalIgnoreCase) == true) lines.RemoveAt(0);
            var errors = new List<string>();
            var added = 0;
            var given = new List<TaskItem>();
            foreach (var (cells, row) in lines.Select((c, i) => (c, i + 2)).Take(2000))
            {
                var title = Validation.Clean(cells.ElementAtOrDefault(0), 200);
                if (title.Length == 0) continue;
                Guid? assignee = null;
                var email = cells.ElementAtOrDefault(1)?.Trim();
                if (!string.IsNullOrEmpty(email))
                {
                    if (byEmail.TryGetValue(email, out var mid))
                    {
                        if (mid != me.Id && !mayAssign) errors.Add($"Row {row}: your role can't give tasks to others. Added without an assignee.");
                        else if (await WorkEndpoints.JoinAsync(db, me, project, mid, ct) is not null) errors.Add($"Row {row}: {email} isn't on this project's team. Added without an assignee.");
                        else assignee = mid;
                    }
                    else errors.Add($"Row {row}: no one in the team has the email {email}. Added without an assignee.");
                }
                DateOnly? due = null;
                var dueText = cells.ElementAtOrDefault(2)?.Trim();
                if (!string.IsNullOrEmpty(dueText))
                {
                    if (DateOnly.TryParseExact(dueText, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) due = d;
                    else errors.Add($"Row {row}: couldn't read the date \"{dueText}\".");
                }
                decimal? est = decimal.TryParse(cells.ElementAtOrDefault(3), NumberStyles.Number, CultureInfo.InvariantCulture, out var h) && h is > 0 and <= 1000 ? h : null;
                var pri = Enum.TryParse<TaskPriority>(cells.ElementAtOrDefault(4)?.Trim(), true, out var pr) && Enum.IsDefined(pr) ? pr : levels.GetValueOrDefault(cells.ElementAtOrDefault(4)?.Trim() ?? "", TaskPriority.Normal);
                var item = new TaskItem
                {
                    ProjectId = project.Id, Project = project, Number = project.NextTaskNumber++, Title = title, AssigneeMemberId = assignee,
                    CreatedByMemberId = me.Id, DueDate = due, EstimateHours = est, Priority = pri, SortOrder = project.NextTaskNumber,
                };
                db.Tasks.Add(item);
                if (assignee is { } a && a != me.Id) given.Add(item);
                added++;
            }
            foreach (var mine in given.GroupBy(t => t.AssigneeMemberId!.Value)) await WorkEndpoints.TellAssigneeAsync(mine.Key, [.. mine], me, db, notify, ct);
            audit.Log(me.UserId, "tasks.imported", "Project", project.Id, added.ToString());
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { added, errors });
        }).RequireRateLimiting("heavy").WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8 * 1024 * 1024));
    }
}

public static class Csv
{
    /// <summary>Quotes a value and defuses spreadsheet formulas (=, +, -, @) so an export can't run code in Excel.</summary>
    public static string Cell(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    public static IEnumerable<List<string>> Parse(string text)
    {
        var row = new List<string>(); var cell = new StringBuilder(); var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (row.Any(x => x.Length > 0)) yield return row;
                row = [];
            }
            else cell.Append(c);
        }
        row.Add(cell.ToString());
        if (row.Any(x => x.Length > 0)) yield return row;
    }
}
