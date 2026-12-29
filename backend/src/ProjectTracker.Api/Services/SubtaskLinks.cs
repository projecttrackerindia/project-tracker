using System.Text.RegularExpressions;
using Npgsql;

namespace ProjectTracker.Api.Services;

/// <summary>
/// The import from the earlier site wrote "Part of: KEY-7 Title" into the text of a sub-task, because there was no place for it then.
/// This turns that line into a real link, once, from the command line: "link-subtasks check" says what it would do and changes nothing,
/// "link-subtasks run" does it. Only where the key and the title both still match one task of the same project; everything else stays as it is
/// and is listed. Plain SQL, so it doesn't depend on how the app reads tasks. Running it again finds nothing left to do.
/// </summary>
public sealed partial class SubtaskLinks(NpgsqlDataSource db, bool write, Action<string> say)
{
    private sealed record Item(Guid Id, Guid Project, string Key, string Title, string Text, Guid? Parent, bool Repeats);

    [GeneratedRegex(@"^Part of: ([A-Z0-9]+-\d+) (.+)$")]
    private static partial Regex Line();

    public async Task<bool> RunAsync(CancellationToken ct)
    {
        await using var con = await db.OpenConnectionAsync(ct);
        var places = new List<(Guid Id, string Name)>();
        await using (var cmd = new NpgsqlCommand("""
            select w."Id", w."Name" from "Workspaces" w where exists (select 1 from "AuditLogs" a where a."WorkspaceId" = w."Id" and a."Action" = 'workspace.imported') order by w."Name", w."Id"
            """, con))
        await using (var r = await cmd.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) places.Add((r.GetGuid(0), r.GetString(1)));
        if (places.Count == 0) say("No workspace here came from the earlier site.");
        var (ok, linked, left) = (true, 0, 0);
        foreach (var (id, name) in places)
            try { var (a, b) = await OneAsync(con, id, name, ct); linked += a; left += b; }
            catch (Exception ex) when (ex is not OperationCanceledException) { ok = false; say($"FAILED {name}: {ex.GetBaseException().Message}. Nothing of this workspace was changed."); }
        say(ok ? $"{(write ? "DONE" : "CHECK, nothing was changed")}: {linked} sub-tasks {(write ? "linked" : "would be linked")}, {left} left as they are." : "Finished with problems, see above.");
        return ok;
    }

    private async Task<(int Linked, int Left)> OneAsync(NpgsqlConnection con, Guid ws, string name, CancellationToken ct)
    {
        await using var tx = await con.BeginTransactionAsync(ct);
        var all = new List<Item>();
        // Locked until the end, so nobody's change in the same moment is lost.
        await using (var cmd = new NpgsqlCommand("""
            select t."Id", t."ProjectId", p."Key" || '-' || t."Number", t."Title", t."Description", t."ParentTaskId", t."RepeatId" is not null
            from "Tasks" t join "Projects" p on p."Id" = t."ProjectId" where t."WorkspaceId" = @w and p."WorkspaceId" = @w and t."DeletedAt" is null order by p."Key", t."Number" for update of t
            """, con, tx))
        {
            cmd.Parameters.AddWithValue("w", ws);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) all.Add(new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6)));
        }
        var byKey = all.ToDictionary(t => (t.Project, t.Key));
        var hasParts = all.Where(t => t.Parent is not null).Select(t => t.Parent!.Value).ToHashSet();
        var (found, left) = (new List<(Item Task, Item Up, string Text)>(), 0);
        void Leave(Item t, string why) { left++; say($"  {t.Key} stays as it is: {why}"); }
        foreach (var t in all)
        {
            var parts = t.Text.Split("\n\n");
            var lines = parts.Select((text, i) => (i, m: Line().Match(text))).Where(x => x.m.Success).ToList();
            if (lines.Count == 0) continue;
            if (lines.Count > 1) { Leave(t, "it names more than one bigger task"); continue; }
            var (at, m) = lines[0];
            var title = m.Groups[2].Value;
            if (t.Parent is not null) { Leave(t, "it is a sub-task already"); continue; }
            if (!byKey.TryGetValue((t.Project, m.Groups[1].Value), out var up)) { Leave(t, $"there is no {m.Groups[1].Value} in its project"); continue; }
            // Exactly the title as the import stored it, with the word it put before cancelled ones.
            if (up.Title != Features.Validation.Clean(title, 300) && up.Title != Features.Validation.Clean("Cancelled: " + title, 300)) { Leave(t, $"{up.Key} has another title now"); continue; }
            if (up.Id == t.Id) { Leave(t, "it names itself"); continue; }
            if (t.Repeats) { Leave(t, "it repeats"); continue; }
            found.Add((t, up, string.Join("\n\n", parts.Where((_, i) => i != at))));
        }
        // One level deep: what is itself a part of something can't have parts.
        var children = found.Select(f => f.Task.Id).ToHashSet();
        var linked = 0;
        foreach (var (t, up, text) in found)
        {
            if (up.Parent is not null || children.Contains(up.Id)) { Leave(t, $"{up.Key} is a sub-task itself, and sub-tasks go one level deep"); continue; }
            if (hasParts.Contains(t.Id)) { Leave(t, "it has sub-tasks of its own"); continue; }
            await using var cmd = new NpgsqlCommand("""
                with done as (update "Tasks" set "ParentTaskId" = @up, "Description" = @text where "Id" = @id and "WorkspaceId" = @w and "ParentTaskId" is null and "Description" = @old returning "Id")
                insert into "TaskEvents" ("WorkspaceId", "TaskId", "MemberId", "Field", "Old", "New", "At") select @w, "Id", null, 'parent', '', @new, now() from done
                """, con, tx);
            cmd.Parameters.AddWithValue("up", up.Id); cmd.Parameters.AddWithValue("new", up.Id.ToString()); cmd.Parameters.AddWithValue("text", text); cmd.Parameters.AddWithValue("id", t.Id); cmd.Parameters.AddWithValue("w", ws); cmd.Parameters.AddWithValue("old", t.Text);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException($"{t.Key} could not be linked");
            say($"  {t.Key} {(write ? "is now" : "would become")} part of {up.Key}");
            linked++;
        }
        if (write) await tx.CommitAsync(ct); else await tx.RollbackAsync(ct);
        say($"{name}: {linked} linked, {left} left as they are.");
        return (linked, left);
    }
}
