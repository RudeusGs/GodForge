using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using GodForge.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GodForge.IntegrationTests.Repositories;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class AutomatedGitOnboardingIntegrationTests(PostgresPersistenceFixture fixture)
{
    [Fact]
    public async Task Model_HasNoPendingChanges_AndSupportsMultiplePendingIdentities()
    {
        await using var db = fixture.CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());

        var now = DateTimeOffset.UtcNow;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var userA = User.Create($"auto-a-{suffix}@example.test", "Auto A", "hash", now);
        var userB = User.Create($"auto-b-{suffix}@example.test", "Auto B", "hash", now);
        db.Users.AddRange(userA, userB);

        var idA = ForgejoIdentity.CreatePendingAutomatic(userA.Id, now);
        var idB = ForgejoIdentity.CreatePendingAutomatic(userB.Id, now);
        db.Set<ForgejoIdentity>().AddRange(idA, idB);

        // Filtered unique index on provider_user_id IS NOT NULL must allow multiple NULL pending rows.
        await db.SaveChangesAsync();

        idA.MarkProvisioning(now);
        var providerId = Random.Shared.NextInt64(100_000, long.MaxValue / 2);
        idA.MarkReady(providerId, $"gf-auto-a-{suffix}", now);
        await db.SaveChangesAsync();

        var reloadedA = await db.Set<ForgejoIdentity>().AsNoTracking().SingleAsync(x => x.UserId == userA.Id);
        Assert.Equal(ForgejoIdentityStatus.Ready, reloadedA.Status);
        Assert.Equal(ForgejoIdentitySource.Automatic, reloadedA.Source);
        Assert.Equal(providerId, reloadedA.ProviderUserId);
        Assert.Equal(ForgejoIdentity.BuildMarker(userA.Id), reloadedA.ProvisionMarker);

        // Duplicate ProviderUserId across two distinct GodForge users must still be rejected by unique index.
        idB.MarkReady(providerId, $"gf-auto-b-{suffix}", now);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task FailedHostedRepository_CanBeReconfiguredAbandonedAndReplacedWithExternalLink()
    {
        await using var db = fixture.CreateContext();
        var now = DateTimeOffset.UtcNow;
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var owner = User.Create($"repo-rec-{suffix}@example.test", "Repo Owner", "hash", now);
        db.Users.Add(owner);
        var org = Organization.Create($"Rec Org {suffix}", $"rec-org-{suffix}", owner.Id, now);
        db.Organizations.Add(org);
        var project = Project.Create(org.Id, $"Rec Proj {suffix}", $"rec-proj-{suffix}", null, "4.3", ProjectVisibility.Private, owner.Id, now);
        db.Projects.Add(project);

        var hosted = GitRepository.RequestHosted(project.Id, "initial-name", "main", false, now);
        db.GitRepositories.Add(hosted);
        await db.SaveChangesAsync();

        hosted.FailProvisioning("FORGEJO_UNAVAILABLE", now.AddSeconds(5));
        await db.SaveChangesAsync();

        // Reconfigure failed hosted repository -> increments ProvisionGeneration and resets to ProvisioningPending
        hosted.ReconfigureFailedHostedProvisioning("renamed-repo", "develop", true, now.AddSeconds(10));
        await db.SaveChangesAsync();

        var reconfigured = await db.GitRepositories.AsNoTracking().SingleAsync(r => r.Id == hosted.Id);
        Assert.Equal(2, reconfigured.ProvisionGeneration);
        Assert.Equal("renamed-repo", reconfigured.HostedName);
        Assert.Equal("develop", reconfigured.DefaultBranch);
        Assert.Equal(GitRepositoryStatus.ProvisioningPending, reconfigured.GitRepositoryStatus);

        // Fail again, abandon cleanly, and attach an ExternalLinked repository on the same project
        hosted.FailProvisioning("FORGEJO_UNAVAILABLE", now.AddSeconds(15));
        hosted.AbandonFailedHostedSetup(now.AddSeconds(20));
        await db.SaveChangesAsync();

        var external = GitRepository.CreateLinked(
            project.Id,
            "https://github.com/godotengine/godot-demo-projects.git",
            GitProvider.GitHub,
            "main",
            null,
            false,
            now.AddSeconds(25));
        db.GitRepositories.Add(external);
        await db.SaveChangesAsync();

        var active = await db.GitRepositories.AsNoTracking().SingleAsync(r => r.ProjectId == project.Id);
        Assert.Equal(external.Id, active.Id);
        Assert.Equal(RepositoryMode.ExternalLinked, active.Mode);
        Assert.Equal(GitRepositoryStatus.Configured, active.GitRepositoryStatus);
    }
}
