using GodForge.Domain.Entities.Collab;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Collab;

public sealed class FindingStateConfiguration : IEntityTypeConfiguration<FindingState>
{
    public void Configure(EntityTypeBuilder<FindingState> builder)
    {
        builder.ToTable("finding_states", "collab");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.StableFindingKey).HasMaxLength(128).IsRequired();
        builder.Property(x => x.RuleCode).HasMaxLength(100).IsRequired();
        builder.Property(x => x.FilePath).HasMaxLength(500);
        builder.Property(x => x.NodePath).HasMaxLength(500);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Priority).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ResolutionCommitSha).HasMaxLength(64);
        builder.Property(x => x.ResolutionReason).HasMaxLength(1000);
        builder.Property(x => x.FirstSeenCommitSha).HasMaxLength(64);
        builder.Property(x => x.LastSeenCommitSha).HasMaxLength(64);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.ProjectId, x.StableFindingKey }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.Status });
    }
}

public sealed class FindingStatusHistoryConfiguration : IEntityTypeConfiguration<FindingStatusHistory>
{
    public void Configure(EntityTypeBuilder<FindingStatusHistory> builder)
    {
        builder.ToTable("finding_status_history", "collab");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.FromStatus).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ToStatus).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.CommitSha).HasMaxLength(64);
        builder.HasIndex(x => new { x.FindingStateId, x.CreatedAt });
    }
}
