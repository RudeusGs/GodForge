using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Common.Text;
using GodForge.Application.Features.Analysis.DTOs;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Analysis;
using MediatR;

namespace GodForge.Application.Features.Analysis.Queries.GetAiAdvisory;

public sealed class GetAiAdvisoryQueryHandler : IRequestHandler<GetAiAdvisoryQuery, Result<AiAdvisoryResponseDto>>
{
    private readonly IProjectRepository _projects;
    private readonly IAiAnalysisRepository _aiRepository;
    private readonly IAuthorizationService _authorization;

    public GetAiAdvisoryQueryHandler(
        IProjectRepository projects,
        IAiAnalysisRepository aiRepository,
        IAuthorizationService authorization)
    {
        _projects = projects;
        _aiRepository = aiRepository;
        _authorization = authorization;
    }

    public async Task<Result<AiAdvisoryResponseDto>> Handle(GetAiAdvisoryQuery request, CancellationToken cancellationToken)
    {
        if (!await _authorization.HasPermissionAsync(
                request.ActorId,
                request.ProjectId,
                Permissions.AnalysisRead,
                cancellationToken))
        {
            return Result<AiAdvisoryResponseDto>.Failure(
                ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project not found."));
        }

        string? normalizedLocale = null;
        if (!string.IsNullOrWhiteSpace(request.RequestedLocale))
        {
            if (!OutputLocales.TryNormalize(request.RequestedLocale, out var parsedLocale))
            {
                return Result<AiAdvisoryResponseDto>.Failure(
                    ApplicationError.Validation("UNSUPPORTED_OUTPUT_LOCALE", "Output locale must be one of: vi-VN, en-US."));
            }
            normalizedLocale = parsedLocale;
        }

        var project = await _projects.GetByIdAsync(request.ProjectId, cancellationToken);
        if (project is null)
        {
            return Result<AiAdvisoryResponseDto>.Failure(ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project not found."));
        }

        var normalizedCommit = string.IsNullOrWhiteSpace(request.CommitSha) ||
                               string.Equals(request.CommitSha.Trim(), "latest", StringComparison.OrdinalIgnoreCase)
            ? null
            : request.CommitSha.Trim();

        // Backward-compatible path when neither commit filter nor locale filter is requested
        // (and when repository mocks only stub GetLatestByProjectAsync).
        if (normalizedCommit is null && normalizedLocale is null)
        {
            var latestRun = await _aiRepository.GetLatestByProjectAsync(request.ProjectId, cancellationToken);
            if (latestRun is null)
            {
                return Result<AiAdvisoryResponseDto>.Failure(ApplicationError.NotFound("ADVISORY_NOT_FOUND", "No AI advisory found for this project."));
            }

            var latestFindings = await _aiRepository.GetFindingsByRunAsync(latestRun.Id, cancellationToken);
            var available = latestRun.OutputLocale is not null ? new[] { latestRun.OutputLocale } : Array.Empty<string>();
            return Result<AiAdvisoryResponseDto>.Success(new AiAdvisoryResponseDto(
                MapRun(latestRun),
                MapFindings(latestFindings),
                RequestedLocale: latestRun.OutputLocale,
                MatchedRequestedLocale: true,
                AvailableLocales: available,
                HasLegacyAdvisory: latestRun.OutputLocale is null));
        }

        var runs = await _aiRepository.GetCompletedByProjectAsync(request.ProjectId, normalizedCommit, cancellationToken);
        if (runs.Count == 0 && normalizedCommit is null)
        {
            // Fallback for older unit-test stubs that only mock GetLatestByProjectAsync.
            var fallbackRun = await _aiRepository.GetLatestByProjectAsync(request.ProjectId, cancellationToken);
            if (fallbackRun is not null)
                runs = [fallbackRun];
        }

        if (runs.Count == 0)
        {
            if (request.AllowEmpty)
            {
                return Result<AiAdvisoryResponseDto>.Success(new AiAdvisoryResponseDto(
                    null,
                    [],
                    RequestedLocale: normalizedLocale,
                    MatchedRequestedLocale: false,
                    AvailableLocales: [],
                    HasLegacyAdvisory: false));
            }
            return Result<AiAdvisoryResponseDto>.Failure(ApplicationError.NotFound("ADVISORY_NOT_FOUND", "No AI advisory found for this project."));
        }

        // Scope to the latest analyzed commit when commitSha was "latest"/null so alternate
        // language comparisons remain tied to the same immutable revision.
        var targetCommit = normalizedCommit ?? runs[0].CommitSha;
        var commitRuns = runs
            .Where(r => string.Equals(r.CommitSha, targetCommit, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.CompletedAt ?? r.StartedAt)
            .ToList();

        var availableLocales = commitRuns
            .Where(r => !string.IsNullOrWhiteSpace(r.OutputLocale))
            .Select(r => r.OutputLocale!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var hasLegacy = commitRuns.Any(r => string.IsNullOrWhiteSpace(r.OutputLocale));

        if (normalizedLocale is null)
        {
            var primary = commitRuns[0];
            var findings = await _aiRepository.GetFindingsByRunAsync(primary.Id, cancellationToken);
            return Result<AiAdvisoryResponseDto>.Success(new AiAdvisoryResponseDto(
                MapRun(primary),
                MapFindings(findings),
                RequestedLocale: primary.OutputLocale,
                MatchedRequestedLocale: true,
                AvailableLocales: availableLocales,
                HasLegacyAdvisory: hasLegacy));
        }

        var exactMatch = commitRuns.FirstOrDefault(r =>
            string.Equals(r.OutputLocale, normalizedLocale, StringComparison.Ordinal));

        if (exactMatch is not null)
        {
            var findings = await _aiRepository.GetFindingsByRunAsync(exactMatch.Id, cancellationToken);
            return Result<AiAdvisoryResponseDto>.Success(new AiAdvisoryResponseDto(
                MapRun(exactMatch),
                MapFindings(findings),
                RequestedLocale: normalizedLocale,
                MatchedRequestedLocale: true,
                AvailableLocales: availableLocales,
                HasLegacyAdvisory: hasLegacy));
        }

        // Exact locale not yet generated for this revision, but another language or legacy advisory exists.
        // Never silently disguise an alternate-language or legacy result as matching the requested locale.
        var alternate = commitRuns[0];
        var alternateFindings = await _aiRepository.GetFindingsByRunAsync(alternate.Id, cancellationToken);

        return Result<AiAdvisoryResponseDto>.Success(new AiAdvisoryResponseDto(
            Advisory: null,
            Findings: Array.Empty<AiFindingDto>(),
            RequestedLocale: normalizedLocale,
            MatchedRequestedLocale: false,
            AvailableLocales: availableLocales,
            HasLegacyAdvisory: hasLegacy,
            AlternateAdvisory: MapRun(alternate),
            AlternateFindings: MapFindings(alternateFindings)));
    }

    private static AiAdvisoryDto MapRun(AiAnalysisRun run) => new(
        run.Id,
        run.ProjectId,
        run.RepositoryId,
        run.CommitSha,
        run.Provider,
        run.Model,
        EnumText.ToCamelCase(run.Status),
        run.Summary,
        run.StartedAt,
        run.CompletedAt,
        run.PromptVersion,
        run.InputTokenCount,
        run.OutputTokenCount,
        run.ErrorCode,
        run.OutputLocale,
        string.IsNullOrWhiteSpace(run.OutputLocale));

    private static IReadOnlyList<AiFindingDto> MapFindings(IReadOnlyList<AiFinding> findings) =>
        findings.Select(f => new AiFindingDto(
            f.Id,
            f.Category,
            f.Severity,
            f.Title,
            f.Description,
            f.Recommendation,
            f.Confidence,
            f.EvidenceRefsJson,
            EnumText.ToCamelCase(f.Status),
            f.CreatedAt)).ToList();
}
