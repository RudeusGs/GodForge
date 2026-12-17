using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Analysis;

public sealed class AnalysisRun : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public Guid SnapshotId { get; private set; }
    public Guid? MetadataRunId { get; private set; }
    public Guid? JobId { get; private set; }
    public RunStatus Status { get; private set; }
    public string ParserVersion { get; private set; } = "1.0.0";
    public string RuleSetVersion { get; private set; } = "1.0.0";
    public string AnalysisProfileKey { get; private set; } = "current-default-v1";
    public string ExecutionMode { get; private set; } = "full";
    public string? InputHash { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    private AnalysisRun() { } // EF Core

    public static AnalysisRun Create(
        Guid projectId, Guid repositoryId, Guid snapshotId,
        Guid? metadataRunId, Guid? jobId, DateTimeOffset now,
        string parserVersion = "1.0.0", string ruleSetVersion = "1.0.0",
        string analysisProfileKey = "current-default-v1", string executionMode = "full",
        string? inputHash = null)
    {
        return new AnalysisRun
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            SnapshotId = snapshotId,
            MetadataRunId = metadataRunId,
            JobId = jobId,
            Status = RunStatus.Running,
            ParserVersion = parserVersion,
            RuleSetVersion = ruleSetVersion,
            AnalysisProfileKey = analysisProfileKey,
            ExecutionMode = executionMode,
            InputHash = inputHash,
            StartedAt = now
        };
    }

    public void AttachMetadataRun(Guid metadataRunId)
    {
        MetadataRunId = metadataRunId;
    }

    public void MarkAsCompleted(DateTimeOffset now)
    {
        Status = RunStatus.Completed;
        CompletedAt = now;
    }

    public void MarkAsFailed(DateTimeOffset now)
    {
        Status = RunStatus.Failed;
        CompletedAt = now;
    }

    public void RestartForResume(DateTimeOffset now)
    {
        Status = RunStatus.Running;
        CompletedAt = null;
        if (StartedAt == default)
            StartedAt = now;
    }

    public void DetachFromJob()
    {
        JobId = null;
    }
}
