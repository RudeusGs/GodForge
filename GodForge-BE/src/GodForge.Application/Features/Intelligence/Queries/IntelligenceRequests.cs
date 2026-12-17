using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Analysis;
using MediatR;

namespace GodForge.Application.Features.Intelligence.Queries;

public sealed record ListRevisionsQuery(Guid ProjectId, Guid ActorId, int Page, int PageSize) : IRequest<Result<PagedResult<RevisionSummaryDto>>>;
public sealed class ListRevisionsQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<ListRevisionsQuery, Result<PagedResult<RevisionSummaryDto>>>
{
    public async Task<Result<PagedResult<RevisionSummaryDto>>> Handle(ListRevisionsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.RevisionsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        return await store.GetRevisionsAsync(r.ProjectId, Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 100), ct);
    }
}

public sealed record GetRevisionValidationQuery(Guid ProjectId, string CommitSha, Guid ActorId) : IRequest<Result<RevisionValidationDto>>;
public sealed class GetRevisionValidationQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetRevisionValidationQuery, Result<RevisionValidationDto>>
{
    public async Task<Result<RevisionValidationDto>> Handle(GetRevisionValidationQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Validation report was not found.");
        var dto = await store.GetRevisionValidationAsync(r.ProjectId, r.CommitSha, ct);
        return dto is null ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Validation report was not found for this revision.") : dto;
    }
}

public sealed record ListScenesQuery(Guid ProjectId, string CommitSha, Guid ActorId, string? Search, int Page, int PageSize) : IRequest<Result<PagedResult<SceneSummaryDto>>>;
public sealed class ListScenesQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<ListScenesQuery, Result<PagedResult<SceneSummaryDto>>>
{
    public async Task<Result<PagedResult<SceneSummaryDto>>> Handle(ListScenesQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Scenes were not found.");
        return await store.GetScenesAsync(r.ProjectId, r.CommitSha, r.Search, Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 100), ct);
    }
}

public sealed record GetSceneDetailQuery(Guid ProjectId, string CommitSha, Guid SceneId, Guid ActorId) : IRequest<Result<SceneDetailDto>>;
public sealed class GetSceneDetailQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetSceneDetailQuery, Result<SceneDetailDto>>
{
    public async Task<Result<SceneDetailDto>> Handle(GetSceneDetailQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Scene was not found.");
        var dto = await store.GetSceneDetailAsync(r.ProjectId, r.CommitSha, r.SceneId, ct);
        return dto is null ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Scene was not found.") : dto;
    }
}

public sealed record ListScriptsQuery(Guid ProjectId, string CommitSha, Guid ActorId, string? Search) : IRequest<Result<IReadOnlyList<ScriptSummaryDto>>>;
public sealed class ListScriptsQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<ListScriptsQuery, Result<IReadOnlyList<ScriptSummaryDto>>>
{
    public async Task<Result<IReadOnlyList<ScriptSummaryDto>>> Handle(ListScriptsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Scripts were not found.");
        var items = await store.GetScriptsAsync(r.ProjectId, r.CommitSha, r.Search, ct);
        return Result<IReadOnlyList<ScriptSummaryDto>>.Success(items);
    }
}

public sealed record ListRevisionAssetsQuery(
    Guid ProjectId,
    string CommitSha,
    Guid ActorId,
    string? AssetType,
    string? Search,
    bool? OnlyOrphans,
    bool? OnlyDuplicates,
    int Page,
    int PageSize,
    string? ModuleKey = null,
    string? FolderPrefix = null,
    long? MinSizeBytes = null,
    long? MaxSizeBytes = null,
    int? MinWidth = null,
    int? MaxWidth = null,
    int? MinHeight = null,
    int? MaxHeight = null,
    string? SortBy = null)
    : IRequest<Result<PagedResult<ProjectAssetDto>>>;
public sealed class ListRevisionAssetsQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<ListRevisionAssetsQuery, Result<PagedResult<ProjectAssetDto>>>
{
    public async Task<Result<PagedResult<ProjectAssetDto>>> Handle(ListRevisionAssetsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Assets were not found.");
        return await store.GetAssetsAsync(
            r.ProjectId, r.CommitSha, r.AssetType, r.Search, r.OnlyOrphans, r.OnlyDuplicates,
            Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 100), ct,
            actorId: r.ActorId,
            moduleKey: r.ModuleKey,
            folderPrefix: r.FolderPrefix,
            minSizeBytes: r.MinSizeBytes,
            maxSizeBytes: r.MaxSizeBytes,
            minWidth: r.MinWidth,
            maxWidth: r.MaxWidth,
            minHeight: r.MinHeight,
            maxHeight: r.MaxHeight,
            sortBy: r.SortBy);
    }
}

public sealed record GetBoundedGraphQuery(Guid ProjectId, string? CommitSha, Guid ActorId, string? NodeType, string? Search, string? RootNodeKey, int Depth, bool ImpactMode)
    : IRequest<Result<BoundedDependencyGraphDto>>;
public sealed class GetBoundedGraphQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetBoundedGraphQuery, Result<BoundedDependencyGraphDto>>
{
    public async Task<Result<BoundedDependencyGraphDto>> Handle(GetBoundedGraphQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("GRAPH_NOT_FOUND", "Dependency graph was not found.");
        var dto = await store.GetDependencyGraphAsync(r.ProjectId, r.CommitSha, r.NodeType, r.Search, r.RootNodeKey, r.Depth, r.ImpactMode, ct);
        return dto is null ? ApplicationError.NotFound("GRAPH_NOT_FOUND", "Dependency graph was not found.") : dto;
    }
}

public sealed record GetRevisionHealthQuery(Guid ProjectId, string? CommitSha, Guid ActorId) : IRequest<Result<RevisionHealthDto>>;
public sealed class GetRevisionHealthQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetRevisionHealthQuery, Result<RevisionHealthDto>>
{
    public async Task<Result<RevisionHealthDto>> Handle(GetRevisionHealthQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("HEALTH_REPORT_NOT_FOUND", "Health report was not found.");
        var dto = await store.GetRevisionHealthAsync(r.ProjectId, r.CommitSha, ct);
        return dto is null ? ApplicationError.NotFound("HEALTH_REPORT_NOT_FOUND", "Health report was not found.") : dto;
    }
}

public sealed record SuppressFindingCommand(Guid ProjectId, string RuleCode, string? FilePath, string? NodePath, string Reason, DateTimeOffset? SuppressedUntil, Guid ActorId)
    : IRequest<Result<Guid>>;
public sealed class SuppressFindingCommandHandler(
    IProjectIntelligenceStore store,
    IAuthorizationService auth,
    IAuditWriter audit,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<SuppressFindingCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(SuppressFindingCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.FindingsSuppress, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only project owners or maintainers can suppress findings.");
        if (string.IsNullOrWhiteSpace(r.RuleCode) || string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Trim().Length < 3)
            return ApplicationError.Validation("VALIDATION_ERROR", "Rule code and a justification reason (min 3 chars) are required.");

        var now = clock.UtcNow;
        var suppression = HealthIssueSuppression.Create(r.ProjectId, r.RuleCode.Trim(), r.FilePath?.Trim(), r.NodePath?.Trim(), r.Reason.Trim(), r.ActorId, r.SuppressedUntil, now);
        await store.AddSuppressionAsync(suppression, ct);
        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "finding.suppressed", "health_suppression", suppression.Id, "succeeded",
            new { suppression.RuleCode, suppression.FilePath, suppression.Reason, suppression.SuppressedUntil }, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return suppression.Id;
    }
}

public sealed record RevokeSuppressionCommand(Guid ProjectId, Guid SuppressionId, Guid ActorId) : IRequest<Result>;
public sealed class RevokeSuppressionCommandHandler(
    IProjectIntelligenceStore store,
    IAuthorizationService auth,
    IAuditWriter audit,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<RevokeSuppressionCommand, Result>
{
    public async Task<Result> Handle(RevokeSuppressionCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.FindingsSuppress, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only project owners or maintainers can revoke suppressions.");
        var suppression = await store.GetSuppressionAsync(r.ProjectId, r.SuppressionId, ct);
        if (suppression is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Suppression was not found.");
        suppression.Revoke(clock.UtcNow);
        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "finding.suppression_revoked", "health_suppression", suppression.Id, "succeeded", new { suppression.RuleCode }, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed record CompareRevisionsCommand(Guid ProjectId, string BaseCommitSha, string HeadCommitSha, Guid ActorId) : IRequest<Result<RevisionComparisonDto>>;
public sealed class CompareRevisionsCommandHandler(
    IProjectIntelligenceStore store,
    IAuthorizationService auth,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<CompareRevisionsCommand, Result<RevisionComparisonDto>>
{
    public async Task<Result<RevisionComparisonDto>> Handle(CompareRevisionsCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.RevisionsRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Project revisions were not found.");
        if (string.IsNullOrWhiteSpace(r.BaseCommitSha) || string.IsNullOrWhiteSpace(r.HeadCommitSha))
            return ApplicationError.Validation("VALIDATION_ERROR", "Both base and head commit SHAs are required.");
        var dto = await store.CompareRevisionsAsync(r.ProjectId, r.BaseCommitSha, r.HeadCommitSha, clock.UtcNow, ct);
        if (dto is null)
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "One or both revisions have not been analyzed yet.");
        await unitOfWork.SaveChangesAsync(ct);
        return dto;
    }
}

public sealed record GetComparisonQuery(Guid ProjectId, Guid ComparisonId, Guid ActorId) : IRequest<Result<RevisionComparisonDto>>;
public sealed class GetComparisonQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetComparisonQuery, Result<RevisionComparisonDto>>
{
    public async Task<Result<RevisionComparisonDto>> Handle(GetComparisonQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.RevisionsRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Comparison was not found.");
        var dto = await store.GetComparisonByIdAsync(r.ProjectId, r.ComparisonId, ct);
        return dto is null ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Comparison was not found.") : dto;
    }
}

public sealed record GlobalSearchQuery(Guid ActorId, string Query, Guid? ProjectId, string? EntityType, int Page, int PageSize)
    : IRequest<Result<PagedResult<SearchResultItemDto>>>;
public sealed class GlobalSearchQueryHandler(IProjectIntelligenceStore store)
    : IRequestHandler<GlobalSearchQuery, Result<PagedResult<SearchResultItemDto>>>
{
    public async Task<Result<PagedResult<SearchResultItemDto>>> Handle(GlobalSearchQuery r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Query) || r.Query.Trim().Length > 200)
            return new PagedResult<SearchResultItemDto>([], 1, 20, 0);
        return await store.SearchAuthorizedAsync(r.ActorId, r.Query.Trim(), r.ProjectId, r.EntityType, Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 50), ct);
    }
}
