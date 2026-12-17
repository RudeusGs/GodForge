using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIntelligentDeliveryAndActionableNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "estimated_duration_days",
                schema: "delivery",
                table: "work_items",
                type: "numeric(6,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "related_module_keys_json",
                schema: "delivery",
                table: "work_items",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "required_skills_json",
                schema: "delivery",
                table: "work_items",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<decimal>(
                name: "availability_percent",
                schema: "delivery",
                table: "project_member_capacities",
                type: "numeric(5,2)",
                nullable: false,
                defaultValue: 100m);

            migrationBuilder.AddColumn<string>(
                name: "availability_status",
                schema: "delivery",
                table: "project_member_capacities",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "available");

            migrationBuilder.AddColumn<string>(
                name: "skills_json",
                schema: "delivery",
                table: "project_member_capacities",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "delivery",
                table: "project_member_capacities",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "due_soon_window_days",
                schema: "delivery",
                table: "project_delivery_policies",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AlterColumn<string>(
                name: "type",
                schema: "collab",
                table: "notifications",
                type: "character varying(80)",
                maxLength: 80,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(40)",
                oldMaxLength: 40);

            migrationBuilder.AddColumn<Guid>(
                name: "actor_user_id",
                schema: "collab",
                table: "notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "category",
                schema: "collab",
                table: "notifications",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "system");

            migrationBuilder.AddColumn<bool>(
                name: "is_archived",
                schema: "collab",
                table: "notifications",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "payload_json",
                schema: "collab",
                table: "notifications",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "read_at",
                schema: "collab",
                table: "notifications",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "severity",
                schema: "collab",
                table: "notifications",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "info");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "superseded_at",
                schema: "collab",
                table: "notifications",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_items_project_due_date",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_work_items_project_parent",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "parent_work_item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_items_project_sprint",
                schema: "delivery",
                table: "work_items",
                columns: new[] { "project_id", "sprint_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_item_dependencies_project_rel",
                schema: "delivery",
                table: "work_item_dependencies",
                columns: new[] { "project_id", "relation_type" });

            migrationBuilder.CreateIndex(
                name: "ix_notifications_user_cat_archived",
                schema: "collab",
                table: "notifications",
                columns: new[] { "user_id", "is_archived", "category", "created_at" },
                descending: new[] { false, false, false, true });

            migrationBuilder.Sql("""
                UPDATE collab.notifications
                SET category = CASE
                    WHEN type LIKE 'work_item_%' OR type = 'dependency_resolved' THEN 'work_item'
                    WHEN type LIKE 'pr_%' THEN 'pull_request'
                    WHEN type = 'discussion_mentioned' THEN 'mention'
                    WHEN type LIKE 'discussion_%' OR type = 'finding_commented' THEN 'discussion'
                    WHEN type LIKE 'analysis_%' OR type = 'critical_finding_detected' OR type = 'finding_assigned' THEN 'analysis'
                    WHEN type LIKE 'milestone_%' THEN 'milestone'
                    ELSE 'system'
                END
                WHERE category = 'system';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_work_items_project_due_date",
                schema: "delivery",
                table: "work_items");

            migrationBuilder.DropIndex(
                name: "ix_work_items_project_parent",
                schema: "delivery",
                table: "work_items");

            migrationBuilder.DropIndex(
                name: "ix_work_items_project_sprint",
                schema: "delivery",
                table: "work_items");

            migrationBuilder.DropIndex(
                name: "ix_work_item_dependencies_project_rel",
                schema: "delivery",
                table: "work_item_dependencies");

            migrationBuilder.DropIndex(
                name: "ix_notifications_user_cat_archived",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "estimated_duration_days",
                schema: "delivery",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "related_module_keys_json",
                schema: "delivery",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "required_skills_json",
                schema: "delivery",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "availability_percent",
                schema: "delivery",
                table: "project_member_capacities");

            migrationBuilder.DropColumn(
                name: "availability_status",
                schema: "delivery",
                table: "project_member_capacities");

            migrationBuilder.DropColumn(
                name: "skills_json",
                schema: "delivery",
                table: "project_member_capacities");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "delivery",
                table: "project_member_capacities");

            migrationBuilder.DropColumn(
                name: "due_soon_window_days",
                schema: "delivery",
                table: "project_delivery_policies");

            migrationBuilder.DropColumn(
                name: "actor_user_id",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "category",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "is_archived",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "payload_json",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "read_at",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "severity",
                schema: "collab",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "superseded_at",
                schema: "collab",
                table: "notifications");

            migrationBuilder.AlterColumn<string>(
                name: "type",
                schema: "collab",
                table: "notifications",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(80)",
                oldMaxLength: 80);
        }
    }
}
