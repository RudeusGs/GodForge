using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserProfileAndContributionSystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "company_name",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "location",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "profile_visibility",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "authenticated");

            migrationBuilder.AddColumn<bool>(
                name: "show_private_contributions",
                schema: "identity",
                table: "user_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "social_links",
                schema: "identity",
                table: "user_profiles",
                type: "jsonb",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_emoji",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_message",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "website_url",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "contributions",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contribution_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    source_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    source_key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    attribution_source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contributions", x => x.id);
                    table.ForeignKey(
                        name: "fk_contributions_git_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_contributions_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_contributions_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "profile_pins",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: true),
                    pin_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_profile_pins", x => x.id);
                    table.CheckConstraint("ck_profile_pins_xor_project_repo", "(project_id IS NOT NULL AND repository_id IS NULL) OR \n              (project_id IS NULL AND repository_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_profile_pins_git_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_profile_pins_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_profile_pins_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "profile_readmes",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    markdown_content = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_profile_readmes", x => x.id);
                    table.ForeignKey(
                        name: "fk_profile_readmes_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "profile_usernames",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    username = table.Column<string>(type: "character varying(39)", maxLength: 39, nullable: false),
                    username_normalized = table.Column<string>(type: "character varying(39)", maxLength: 39, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_profile_usernames", x => x.id);
                    table.ForeignKey(
                        name: "fk_profile_usernames_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_followers",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    follower_id = table.Column<Guid>(type: "uuid", nullable: false),
                    following_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_followers", x => x.id);
                    table.CheckConstraint("ck_user_followers_no_self_follow", "follower_id != following_id");
                    table.ForeignKey(
                        name: "fk_user_followers_users_follower_id",
                        column: x => x.follower_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_followers_users_following_id",
                        column: x => x.following_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_stars",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_stars", x => x.id);
                    table.CheckConstraint("ck_user_stars_xor_project_repo", "(project_id IS NOT NULL AND repository_id IS NULL) OR \n              (project_id IS NULL AND repository_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_user_stars_git_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_stars_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_stars_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_contributions_project_id",
                schema: "identity",
                table: "contributions",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_contributions_repository_id",
                schema: "identity",
                table: "contributions",
                column: "repository_id");

            migrationBuilder.CreateIndex(
                name: "ix_contributions_source",
                schema: "identity",
                table: "contributions",
                columns: new[] { "source_type", "source_key" });

            migrationBuilder.CreateIndex(
                name: "ix_contributions_user_project",
                schema: "identity",
                table: "contributions",
                columns: new[] { "user_id", "project_id" });

            migrationBuilder.CreateIndex(
                name: "ix_contributions_user_time",
                schema: "identity",
                table: "contributions",
                columns: new[] { "user_id", "occurred_at_utc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_profile_pins_project_id",
                schema: "identity",
                table: "profile_pins",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_profile_pins_repository_id",
                schema: "identity",
                table: "profile_pins",
                column: "repository_id");

            migrationBuilder.CreateIndex(
                name: "ux_profile_pins_user_order",
                schema: "identity",
                table: "profile_pins",
                columns: new[] { "user_id", "pin_order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_profile_readmes_user_id",
                schema: "identity",
                table: "profile_readmes",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_profile_usernames_normalized",
                schema: "identity",
                table: "profile_usernames",
                column: "username_normalized",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_profile_usernames_user_id",
                schema: "identity",
                table: "profile_usernames",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_followers_following",
                schema: "identity",
                table: "user_followers",
                column: "following_id");

            migrationBuilder.CreateIndex(
                name: "ux_user_followers_relationship",
                schema: "identity",
                table: "user_followers",
                columns: new[] { "follower_id", "following_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_stars_project_id",
                schema: "identity",
                table: "user_stars",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_stars_repository_id",
                schema: "identity",
                table: "user_stars",
                column: "repository_id");

            migrationBuilder.CreateIndex(
                name: "ux_user_stars_unique",
                schema: "identity",
                table: "user_stars",
                columns: new[] { "user_id", "project_id", "repository_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "contributions",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "profile_pins",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "profile_readmes",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "profile_usernames",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "user_followers",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "user_stars",
                schema: "identity");

            migrationBuilder.DropColumn(
                name: "location",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "profile_visibility",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "show_private_contributions",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "social_links",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "status_emoji",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "status_message",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "website_url",
                schema: "identity",
                table: "user_profiles");

            migrationBuilder.AlterColumn<string>(
                name: "company_name",
                schema: "identity",
                table: "user_profiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(255)",
                oldMaxLength: 255,
                oldNullable: true);
        }
    }
}
