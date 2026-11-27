using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutputLocaleToAiRunsAndReportExports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ai_analysis_runs_cache",
                schema: "analysis",
                table: "ai_analysis_runs");

            // Existing AI runs keep output_locale = NULL and are surfaced explicitly as legacy results.
            migrationBuilder.AddColumn<string>(
                name: "output_locale",
                schema: "analysis",
                table: "ai_analysis_runs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "include_ai_advisory",
                schema: "storage",
                table: "report_exports",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "output_locale",
                schema: "storage",
                table: "report_exports",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_runs_cache",
                schema: "analysis",
                table: "ai_analysis_runs",
                columns: new[] { "repository_id", "commit_sha", "analysis_profile", "provider", "model", "prompt_version", "output_locale", "input_hash", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_runs_project_commit_locale",
                schema: "analysis",
                table: "ai_analysis_runs",
                columns: new[] { "project_id", "commit_sha", "output_locale", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ai_analysis_runs_cache",
                schema: "analysis",
                table: "ai_analysis_runs");

            migrationBuilder.DropIndex(
                name: "ix_ai_analysis_runs_project_commit_locale",
                schema: "analysis",
                table: "ai_analysis_runs");

            migrationBuilder.DropColumn(
                name: "output_locale",
                schema: "analysis",
                table: "ai_analysis_runs");

            migrationBuilder.DropColumn(
                name: "include_ai_advisory",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.DropColumn(
                name: "output_locale",
                schema: "storage",
                table: "report_exports");

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_runs_cache",
                schema: "analysis",
                table: "ai_analysis_runs",
                columns: new[] { "repository_id", "commit_sha", "analysis_profile", "provider", "model", "prompt_version", "input_hash", "status" });
        }
    }
}
