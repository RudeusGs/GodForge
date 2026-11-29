using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations;

// Operational indexes (as with the existing trigram index migration).
[DbContext(typeof(GodForgeDbContext))]
[Migration("20261129102000_AddScopedGraphQueryIndexes")]
public partial class AddScopedGraphQueryIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_graph_scope_node ON analysis.dependency_graph_nodes (graph_snapshot_id, node_key);");
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_graph_scope_source ON analysis.dependency_graph_edges (graph_snapshot_id, source_node_key);");
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_gf_graph_scope_target ON analysis.dependency_graph_edges (graph_snapshot_id, target_node_key);");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS analysis.ix_gf_graph_scope_target;");
        migrationBuilder.Sql("DROP INDEX IF EXISTS analysis.ix_gf_graph_scope_source;");
        migrationBuilder.Sql("DROP INDEX IF EXISTS analysis.ix_gf_graph_scope_node;");
    }
}
