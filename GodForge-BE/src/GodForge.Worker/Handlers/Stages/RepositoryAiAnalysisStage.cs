using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Features.Settings;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Repo;

namespace GodForge.Worker.Handlers.Stages;

public sealed record RepositoryAiStageResult(
    AiStageStatus Status,
    string? Summary,
    int FindingCount,
    string? ErrorCode,
    string OutputLocale = OutputLocales.Default)
{
    public static RepositoryAiStageResult NotRequested(string outputLocale = OutputLocales.Default)
        => new(AiStageStatus.NotRequested, null, 0, null, outputLocale);
}

public sealed class RepositoryAiAnalysisStage
{
    public const string PromptVersion = "health-overview-v2";
    private readonly IAiAnalysisRepository _aiRepository;
    private readonly IAiAnalysisProvider _aiProvider;
    private readonly IClock _clock;
    private readonly IAiExecutionPolicy _policy;

    public RepositoryAiAnalysisStage(
        IAiAnalysisRepository aiRepository,
        IAiAnalysisProvider aiProvider,
        IClock clock,
        IAiExecutionPolicy policy)
    {
        _aiRepository = aiRepository;
        _aiProvider = aiProvider;
        _clock = clock;
        _policy = policy;
    }

    public async Task<RepositoryAiStageResult> StageAsync(
        RepositoryAnalysisJobMessage message,
        GitRepository repository,
        RepositoryDeterministicStageResult stageResult,
        CancellationToken cancellationToken)
    {
        var outputLocale = OutputLocales.NormalizeOrDefault(message.OutputLocale);
        if (!message.IncludeAi)
            return RepositoryAiStageResult.NotRequested(outputLocale);
        if (!await _policy.IsAllowedAsync(message.ProjectId, cancellationToken))
            return new RepositoryAiStageResult(AiStageStatus.Disabled, null, 0, null, outputLocale);

        var cachedRun = await _aiRepository.GetCompletedAsync(
            repository.Id,
            stageResult.Sync.CommitSha,
            message.AnalysisProfile,
            _aiProvider.ProviderName,
            _aiProvider.ModelName,
            PromptVersion,
            outputLocale,
            stageResult.Context.InputHash,
            cancellationToken);

        // Policy may be revoked while the cache query is in flight.
        if (!await _policy.IsAllowedAsync(message.ProjectId, cancellationToken))
            return new RepositoryAiStageResult(AiStageStatus.Disabled, null, 0, null, outputLocale);

        if (cachedRun is not null)
            return new RepositoryAiStageResult(AiStageStatus.Cached, cachedRun.Summary, 0, null, outputLocale);

        var aiResult = await _aiProvider.AnalyzeAsync(new AiAnalysisRequest(
            message.ProjectId,
            repository.Id,
            stageResult.Sync.CommitSha,
            message.AnalysisProfile,
            PromptVersion,
            stageResult.Context,
            stageResult.Deterministic,
            outputLocale), cancellationToken);

        // A restriction may have changed while an external provider request was in flight.
        // Discard its result rather than publishing advisory under revoked policy.
        if (!await _policy.IsAllowedAsync(message.ProjectId, cancellationToken))
            return new RepositoryAiStageResult(AiStageStatus.Disabled, null, 0, null, outputLocale);

        if (!aiResult.IsEnabled)
            return new RepositoryAiStageResult(AiStageStatus.Disabled, null, 0, null, outputLocale);

        var run = AiAnalysisRun.Create(
            message.ProjectId,
            repository.Id,
            stageResult.Sync.CommitSha,
            message.AnalysisProfile,
            _aiProvider.ProviderName,
            _aiProvider.ModelName,
            PromptVersion,
            stageResult.Context.InputHash,
            _clock.UtcNow,
            outputLocale);
        await _aiRepository.AddRunAsync(run, cancellationToken);

        if (!aiResult.IsSuccess)
        {
            var errorCode = aiResult.ErrorCode ?? "AI_ANALYSIS_FAILED";
            run.MarkFailed(errorCode, _clock.UtcNow);
            return new RepositoryAiStageResult(AiStageStatus.Failed, null, 0, errorCode, outputLocale);
        }

        run.MarkCompleted(
            aiResult.Summary ?? string.Empty,
            aiResult.InputTokenCount,
            aiResult.OutputTokenCount,
            null,
            null,
            _clock.UtcNow);

        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in aiResult.Findings)
        {
            var evidenceJson = JsonSerializer.Serialize(finding.EvidenceRefs);
            var fingerprint = CreateFingerprint(finding.Title, evidenceJson);
            if (!fingerprints.Add(fingerprint))
                continue;

            await _aiRepository.AddFindingAsync(AiFinding.Create(
                run.Id,
                finding.Category,
                finding.Severity,
                finding.Title,
                finding.Description,
                finding.Recommendation,
                finding.Confidence,
                evidenceJson,
                fingerprint,
                _clock.UtcNow), cancellationToken);
        }

        return new RepositoryAiStageResult(AiStageStatus.Completed, aiResult.Summary, fingerprints.Count, null, outputLocale);
    }

    private static string CreateFingerprint(string title, string evidenceJson)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(title + "\n" + evidenceJson));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
