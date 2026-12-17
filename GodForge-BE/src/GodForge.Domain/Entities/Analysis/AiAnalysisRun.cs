using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Analysis;

public sealed class AiAnalysisRun : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public string CommitSha { get; private set; } = default!;
    public string AnalysisProfile { get; private set; } = default!;
    public string Provider { get; private set; } = default!;
    public string Model { get; private set; } = default!;
    public string PromptVersion { get; private set; } = default!;
    public string? OutputLocale { get; private set; }
    public string InputHash { get; private set; } = default!;
    public RunStatus Status { get; private set; }
    public string? Summary { get; private set; }
    public string? RawArtifactKey { get; private set; }
    public int? InputTokenCount { get; private set; }
    public int? OutputTokenCount { get; private set; }
    public decimal? EstimatedCost { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? ErrorCode { get; private set; }

    private AiAnalysisRun() { }

    public static AiAnalysisRun Create(
        Guid projectId,
        Guid repositoryId,
        string commitSha,
        string analysisProfile,
        string provider,
        string model,
        string promptVersion,
        string inputHash,
        DateTimeOffset now,
        string? outputLocale = OutputLocales.Default)
    {
        if (outputLocale is not null && !OutputLocales.IsSupported(outputLocale))
            throw new ArgumentException($"Unsupported AI output locale '{outputLocale}'.", nameof(outputLocale));

        return new AiAnalysisRun
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            CommitSha = commitSha,
            AnalysisProfile = analysisProfile,
            Provider = provider,
            Model = model,
            PromptVersion = promptVersion,
            OutputLocale = outputLocale,
            InputHash = inputHash,
            Status = RunStatus.Running,
            StartedAt = now
        };
    }

    public void MarkCompleted(
        string summary,
        int? inputTokenCount,
        int? outputTokenCount,
        decimal? estimatedCost,
        string? rawArtifactKey,
        DateTimeOffset now)
    {
        Status = RunStatus.Completed;
        Summary = summary;
        InputTokenCount = inputTokenCount;
        OutputTokenCount = outputTokenCount;
        EstimatedCost = estimatedCost;
        RawArtifactKey = rawArtifactKey;
        ErrorCode = null;
        CompletedAt = now;
    }

    public void MarkFailed(string errorCode, DateTimeOffset now)
    {
        Status = RunStatus.Failed;
        ErrorCode = errorCode;
        CompletedAt = now;
    }
}
