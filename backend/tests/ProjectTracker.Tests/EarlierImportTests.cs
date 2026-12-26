using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

/// <summary>The one-time import, against a small copy of the earlier database: only the tables and columns the importer reads.</summary>
public sealed class EarlierImportTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string Schema = """
        create table "Tenants" ("Id" uuid, "Name" text, "Type" text default 'Organization', "Status" text default 'Active', "OwnerUserId" uuid, "TimeZone" text, "BillingName" text, "ProjectVisibility" int default 0, "IsDeleted" bool default false, "CreatedAt" timestamptz default now());
        create table "Users" ("Id" uuid, "Email" text, "DisplayName" text, "IsActive" bool default true, "CreatedAt" timestamptz default now());
        create table "TenantMembers" ("TenantId" uuid, "UserId" uuid, "Role" text, "Status" text default 'Active', "ReportsToUserId" uuid, "WeeklyCapacityMinutes" int, "CreatedAt" timestamptz default now());
        create table "Teams" ("Id" uuid, "TenantId" uuid, "Name" text, "CreatedAt" timestamptz default now());
        create table "TeamMembers" ("TenantId" uuid, "TeamId" uuid, "UserId" uuid, "IsLead" bool, "CreatedAt" timestamptz default now());
        create table "Projects" ("Id" uuid, "TenantId" uuid, "Name" text, "Key" text, "Description" text, "Status" text default 'Active', "OwnerId" uuid, "StartDate" date, "DueDate" date, "BudgetHours" numeric, "ArchivedAt" timestamptz, "UpdatedAt" timestamptz, "IsDeleted" bool default false, "CreatedAt" timestamptz default now());
        create table "ProjectMembers" ("TenantId" uuid, "ProjectId" uuid, "UserId" uuid, "CreatedAt" timestamptz default now());
        create table "WorkflowStatuses" ("Id" uuid, "TenantId" uuid, "Name" text, "Category" text, "Order" int);
        create table "ProjectStages" ("Id" uuid, "TenantId" uuid, "ProjectId" uuid, "Name" text, "Order" int, "Status" text, "PlannedStart" date, "PlannedEnd" date, "OwnerId" uuid, "AssigneeId" uuid, "UpdatedAt" timestamptz);
        create table "WorkItems" ("Id" uuid, "TenantId" uuid, "ItemType" text default 'Task', "Kind" text, "ProjectId" uuid, "RelatedProjectId" uuid, "ScopeProjectId" uuid generated always as (coalesce("ProjectId", "RelatedProjectId")) stored, "Number" int, "Title" text, "Description" text, "Details" text, "StatusId" uuid, "Status" text, "Priority" text default 'Medium', "StageId" uuid, "ParentTaskId" uuid, "AssigneeId" uuid, "ReporterId" uuid, "StartDate" date, "DueDate" date, "DueTime" time, "EstimatedHours" numeric, "LatestNote" text, "ResolutionNote" text, "CompletedAt" timestamptz, "ResolvedAt" timestamptz, "UpdatedAt" timestamptz, "IsDeleted" bool default false, "CreatedAt" timestamptz default now());
        create table "WorkItemComments" ("TenantId" uuid, "WorkItemId" uuid, "AuthorId" uuid, "Body" text, "IsDeleted" bool default false, "CreatedAt" timestamptz default now());
        create table "ChecklistItems" ("TenantId" uuid, "TaskId" uuid, "Title" text, "IsDone" bool, "Position" float8);
        create table "TaskDependencies" ("TenantId" uuid, "TaskId" uuid, "DependsOnTaskId" uuid, "CreatedAt" timestamptz default now());
        create table "TimeEntries" ("TenantId" uuid, "UserId" uuid, "TaskId" uuid, "WorkTaskId" uuid, "ProjectId" uuid, "WorkDate" date, "Minutes" int, "Note" text, "MeetingTitle" text, "CreatedAt" timestamptz default now());
        create table "PlannedLeaves" ("TenantId" uuid, "UserId" uuid, "RequestId" uuid, "WorkDate" date, "Note" text, "IsDeleted" bool default false, "CreatedAt" timestamptz default now());
        create table "Holidays" ("TenantId" uuid, "Date" date, "Name" text);
        create table "Conversations" ("Id" uuid, "TenantId" uuid, "Type" text, "Name" text, "ProjectId" uuid, "DirectKey" text, "IsPrivate" bool default false, "CreatedAt" timestamptz default now());
        create table "ConversationMembers" ("TenantId" uuid, "ConversationId" uuid, "UserId" uuid, "CreatedAt" timestamptz default now());
        create table "ChatMessages" ("Id" uuid, "TenantId" uuid, "ConversationId" uuid, "SenderId" uuid, "Kind" text default 'User', "Body" text, "Cipher" text, "ReplyToId" uuid, "ThreadRootId" uuid, "EditedAt" timestamptz, "DeletedAt" timestamptz, "CreatedAt" timestamptz default clock_timestamp());
        create table "ChatAttachments" ("TenantId" uuid, "MessageId" uuid, "FileName" text, "IsVoice" bool default false, "Transcript" text, "CreatedAt" timestamptz default now());
        """;

    // Ids are readable: id(1) is 00000000-0000-0000-0000-000000000001. Workspaces 1 to 3, people 11 to 16, projects 21 to 25, tasks 31 to 36, chats 41 to 43, messages 51 to 56.
    private const string Rows = """
        create function id(n int) returns uuid language sql immutable as $$ select lpad(n::text, 32, '0')::uuid $$;
        insert into "Users" ("Id", "Email", "DisplayName") values (id(11), 'Olga@Example.com', 'Olga One'), (id(12), 'mark@example.com', 'Mark Two'), (id(13), 'sven@example.com', 'Sven Three'), (id(14), 'gita@example.com', 'Gita Four'), (id(15), 'left@example.com', 'Lea Five');
        insert into "Tenants" ("Id", "Name", "Type", "OwnerUserId", "TimeZone", "CreatedAt") values (id(1), 'Mark', 'Personal', id(12), null, '2025-01-01Z'), (id(2), 'Alpha', 'Organization', id(11), 'Europe/Berlin', '2026-01-01Z'), (id(3), 'Empty', 'Personal', id(11), null, now());
        insert into "TenantMembers" ("TenantId", "UserId", "Role", "Status", "ReportsToUserId") values (id(1), id(12), 'Owner', 'Active', null), (id(2), id(11), 'Owner', 'Active', null), (id(2), id(12), 'Member', 'Active', id(13)), (id(2), id(13), 'Manager', 'Suspended', id(11)), (id(2), id(14), 'Guest', 'Active', null), (id(3), id(11), 'Owner', 'Active', null);
        insert into "Teams" values (id(5), id(2), 'Core'); insert into "TeamMembers" values (id(2), id(5), id(12), true);
        insert into "Projects" ("Id", "TenantId", "Name", "Key", "OwnerId", "StartDate", "DueDate", "IsDeleted") values (id(21), id(1), 'Home', 'HOME', id(12), null, null, false), (id(22), id(2), 'Launch', 'LAUNCHSITE', id(13), '2026-10-10', '2026-10-01', false), (id(23), id(2), 'Gone', 'GONE', id(11), null, null, true);
        insert into "ProjectMembers" values (id(2), id(22), id(12)), (id(2), id(22), id(14));
        insert into "WorkflowStatuses" values (id(8), id(2), 'Doing', 'Active', 1), (id(9), id(2), 'Dropped', 'Cancelled', 2);
        insert into "ProjectStages" values (id(10), id(2), id(22), 'Design', 0, 'Completed', '2026-10-01', '2026-10-03', id(12), null, now());
        insert into "WorkItems" ("Id", "TenantId", "ProjectId", "Number", "Title", "Description", "StatusId", "AssigneeId", "ReporterId", "StartDate", "DueDate") values (id(31), id(2), id(22), 7, 'Write', 'Use List<string>', id(8), id(12), id(15), '2026-11-05', '2026-11-01'), (id(32), id(2), id(22), 8, 'Drop', null, id(9), null, id(11), null, null), (id(33), id(2), id(23), 1, 'In a deleted project', null, id(8), null, id(11), null, null), (id(36), id(1), id(21), 1, 'Paint', null, null, id(12), id(12), null, null);
        insert into "WorkItems" ("Id", "TenantId", "ItemType", "ProjectId", "Number", "Title", "Status", "Details", "ReporterId") values (id(34), id(2), 'Issue', id(22), 7, 'Bug', 'Fixed', 'Broken', id(12)), (id(35), id(2), 'Work', null, 1, 'Loose', 'OnHold', null, id(11));
        insert into "WorkItems" ("Id", "TenantId", "ItemType", "Kind", "RelatedProjectId", "Number", "Title", "Status", "ReporterId") values (id(37), id(2), 'Work', 'Operational', id(23), 2, 'Ticket', 'ToDo', id(11)), (id(38), id(2), 'Work', 'ActionItem', id(23), 3, 'Follow up', 'ToDo', id(11));
        update "Projects" set "Description" = repeat('A long story. ', 40) || 'The end.' where "Id" = id(22);
        insert into "Tenants" ("Id", "Name", "OwnerUserId", "Status", "CreatedAt") values (id(4), 'Only leave', id(12), 'Active', now()), (id(5), 'Paused', id(12), 'Suspended', '2020-01-01Z');
        insert into "TenantMembers" ("TenantId", "UserId", "Role") values (id(4), id(12), 'Owner'), (id(5), id(12), 'Owner');
        insert into "PlannedLeaves" ("TenantId", "UserId", "RequestId", "WorkDate") values (id(4), id(12), id(7), '2026-11-02'); insert into "Holidays" values (id(5), '2026-11-03', 'Anniversary');
        insert into "WorkItemComments" ("TenantId", "WorkItemId", "AuthorId", "Body") values (id(2), id(31), id(12), 'Ask @[Olga One](00000000-0000-0000-0000-000000000011) about Dictionary<int,string>'), (id(2), id(33), id(11), 'nobody can read this');
        insert into "WorkItems" ("Id", "TenantId", "ProjectId", "Number", "Title", "ReporterId", "ParentTaskId") values (id(61), id(2), id(22), 20, 'Big', id(11), null), (id(62), id(2), id(22), 21, 'Part', id(11), id(61)), (id(63), id(2), id(22), 22, 'Part of a part', id(11), id(62));
        insert into "ChecklistItems" values (id(2), id(31), 'Second', true, 2), (id(2), id(31), 'First', false, 1);
        insert into "TaskDependencies" values (id(2), id(31), id(32)), (id(2), id(31), id(33));
        insert into "TimeEntries" ("TenantId", "UserId", "TaskId", "WorkDate", "Minutes") values (id(2), id(12), id(31), '2026-10-06', 90), (id(2), id(15), id(33), '2026-10-06', 30), (id(2), id(12), id(31), '2026-10-07', 0);
        insert into "PlannedLeaves" ("TenantId", "UserId", "RequestId", "WorkDate", "Note") values (id(2), id(12), id(6), '2026-10-09', 'Family'), (id(2), id(12), id(6), '2026-10-12', 'Family'), (id(2), id(12), id(6), '2026-10-14', null);
        insert into "Holidays" values (id(2), '2026-10-02', 'Founders day');
        insert into "Conversations" ("Id", "TenantId", "Type", "Name", "DirectKey", "IsPrivate") values (id(41), id(2), 'Direct', null, '00000000000000000000000000000011:00000000000000000000000000000015', false), (id(42), id(2), 'Group', 'Lunch club', null, false), (id(43), id(2), 'Direct', null, null, true);
        insert into "ConversationMembers" values (id(2), id(41), id(11)), (id(2), id(42), id(11)), (id(2), id(42), id(12)), (id(2), id(42), id(13)), (id(2), id(43), id(11)), (id(2), id(43), id(12));
        insert into "ChatMessages" ("Id", "TenantId", "ConversationId", "SenderId", "Body", "Cipher", "ReplyToId", "ThreadRootId", "Kind") values (id(51), id(2), id(41), id(15), 'Bye all', null, null, null, 'User'), (id(52), id(2), id(42), id(12), 'Where to?', null, null, null, 'User'), (id(53), id(2), id(42), id(11), 'Noodles', null, null, id(52), 'User'), (id(54), id(2), id(42), id(12), 'Good', null, id(53), null, 'User'), (id(55), id(2), id(42), null, 'Olga joined', null, null, null, 'System'), (id(56), id(2), id(43), id(11), '', 'sealed', null, null, 'User');
        insert into "ChatAttachments" ("TenantId", "MessageId", "FileName") values (id(2), id(52), 'menu.pdf');
        """;

    private static readonly NpgsqlConnectionStringBuilder Earlier = new(ApiFactory.ConnectionString) { Pooling = false };
    private static Guid Id(int n) => Guid.Parse(n.ToString().PadLeft(32, '0'));

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        Earlier.Database = new NpgsqlConnectionStringBuilder(ApiFactory.ConnectionString).Database + "_earlier";
        await using (var admin = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Earlier.ConnectionString) { Database = "postgres" }))
        {
            await admin.CreateCommand($"drop database if exists \"{Earlier.Database}\" with (force)").ExecuteNonQueryAsync();
            await admin.CreateCommand($"create database \"{Earlier.Database}\"").ExecuteNonQueryAsync();
        }
        await using var old = NpgsqlDataSource.Create(Earlier);
        await old.CreateCommand(Schema + Rows).ExecuteNonQueryAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<List<string>> ImportAsync(bool write)
    {
        await using var old = NpgsqlDataSource.Create(Earlier);
        var lines = new List<string>();
        Assert.True(await new EarlierImport(factory.Services.GetRequiredService<IServiceScopeFactory>(), old, write, lines.Add).RunAsync(default), string.Join("\n", lines));
        return lines;
    }

    private async Task<(HttpClient client, JsonElement session)> SignInAsync(string email, string? name = null, string? workspace = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await client.PostAsJsonAsync("/api/auth/start", new { email })).EnsureSuccessStatusCode();
        var session = await Body(await client.VerifyAsync(new { email, code = await factory.LatestCodeAsync(email), name, workspaceName = workspace, acceptTerms = true }));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
        return (client, session);
    }

    private static async Task<JsonElement> Body(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<List<string>> MailsAsync() => DbAsync(db => db.OutboxEmails.Where(e => !e.Subject.Contains("code")).Select(e => e.To + " " + e.Subject).ToListAsync());

    [Fact]
    public async Task Check_writes_nothing_and_a_second_run_skips_everything()
    {
        var said = await ImportAsync(write: false);
        Assert.Contains("  skipped 1 tasks of a deleted project", said); Assert.Contains("  skipped 1 action items of a deleted project", said);
        Assert.Contains("  skipped 1 messages locked on the sender's own device (nobody can move those)", said);
        Assert.Contains(said, l => l.StartsWith("Skipped workspaces, empty") && l.EndsWith("1 (personal Empty)."));
        Assert.Equal((0, 0, 0), await DbAsync(async db => (await db.Workspaces.CountAsync(), await db.Users.CountAsync(), await db.DataKeys.CountAsync())));

        await ImportAsync(write: true);
        Task<(int, int, int)> Count() => DbAsync(async db => (await db.Workspaces.CountAsync(), await db.Tasks.IgnoreQueryFilters().CountAsync(), await db.Members.IgnoreQueryFilters().CountAsync()));
        var first = await Count();
        Assert.Equal((4, 11, 8), first); // tasks: 8 of Alpha, its stage plan and project notes, 1 of Mark's
        Assert.Equal(4, (await ImportAsync(write: true)).Count(l => l.EndsWith("already here, skipped.")));
        Assert.Equal(first, await Count());
    }

    [Fact]
    public async Task Imported_plans_and_notes_take_the_name_of_their_project_once()
    {
        await ImportAsync(write: true);
        Task<List<string>> Titles() => DbAsync(db => db.Tasks.IgnoreQueryFilters().Select(t => t.Title).OrderBy(t => t).ToListAsync());
        // A task someone made by hand with the same title keeps it.
        await DbAsync(async db =>
        {
            var plan = await db.Tasks.IgnoreQueryFilters().AsNoTracking().FirstAsync(t => t.Title == "Project stages");
            await db.Database.ExecuteSqlAsync($"""update "Tasks" set "Title" = 'Project notes', "Description" = 'By hand', "CreatedAt" = now() where "Id" = {Id(32)}""");
            return plan;
        });
        var before = await Titles(); var said = new List<string>();
        await NameImported.RunAsync(factory.Services, false, said.Add);
        Assert.Equal(before, await Titles()); Assert.StartsWith("2 tasks in 1 workspaces would be renamed", said[^1]);
        await NameImported.RunAsync(factory.Services, true, said.Add);
        var after = await Titles();
        Assert.Contains("Launch: stages", after); Assert.Contains("Launch: notes", after); Assert.DoesNotContain("Project stages", after); Assert.Single(after, "Project notes");
        await NameImported.RunAsync(factory.Services, true, said.Add);
        Assert.StartsWith("0 tasks", said[^1]);
    }

    [Fact]
    public async Task One_sign_in_opens_every_imported_workspace_with_its_work_and_chats()
    {
        var (own, _) = await SignInAsync("mark@example.com", "Mark", "Mark's shop"); // already uses the new app
        await ImportAsync(write: true);

        var (mark, session) = await SignInAsync("mark@example.com");
        Assert.Equal(["Alpha", "Mark Two's workspace", "Mark's shop", "Only leave", "Paused"], session.GetProperty("workspaces").EnumerateArray().Select(w => w.GetProperty("name").GetString()!).Order());
        Assert.Equal("Alpha", session.GetProperty("me").GetProperty("workspaceName").GetString()); // the company one, not the older personal one
        await Body(await own.GetAsync("/api/projects")); // the session that was open keeps working

        var tasks = (await Body(await mark.GetAsync("/api/tasks"))).EnumerateArray().ToDictionary(t => t.GetProperty("title").GetString()!);
        Assert.Equal(["Big", "Bug", "Cancelled: Drop", "Loose", "Part", "Part of a part", "Project notes", "Project stages", "Ticket", "Write"], tasks.Keys.Order());
        Assert.Equal("LAUNCHSITE-7", tasks["Write"].GetProperty("key").GetString());
        Assert.Equal("Use List<string>\n\nStart date there: 2026-11-05, after the due date.", tasks["Write"].GetProperty("description").GetString());
        Assert.Contains("A long story. The end.", tasks["Project notes"].GetProperty("description").GetString());
        Assert.Equal((Id(61), ""), (tasks["Part"].GetProperty("parentTaskId").GetGuid(), tasks["Part"].GetProperty("description").GetString()));
        Assert.Equal((System.Text.Json.JsonValueKind.Null, "Part of: LAUNCHSITE-21 Part"), (tasks["Part of a part"].GetProperty("parentTaskId").ValueKind, tasks["Part of a part"].GetProperty("description").GetString())); // one level deep
        Assert.Equal("General work", tasks["Ticket"].GetProperty("projectName").GetString()); // only the project it pointed to is gone
        await Body(await mark.PatchAsJsonAsync($"/api/tasks/{Id(31)}", new { title = "Write it" })); // dates the wrong way round would block this
        var task = await Body(await mark.GetAsync($"/api/tasks/{Id(31)}"));
        Assert.Equal("Ask @Olga One about Dictionary<int,string>", task.GetProperty("comments")[0].GetProperty("body").GetString());
        Assert.Equal(["First", "Second"], task.GetProperty("checklist").EnumerateArray().Select(c => c.GetProperty("text").GetString()!));
        Assert.Equal(1, task.GetProperty("dependencies").GetArrayLength());
        Assert.Equal(1, task.GetProperty("timeLog").GetArrayLength());

        var chats = (await Body(await mark.GetAsync("/api/conversations"))).EnumerateArray().ToList();
        var group = Assert.Single(chats, c => c.GetProperty("title").GetString() == "Lunch club");
        Assert.Equal(2, group.GetProperty("memberIds").GetArrayLength()); // the suspended person is not in it
        var said = await Body(await mark.GetAsync($"/api/conversations/{Id(42)}/messages"));
        Assert.Equal("Where to?\n[File in the earlier app: menu.pdf]", Assert.Single(said.EnumerateArray()).GetProperty("body").GetString());
        var thread = await Body(await mark.GetAsync($"/api/messages/{Id(52)}/thread"));
        Assert.Equal(["Noodles", "Good"], thread.GetProperty("replies").EnumerateArray().Select(r => r.GetProperty("body").GetString()!));
        await Body(await mark.PostAsJsonAsync($"/api/conversations/{Id(42)}/messages", new { body = "@Olga coming?" }));

        var leave = (await Body(await mark.GetAsync("/api/leave?year=2026&month=10"))).GetProperty("leave").EnumerateArray().ToList();
        Assert.Equal(["2026-10-09 2026-10-12 Family", "2026-10-14 2026-10-14 "], leave.Select(l => $"{l.GetProperty("startDate")} {l.GetProperty("endDate")} {l.GetProperty("reason")}"));

        var (olga, owner) = await SignInAsync("olga@example.com");
        Assert.Equal("Owner", owner.GetProperty("me").GetProperty("role").GetString());
        Assert.Equal("Bye all", (await Body(await olga.GetAsync($"/api/conversations/{Id(41)}/messages")))[0].GetProperty("body").GetString()); // from someone who left
        Assert.Contains((await Body(await olga.GetAsync("/api/notifications"))).GetProperty("items").EnumerateArray(), n => n.GetProperty("title").GetString() == "Mark Two mentioned you in Lunch club" || n.GetProperty("title").GetString() == "Mark mentioned you in Lunch club");
        var people = (await Body(await olga.GetAsync("/api/members"))).EnumerateArray().ToDictionary(m => m.GetProperty("email").GetString()!);
        Assert.Equal(["mark@example.com", "olga@example.com"], people.Keys.Order()); // not the guest, the suspended or the one who left
        Assert.Equal(people["olga@example.com"].GetProperty("id").GetGuid(), people["mark@example.com"].GetProperty("reportsToMemberId").GetGuid()); // past the suspended manager
    }

    /// <summary>What was imported before sub-tasks existed has them as a line of text.</summary>
    [Fact]
    public async Task Lines_of_text_become_real_sub_tasks_only_where_key_and_title_match()
    {
        await ImportAsync(write: true);
        async Task<List<string>> LinkAsync(bool write)
        {
            await using var db = NpgsqlDataSource.Create(ApiFactory.ConnectionString); var lines = new List<string>();
            Assert.True(await new SubtaskLinks(db, write, lines.Add).RunAsync(default), string.Join("\n", lines));
            return lines;
        }
        Task Write(int task, string text) => DbAsync(db => db.Tasks.IgnoreQueryFilters().Where(t => t.Id == Id(task)).ExecuteUpdateAsync(s => s.SetProperty(t => t.Description, text).SetProperty(t => t.ParentTaskId, (Guid?)null)));
        Task<Dictionary<Guid, (Guid?, string)>> Read() => DbAsync(async db => (await db.Tasks.IgnoreQueryFilters().AsNoTracking().ToListAsync()).ToDictionary(t => t.Id, t => (t.ParentTaskId, t.Description)));
        await Write(62, "Use two\n\nlines\n\nPart of: LAUNCHSITE-20 Big\n\nDue at 10:00.");
        await Write(63, "Part of: LAUNCHSITE-21 Part");             // of something that becomes a sub-task itself
        await Write(31, "Part of: LAUNCHSITE-8 Drop");              // cancelled there, so its title here starts with that
        await Write(32, "We talked about it. Part of: LAUNCHSITE-20 Big"); // not a line of its own
        await Write(34, "Part of: LAUNCHSITE-20 Bigger");           // renamed since
        await Write(36, "Part of: LAUNCHSITE-20 Big");              // another workspace
        var before = await Read();
        var said = await LinkAsync(write: false);
        Assert.Equal("CHECK, nothing was changed: 2 sub-tasks would be linked, 3 left as they are.", said[^1]);
        Assert.Equal(before, await Read());

        Assert.Equal("DONE: 2 sub-tasks linked, 3 left as they are.", (await LinkAsync(write: true))[^1]);
        var after = await Read();
        Assert.Equal((Id(61), "Use two\n\nlines\n\nDue at 10:00."), after[Id(62)]);
        Assert.Equal((Id(32), ""), after[Id(31)]);
        foreach (var same in new[] { 61, 63, 32, 34, 36 }) Assert.Equal(before[Id(same)], after[Id(same)]);
        Assert.Equal(2, await DbAsync(db => db.TaskEvents.IgnoreQueryFilters().CountAsync(e => e.Field == "parent" && e.MemberId == null)));
        Assert.StartsWith("DONE: 0 sub-tasks linked", (await LinkAsync(write: true))[^1]); // again: nothing left
        Assert.Equal(after, await Read());
    }

    [Fact]
    public async Task Imported_people_get_no_email_until_they_sign_in()
    {
        await ImportAsync(write: true);
        var friday = new Clock(new DateTimeOffset(2026, 10, 9, 13, 0, 0, TimeSpan.Zero)); // 15:00 in Berlin: timesheets are due at 16:00
        var worker = new SchedulerWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), friday, NullLogger<SchedulerWorker>.Instance, factory.Services.GetRequiredService<IConfiguration>());
        await worker.RunOnceAsync(default);
        friday.Now = friday.Now.AddHours(4); // past the weekly report
        await worker.RunOnceAsync(default);
        Assert.Empty(await MailsAsync());

        // Mark joins; the owner still hasn't. His leave waits for her, in the app only.
        var (mark, _) = await SignInAsync("mark@example.com");
        var asked = await Body(await mark.PostAsJsonAsync("/api/leave", new { type = "Leave", startDate = "2027-02-01", endDate = "2027-02-02" }));
        Assert.Equal("Pending", asked.GetProperty("status").GetString());
        Assert.Empty(await MailsAsync());

        friday.Now = friday.Now.AddDays(7);
        await worker.RunOnceAsync(default);
        Assert.All(await MailsAsync(), m => Assert.StartsWith("mark@example.com", m));
        Assert.NotEmpty(await MailsAsync());
    }

    private sealed class Sent : IEmailSender
    {
        public readonly List<(string To, string Subject, string Html)> All = [];
        public Task SendAsync(string to, string subject, string html, string unsubscribe, CancellationToken ct) { All.Add((to, subject, html)); return Task.CompletedTask; }
    }

    [Fact]
    public async Task People_who_came_over_are_told_once_at_the_time_and_not_if_they_are_in_already()
    {
        await ImportAsync(write: true);
        var waiting = await DbAsync(db => db.Members.IgnoreQueryFilters().Where(m => m.Status == MemberStatus.Invited).Select(m => m.User!.Email).Distinct().OrderBy(e => e).ToListAsync());
        Assert.Contains("mark@example.com", waiting); Assert.True(waiting.Count > 1);
        async Task<List<string>> Queue(bool write) { using var s = factory.Services.CreateScope(); return await s.ServiceProvider.GetRequiredService<MailGroups>().QueueMovedAsync([.. waiting, "nobody@example.com"], DateTimeOffset.UtcNow.AddDays(3), write, default); }
        var sent = new Sent(); var worker = new OutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), sent, NullLogger<OutboxWorker>.Instance);

        Assert.Equal(waiting.Count, (await Queue(false)).Count(l => l.StartsWith("WOULD"))); Assert.Empty(await MailsAsync());
        var said = await Queue(true);
        Assert.Equal(waiting.Count, said.Count(l => l.StartsWith("QUEUED"))); Assert.Single(said, l => l.StartsWith("NO ") && l.Contains("nobody@"));
        Assert.Equal(waiting.Count, (await Queue(true)).Count(l => l.StartsWith("TWICE")));
        await worker.RunOnceAsync(default); Assert.Empty(sent.All); // not before its time

        // Mark signs in on the way. His code says it is for signing in, not for an invitation he never got.
        var (mark, _) = await SignInAsync("mark@example.com"); Assert.Equal(HttpStatusCode.OK, (await mark.GetAsync("/api/me")).StatusCode);
        await DbAsync(db => db.OutboxEmails.ExecuteUpdateAsync(s => s.SetProperty(e => e.SendAfter, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await worker.RunOnceAsync(default); await worker.RunOnceAsync(default);
        var told = sent.All.Where(m => !m.Subject.Contains("code")).ToList();
        Assert.Equal(waiting.Where(e => e != "mark@example.com"), told.Select(m => m.To).Order(StringComparer.Ordinal)); Assert.All(told, m => Assert.Contains("/sign-in", m.Html));
        Assert.DoesNotContain(sent.All, m => m.Subject.Contains("join your team"));
        Assert.Equal(waiting.Count - 1, (await Queue(true)).Count(l => l.StartsWith("TWICE"))); // never again

        using var scope = factory.Services.CreateScope(); Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<MailGroups>().CancelMovedAsync(default));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
