using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SecContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                table: "OutboxEmails",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FromWorkspace",
                table: "OutboxEmails",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "OutboxEmails",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                table: "OutboxEmails",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // >>> HAND-WRITTEN SQL (keep when migrations are merged, and keep it BEFORE CK_Tasks_SortOrder is added) >>>
            // Tasks whose place in the list became Infinity, NaN or absurdly big get their number as their place: the rule below refuses such rows.
            migrationBuilder.Sql("""update "Tasks" set "SortOrder" = "Number" where not ("SortOrder" between -1000000000000 and 1000000000000);""");
            // States, priorities and days that don't exist, which could be stored before they were checked, go back to the usual ones.
            migrationBuilder.Sql("""update "Tasks" set "Status" = 0 where "Status" not between 0 and 3;""");
            migrationBuilder.Sql("""update "Tasks" set "Priority" = 1 where "Priority" not between 0 and 2;""");
            migrationBuilder.Sql("""update "TaskRepeats" set "Priority" = 1 where "Priority" not between 0 and 2;""");
            migrationBuilder.Sql("""update "Workspaces" set "TimesheetDueDay" = 5 where "TimesheetDueDay" not between 0 and 6;""");
            migrationBuilder.Sql("""update "Workspaces" set "WeeklyReportDay" = 5 where "WeeklyReportDay" not between 0 and 6;""");
            migrationBuilder.Sql("""update "Workspaces" set "WeeklyReportAudience" = 0 where "WeeklyReportAudience" not between 0 and 1;""");
            migrationBuilder.Sql("""update "LeaveRequests" set "Type" = 0 where "Type" not between 0 and 3;""");
            // <<< END OF HAND-WRITTEN SQL <<<

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tasks_SortOrder",
                table: "Tasks",
                sql: "\"SortOrder\" between -1000000000000 and 1000000000000");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxEmails_FromWorkspace_CreatedAt",
                table: "OutboxEmails",
                columns: new[] { "FromWorkspace", "CreatedAt" },
                filter: "\"Kind\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxEmails_To_CreatedAt",
                table: "OutboxEmails",
                columns: new[] { "To", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Tasks_SortOrder",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_OutboxEmails_FromWorkspace_CreatedAt",
                table: "OutboxEmails");

            migrationBuilder.DropIndex(
                name: "IX_OutboxEmails_To_CreatedAt",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "FromWorkspace",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "OutboxEmails");
        }
    }
}
