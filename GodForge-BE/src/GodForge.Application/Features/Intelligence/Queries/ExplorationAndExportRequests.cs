using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Intelligence.Queries;

// --- Exploration & Unified Server-Side Graph Filtering ---

public sealed record QueryFilteredGraphQuery(
    Guid ProjectId,
    Guid ActorId,
    FilteredGraphFilterSpec Filter) : IRequest<Result<FilteredGraphResultDto>>;

public sealed class QueryFilteredGraphQueryHandler(IProjectExplorationStore store, IAuthorizationService auth)
    : IRequestHandler<QueryFilteredGraphQuery, Result<FilteredGraphResultDto>>
{
    public async Task<Result<FilteredGraphResultDto>> Handle(QueryFilteredGraphQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("GRAPH_NOT_FOUND", "Dependency graph was not found.");

        var normalized = r.Filter with
        {
            Depth = Math.Clamp(r.Filter.Depth, 1, 6),
            Page = Math.Max(1, r.Filter.Page),
            PageSize = Math.Clamp(r.Filter.PageSize, 1, 250),
            Direction = NormalizeDirection(r.Filter.Direction),
            ScopeMode = NormalizeScopeMode(r.Filter.ScopeMode),
        };

        var result = await store.QueryFilteredGraphAsync(r.ProjectId, normalized, ct);
        return result is null
            ? ApplicationError.NotFound("GRAPH_NOT_FOUND", "Dependency graph snapshot was not found for this revision.")
            : result;
    }

    private static string NormalizeDirection(string? value)
        => (value ?? "both").Trim().ToLowerInvariant() switch
        {
            "outgoing" => "outgoing",
            "incoming" => "incoming",
            _ => "both"
        };

    private static string NormalizeScopeMode(string? value)
        => (value ?? "all").Trim().ToLowerInvariant() switch
        {
            "internal_only" => "internal_only",
            "cross_module_only" => "cross_module_only",
            _ => "all"
        };
}

public sealed record GetArchitectureSummaryQuery(Guid ProjectId, string? CommitSha, Guid ActorId)
    : IRequest<Result<ArchitectureSummaryDto>>;

public sealed class GetArchitectureSummaryQueryHandler(IProjectExplorationStore store, IAuthorizationService auth)
    : IRequestHandler<GetArchitectureSummaryQuery, Result<ArchitectureSummaryDto>>
{
    public async Task<Result<ArchitectureSummaryDto>> Handle(GetArchitectureSummaryQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Architecture summary was not found.");

        var result = await store.GetArchitectureSummaryAsync(r.ProjectId, r.CommitSha, ct);
        return result is null
            ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "No analyzed revision was found for this project.")
            : result;
    }
}

public sealed record GetDependencyMatrixQuery(
    Guid ProjectId,
    string? CommitSha,
    Guid ActorId,
    string? Metric,
    IReadOnlyList<string>? ReferenceKinds,
    IReadOnlyList<string>? ResolutionStatuses,
    string? Search,
    string? Sort,
    int Page = 1,
    int PageSize = 25) : IRequest<Result<DependencyMatrixDto>>;

public sealed class GetDependencyMatrixQueryHandler(IProjectExplorationStore store, IAuthorizationService auth)
    : IRequestHandler<GetDependencyMatrixQuery, Result<DependencyMatrixDto>>
{
    public async Task<Result<DependencyMatrixDto>> Handle(GetDependencyMatrixQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Dependency matrix was not found.");

        var metric = string.IsNullOrWhiteSpace(r.Metric) ? MatrixMetrics.SymbolReferences : r.Metric.Trim().ToLowerInvariant();
        if (!MatrixMetrics.Allowed.Contains(metric))
            return ApplicationError.Validation("VALIDATION_ERROR", $"Unsupported matrix metric '{metric}'.");

        var result = await store.GetDependencyMatrixAsync(
            r.ProjectId,
            r.CommitSha,
            metric,
            r.ReferenceKinds,
            r.ResolutionStatuses,
            r.Search,
            r.Sort,
            Math.Max(1, r.Page),
            Math.Clamp(r.PageSize, 1, 100),
            ct);
        return result is null
            ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "No analyzed revision was found for this project.")
            : result;
    }
}

public sealed record FindDependencyPathsQuery(
    Guid ProjectId,
    string? CommitSha,
    Guid ActorId,
    string SourceType,
    string SourceId,
    string TargetType,
    string TargetId,
    int MaxDepth = 6,
    int MaxPaths = 5,
    bool IncludeReverse = false,
    IReadOnlyList<string>? RelationKinds = null,
    bool IncludeSymbolRefs = true) : IRequest<Result<DependencyPathResultDto>>;

public sealed class FindDependencyPathsQueryHandler(IProjectExplorationStore store, IAuthorizationService auth)
    : IRequestHandler<FindDependencyPathsQuery, Result<DependencyPathResultDto>>
{
    public async Task<Result<DependencyPathResultDto>> Handle(FindDependencyPathsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Dependency graph was not found.");

        var srcType = (r.SourceType ?? "file").Trim().ToLowerInvariant();
        var tgtType = (r.TargetType ?? "file").Trim().ToLowerInvariant();
        if (srcType is not ("file" or "module" or "symbol") || tgtType is not ("file" or "module" or "symbol"))
            return ApplicationError.Validation("VALIDATION_ERROR", "Source and target types must be file, module, or symbol.");
        if (string.IsNullOrWhiteSpace(r.SourceId) || string.IsNullOrWhiteSpace(r.TargetId))
            return ApplicationError.Validation("VALIDATION_ERROR", "SourceId and TargetId are required.");

        var result = await store.FindDependencyPathsAsync(
            r.ProjectId,
            r.CommitSha,
            srcType,
            r.SourceId.Trim(),
            tgtType,
            r.TargetId.Trim(),
            Math.Clamp(r.MaxDepth, 1, 10),
            Math.Clamp(r.MaxPaths, 1, 10),
            r.IncludeReverse,
            r.RelationKinds,
            r.IncludeSymbolRefs,
            ct);
        return result is null
            ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "No analyzed revision was found for this project.")
            : result;
    }
}

public sealed record GetArchitectureHotspotsQuery(
    Guid ProjectId,
    string? CommitSha,
    Guid ActorId,
    int Limit = 15,
    string? BaseCommitSha = null) : IRequest<Result<ArchitectureHotspotsDto>>;

public sealed class GetArchitectureHotspotsQueryHandler(IProjectExplorationStore store, IAuthorizationService auth)
    : IRequestHandler<GetArchitectureHotspotsQuery, Result<ArchitectureHotspotsDto>>
{
    public async Task<Result<ArchitectureHotspotsDto>> Handle(GetArchitectureHotspotsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Architecture hotspots were not found.");

        var result = await store.GetArchitectureHotspotsAsync(
            r.ProjectId,
            r.CommitSha,
            Math.Clamp(r.Limit, 1, 50),
            r.BaseCommitSha,
            ct);
        return result is null
            ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "No analyzed revision was found for this project.")
            : result;
    }
}

// --- AI Context Export ---

public static class AiContextExportRules
{
    public const string ExportType = "ai_context_export";

    public static readonly IReadOnlySet<string> AllowedFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "json", "xml", "markdown", "zip"
    };

    public static readonly IReadOnlySet<string> AllowedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "full_project", "modules", "file", "symbol", "neighborhood", "filtered_graph", "change_impact", "findings", "revision_comparison"
    };

    public static readonly IReadOnlySet<string> AllowedPresets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "compact", "detailed"
    };

    public static AiContextExportRequest Normalize(AiContextExportRequest raw, string resolvedCommitSha, string? resolvedBaseSha, string outputLocale)
    {
        var preset = AllowedPresets.Contains(raw.Preset ?? string.Empty) ? raw.Preset!.Trim().ToLowerInvariant() : "compact";
        var format = AllowedFormats.Contains(raw.Format ?? string.Empty) ? raw.Format!.Trim().ToLowerInvariant() : "json";
        var scope = AllowedScopes.Contains(raw.Scope ?? string.Empty) ? raw.Scope!.Trim().ToLowerInvariant() : "full_project";
        var sections = raw.Sections ?? (preset == "detailed"
            ? new AiContextExportSections()
            : new AiContextExportSections
            {
                DirectoryTree = false,
                SceneHierarchy = false,
                Diagnostics = false,
                AiAdvisory = false
            });

        return raw with
        {
            CommitSha = resolvedCommitSha,
            BaseCommitSha = resolvedBaseSha,
            Format = format,
            Scope = scope,
            Preset = preset,
            OutputLocale = outputLocale,
            Direction = (raw.Direction ?? "both").Trim().ToLowerInvariant() switch
            {
                "outgoing" => "outgoing",
                "incoming" => "incoming",
                _ => "both"
            },
            TraversalDepth = Math.Clamp(raw.TraversalDepth, 1, 6),
            MaxBytes = raw.MaxBytes is > 0 ? Math.Clamp(raw.MaxBytes.Value, 32 * 1024, 50L * 1024 * 1024) : 20L * 1024 * 1024,
            MaxRecords = raw.MaxRecords is > 0 ? Math.Clamp(raw.MaxRecords.Value, 50, 250_000) : 100_000,
            Sections = sections
        };
    }

    public static AiContextExportItemDto MapItem(ReportExport export)
    {
        string scope = "full_project";
        string preset = "compact";
        bool includeFullSource = false;
        string? completenessStatus = null;
        string? fileName = null;
        long? sizeBytes = null;
        string? checksum = null;

        if (!string.IsNullOrWhiteSpace(export.ProvenanceJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(export.ProvenanceJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("scope", out var s) && s.ValueKind == JsonValueKind.String) scope = s.GetString() ?? scope;
                if (root.TryGetProperty("preset", out var p) && p.ValueKind == JsonValueKind.String) preset = p.GetString() ?? preset;
                if (root.TryGetProperty("includeFullSource", out var src) && (src.ValueKind == JsonValueKind.True || src.ValueKind == JsonValueKind.False)) includeFullSource = src.GetBoolean();
                if (root.TryGetProperty("completenessStatus", out var cmp) && cmp.ValueKind == JsonValueKind.String) completenessStatus = cmp.GetString();
                if (root.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String) fileName = fn.GetString();
                if (root.TryGetProperty("sizeBytes", out var sz) && sz.TryGetInt64(out var parsedSize)) sizeBytes = parsedSize;
                if (root.TryGetProperty("sha256Checksum", out var cs) && cs.ValueKind == JsonValueKind.String) checksum = cs.GetString();
            }
            catch (JsonException) { }
        }

        return new AiContextExportItemDto(
            export.Id,
            export.ProjectId,
            export.Format,
            scope,
            preset,
            export.Status.ToString(),
            export.HeadCommitSha,
            export.BaseCommitSha,
            export.OutputLocale ?? OutputLocales.Default,
            includeFullSource,
            completenessStatus,
            export.JobId,
            fileName,
            sizeBytes,
            checksum,
            export.ExpiresAt,
            export.CreatedAt,
            export.ProvenanceJson);
    }
}

public sealed record EstimateAiContextExportQuery(
    Guid ProjectId,
    Guid ActorId,
    AiContextExportRequest Request) : IRequest<Result<AiContextExportEstimateDto>>;

public sealed class EstimateAiContextExportQueryHandler(IProjectExplorationStore store, IAuthorizationService auth)
    : IRequestHandler<EstimateAiContextExportQuery, Result<AiContextExportEstimateDto>>
{
    public async Task<Result<AiContextExportEstimateDto>> Handle(EstimateAiContextExportQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "Project analysis was not found.");

        if (!AiContextExportRules.AllowedFormats.Contains(r.Request.Format ?? string.Empty))
            return ApplicationError.Validation("VALIDATION_ERROR", "Format must be json, xml, markdown, or zip.");
        if (!AiContextExportRules.AllowedScopes.Contains(r.Request.Scope ?? string.Empty))
            return ApplicationError.Validation("VALIDATION_ERROR", "Unsupported export scope.");

        var estimate = await store.EstimateAiContextExportAsync(r.ProjectId, r.Request, ct);
        return estimate is null
            ? ApplicationError.NotFound("ANALYSIS_NOT_FOUND", "No analyzed revision was found for this project.")
            : estimate;
    }
}

public sealed record CreateAiContextExportCommand(
    Guid ProjectId,
    Guid ActorId,
    AiContextExportRequest Request,
    string CorrelationId,
    string? IdempotencyKey = null) : IRequest<Result<AiContextExportItemDto>>;

public sealed class CreateAiContextExportCommandHandler(
    ICollaborationStore collabStore,
    IProjectIntelligenceStore intelligence,
    IProjectRepository projects,
    IGitRepositoryRepository repositories,
    IJobRepository jobs,
    IOutboxWriter outbox,
    IAuthorizationService auth,
    IAuditWriter audit,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<CreateAiContextExportCommand, Result<AiContextExportItemDto>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result<AiContextExportItemDto>> Handle(CreateAiContextExportCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ReportsExport, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to export project context.");

        if ((r.Request.IncludeFullSource || r.Request.IncludeSourceExcerpts) &&
            !await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.RepositoryRead, ct))
        {
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Repository read permission is required to include source code or source excerpts.");
        }

        var fmt = (r.Request.Format ?? "json").Trim().ToLowerInvariant();
        if (!AiContextExportRules.AllowedFormats.Contains(fmt))
            return ApplicationError.Validation("VALIDATION_ERROR", "Export format must be json, xml, markdown, or zip.");

        var scope = (r.Request.Scope ?? "full_project").Trim().ToLowerInvariant();
        if (!AiContextExportRules.AllowedScopes.Contains(scope))
            return ApplicationError.Validation("VALIDATION_ERROR", "Unsupported export scope.");

        if (!OutputLocales.TryNormalize(r.Request.OutputLocale, out var outputLocale))
            return ApplicationError.Validation("UNSUPPORTED_OUTPUT_LOCALE", "Output locale must be one of: vi-VN, en-US.");

        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var requestedCommit = string.IsNullOrWhiteSpace(r.Request.CommitSha) ? "latest" : r.Request.CommitSha.Trim();
        var headSummary = await intelligence.GetRevisionSummaryAsync(r.ProjectId, requestedCommit, ct);
        if (headSummary is null)
            return ApplicationError.Conflict("ANALYSIS_INCOMPLETE", "Completed analysis for the selected revision is required before exporting AI context.");

        string? resolvedBaseSha = null;
        if (!string.IsNullOrWhiteSpace(r.Request.BaseCommitSha))
        {
            var baseSummary = await intelligence.GetRevisionSummaryAsync(r.ProjectId, r.Request.BaseCommitSha.Trim(), ct);
            if (baseSummary is null)
                return ApplicationError.Conflict("ANALYSIS_INCOMPLETE", "Completed analysis for the base comparison revision is required.");
            resolvedBaseSha = baseSummary.CommitSha;
        }
        else if (scope == "revision_comparison")
        {
            return ApplicationError.Validation("VALIDATION_ERROR", "BaseCommitSha is required for revision_comparison export scope.");
        }

        var normalizedRequest = AiContextExportRules.Normalize(r.Request, headSummary.CommitSha, resolvedBaseSha, outputLocale);
        var requestJson = JsonSerializer.Serialize(normalizedRequest, JsonOptions);
        var now = clock.UtcNow;

        var triggerKey = !string.IsNullOrWhiteSpace(r.IdempotencyKey)
            ? $"ctx:{r.ProjectId:N}:{r.IdempotencyKey.Trim()}"
            : $"ctx:{r.ProjectId:N}:{fmt}:{scope}:{headSummary.CommitSha}:{Guid.NewGuid():N}";

        if (!string.IsNullOrWhiteSpace(r.IdempotencyKey))
        {
            var existingJob = await jobs.GetByIdempotencyKeyAsync(r.ProjectId, JobType.BuildAiContext, triggerKey, ct);
            if (existingJob is not null)
            {
                var existingExport = await collabStore.GetReportExportByJobIdAsync(existingJob.Id, ct);
                if (existingExport is not null)
                    return AiContextExportRules.MapItem(existingExport);
            }
        }

        var repo = await repositories.GetByProjectIdAsync(r.ProjectId, ct);
        var initialProvenance = JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            scope = normalizedRequest.Scope,
            preset = normalizedRequest.Preset,
            format = normalizedRequest.Format,
            includeFullSource = normalizedRequest.IncludeFullSource,
            includeSourceExcerpts = normalizedRequest.IncludeSourceExcerpts,
            includeAiAdvisory = normalizedRequest.Sections?.AiAdvisory ?? false,
            outputLocale
        }, JsonOptions);

        var export = ReportExport.Create(
            r.ProjectId,
            AiContextExportRules.ExportType,
            now,
            fmt,
            resolvedBaseSha,
            headSummary.CommitSha,
            null,
            r.ActorId,
            initialProvenance,
            outputLocale,
            normalizedRequest.Sections?.AiAdvisory ?? false);

        var job = Job.Create(
            r.ProjectId,
            repo?.Id,
            JobType.BuildAiContext,
            WorkerQueueNames.RepositoryContext,
            priority: 1,
            requestJson,
            triggerKey,
            maxAttempts: 3,
            r.ActorId,
            r.CorrelationId,
            availableAt: now,
            now);

        export.AttachJob(job.Id);

        await jobs.AddAsync(job, ct);
        await collabStore.AddPendingReportExportAsync(export, ct);

        await outbox.EnqueueAsync(
            WorkerQueueNames.RepositoryContext,
            new AiContextExportJobMessage
            {
                JobId = job.Id,
                ProjectId = r.ProjectId,
                OrganizationId = project.OrganizationId,
                RepositoryId = repo?.Id,
                ExportId = export.Id,
                RequestedByUserId = r.ActorId,
                RequestJson = requestJson,
                CorrelationId = r.CorrelationId,
                InputHash = triggerKey,
                CreatedAt = now
            },
            ct);

        await audit.WriteAuditAsync(
            r.ActorId,
            r.ProjectId,
            "context.export_requested",
            "ai_context_export",
            export.Id,
            "succeeded",
            new
            {
                format = fmt,
                scope = normalizedRequest.Scope,
                preset = normalizedRequest.Preset,
                includeFullSource = normalizedRequest.IncludeFullSource,
                commitSha = headSummary.CommitSha,
                baseCommitSha = resolvedBaseSha,
                jobId = job.Id
            },
            ct);

        await activity.WriteAsync(
            r.ProjectId,
            r.ActorId,
            "context.export_requested",
            "ai_context_export",
            export.Id.ToString(),
            ActivityStatus.Succeeded,
            r.CorrelationId,
            null,
            ct);

        await unitOfWork.SaveChangesAsync(ct);
        return AiContextExportRules.MapItem(export);
    }
}

public sealed record ListAiContextExportsQuery(Guid ProjectId, Guid ActorId, int Page = 1, int PageSize = 20)
    : IRequest<Result<PagedResult<AiContextExportItemDto>>>;

public sealed class ListAiContextExportsQueryHandler(ICollaborationStore collabStore, IAuthorizationService auth)
    : IRequestHandler<ListAiContextExportsQuery, Result<PagedResult<AiContextExportItemDto>>>
{
    public async Task<Result<PagedResult<AiContextExportItemDto>>> Handle(ListAiContextExportsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var paged = await collabStore.GetReportExportsByTypeAsync(
            r.ProjectId,
            AiContextExportRules.ExportType,
            Math.Max(1, r.Page),
            Math.Clamp(r.PageSize, 1, 50),
            ct);
        return new PagedResult<AiContextExportItemDto>(
            paged.Items.Select(AiContextExportRules.MapItem).ToList(),
            paged.Page,
            paged.PageSize,
            paged.TotalItems);
    }
}

public sealed record GetAiContextExportQuery(Guid ProjectId, Guid ExportId, Guid ActorId)
    : IRequest<Result<AiContextExportItemDto>>;

public sealed class GetAiContextExportQueryHandler(ICollaborationStore collabStore, IAuthorizationService auth)
    : IRequestHandler<GetAiContextExportQuery, Result<AiContextExportItemDto>>
{
    public async Task<Result<AiContextExportItemDto>> Handle(GetAiContextExportQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Context export was not found.");

        var export = await collabStore.GetReportExportByIdAsync(r.ProjectId, r.ExportId, ct);
        if (export is null || !string.Equals(export.Type, AiContextExportRules.ExportType, StringComparison.Ordinal))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Context export was not found.");

        return AiContextExportRules.MapItem(export);
    }
}
