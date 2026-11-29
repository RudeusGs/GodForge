using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRepositoryAssetPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "repository_id",
                schema: "storage",
                table: "vault_assets",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "repository_asset_policies",
                schema: "storage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    default_visibility = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    protected_patterns = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    protected_extensions = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    excluded_patterns = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    server_enforcement_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    enforcement_verified_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    enforcement_error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    enforcement_generation = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    enforcement_confirmed_generation = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_repository_asset_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_repository_asset_policies_repositories_repository_id",
                        column: x => x.repository_id,
                        principalSchema: "repo",
                        principalTable: "repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vault_assets_repository_id",
                schema: "storage",
                table: "vault_assets",
                column: "repository_id");

            migrationBuilder.CreateIndex(
                name: "ix_repository_asset_policies_project",
                schema: "storage",
                table: "repository_asset_policies",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_repository_asset_policies_repository",
                schema: "storage",
                table: "repository_asset_policies",
                column: "repository_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_vault_assets_repositories_repository_id",
                schema: "storage",
                table: "vault_assets",
                column: "repository_id",
                principalSchema: "repo",
                principalTable: "repositories",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_vault_assets_repositories_repository_id",
                schema: "storage",
                table: "vault_assets");

            migrationBuilder.DropTable(
                name: "repository_asset_policies",
                schema: "storage");

            migrationBuilder.DropIndex(
                name: "ix_vault_assets_repository_id",
                schema: "storage",
                table: "vault_assets");

            migrationBuilder.DropColumn(
                name: "repository_id",
                schema: "storage",
                table: "vault_assets");
        }
    }
}
