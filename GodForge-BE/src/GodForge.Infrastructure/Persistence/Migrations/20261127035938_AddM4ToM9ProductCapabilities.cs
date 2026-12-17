using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddM4ToM9ProductCapabilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "artifact_id",
                schema: "storage",
                table: "report_exports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "base_commit_sha",
                schema: "storage",
                table: "report_exports",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "format",
                schema: "storage",
                table: "report_exports",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "head_commit_sha",
                schema: "storage",
                table: "report_exports",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "job_id",
                schema: "storage",
                table: "report_exports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provenance_json",
                schema: "storage",
                table: "report_exports",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "requested_by",
                schema: "storage",
                table: "report_exports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "analysis_profile_key",
                schema: "analysis",
                table: "analysis_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "execution_mode",
                schema: "analysis",
                table: "analysis_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "input_hash",
                schema: "analysis",
                table: "analysis_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "parser_version",
                schema: "analysis",
                table: "analysis_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "rule_set_version",
                schema: "analysis",
                table: "analysis_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "finding_states",
                schema: "collab",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stable_finding_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    rule_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    file_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    node_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    priority = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    assignee_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    due_date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    resolution_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    first_seen_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_seen_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_finding_states", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "finding_status_history",
                schema: "collab",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    finding_state_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    to_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_finding_status_history", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vault_asset_download_audits",
                schema: "storage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vault_asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vault_asset_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vault_asset_download_audits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vault_asset_manifests",
                schema: "storage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    logical_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    vault_asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    sha256hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vault_asset_manifests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vault_asset_permissions",
                schema: "storage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vault_asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    granted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vault_asset_permissions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vault_asset_versions",
                schema: "storage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vault_asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    object_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    sha256hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    mime_type = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    quarantine_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vault_asset_versions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vault_assets",
                schema: "storage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    logical_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    visibility = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    current_version_number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    license_spdx = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vault_assets", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_finding_states_project_id_stable_finding_key",
                schema: "collab",
                table: "finding_states",
                columns: new[] { "project_id", "stable_finding_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_finding_states_project_id_status",
                schema: "collab",
                table: "finding_states",
                columns: new[] { "project_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_finding_status_history_finding_state_id_created_at",
                schema: "collab",
                table: "finding_status_history",
                columns: new[] { "finding_state_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_vault_asset_download_audits_project_id_created_at",
                schema: "storage",
                table: "vault_asset_download_audits",
                columns: new[] { "project_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_vault_asset_download_audits_vault_asset_id_created_at",
                schema: "storage",
                table: "vault_asset_download_audits",
                columns: new[] { "vault_asset_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_vault_asset_manifests_project_id_logical_path",
                schema: "storage",
                table: "vault_asset_manifests",
                columns: new[] { "project_id", "logical_path" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vault_asset_permissions_vault_asset_id_subject_type_subject",
                schema: "storage",
                table: "vault_asset_permissions",
                columns: new[] { "vault_asset_id", "subject_type", "subject_id" });

            migrationBuilder.CreateIndex(
                name: "ix_vault_asset_versions_sha256hash",
                schema: "storage",
                table: "vault_asset_versions",
                column: "sha256hash");

            migrationBuilder.CreateIndex(
                name: "ix_vault_asset_versions_vault_asset_id_version_number",
                schema: "storage",
                table: "vault_asset_versions",
                columns: new[] { "vault_asset_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vault_assets_project_id_logical_path",
                schema: "storage",
                table: "vault_assets",
                columns: new[] { "project_id", "logical_path" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_vault_assets_project_id_visibility",
                schema: "storage",
                table: "vault_assets",
                columns: new[] { "project_id", "visibility" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "finding_states",
                schema: "collab");

            migrationBuilder.DropTable(
                name: "finding_status_history",
                schema: "collab");

            migrationBuilder.DropTable(
                name: "vault_asset_download_audits",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "vault_asset_manifests",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "vault_asset_permissions",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "vault_asset_versions",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "vault_assets",
                schema: "storage");

            migrationBuilder.DropColumn(
                name: "artifact_id",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "base_commit_sha",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "format",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "head_commit_sha",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "job_id",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "provenance_json",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "requested_by",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "analysis_profile_key",
                schema: "analysis",
                table: "analysis_runs");

            migrationBuilder.DropColumn(
                name: "execution_mode",
                schema: "analysis",
                table: "analysis_runs");

            migrationBuilder.DropColumn(
                name: "input_hash",
                schema: "analysis",
                table: "analysis_runs");

            migrationBuilder.DropColumn(
                name: "parser_version",
                schema: "analysis",
                table: "analysis_runs");

            migrationBuilder.DropColumn(
                name: "rule_set_version",
                schema: "analysis",
                table: "analysis_runs");
        }
    }
}
