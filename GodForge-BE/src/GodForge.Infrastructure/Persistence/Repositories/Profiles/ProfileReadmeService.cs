using GodForge.Application.Common.Models;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Identity;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories.Profiles;

public sealed class ProfileReadmeService(GodForgeDbContext context, IProfileService profiles) : IProfileReadmeService
{
    public async Task<Result<UserProfileDto>> UpdateReadmeAsync(
        Guid userId,
        string? markdownContent,
        long? expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var existing = await context.ProfileReadmes.SingleOrDefaultAsync(r => r.UserId == userId, cancellationToken);

        // Optimistic concurrency guard
        if (existing is not null)
        {
            if (expectedVersion.HasValue && existing.Version != expectedVersion.Value)
            {
                return ApplicationError.Conflict(
                    "PROFILE_README_VERSION_CONFLICT",
                    $"Your README was updated elsewhere (current version {existing.Version}). Reload and retry.");
            }
        }
        else if (expectedVersion.HasValue && expectedVersion.Value > 0)
        {
            return ApplicationError.Conflict(
                "PROFILE_README_VERSION_CONFLICT",
                "Your README was removed or changed elsewhere. Reload and retry.");
        }

        if (string.IsNullOrWhiteSpace(markdownContent))
        {
            if (existing is not null)
            {
                context.ProfileReadmes.Remove(existing);
                try
                {
                    await context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return ApplicationError.Conflict(
                        "PROFILE_README_VERSION_CONFLICT",
                        "Your README was modified concurrently. Reload and retry.");
                }
            }
            return (await profiles.GetProfileAsync(userId, userId, null, cancellationToken))!;
        }

        if (existing is null)
        {
            context.ProfileReadmes.Add(ProfileReadme.Create(userId, markdownContent, now));
        }
        else
        {
            existing.Update(markdownContent, now);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict(
                "PROFILE_README_VERSION_CONFLICT",
                "Your README was modified in another session. Reload to see the latest version.");
        }
        catch (DbUpdateException)
        {
            return ApplicationError.Conflict(
                "PROFILE_README_VERSION_CONFLICT",
                "Your README was created concurrently in another session. Reload and retry.");
        }

        return (await profiles.GetProfileAsync(userId, userId, null, cancellationToken))!;
    }

    public Task<Result<UserProfileDto>> DeleteReadmeAsync(
        Guid userId,
        long? expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
        => UpdateReadmeAsync(userId, null, expectedVersion, now, cancellationToken);
}
