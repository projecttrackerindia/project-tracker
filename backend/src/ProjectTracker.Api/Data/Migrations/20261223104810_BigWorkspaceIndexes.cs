using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BigWorkspaceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Timesheets_WorkspaceId_WeekStart",
                table: "Timesheets",
                columns: new[] { "WorkspaceId", "WeekStart" });

            migrationBuilder.CreateIndex(
                name: "IX_TimeEntries_ProjectId",
                table: "TimeEntries",
                column: "ProjectId")
                .Annotation("Npgsql:IndexInclude", new[] { "Minutes" });

            migrationBuilder.CreateIndex(
                name: "IX_TimeEntries_TaskId",
                table: "TimeEntries",
                column: "TaskId")
                .Annotation("Npgsql:IndexInclude", new[] { "Minutes" });

            migrationBuilder.CreateIndex(
                name: "IX_TimeEntries_WorkspaceId_Date",
                table: "TimeEntries",
                columns: new[] { "WorkspaceId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_WorkspaceId_CompletedAt",
                table: "Tasks",
                columns: new[] { "WorkspaceId", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_WorkspaceId_SortOrder",
                table: "Tasks",
                columns: new[] { "WorkspaceId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_WorkspaceId_Status_DueDate",
                table: "Tasks",
                columns: new[] { "WorkspaceId", "Status", "DueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_TaskDependencies_DependsOnTaskId",
                table: "TaskDependencies",
                column: "DependsOnTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_ParentMessageId",
                table: "Messages",
                column: "ParentMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_ProjectId",
                table: "Conversations",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ConversationMembers_MemberId",
                table: "ConversationMembers",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_Comments_TaskId",
                table: "Comments",
                column: "TaskId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Timesheets_WorkspaceId_WeekStart",
                table: "Timesheets");

            migrationBuilder.DropIndex(
                name: "IX_TimeEntries_ProjectId",
                table: "TimeEntries");

            migrationBuilder.DropIndex(
                name: "IX_TimeEntries_TaskId",
                table: "TimeEntries");

            migrationBuilder.DropIndex(
                name: "IX_TimeEntries_WorkspaceId_Date",
                table: "TimeEntries");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_WorkspaceId_CompletedAt",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_WorkspaceId_SortOrder",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_WorkspaceId_Status_DueDate",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_TaskDependencies_DependsOnTaskId",
                table: "TaskDependencies");

            migrationBuilder.DropIndex(
                name: "IX_Messages_ParentMessageId",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Conversations_ProjectId",
                table: "Conversations");

            migrationBuilder.DropIndex(
                name: "IX_ConversationMembers_MemberId",
                table: "ConversationMembers");

            migrationBuilder.DropIndex(
                name: "IX_Comments_TaskId",
                table: "Comments");
        }
    }
}
