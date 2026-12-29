using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmailChoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "LastDigestDate",
                table: "Workspaces",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Data",
                table: "OutboxEmails",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "GroupKey",
                table: "OutboxEmails",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SendAfter",
                table: "OutboxEmails",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnsubscribeUrl",
                table: "OutboxEmails",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "EmailOff",
                table: "Members",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InviteRemindedAt",
                table: "Members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InvitedAt",
                table: "Members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "InvitedByMemberId",
                table: "Members",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastDigestDate",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "Data",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "GroupKey",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "SendAfter",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "UnsubscribeUrl",
                table: "OutboxEmails");

            migrationBuilder.DropColumn(
                name: "EmailOff",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "InviteRemindedAt",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "InvitedAt",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "InvitedByMemberId",
                table: "Members");
        }
    }
}
