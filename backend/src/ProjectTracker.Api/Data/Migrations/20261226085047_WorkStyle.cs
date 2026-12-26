using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkStyle : Migration
    {
        private static readonly (string Table, string Column, string To)[] Own = [("ProjectPhases", "ProjectId", "Projects"), ("ProjectTemplates", "CreatedByMemberId", "Members"), ("Tasks", "StatusId", "WorkStatuses"), ("Tasks", "PhaseId", "ProjectPhases")];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PriorityNames",
                table: "Workspaces",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "PhaseId",
                table: "Tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StatusId",
                table: "Tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "HiddenStatuses",
                table: "Projects",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.CreateTable(
                name: "ProjectPhases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    Finished = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectPhases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectPhases_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CreatedByMemberId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectTemplates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkStatuses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Group = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    IsBase = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkStatuses", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_PhaseId",
                table: "Tasks",
                column: "PhaseId");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_StatusId",
                table: "Tasks",
                column: "StatusId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPhases_ProjectId_SortOrder",
                table: "ProjectPhases",
                columns: new[] { "ProjectId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTemplates_WorkspaceId",
                table: "ProjectTemplates",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkStatuses_WorkspaceId_Group",
                table: "WorkStatuses",
                columns: new[] { "WorkspaceId", "Group" });

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_ProjectPhases_PhaseId",
                table: "Tasks",
                column: "PhaseId",
                principalTable: "ProjectPhases",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_WorkStatuses_StatusId",
                table: "Tasks",
                column: "StatusId",
                principalTable: "WorkStatuses",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // >>> HAND-WRITTEN SQL >>> The database's own rule: nothing may point into another workspace (SecAccess). Checked at the end of a transaction.
            foreach (var to in new[] { "WorkStatuses", "ProjectPhases" }) migrationBuilder.Sql($"""alter table "{to}" add constraint "UX_{to}_Workspace_Id" unique ("WorkspaceId", "Id");""");
            foreach (var (table, column, to) in Own)
                migrationBuilder.Sql($"""alter table "{table}" add constraint "FK_{table}_{column}_same_workspace" foreign key ("WorkspaceId", "{column}") references "{to}" ("WorkspaceId", "Id") deferrable initially deferred;""");
            // <<< END OF HAND-WRITTEN SQL <<<
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, column, _) in Own) migrationBuilder.Sql($"""alter table "{table}" drop constraint "FK_{table}_{column}_same_workspace";""");

            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_ProjectPhases_PhaseId",
                table: "Tasks");

            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_WorkStatuses_StatusId",
                table: "Tasks");

            migrationBuilder.DropTable(
                name: "ProjectPhases");

            migrationBuilder.DropTable(
                name: "ProjectTemplates");

            migrationBuilder.DropTable(
                name: "WorkStatuses");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_PhaseId",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_StatusId",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "PriorityNames",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "PhaseId",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "StatusId",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "HiddenStatuses",
                table: "Projects");
        }
    }
}
