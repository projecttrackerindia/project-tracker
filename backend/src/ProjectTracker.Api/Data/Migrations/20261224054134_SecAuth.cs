using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProjectTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SecAuth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InviteDomains",
                table: "Workspaces",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "SecondStepFrom",
                table: "Workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SecondStepSince",
                table: "Workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SessionLength",
                table: "Workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Inbox",
                table: "Users",
                type: "character varying(320)",
                maxLength: 320,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<byte[]>(
                name: "Browser",
                table: "LoginCodes",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Known",
                table: "LoginCodes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Letters",
                table: "LoginCodes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "KnownBrowsers",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnownBrowsers", x => new { x.UserId, x.Hash });
                });

            migrationBuilder.CreateTable(
                name: "RecoveryCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Salt = table.Column<byte[]>(type: "bytea", nullable: false),
                    Hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    UsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecoveryCodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SecondSteps",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SecretWrapped = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastStep = table.Column<long>(type: "bigint", nullable: false),
                    Failures = table.Column<int>(type: "integer", nullable: false),
                    FailuresSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecondSteps", x => x.UserId);
                });

            migrationBuilder.CreateTable(
                name: "Sessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Device = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    SecondStepAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SignInTickets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Stage = table.Column<int>(type: "integer", nullable: false),
                    Hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    Browser = table.Column<byte[]>(type: "bytea", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    SecondStepAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignInTickets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Users_Inbox",
                table: "Users",
                column: "Inbox");

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_SessionId",
                table: "RefreshTokens",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryCodes_UserId",
                table: "RecoveryCodes",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_UserId",
                table: "Sessions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_WorkspaceId",
                table: "Sessions",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_SignInTickets_Hash",
                table: "SignInTickets",
                column: "Hash",
                unique: true);

            // ===== HAND-WRITTEN SQL (SecAuth): copy this block when migrations are made again. Safe to run twice. =====
            // Whoever is signed in stays signed in. A sign-in is all refresh tokens with one SessionId; rows from before that existed stand for
            // themselves. Everyone gets a fresh 60 days (30 for owners and admins), counted from today.
            migrationBuilder.Sql("""
                update "RefreshTokens" set "SessionId" = "Id" where "SessionId" = '00000000-0000-0000-0000-000000000000';
                insert into "Sessions" ("Id", "UserId", "WorkspaceId", "CreatedAt", "LastUsedAt", "EndsAt", "RevokedAt", "Device", "SecondStepAt")
                select distinct on (r."SessionId") r."SessionId", r."UserId", r."WorkspaceId",
                    (select min(coalesce(x."SignedInAt", x."CreatedAt")) from "RefreshTokens" x where x."SessionId" = r."SessionId"), now(), now() + interval '60 days', null, left(r."Device", 80), null
                from "RefreshTokens" r where r."RevokedAt" is null and r."ExpiresAt" > now()
                order by r."SessionId", r."CreatedAt" desc
                on conflict ("Id") do nothing;
                """);
            // The mailbox behind each address, for the limit on new workspaces. The same rule as SignUpRules.Inbox.
            migrationBuilder.Sql("""
                update "Users" u set "Inbox" = case when d in ('gmail.com', 'googlemail.com') then replace(n, '.', '') || '@gmail.com' else n || '@' || d end
                from (select "Id", regexp_replace(regexp_replace("Email", '@[^@]*$', ''), '^([^+]+)\+.*$', '\1') n, substring("Email" from '[^@]*$') d from "Users") x
                where x."Id" = u."Id" and u."Email" like '%@%';
                """);
            // ===== END OF HAND-WRITTEN SQL =====
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KnownBrowsers");

            migrationBuilder.DropTable(
                name: "RecoveryCodes");

            migrationBuilder.DropTable(
                name: "SecondSteps");

            migrationBuilder.DropTable(
                name: "Sessions");

            migrationBuilder.DropTable(
                name: "SignInTickets");

            migrationBuilder.DropIndex(
                name: "IX_Users_Inbox",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_RefreshTokens_SessionId",
                table: "RefreshTokens");

            migrationBuilder.DropColumn(
                name: "InviteDomains",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "SecondStepFrom",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "SecondStepSince",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "SessionLength",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "Inbox",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Browser",
                table: "LoginCodes");

            migrationBuilder.DropColumn(
                name: "Known",
                table: "LoginCodes");

            migrationBuilder.DropColumn(
                name: "Letters",
                table: "LoginCodes");
        }
    }
}
