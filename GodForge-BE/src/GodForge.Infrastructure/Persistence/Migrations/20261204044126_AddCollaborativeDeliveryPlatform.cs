using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCollaborativeDeliveryPlatform : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_review_threads_project_id",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.EnsureSchema(
                name: "delivery");

            migrationBuilder.AlterColumn<string>(
                name: "target_id",
                schema: "collab",
                table: "review_threads",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.AlterColumn<Guid>(
                name: "repository_id",
                schema: "collab",
                table: "review_threads",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "anchor_status",
                schema: "collab",
                table: "review_threads",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "current");

            migrationBuilder.AddColumn<string>(
                name: "branch_name",
                schema: "collab",
                table: "review_threads",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "commit_sha",
                schema: "collab",
                table: "review_threads",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "context_fingerprint",
                schema: "collab",
                table: "review_threads",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "context_snippet",
                schema: "collab",
                table: "review_threads",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "context_type",
                schema: "collab",
                table: "review_threads",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "finding");

            migrationBuilder.AddColumn<string>(
                name: "diff_side",
                schema: "collab",
                table: "review_threads",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "end_column",
                schema: "collab",
                table: "review_threads",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "end_line",
                schema: "collab",
                table: "review_threads",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "file_path",
                schema: "collab",
                table: "review_threads",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pull_request_id",
                schema: "collab",
                table: "review_threads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reopened_at",
                schema: "collab",
                table: "review_threads",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reopened_by",
                schema: "collab",
                table: "review_threads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "resolved_at",
                schema: "collab",
                table: "review_threads",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_by",
                schema: "collab",
                table: "review_threads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "review_revision_sha",
                schema: "collab",
                table: "review_threads",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "start_column",
                schema: "collab",
                table: "review_threads",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "start_line",
                schema: "collab",
                table: "review_threads",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "title",
                schema: "collab",
                table: "review_threads",
                type: "character varying(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "collab",
                table: "review_threads",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                schema: "collab",
                table: "review_thread_comments",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                schema: "collab",
                table: "review_thread_comments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "edit_count",
                schema: "collab",
                table: "review_thread_comments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "edited_at",
                schema: "collab",
                table: "review_thread_comments",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "edited_by",
                schema: "collab",
                table: "review_thread_comments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_deleted",
                schema: "collab",
                table: "review_thread_comments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "mentioned_user_ids_json",
                schema: "collab",
                table: "review_thread_comments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "moderation_reason",
                schema: "collab",
                table: "review_thread_comments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "parent_comment_id",
                schema: "collab",
                table: "review_thread_comments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "collab",
                table: "review_thread_comments",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "dedupe_key",
                schema: "collab",
                table: "notifications",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "branch_finding_states",
                schema: "collab",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    stable_finding_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    finding_state_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    first_observed_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    last_observed_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    last_evaluated_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    verified_fixed_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    verified_rule_set_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    fix_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    linked_pull_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    suppression_scope = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    reappearance_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    last_evaluated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_branch_finding_states", x => x.id);
                    table.ForeignKey(
                        name: "fk_branch_finding_states_git_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_branch_finding_states_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "finding_occurrences",
                schema: "collab",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    analysis_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    branch_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    stable_finding_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    rule_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    rule_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    rule_set_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    severity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    file_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    node_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    line_number = table.Column<int>(type: "integer", nullable: true),
                    message = table.Column<string>(type: "text", nullable: false),
                    evidence_json = table.Column<string>(type: "jsonb", nullable: true),
                    is_suppressed = table.Column<bool>(type: "boolean", nullable: false),
                    observed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_finding_occurrences", x => x.id);
                    table.ForeignKey(
                        name: "fk_finding_occurrences_git_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_finding_occurrences_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "milestones",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    target_date = table.Column<DateOnly>(type: "date", nullable: true),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    delivery_criteria_json = table.Column<string>(type: "jsonb", nullable: false),
                    planned_weight = table.Column<decimal>(type: "numeric(10,2)", nullable: true),
                    related_milestone_ids_json = table.Column<string>(type: "jsonb", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    accepted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    acceptance_notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_milestones", x => x.id);
                    table.ForeignKey(
                        name: "fk_milestones_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_delivery_policies",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    required_approvals = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    required_reviewer_roles_json = table.Column<string>(type: "jsonb", nullable: false),
                    prevent_self_approval = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    require_resolved_discussions = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    require_analysis_checks = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    block_on_critical_findings = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    require_target_branch_protection = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    invalidate_approvals_on_push = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    auto_analyze_branches_json = table.Column<string>(type: "jsonb", nullable: false),
                    auto_analyze_pull_requests = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    default_code_acceptance_policy_json = table.Column<string>(type: "jsonb", nullable: false),
                    default_non_code_acceptance_policy_json = table.Column<string>(type: "jsonb", nullable: false),
                    project_timezone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    estimation_unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    work_item_key_prefix = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    allow_single_member_self_acceptance = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_delivery_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_delivery_policies_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_member_capacities",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    weekly_capacity_effort = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_member_capacities", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_member_capacities_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_project_member_capacities_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_member_delegations",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    granted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    granted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    revoked_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_member_delegations", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_member_delegations_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_project_member_delegations_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_plans",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    objectives = table.Column<string>(type: "text", nullable: false),
                    planned_start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    planned_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    project_timezone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    phases_json = table.Column<string>(type: "jsonb", nullable: false),
                    delivery_criteria_json = table.Column<string>(type: "jsonb", nullable: false),
                    acceptance_criteria_json = table.Column<string>(type: "jsonb", nullable: false),
                    assumptions = table.Column<string>(type: "text", nullable: false),
                    current_version_number = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    approved_baseline_version_number = table.Column<int>(type: "integer", nullable: true),
                    approved_baseline_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    approved_baseline_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_plans", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_plans_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_progress_snapshots",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_date = table.Column<DateOnly>(type: "date", nullable: false),
                    project_timezone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    estimation_method = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    total_planned_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    accepted_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    in_progress_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    in_review_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    awaiting_acceptance_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    blocked_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    overdue_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    baseline_planned_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    added_scope_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    removed_scope_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    reopened_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    remaining_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    planned_progress_percent = table.Column<decimal>(type: "numeric(6,2)", nullable: true),
                    official_progress_percent = table.Column<decimal>(type: "numeric(6,2)", nullable: true),
                    schedule_variance_percent = table.Column<decimal>(type: "numeric(6,2)", nullable: true),
                    milestone_summary_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_progress_snapshots", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_progress_snapshots_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_work_item_sequences",
                schema: "delivery",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    prefix = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    next_number = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_work_item_sequences", x => x.project_id);
                    table.ForeignKey(
                        name: "fk_project_work_item_sequences_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pull_requests",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_pr_number = table.Column<long>(type: "bigint", nullable: false),
                    provider_pr_id = table.Column<long>(type: "bigint", nullable: true),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    is_draft = table.Column<bool>(type: "boolean", nullable: false),
                    source_branch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    target_branch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    head_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    base_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    merge_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    author_external_login = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    provider_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    mergeable_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    sync_state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    last_sync_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    last_synced_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    provider_updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    merged_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    merged_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pull_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_pull_requests_git_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_pull_requests_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "review_anchor_mappings",
                schema: "collab",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    thread_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    mapped_file_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    mapped_start_line = table.Column<int>(type: "integer", nullable: true),
                    mapped_end_line = table.Column<int>(type: "integer", nullable: true),
                    mapping_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    explanation = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_anchor_mappings", x => x.id);
                    table.ForeignKey(
                        name: "fk_review_anchor_mappings_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_review_anchor_mappings_review_threads_thread_id",
                        column: x => x.thread_id,
                        principalSchema: "collab",
                        principalTable: "review_threads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "review_comment_edit_history",
                schema: "collab",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    comment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_content = table.Column<string>(type: "text", nullable: false),
                    edited_by = table.Column<Guid>(type: "uuid", nullable: false),
                    edited_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_comment_edit_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_review_comment_edit_history_review_thread_comments_comment_",
                        column: x => x.comment_id,
                        principalSchema: "collab",
                        principalTable: "review_thread_comments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sprints",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    milestone_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    goal = table.Column<string>(type: "text", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    capacity_effort = table.Column<decimal>(type: "numeric(10,2)", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sprints", x => x.id);
                    table.ForeignKey(
                        name: "fk_sprints_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_item_saved_filters",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    is_shared = table.Column<bool>(type: "boolean", nullable: false),
                    filter_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_saved_filters", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_saved_filters_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "milestone_acceptance_records",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    milestone_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    evidence_json = table.Column<string>(type: "jsonb", nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_milestone_acceptance_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_milestone_acceptance_records_milestones_milestone_id",
                        column: x => x.milestone_id,
                        principalSchema: "delivery",
                        principalTable: "milestones",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_plan_versions",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    is_approved_baseline = table.Column<bool>(type: "boolean", nullable: false),
                    change_summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    change_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                    total_planned_effort = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    work_item_count = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_plan_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_plan_versions_project_plans_project_plan_id",
                        column: x => x.project_plan_id,
                        principalSchema: "delivery",
                        principalTable: "project_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pull_request_reviewers",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pull_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    responded_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pull_request_reviewers", x => x.id);
                    table.ForeignKey(
                        name: "fk_pull_request_reviewers_pull_requests_pull_request_id",
                        column: x => x.pull_request_id,
                        principalSchema: "delivery",
                        principalTable: "pull_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pull_request_reviewers_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pull_request_reviews",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pull_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reviewed_head_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    body = table.Column<string>(type: "text", nullable: true),
                    is_stale = table.Column<bool>(type: "boolean", nullable: false),
                    invalidated_by_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    invalidated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    provider_review_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pull_request_reviews", x => x.id);
                    table.ForeignKey(
                        name: "fk_pull_request_reviews_pull_requests_pull_request_id",
                        column: x => x.pull_request_id,
                        principalSchema: "delivery",
                        principalTable: "pull_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pull_request_reviews_users_reviewer_user_id",
                        column: x => x.reviewer_user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_items",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence_number = table.Column<int>(type: "integer", nullable: false),
                    key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    priority = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    workflow_mode = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reporter_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    primary_assignee_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewer_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    acceptance_owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    needs_reassignment = table.Column<bool>(type: "boolean", nullable: false),
                    reassignment_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    estimated_effort = table.Column<decimal>(type: "numeric(10,2)", nullable: true),
                    estimation_unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    milestone_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sprint_id = table.Column<Guid>(type: "uuid", nullable: true),
                    parent_work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    labels_json = table.Column<string>(type: "jsonb", nullable: false),
                    acceptance_criteria_json = table.Column<string>(type: "jsonb", nullable: false),
                    is_blocked = table.Column<bool>(type: "boolean", nullable: false),
                    blocked_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    exclude_from_progress = table.Column<bool>(type: "boolean", nullable: false),
                    is_in_approved_plan = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    was_reopened = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    board_column_order = table.Column<int>(type: "integer", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    accepted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_items_milestones_milestone_id",
                        column: x => x.milestone_id,
                        principalSchema: "delivery",
                        principalTable: "milestones",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_work_items_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "core",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_items_sprints_sprint_id",
                        column: x => x.sprint_id,
                        principalSchema: "delivery",
                        principalTable: "sprints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_work_items_work_items_parent_work_item_id",
                        column: x => x.parent_work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_item_acceptances",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pull_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    evidence_json = table.Column<string>(type: "jsonb", nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_acceptances", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_acceptances_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_attachments",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vault_asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    file_name = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    content_type = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    external_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_attachments", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_attachments_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_checklist_items",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    is_completed = table.Column<bool>(type: "boolean", nullable: false),
                    completed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_checklist_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_checklist_items_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_collaborators",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_collaborators", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_collaborators_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_dependencies",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relation_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_dependencies", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_dependencies_work_items_source_work_item_id",
                        column: x => x.source_work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_work_item_dependencies_work_items_target_work_item_id",
                        column: x => x.target_work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_effort_logs",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    logged_date = table.Column<DateOnly>(type: "date", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_effort_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_effort_logs_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_finding_links",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    finding_state_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stable_finding_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    branch_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    linked_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_finding_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_finding_links_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_git_links",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    branch_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pull_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    link_method = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    provenance_text = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    is_delivery_evidence = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    linked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_git_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_git_links_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_item_status_history",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    to_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_item_status_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_item_status_history_work_items_work_item_id",
                        column: x => x.work_item_id,
                        principalSchema: "delivery",
                        principalTable: "work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_review_threads_project_commit_file",
                schema: "collab",
                table: "review_threads",
                columns: new[] { "project_id", "commit_sha", "file_path" });

            migrationBuilder.CreateIndex(
                name: "ix_review_threads_project_context",
                schema: "collab",
                table: "review_threads",
                columns: new[] { "project_id", "context_type", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_review_threads_project_pr",
                schema: "collab",
                table: "review_threads",
                columns: new[] { "project_id", "pull_request_id" });

            migrationBuilder.CreateIndex(
                name: "ux_notifications_user_dedupe",
                schema: "collab",
                table: "notifications",
                columns: new[] { "user_id", "dedupe_key" },
                unique: true,
                filter: "dedupe_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_branch_finding_states_project_branch_status",
                schema: "collab",
                table: "branch_finding_states",
                columns: new[] { "project_id", "branch_name", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_branch_finding_states_repository_id",
                schema: "collab",
                table: "branch_finding_states",
                column: "repository_id");

            migrationBuilder.CreateIndex(
                name: "ux_branch_finding_states_project_branch_key",
                schema: "collab",
                table: "branch_finding_states",
                columns: new[] { "project_id", "branch_name", "stable_finding_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_finding_occurrences_project_commit",
                schema: "collab",
                table: "finding_occurrences",
                columns: new[] { "project_id", "commit_sha" });

            migrationBuilder.CreateIndex(
                name: "ix_finding_occurrences_project_key_time",
                schema: "collab",
                table: "finding_occurrences",
                columns: new[] { "project_id", "stable_finding_key", "observed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_finding_occurrences_repository_id",
                schema: "collab",
                table: "finding_occurrences",
                column: "repository_id");

            migrationBuilder.CreateIndex(
                name: "ux_finding_occurrences_run_key",
                schema: "collab",
                table: "finding_occurrences",
                columns: new[] { "analysis_run_id", "stable_finding_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_milestone_acceptances_milestone_time",
                schema: "delivery",
                table: "milestone_acceptance_records",
                columns: new[] { "milestone_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_milestones_project_status_date",
                schema: "delivery",
                table: "milestones",
                columns: new[] { "project_id", "status", "target_date" });

            migrationBuilder.CreateIndex(
                name: "ux_project_delivery_policies_project",
                schema: "delivery",
                table: "project_delivery_policies",
                column: "project_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_project_member_capacities_user_id",
                schema: "delivery",
                table: "project_member_capacities",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_project_member_capacities_project_user",
                schema: "delivery",
                table: "project_member_capacities",
                columns: new[] { "project_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_project_member_delegations_lookup",
                schema: "delivery",
                table: "project_member_delegations",
                columns: new[] { "project_id", "user_id", "permission_key" });

            migrationBuilder.CreateIndex(
                name: "ix_project_member_delegations_user_id",
                schema: "delivery",
                table: "project_member_delegations",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_project_plan_versions_plan_ver",
                schema: "delivery",
                table: "project_plan_versions",
                columns: new[] { "project_plan_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_project_plans_project",
                schema: "delivery",
                table: "project_plans",
                column: "project_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_project_progress_snapshots_project_date",
                schema: "delivery",
                table: "project_progress_snapshots",
                columns: new[] { "project_id", "snapshot_date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pr_reviewers_user_status",
                schema: "delivery",
                table: "pull_request_reviewers",
                columns: new[] { "user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_pr_reviewers_pr_user",
                schema: "delivery",
                table: "pull_request_reviewers",
                columns: new[] { "pull_request_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pr_reviews_pr_time",
                schema: "delivery",
                table: "pull_request_reviews",
                columns: new[] { "pull_request_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_pull_request_reviews_reviewer_user_id",
                schema: "delivery",
                table: "pull_request_reviews",
                column: "reviewer_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_pull_requests_project_state",
                schema: "delivery",
                table: "pull_requests",
                columns: new[] { "project_id", "state", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_pull_requests_repo_number",
                schema: "delivery",
                table: "pull_requests",
                columns: new[] { "repository_id", "provider_pr_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_review_anchor_mappings_project_id",
                schema: "collab",
                table: "review_anchor_mappings",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_review_anchor_mappings_thread_commit",
                schema: "collab",
                table: "review_anchor_mappings",
                columns: new[] { "thread_id", "target_commit_sha" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_review_comment_edit_history_comment_time",
                schema: "collab",
                table: "review_comment_edit_history",
                columns: new[] { "comment_id", "edited_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sprints_project_status",
                schema: "delivery",
                table: "sprints",
                columns: new[] { "project_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_work_item_acceptances_item_time",
                schema: "delivery",
                table: "work_item_acceptances",
                columns: new[] { "work_item_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_work_item_acceptances_idempotency",
                schema: "delivery",
                table: "work_item_acceptances",
                columns: new[] { "project_id", "work_item_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_work_item_attachments_item",
                schema: "delivery",
                table: "work_item_attachments",
                column: "work_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_item_checklist_item_order",
                schema: "delivery",
                table: "work_item_checklist_items",
                columns: new[] { "work_item_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ux_work_item_collaborators_item_user",
                schema: "delivery",
                table: "work_item_collaborators",
                columns: new[] { "work_item_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_item_dependencies_target",
                schema: "delivery",
                table: "work_item_dependencies",
                column: "target_work_item_id");

            migrationBuilder.CreateIndex(
                name: "ux_work_item_dependencies_triple",
                schema: "delivery",
                table: "work_item_dependencies",
                columns: new[] { "source_work_item_id", "target_work_item_id", "relation_type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_item_effort_logs_item_date",
                schema: "delivery",
                table: "work_item_effort_logs",
                columns: new[] { "work_item_id", "logged_date" });

            migrationBuilder.CreateIndex(
                name: "ix_work_item_finding_links_project_key",
                schema: "delivery",
                table: "work_item_finding_links",
                columns: new[] { "project_id", "stable_finding_key" });

            migrationBuilder.CreateIndex(
                name: "ux_work_item_finding_links_item_key",
                schema: "delivery",
                table: "work_item_finding_links",
                columns: new[] { "work_item_id", "stable_finding_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_item_git_links_item",
                schema: "delivery",
                table: "work_item_git_links",
                column: "work_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_item_git_links_pr",
                schema: "delivery",
                table: "work_item_git_links",
                column: "pull_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_item_git_links_repo_commit",
                schema: "delivery",
                table: "work_item_git_links",
                columns: new[] { "repository_id", "commit_sha" });

            migrationBuilder.CreateIndex(
                name: "ix_work_item_saved_filters_project_owner",
                schema: "delivery",
                table: "work_item_saved_filters",
                columns: new[] { "project_id", "owner_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_item_status_history_item_time",
                schema: "delivery",
                table: "work_item_status_history",
                columns: new[] { "work_item_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_work_items_milestone_id",
                schema: "delivery",
                table: "work_items",
                column: "milestone_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_items_parent_work_item_id",
                schema: "delivery",
                table: "work_items",
                column: "parent_work_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_items_project_assignee",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "primary_assignee_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_items_project_milestone",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "milestone_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_items_project_status",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "status", "board_column_order" });

            migrationBuilder.CreateIndex(
                name: "ix_work_items_sprint_id",
                schema: "delivery",
                table: "work_items",
                column: "sprint_id");

            migrationBuilder.CreateIndex(
                name: "ux_work_items_project_key",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_work_items_project_seq",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "sequence_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "branch_finding_states",
                schema: "collab");

            migrationBuilder.DropTable(
                name: "finding_occurrences",
                schema: "collab");

            migrationBuilder.DropTable(
                name: "milestone_acceptance_records",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_delivery_policies",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_member_capacities",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_member_delegations",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_plan_versions",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_progress_snapshots",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_work_item_sequences",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "pull_request_reviewers",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "pull_request_reviews",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "review_anchor_mappings",
                schema: "collab");

            migrationBuilder.DropTable(
                name: "review_comment_edit_history",
                schema: "collab");

            migrationBuilder.DropTable(
                name: "work_item_acceptances",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_attachments",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_checklist_items",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_collaborators",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_dependencies",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_effort_logs",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_finding_links",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_git_links",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_saved_filters",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_item_status_history",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "project_plans",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "pull_requests",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "work_items",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "milestones",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "sprints",
                schema: "delivery");

            migrationBuilder.DropIndex(
                name: "ix_review_threads_project_commit_file",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropIndex(
                name: "ix_review_threads_project_context",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropIndex(
                name: "ix_review_threads_project_pr",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropIndex(
                name: "ux_notifications_user_dedupe",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "anchor_status",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "branch_name",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "commit_sha",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "context_fingerprint",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "context_snippet",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "context_type",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "diff_side",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "end_column",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "end_line",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "file_path",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "pull_request_id",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "reopened_at",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "reopened_by",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "resolved_at",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "resolved_by",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "review_revision_sha",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "start_column",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "start_line",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "title",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "collab",
                table: "review_threads");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "edit_count",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "edited_at",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "edited_by",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "is_deleted",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "mentioned_user_ids_json",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "moderation_reason",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "parent_comment_id",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "collab",
                table: "review_thread_comments");

            migrationBuilder.DropColumn(
                name: "dedupe_key",
                schema: "collab",
                table: "notifications");

            migrationBuilder.AlterColumn<string>(
                name: "target_id",
                schema: "collab",
                table: "review_threads",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<Guid>(
                name: "repository_id",
                schema: "collab",
                table: "review_threads",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_review_threads_project_id",
                schema: "collab",
                table: "review_threads",
                column: "project_id");
        }
    }
}
