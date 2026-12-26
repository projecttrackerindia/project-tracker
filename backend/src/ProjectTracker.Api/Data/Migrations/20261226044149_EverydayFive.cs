using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class EverydayFive : Migration
    {
        private static readonly (string Table, string Column)[] Own = [("ChatReports", "ReporterMemberId"), ("ChatReports", "AboutMemberId"), ("ChatReports", "ClosedByMemberId"), ("MemberBlocks", "MemberId"), ("MemberBlocks", "BlockedMemberId")];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "LastHoursAskDate",
                table: "Workspaces",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClearedAt",
                table: "Notifications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TargetId",
                table: "Notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ChatReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReporterMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    AboutMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    NoteCipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    TextCipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedByMemberId = table.Column<Guid>(type: "uuid", nullable: true),
                    MessageRemoved = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChatReports_Members_AboutMemberId",
                        column: x => x.AboutMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChatReports_Members_ReporterMemberId",
                        column: x => x.ReporterMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MemberBlocks",
                columns: table => new
                {
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    BlockedMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberBlocks", x => new { x.MemberId, x.BlockedMemberId });
                    table.ForeignKey(
                        name: "FK_MemberBlocks_Members_BlockedMemberId",
                        column: x => x.BlockedMemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MemberBlocks_Members_MemberId",
                        column: x => x.MemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChatReports_AboutMemberId",
                table: "ChatReports",
                column: "AboutMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ChatReports_ReporterMemberId",
                table: "ChatReports",
                column: "ReporterMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ChatReports_WorkspaceId_ClosedAt",
                table: "ChatReports",
                columns: new[] { "WorkspaceId", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MemberBlocks_BlockedMemberId",
                table: "MemberBlocks",
                column: "BlockedMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_MemberBlocks_WorkspaceId",
                table: "MemberBlocks",
                column: "WorkspaceId");

            // >>> HAND-WRITTEN SQL >>> The database's own rule: nothing may point into another workspace (SecAccess). Checked at the end of a transaction.
            foreach (var (table, column) in Own)
                migrationBuilder.Sql($"""alter table "{table}" add constraint "FK_{table}_{column}_same_workspace" foreign key ("WorkspaceId", "{column}") references "Members" ("WorkspaceId", "Id") deferrable initially deferred;""");
            // <<< END OF HAND-WRITTEN SQL <<<
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChatReports");

            migrationBuilder.DropTable(
                name: "MemberBlocks");

            migrationBuilder.DropColumn(
                name: "LastHoursAskDate",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "ClearedAt",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "TargetId",
                table: "Notifications");
        }
    }
}
