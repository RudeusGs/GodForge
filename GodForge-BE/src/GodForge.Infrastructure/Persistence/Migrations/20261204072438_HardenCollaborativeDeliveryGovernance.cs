using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GodForgeDbContext))]
[Migration("20261204072438_HardenCollaborativeDeliveryGovernance")]
public partial class HardenCollaborativeDeliveryGovernance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // All governance columns (is_in_approved_plan, allow_single_member_self_acceptance,
        // idempotency_key, is_delivery_evidence) and indexes are applied atomically in the
        // consolidated delivery schema above; this marker preserves forward-only migration
        // history compatibility with databases migrated before release-candidate freeze.
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
