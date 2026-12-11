using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GodForgeDbContext))]
[Migration("20261201153000_AddGraphAndReferenceExplorationIndexes")]
public partial class AddGraphAndReferenceExplorationIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_graph_edge_relation ON analysis.dependency_graph_edges (graph_snapshot_id, relation);");
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_graph_node_path ON analysis.dependency_graph_nodes (graph_snapshot_id, file_path);");
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_graph_node_type ON analysis.dependency_graph_nodes (graph_snapshot_id, node_type);");
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_code_refs_file_pair ON metadata.code_references (snapshot_id, source_file_path, target_file_path);");
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_code_refs_target_file ON metadata.code_references (snapshot_id, target_file_path);");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS metadata.ix_gf_code_refs_target_file;");
        migrationBuilder.Sql("DROP INDEX IF EXISTS metadata.ix_gf_code_refs_file_pair;");
        migrationBuilder.Sql("DROP INDEX IF EXISTS analysis.ix_gf_graph_node_type;");
        migrationBuilder.Sql("DROP INDEX IF EXISTS analysis.ix_gf_graph_node_path;");
        migrationBuilder.Sql("DROP INDEX IF EXISTS analysis.ix_gf_graph_edge_relation;");
    }
}
