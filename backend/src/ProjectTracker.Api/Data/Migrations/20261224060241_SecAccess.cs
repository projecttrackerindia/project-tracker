using System;
using System.Linq;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable enable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SecAccess : Migration
    {
        // >>> HAND-WRITTEN (keep when migrations are merged) >>>
        /// <summary>
        /// Which columns point at a person, project, task or chat. The database refuses a row that points into another workspace. Not in here, because old
        /// rows may point at something deleted since: Messages.SharedTaskId, the ids on Notifications, ErasureRequests, TaskEvents.MemberId.
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> Links = new()
        {
            ["Members"] = """
                ProjectMembers.MemberId Projects.LeadMemberId Tasks.AssigneeMemberId Tasks.CreatedByMemberId Tasks.DeletedByMemberId Comments.AuthorMemberId TimeEntries.MemberId RunningTimers.MemberId
                Timesheets.MemberId Timesheets.ReviewerMemberId LeaveRequests.MemberId LeaveRequests.ApproverMemberId LeaveLines.MemberId LeaveLines.ByMemberId ConversationMembers.MemberId Conversations.LeftMemberId Conversations.CreatedByMemberId Messages.AuthorMemberId Messages.PinnedByMemberId
                MessageReactions.MemberId MessageMentions.MemberId ThreadSeen.MemberId Attachments.UploaderMemberId Notifications.RecipientMemberId Members.ReportsToMemberId Members.BackupApproverMemberId Members.InvitedByMemberId Teams.HeadMemberId
                TaskRepeats.AssigneeMemberId TaskRepeats.CreatedByMemberId PushDevices.MemberId PresenceChoices.MemberId AlertChoices.MemberId ReturnWatches.WatcherMemberId ReturnWatches.TargetMemberId MeetConnections.MemberId AiUsage.MemberId
                """,
            ["Projects"] = """
                ProjectMembers.ProjectId Tasks.ProjectId TimeEntries.ProjectId TaskRepeats.ProjectId Conversations.ProjectId
                """,
            ["Tasks"] = """
                ChecklistItems.TaskId Comments.TaskId TaskDependencies.TaskId TaskDependencies.DependsOnTaskId TimeEntries.TaskId RunningTimers.TaskId TaskEvents.TaskId TaskLabels.TaskId Attachments.TaskId Tasks.ParentTaskId
                """,
            ["Conversations"] = """
                ConversationMembers.ConversationId Messages.ConversationId MessageMentions.ConversationId ThreadSeen.ConversationId Attachments.ConversationId
                """,
        };
        private static System.Collections.Generic.IEnumerable<(string Table, string Column, string To)> Each() => Links.SelectMany(l =>
            l.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => (x.Split('.')[0], x.Split('.')[1], l.Key)));
        // <<< END OF HAND-WRITTEN <<<

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AboutMemberId",
                table: "Notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ConversationId",
                table: "Notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "Notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TaskId",
                table: "Notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NameHidden",
                table: "Members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "LeftMemberId",
                table: "Conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_TaskId",
                table: "Notifications",
                column: "TaskId",
                filter: "\"TaskId\" is not null");

            // >>> HAND-WRITTEN SQL (keep when migrations are merged, after the columns above) >>>
            // 1. What each notice is about, as far as its link says so. The rest stays hidden if it points at a task or project (Viewer.NoticesAsync).
            const string uuid = "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}";
            migrationBuilder.Sql($"""
                update "Notifications" n set "TaskId" = t."Id", "ProjectId" = t."ProjectId" from "Tasks" t
                where n."Link" ~ '^/tasks/{uuid}' and t."Id" = substring(n."Link" from '{uuid}')::uuid and t."WorkspaceId" = n."WorkspaceId";
                """);
            migrationBuilder.Sql($"""
                update "Notifications" n set "ProjectId" = p."Id" from "Projects" p
                where n."ProjectId" is null and n."Link" ~ '[?&]project={uuid}' and p."Id" = substring(n."Link" from '[?&]project=({uuid})')::uuid and p."WorkspaceId" = n."WorkspaceId";
                """);
            migrationBuilder.Sql($"""
                update "Notifications" n set "ConversationId" = c."Id" from "Conversations" c
                where n."Link" ~ '[?&]c={uuid}' and c."Id" = substring(n."Link" from '[?&]c=({uuid})')::uuid and c."WorkspaceId" = n."WorkspaceId";
                """);
            migrationBuilder.Sql($"""
                update "Notifications" n set "AboutMemberId" = s."MemberId" from "Timesheets" s
                where n."Kind" = 'approve-timesheet' and n."Link" ~ '^/time/review/{uuid}' and s."Id" = substring(n."Link" from '{uuid}')::uuid and s."WorkspaceId" = n."WorkspaceId";
                """);
            // Time off has no id in its link: the name in the title, when exactly one person here has it.
            migrationBuilder.Sql("""
                with who as (
                  select n."Id", min(m."Id"::text)::uuid as "MemberId" from "Notifications" n join "Members" m on m."WorkspaceId" = n."WorkspaceId" join "Users" u on u."Id" = m."UserId"
                  where n."Kind" in ('approve-leave', 'leave-cancelled') and n."Title" in (u."Name" || ' asked for sick leave', u."Name" || ' asked for leave', u."Name" || ' asked for a half day',
                    u."Name" || ' asked to work from home', u."Name" || ' won''t be away after all', u."Name" || ' took back a leave request')
                  group by n."Id" having count(*) = 1)
                update "Notifications" n set "AboutMemberId" = who."MemberId" from who where who."Id" = n."Id";
                """);
            // 2. Titles no longer say which kind of leave, or how many hours.
            migrationBuilder.Sql("""update "Notifications" set "Title" = regexp_replace("Title", ' asked (for sick leave|for leave|for a half day|to work from home)$', ' asked for time off') where "Kind" = 'approve-leave';""");
            migrationBuilder.Sql("""update "Notifications" set "Title" = regexp_replace("Title", ' sent their timesheet: [0-9.,]+ hours$', ' sent their timesheet') where "Kind" = 'approve-timesheet';""");
            // 3. People who were invited here and haven't joined: shown by address. Without a date they came with the import, under the name their own company gave.
            migrationBuilder.Sql("""update "Members" set "NameHidden" = true where "Status" = 0 and "InvitedAt" is not null;""");
            // 4. Nothing may point into another workspace. Looked at first; nothing is changed or deleted. Rows found are for a person to look at.
            var bad = string.Join(" union all ", Each().Select(l => $"""select '{l.Table}.{l.Column}' as at, count(*) as n from "{l.Table}" x where x."{l.Column}" is not null and not exists (select 1 from "{l.To}" p where p."Id" = x."{l.Column}" and p."WorkspaceId" = x."WorkspaceId")"""));
            migrationBuilder.Sql($"""
                do $check$ declare found text; begin
                  select string_agg(at || ': ' || n, ', ' order by at) into found from ({bad}) b where n > 0;
                  if found is not null then raise exception 'SecAccess stopped, nothing was changed. These rows point at something that is missing or in another workspace: %. See docs/SECURITY.md, Links between tables.', found; end if;
                end $check$;
                """);
            foreach (var to in Links.Keys) migrationBuilder.Sql($"""alter table "{to}" add constraint "UX_{to}_Workspace_Id" unique ("WorkspaceId", "Id");""");
            // Checked at the end of a transaction, so the order in which rows are saved or deleted doesn't matter.
            foreach (var (table, column, to) in Each())
                migrationBuilder.Sql($"""alter table "{table}" add constraint "FK_{table}_{column}_same_workspace" foreign key ("WorkspaceId", "{column}") references "{to}" ("WorkspaceId", "Id") deferrable initially deferred;""");
            // <<< END OF HAND-WRITTEN SQL <<<
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // >>> HAND-WRITTEN SQL >>>
            foreach (var (table, column, _) in Each()) migrationBuilder.Sql($"""alter table "{table}" drop constraint "FK_{table}_{column}_same_workspace";""");
            foreach (var to in Links.Keys) migrationBuilder.Sql($"""alter table "{to}" drop constraint "UX_{to}_Workspace_Id";""");
            // <<< END OF HAND-WRITTEN SQL <<<

            migrationBuilder.DropIndex(
                name: "IX_Notifications_TaskId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "AboutMemberId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "ConversationId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "TaskId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "NameHidden",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "LeftMemberId",
                table: "Conversations");
        }
    }
}
