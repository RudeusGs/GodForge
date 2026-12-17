using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCodeIntelligenceSymbolIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "code_module_edges",
                schema: "metadata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    metadata_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_module_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    target_module_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    relation_kind = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    reference_count = table.Column<int>(type: "integer", nullable: false),
                    file_edge_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_code_module_edges", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "code_modules",
                schema: "metadata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    metadata_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    label = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    detection_basis = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    file_count = table.Column<int>(type: "integer", nullable: false),
                    scene_count = table.Column<int>(type: "integer", nullable: false),
                    script_count = table.Column<int>(type: "integer", nullable: false),
                    resource_count = table.Column<int>(type: "integer", nullable: false),
                    asset_count = table.Column<int>(type: "integer", nullable: false),
                    symbol_count = table.Column<int>(type: "integer", nullable: false),
                    reference_count = table.Column<int>(type: "integer", nullable: false),
                    project_root_path = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_code_modules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "code_references",
                schema: "metadata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    metadata_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference_id = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    source_file_path = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: false),
                    source_symbol_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    target_symbol_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    target_file_path = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    target_name = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    reference_kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    resolution_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    evidence = table.Column<string>(type: "jsonb", nullable: true),
                    candidate_count = table.Column<int>(type: "integer", nullable: false),
                    range_start_line = table.Column<int>(type: "integer", nullable: false),
                    range_start_column = table.Column<int>(type: "integer", nullable: false),
                    range_end_line = table.Column<int>(type: "integer", nullable: false),
                    range_end_column = table.Column<int>(type: "integer", nullable: false),
                    identifier_start_line = table.Column<int>(type: "integer", nullable: false),
                    identifier_start_column = table.Column<int>(type: "integer", nullable: false),
                    identifier_end_line = table.Column<int>(type: "integer", nullable: false),
                    identifier_end_column = table.Column<int>(type: "integer", nullable: false),
                    module_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    resolver_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_code_references", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "code_symbols",
                schema: "metadata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    metadata_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stable_symbol_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    file_path = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: false),
                    project_root_path = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    symbol_kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    qualified_name = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    parent_symbol_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    scope_path = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    declared_type = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    signature = table.Column<string>(type: "text", nullable: true),
                    declaration_start_line = table.Column<int>(type: "integer", nullable: false),
                    declaration_start_column = table.Column<int>(type: "integer", nullable: false),
                    declaration_end_line = table.Column<int>(type: "integer", nullable: false),
                    declaration_end_column = table.Column<int>(type: "integer", nullable: false),
                    identifier_start_line = table.Column<int>(type: "integer", nullable: false),
                    identifier_start_column = table.Column<int>(type: "integer", nullable: false),
                    identifier_end_line = table.Column<int>(type: "integer", nullable: false),
                    identifier_end_column = table.Column<int>(type: "integer", nullable: false),
                    is_definition = table.Column<bool>(type: "boolean", nullable: false),
                    container_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    module_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    parser_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_code_symbols", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_code_module_edges_snapshot_source",
                schema: "metadata",
                table: "code_module_edges",
                columns: new[] { "snapshot_id", "source_module_key" });

            migrationBuilder.CreateIndex(
                name: "ix_code_module_edges_snapshot_target",
                schema: "metadata",
                table: "code_module_edges",
                columns: new[] { "snapshot_id", "target_module_key" });

            migrationBuilder.CreateIndex(
                name: "ux_code_module_edges_snapshot_edge",
                schema: "metadata",
                table: "code_module_edges",
                columns: new[] { "snapshot_id", "source_module_key", "target_module_key", "relation_kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_code_modules_snapshot_label",
                schema: "metadata",
                table: "code_modules",
                columns: new[] { "snapshot_id", "label" });

            migrationBuilder.CreateIndex(
                name: "ux_code_modules_snapshot_module_key",
                schema: "metadata",
                table: "code_modules",
                columns: new[] { "snapshot_id", "module_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_kind",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "reference_kind" });

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_module",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "module_key" });

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_source_file",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "source_file_path" });

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_source_symbol",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "source_symbol_id" });

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_status",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "resolution_status" });

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_target_name",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "target_name" });

            migrationBuilder.CreateIndex(
                name: "ix_code_references_snapshot_target_symbol",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "target_symbol_id" });

            migrationBuilder.CreateIndex(
                name: "ux_code_references_snapshot_reference_id",
                schema: "metadata",
                table: "code_references",
                columns: new[] { "snapshot_id", "reference_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_code_symbols_snapshot_file",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "file_path" });

            migrationBuilder.CreateIndex(
                name: "ix_code_symbols_snapshot_kind",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "symbol_kind" });

            migrationBuilder.CreateIndex(
                name: "ix_code_symbols_snapshot_module",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "module_key" });

            migrationBuilder.CreateIndex(
                name: "ix_code_symbols_snapshot_name",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "name" });

            migrationBuilder.CreateIndex(
                name: "ix_code_symbols_snapshot_parent",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "parent_symbol_id" });

            migrationBuilder.CreateIndex(
                name: "ix_code_symbols_snapshot_qualified_name",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "qualified_name" });

            migrationBuilder.CreateIndex(
                name: "ux_code_symbols_snapshot_stable_id",
                schema: "metadata",
                table: "code_symbols",
                columns: new[] { "snapshot_id", "stable_symbol_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "code_module_edges",
                schema: "metadata");

            migrationBuilder.DropTable(
                name: "code_modules",
                schema: "metadata");

            migrationBuilder.DropTable(
                name: "code_references",
                schema: "metadata");

            migrationBuilder.DropTable(
                name: "code_symbols",
                schema: "metadata");
        }
    }
}
