using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Repo;

public sealed class ForgejoIdentityConfiguration : IEntityTypeConfiguration<ForgejoIdentity>
{
    public void Configure(EntityTypeBuilder<ForgejoIdentity> builder)
    {
        builder.ToTable("forgejo_identities", "repo");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProviderUserId).IsRequired(false);
        builder.Property(x => x.Login).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Source).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ProvisionMarker).HasMaxLength(64);
        builder.Property(x => x.LastErrorCode).HasMaxLength(100);
        builder.Property(x => x.AttemptCount).HasDefaultValue(0);
        builder.Property(x => x.VerifiedAt).IsRequired(false);
        builder.Property(x => x.UpdatedAt).IsRequired();
        builder.HasIndex(x => x.UserId).IsUnique();
        builder.HasIndex(x => x.ProviderUserId).IsUnique().HasFilter("provider_user_id IS NOT NULL");
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
