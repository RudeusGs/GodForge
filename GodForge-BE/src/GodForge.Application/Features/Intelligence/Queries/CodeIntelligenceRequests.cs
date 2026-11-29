using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Intelligence.DTOs;
using MediatR;

namespace GodForge.Application.Features.Intelligence.Queries;

// ---------------------------------------------------------------- architecture

public sealed record GetArchitectureOverviewQuery(Guid ProjectId, string? CommitSha, Guid ActorId)
    : IRequest<Result<ArchitectureOverviewDto>>;
public sealed class GetArchitectureOverviewQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetArchitectureOverviewQuery, Result<ArchitectureOverviewDto>>
{
    public async Task<Result<ArchitectureOverviewDto>> Handle(GetArchitectureOverviewQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Architecture overview was not found.");
        var dto = await store.GetArchitectureOverviewAsync(r.ProjectId, r.CommitSha, ct);
        return dto is null
            ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Architecture overview was not found for this revision.")
            : dto;
    }
}

// ---------------------------------------------------------------- symbol search

public sealed record SearchSymbolsQuery(
    Guid ProjectId, string? CommitSha, Guid ActorId, string? Query, string? SymbolKind, string? ModuleKey, int Page, int PageSize)
    : IRequest<Result<PagedResult<CodeSymbolDto>>>;
public sealed class SearchSymbolsQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<SearchSymbolsQuery, Result<PagedResult<CodeSymbolDto>>>
{
    public async Task<Result<PagedResult<CodeSymbolDto>>> Handle(SearchSymbolsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Symbols were not found.");
        return await store.SearchSymbolsAsync(
            r.ProjectId, r.CommitSha, r.Query, r.SymbolKind, r.ModuleKey,
            Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 100), ct);
    }
}

// ---------------------------------------------------------------- go to definition

public sealed record GetSymbolDefinitionQuery(
    Guid ProjectId, string? CommitSha, Guid ActorId, string? SymbolId, string? QualifiedName)
    : IRequest<Result<SymbolDefinitionDto>>;
public sealed class GetSymbolDefinitionQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetSymbolDefinitionQuery, Result<SymbolDefinitionDto>>
{
    public async Task<Result<SymbolDefinitionDto>> Handle(GetSymbolDefinitionQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Symbol was not found.");
        var dto = await store.GetSymbolDefinitionAsync(r.ProjectId, r.CommitSha, r.SymbolId, r.QualifiedName, ct);
        return dto is null
            ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Symbol was not found.")
            : dto;
    }
}

// ---------------------------------------------------------------- find references

public sealed record GetSymbolReferencesQuery(
    Guid ProjectId, string? CommitSha, Guid ActorId, string SymbolId, string? ReferenceKind, int Page, int PageSize)
    : IRequest<Result<SymbolReferencesDto>>;
public sealed class GetSymbolReferencesQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetSymbolReferencesQuery, Result<SymbolReferencesDto>>
{
    public async Task<Result<SymbolReferencesDto>> Handle(GetSymbolReferencesQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Symbol references were not found.");
        var dto = await store.GetSymbolReferencesAsync(
            r.ProjectId, r.CommitSha, r.SymbolId, r.ReferenceKind,
            Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 200), ct);
        return dto is null
            ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Symbol references were not found.")
            : dto;
    }
}

// ---------------------------------------------------------------- edge evidence

public sealed record GetRelationshipEvidenceQuery(
    Guid ProjectId, string? CommitSha, Guid ActorId, string SourceFilePath, string TargetFilePath, string? Kind = null, bool ResolvedOnly = false, int Page = 1)
    : IRequest<Result<RelationshipEvidenceDto>>;
public sealed class GetRelationshipEvidenceQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetRelationshipEvidenceQuery, Result<RelationshipEvidenceDto>>
{
    public async Task<Result<RelationshipEvidenceDto>> Handle(GetRelationshipEvidenceQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Relationship evidence was not found.");
        var dto = await store.GetRelationshipEvidenceAsync(
            r.ProjectId, r.CommitSha, r.SourceFilePath, r.TargetFilePath, ct, r.Kind, r.ResolvedOnly, r.Page);
        return dto is null
            ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Relationship evidence was not found.")
            : dto;
    }
}

// ---------------------------------------------------------------- module drill-down

public sealed record GetModuleRelationshipEvidenceQuery(
    Guid ProjectId, string? CommitSha, Guid ActorId, string SourceModuleKey, string TargetModuleKey, int Page = 1)
    : IRequest<Result<ModuleRelationshipEvidenceDto>>;
public sealed class GetModuleRelationshipEvidenceQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetModuleRelationshipEvidenceQuery, Result<ModuleRelationshipEvidenceDto>>
{
    public async Task<Result<ModuleRelationshipEvidenceDto>> Handle(GetModuleRelationshipEvidenceQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Module relationship evidence was not found.");
        var dto = await store.GetModuleRelationshipEvidenceAsync(
            r.ProjectId, r.CommitSha, r.SourceModuleKey, r.TargetModuleKey, ct, r.Page);
        return dto is null
            ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Module relationship evidence was not found.")
            : dto;
    }
}

// ---------------------------------------------------------------- call hierarchy

public sealed record GetCallHierarchyQuery(Guid ProjectId, string? CommitSha, Guid ActorId, string SymbolId, int Depth)
    : IRequest<Result<CallHierarchyDto>>;
public sealed class GetCallHierarchyQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetCallHierarchyQuery, Result<CallHierarchyDto>>
{
    public async Task<Result<CallHierarchyDto>> Handle(GetCallHierarchyQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Call hierarchy was not found.");
        var dto = await store.GetCallHierarchyAsync(r.ProjectId, r.CommitSha, r.SymbolId, r.Depth, ct);
        return dto is null
            ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Call hierarchy was not found.")
            : dto;
    }
}

// ---------------------------------------------------------------- signals

public sealed record GetSignalRelationshipsQuery(Guid ProjectId, string? CommitSha, Guid ActorId, string? SignalName, int Page = 1)
    : IRequest<Result<PagedResult<SignalRelationshipDto>>>;
public sealed class GetSignalRelationshipsQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetSignalRelationshipsQuery, Result<PagedResult<SignalRelationshipDto>>>
{
    public async Task<Result<PagedResult<SignalRelationshipDto>>> Handle(GetSignalRelationshipsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Signal relationships were not found.");
        var items = await store.GetSignalRelationshipsAsync(r.ProjectId, r.CommitSha, r.SignalName, ct, r.Page);
        return Result<PagedResult<SignalRelationshipDto>>.Success(items);
    }
}

// ---------------------------------------------------------------- variable usage

public sealed record GetVariableUsageQuery(Guid ProjectId, string? CommitSha, Guid ActorId, string SymbolId, int Page = 1)
    : IRequest<Result<VariableUsageDto>>;
public sealed class GetVariableUsageQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth)
    : IRequestHandler<GetVariableUsageQuery, Result<VariableUsageDto>>
{
    public async Task<Result<VariableUsageDto>> Handle(GetVariableUsageQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Variable usage was not found.");
        var dto = await store.GetVariableUsageAsync(r.ProjectId, r.CommitSha, r.SymbolId, ct, r.Page);
        return dto is null
            ? ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Variable usage was not found.")
            : dto;
    }
}

public sealed record GetFeatureGraphQuery(Guid ProjectId, string? CommitSha, Guid ActorId, string ModuleKey, int FilePage, string? FocusNodeKey, int RelationshipPage) : IRequest<Result<FeatureGraphDto>>;
public sealed class GetFeatureGraphQueryHandler(IProjectIntelligenceStore store, IAuthorizationService auth) : IRequestHandler<GetFeatureGraphQuery, Result<FeatureGraphDto>>
{
    public async Task<Result<FeatureGraphDto>> Handle(GetFeatureGraphQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("GRAPH_NOT_FOUND", "Dependency graph was not found.");
        var dto = await store.GetFeatureGraphAsync(r.ProjectId, r.CommitSha, r.ModuleKey, r.FilePage, r.FocusNodeKey, r.RelationshipPage, ct);
        return dto is null ? ApplicationError.NotFound("GRAPH_NOT_FOUND", "Dependency graph was not found.") : dto;
    }
}
