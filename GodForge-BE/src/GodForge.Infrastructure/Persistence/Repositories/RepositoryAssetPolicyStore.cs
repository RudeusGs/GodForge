using GodForge.Application.Features.AssetVault;
using GodForge.Domain.Entities.Storage;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class RepositoryAssetPolicyStore(GodForgeDbContext context) : IRepositoryAssetPolicyStore
{
    public Task<RepositoryAssetPolicy?> GetByRepositoryAsync(Guid repositoryId, CancellationToken ct = default)
        => context.RepositoryAssetPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.RepositoryId == repositoryId, ct);

    public Task<RepositoryAssetPolicy?> GetByProjectAsync(Guid projectId, CancellationToken ct = default)
        => context.RepositoryAssetPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);

    public async Task AddAsync(RepositoryAssetPolicy policy, CancellationToken ct = default)
        => await context.RepositoryAssetPolicies.AddAsync(policy, ct);

    public Task SaveChangesAsync(CancellationToken ct = default)
        => context.SaveChangesAsync(ct);
}
