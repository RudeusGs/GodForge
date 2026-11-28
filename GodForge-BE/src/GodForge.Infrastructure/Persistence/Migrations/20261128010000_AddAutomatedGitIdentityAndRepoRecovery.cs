using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAutomatedGitIdentityAndRepoRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_forgejo_identities_provider_user_id",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.AlterColumn<long>(
                name: "provider_user_id",
                schema: "repo",
                table: "forgejo_identities",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<string>(
                name: "login",
                schema: "repo",
                table: "forgejo_identities",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "verified_at",
                schema: "repo",
                table: "forgejo_identities",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<int>(
                name: "attempt_count",
                schema: "repo",
                table: "forgejo_identities",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "last_error_code",
                schema: "repo",
                table: "forgejo_identities",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provision_marker",
                schema: "repo",
                table: "forgejo_identities",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source",
                schema: "repo",
                table: "forgejo_identities",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "ManualLegacy");

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "repo",
                table: "forgejo_identities",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Ready");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "updated_at",
                schema: "repo",
                table: "forgejo_identities",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "NOW()");

            migrationBuilder.Sql(
                """
                UPDATE repo.forgejo_identities
                SET updated_at = COALESCE(verified_at, NOW())
                WHERE verified_at IS NOT NULL;
                """);

            migrationBuilder.AddColumn<long>(
                name: "provision_generation",
                schema: "repo",
                table: "repositories",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateIndex(
                name: "ix_forgejo_identities_provider_user_id",
                schema: "repo",
                table: "forgejo_identities",
                column: "provider_user_id",
                unique: true,
                filter: "provider_user_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_forgejo_identities_provider_user_id",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "attempt_count",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "last_error_code",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "provision_marker",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "source",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "updated_at",
                schema: "repo",
                table: "forgejo_identities");

            migrationBuilder.DropColumn(
                name: "provision_generation",
                schema: "repo",
                table: "repositories");

            migrationBuilder.AlterColumn<long>(
                name: "provider_user_id",
                schema: "repo",
                table: "forgejo_identities",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "login",
                schema: "repo",
                table: "forgejo_identities",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "verified_at",
                schema: "repo",
                table: "forgejo_identities",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_forgejo_identities_provider_user_id",
                schema: "repo",
                table: "forgejo_identities",
                column: "provider_user_id",
                unique: true);
        }
    }
}
