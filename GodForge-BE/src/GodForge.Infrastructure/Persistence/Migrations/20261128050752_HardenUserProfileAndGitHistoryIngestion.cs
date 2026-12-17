using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenUserProfileAndGitHistoryIngestion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_user_stars_unique",
                schema: "identity",
                table: "user_stars");

            migrationBuilder.AddColumn<string>(
                name: "history_backfill_status",
                schema: "repo",
                table: "repositories",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "pending");

            migrationBuilder.AddColumn<string>(
                name: "history_checkpoint_branch",
                schema: "repo",
                table: "repositories",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "history_checkpoint_page",
                schema: "repo",
                table: "repositories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "history_ingested_commit_count",
                schema: "repo",
                table: "repositories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "history_is_complete",
                schema: "repo",
                table: "repositories",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "history_last_backfilled_at",
                schema: "repo",
                table: "repositories",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "updated_at",
                schema: "identity",
                table: "profile_usernames",
                type: "timestamptz",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "author_email_normalized",
                schema: "repo",
                table: "git_commits",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "is_default_branch",
                schema: "repo",
                table: "git_commits",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "parent_count",
                schema: "repo",
                table: "git_commits",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "provider_author_id",
                schema: "repo",
                table: "git_commits",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provider_author_login",
                schema: "repo",
                table: "git_commits",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "category",
                schema: "identity",
                table: "contributions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "git");

            migrationBuilder.CreateTable(
                name: "profile_username_history",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_username = table.Column<string>(type: "character varying(39)", maxLength: 39, nullable: false),
                    previous_username_normalized = table.Column<string>(type: "character varying(39)", maxLength: 39, nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_profile_username_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_profile_username_history_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Idempotent data backfill & deduplication before unique index creation
            migrationBuilder.Sql(@"
                UPDATE repo.git_commits
                SET author_email_normalized = UPPER(BTRIM(author_email))
                WHERE author_email_normalized = '' AND author_email IS NOT NULL AND BTRIM(author_email) <> '';

                UPDATE identity.profile_usernames
                SET updated_at = created_at
                WHERE updated_at < TIMESTAMPTZ '2000-01-01 00:00:00+00';

                DELETE FROM identity.user_stars a
                USING identity.user_stars b
                WHERE a.id > b.id
                  AND a.user_id = b.user_id
                  AND a.project_id IS NOT NULL
                  AND a.project_id = b.project_id;

                DELETE FROM identity.user_stars a
                USING identity.user_stars b
                WHERE a.id > b.id
                  AND a.user_id = b.user_id
                  AND a.repository_id IS NOT NULL
                  AND a.repository_id = b.repository_id;

                DELETE FROM identity.profile_pins a
                USING identity.profile_pins b
                WHERE a.id > b.id
                  AND a.user_id = b.user_id
                  AND a.project_id IS NOT NULL
                  AND a.project_id = b.project_id;

                DELETE FROM identity.profile_pins a
                USING identity.profile_pins b
                WHERE a.id > b.id
                  AND a.user_id = b.user_id
                  AND a.repository_id IS NOT NULL
                  AND a.repository_id = b.repository_id;

                DELETE FROM identity.contributions a
                USING identity.contributions b
                WHERE a.id > b.id
                  AND a.user_id = b.user_id
                  AND a.source_type = b.source_type
                  AND a.source_key = b.source_key
                  AND a.contribution_type = b.contribution_type;
            ");

            migrationBuilder.CreateIndex(
                name: "ux_user_stars_user_project",
                schema: "identity",
                table: "user_stars",
                columns: new[] { "user_id", "project_id" },
                unique: true,
                filter: "project_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_user_stars_user_repo",
                schema: "identity",
                table: "user_stars",
                columns: new[] { "user_id", "repository_id" },
                unique: true,
                filter: "repository_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_profile_pins_user_project",
                schema: "identity",
                table: "profile_pins",
                columns: new[] { "user_id", "project_id" },
                unique: true,
                filter: "project_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_profile_pins_user_repo",
                schema: "identity",
                table: "profile_pins",
                columns: new[] { "user_id", "repository_id" },
                unique: true,
                filter: "repository_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_profile_pins_order_range",
                schema: "identity",
                table: "profile_pins",
                sql: "pin_order >= 0 AND pin_order < 6");

            migrationBuilder.CreateIndex(
                name: "ix_git_commits_author_email_norm_time",
                schema: "repo",
                table: "git_commits",
                columns: new[] { "author_email_normalized", "authored_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_git_commits_provider_author",
                schema: "repo",
                table: "git_commits",
                column: "provider_author_id",
                filter: "provider_author_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_contributions_user_cat_time",
                schema: "identity",
                table: "contributions",
                columns: new[] { "user_id", "category", "occurred_at_utc" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ux_contributions_user_source_key",
                schema: "identity",
                table: "contributions",
                columns: new[] { "user_id", "source_type", "source_key", "contribution_type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_profile_username_history_prev_time",
                schema: "identity",
                table: "profile_username_history",
                columns: new[] { "previous_username_normalized", "changed_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_profile_username_history_user",
                schema: "identity",
                table: "profile_username_history",
                column: "user_id");

            // Idempotent backfill: auto-assign safe usernames (never from email) for existing active users without one,
            // and backfill verified Git commit contributions into identity.contributions.
            migrationBuilder.Sql(@"
                INSERT INTO identity.profile_usernames (id, user_id, username, username_normalized, created_at, updated_at)
                SELECT
                    u.id,
                    u.id,
                    LEFT(
                        COALESCE(
                            NULLIF(TRIM(BOTH '-' FROM REGEXP_REPLACE(LOWER(u.display_name), '[^a-z0-9]+', '-', 'g')), ''),
                            'creator'
                        ),
                        24
                    ) || '-' || LEFT(REPLACE(u.id::text, '-', ''), 6),
                    LOWER(
                        LEFT(
                            COALESCE(
                                NULLIF(TRIM(BOTH '-' FROM REGEXP_REPLACE(LOWER(u.display_name), '[^a-z0-9]+', '-', 'g')), ''),
                                'creator'
                            ),
                            24
                        ) || '-' || LEFT(REPLACE(u.id::text, '-', ''), 6)
                    ),
                    COALESCE(u.created_at, NOW()),
                    COALESCE(u.created_at, NOW())
                FROM identity.users u
                LEFT JOIN identity.profile_usernames pu ON pu.user_id = u.id
                WHERE pu.id IS NULL
                  AND u.deleted_at IS NULL
                ON CONFLICT DO NOTHING;

                INSERT INTO identity.contributions (id, user_id, project_id, repository_id, category, contribution_type, source_type, source_key, occurred_at_utc, attribution_source, created_at)
                SELECT
                    gc.id,
                    u.id,
                    r.project_id,
                    r.id,
                    'git',
                    'commit_created',
                    'git',
                    REPLACE(r.id::text, '-', '') || ':' || LOWER(gc.hash),
                    gc.authored_at,
                    'email_verified',
                    NOW()
                FROM repo.git_commits gc
                INNER JOIN repo.repositories r ON r.id = gc.repository_id AND r.deleted_at IS NULL
                INNER JOIN identity.users u ON u.normalized_email = gc.author_email_normalized
                WHERE u.email_verified_at IS NOT NULL
                  AND u.status = 'Active'
                  AND u.deleted_at IS NULL
                  AND gc.parent_count <= 1
                  AND gc.authored_at <= NOW() + INTERVAL '5 minutes'
                ON CONFLICT (user_id, source_type, source_key, contribution_type) DO NOTHING;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "profile_username_history",
                schema: "identity");

            migrationBuilder.DropIndex(
                name: "ux_user_stars_user_project",
                schema: "identity",
                table: "user_stars");

            migrationBuilder.DropIndex(
                name: "ux_user_stars_user_repo",
                schema: "identity",
                table: "user_stars");

            migrationBuilder.DropIndex(
                name: "ux_profile_pins_user_project",
                schema: "identity",
                table: "profile_pins");

            migrationBuilder.DropIndex(
                name: "ux_profile_pins_user_repo",
                schema: "identity",
                table: "profile_pins");

            migrationBuilder.DropCheckConstraint(
                name: "ck_profile_pins_order_range",
                schema: "identity",
                table: "profile_pins");

            migrationBuilder.DropIndex(
                name: "ix_git_commits_author_email_norm_time",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropIndex(
                name: "ix_git_commits_provider_author",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropIndex(
                name: "ix_contributions_user_cat_time",
                schema: "identity",
                table: "contributions");

            migrationBuilder.DropIndex(
                name: "ux_contributions_user_source_key",
                schema: "identity",
                table: "contributions");

            migrationBuilder.DropColumn(
                name: "history_backfill_status",
                schema: "repo",
                table: "repositories");

            migrationBuilder.DropColumn(
                name: "history_checkpoint_branch",
                schema: "repo",
                table: "repositories");

            migrationBuilder.DropColumn(
                name: "history_checkpoint_page",
                schema: "repo",
                table: "repositories");

            migrationBuilder.DropColumn(
                name: "history_ingested_commit_count",
                schema: "repo",
                table: "repositories");

            migrationBuilder.DropColumn(
                name: "history_is_complete",
                schema: "repo",
                table: "repositories");

            migrationBuilder.DropColumn(
                name: "history_last_backfilled_at",
                schema: "repo",
                table: "repositories");

            migrationBuilder.DropColumn(
                name: "updated_at",
                schema: "identity",
                table: "profile_usernames");

            migrationBuilder.DropColumn(
                name: "author_email_normalized",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropColumn(
                name: "is_default_branch",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropColumn(
                name: "parent_count",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropColumn(
                name: "provider_author_id",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropColumn(
                name: "provider_author_login",
                schema: "repo",
                table: "git_commits");

            migrationBuilder.DropColumn(
                name: "category",
                schema: "identity",
                table: "contributions");

            migrationBuilder.CreateIndex(
                name: "ux_user_stars_unique",
                schema: "identity",
                table: "user_stars",
                columns: new[] { "user_id", "project_id", "repository_id" },
                unique: true);
        }
    }
}
