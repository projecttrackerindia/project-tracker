using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Chat2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Forwarded",
                table: "Messages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "MentionsAll",
                table: "Messages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PinnedAt",
                table: "Messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PinnedByMemberId",
                table: "Messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "QuotedMessageId",
                table: "Messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CreatedByMemberId",
                table: "Conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Alerts",
                table: "ConversationMembers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsAdmin",
                table: "ConversationMembers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MutedUntil",
                table: "ConversationMembers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MessageMentions",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessageMentions", x => new { x.MessageId, x.MemberId });
                    table.ForeignKey(
                        name: "FK_MessageMentions_Messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "Messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ThreadSeen",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ThreadSeen", x => new { x.MessageId, x.MemberId });
                    table.ForeignKey(
                        name: "FK_ThreadSeen_Messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "Messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_Chat",
                table: "Notifications",
                columns: new[] { "RecipientMemberId", "Link" },
                filter: "\"Kind\" = 'message'");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_Pinned",
                table: "Messages",
                column: "ConversationId",
                filter: "\"PinnedAt\" is not null");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_WorkspaceId_CreatedAt_Id",
                table: "Messages",
                columns: new[] { "WorkspaceId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MessageMentions_MemberId",
                table: "MessageMentions",
                column: "MemberId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MessageMentions");

            migrationBuilder.DropTable(
                name: "ThreadSeen");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_Chat",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Messages_Pinned",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_WorkspaceId_CreatedAt_Id",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "Forwarded",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "MentionsAll",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "PinnedAt",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "PinnedByMemberId",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "QuotedMessageId",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "CreatedByMemberId",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "Alerts",
                table: "ConversationMembers");

            migrationBuilder.DropColumn(
                name: "IsAdmin",
                table: "ConversationMembers");

            migrationBuilder.DropColumn(
                name: "MutedUntil",
                table: "ConversationMembers");
        }
    }
}
