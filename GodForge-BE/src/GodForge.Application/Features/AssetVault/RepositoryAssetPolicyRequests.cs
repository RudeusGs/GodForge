using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.AssetVault;

/// <summary>
/// Application-level access to the repository protected-asset policy, including
/// installation and verification of the server-side Git guard.
/// </summary>
public interface IProtectedAssetPolicyService
{
    Task<RepositoryAssetPolicyDto?> GetAsync(Guid projectId, CancellationToken ct = default);
    Task<(RepositoryAssetPolicyDto? Policy, Result Result)> ConfigureAsync(
        Guid projectId,
        Guid actorId,
        bool enabled,
        string defaultVisibility,
        IReadOnlyList<string> protectedPatterns,
        IReadOnlyList<string> protectedExtensions,
        IReadOnlyList<string> excludedPatterns,
        string correlationId,
        CancellationToken ct = default);
    Task<Result> ApplyServerEnforcementAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
}

public sealed record GetRepositoryAssetPolicyQuery(Guid ProjectId, Guid ActorId) : IRequest<Result<RepositoryAssetPolicyDto>>;

public sealed class GetRepositoryAssetPolicyQueryHandler(
    IProtectedAssetPolicyService policies,
    IAuthorizationService auth) : IRequestHandler<GetRepositoryAssetPolicyQuery, Result<RepositoryAssetPolicyDto>>
{
    public async Task<Result<RepositoryAssetPolicyDto>> Handle(GetRepositoryAssetPolicyQuery request, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var policy = await policies.GetAsync(request.ProjectId, ct);
        return policy is null
            ? ApplicationError.NotFound("ASSET_POLICY_NOT_CONFIGURED", "Protected asset management is not configured for this repository.")
            : Result<RepositoryAssetPolicyDto>.Success(policy);
    }
}

public sealed record ConfigureRepositoryAssetPolicyCommand(
    Guid ProjectId,
    Guid ActorId,
    bool Enabled,
    string DefaultVisibility,
    IReadOnlyList<string>? ProtectedPatterns,
    IReadOnlyList<string>? ProtectedExtensions,
    IReadOnlyList<string>? ExcludedPatterns,
    string CorrelationId) : IRequest<Result<RepositoryAssetPolicyDto>>;

public sealed class ConfigureRepositoryAssetPolicyCommandHandler(
    IProtectedAssetPolicyService policies,
    IAuthorizationService auth) : IRequestHandler<ConfigureRepositoryAssetPolicyCommand, Result<RepositoryAssetPolicyDto>>
{
    public async Task<Result<RepositoryAssetPolicyDto>> Handle(ConfigureRepositoryAssetPolicyCommand request, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryManage, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to configure protected asset management.");
        if (!await auth.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.AssetsManagePolicy, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to configure asset policies.");

        var (policy, result) = await policies.ConfigureAsync(
            request.ProjectId,
            request.ActorId,
            request.Enabled,
            request.DefaultVisibility,
            request.ProtectedPatterns ?? [],
            request.ProtectedExtensions ?? [],
            request.ExcludedPatterns ?? [],
            request.CorrelationId,
            ct);

        if (!result.IsSuccess) return Result<RepositoryAssetPolicyDto>.Failure(result.Error!);
        return Result<RepositoryAssetPolicyDto>.Success(policy!);
    }
}

public sealed record ApplyRepositoryAssetEnforcementCommand(Guid ProjectId, Guid ActorId, string CorrelationId)
    : IRequest<Result<RepositoryAssetPolicyDto>>;

public sealed class ApplyRepositoryAssetEnforcementCommandHandler(
    IProtectedAssetPolicyService policies,
    IAuthorizationService auth) : IRequestHandler<ApplyRepositoryAssetEnforcementCommand, Result<RepositoryAssetPolicyDto>>
{
    public async Task<Result<RepositoryAssetPolicyDto>> Handle(ApplyRepositoryAssetEnforcementCommand request, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryManage, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to configure repository protection.");

        var result = await policies.ApplyServerEnforcementAsync(request.ProjectId, request.ActorId, ct);
        if (!result.IsSuccess) return Result<RepositoryAssetPolicyDto>.Failure(result.Error!);

        var policy = await policies.GetAsync(request.ProjectId, ct);
        return policy is null
            ? ApplicationError.NotFound("ASSET_POLICY_NOT_CONFIGURED", "Protected asset management is not configured for this repository.")
            : Result<RepositoryAssetPolicyDto>.Success(policy);
    }
}
