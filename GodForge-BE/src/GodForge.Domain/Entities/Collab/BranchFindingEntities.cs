using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Collab;

/// <summary>
/// Immutable observation of a deterministic static-analysis finding at an exact analyzed revision.
/// </summary>
public sealed class FindingOccurrence : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public Guid SnapshotId { get; private set; }
    public Guid AnalysisRunId { get; private set; }
    public string CommitSha { get; private set; } = default!;
    public string? BranchName { get; private set; }
    public string StableFindingKey { get; private set; } = default!;
    public string RuleCode { get; private set; } = default!;
    public string RuleVersion { get; private set; } = default!;
    public string RuleSetVersion { get; private set; } = default!;
    public string Severity { get; private set; } = default!;
    public string Category { get; private set; } = default!;
    public string? FilePath { get; private set; }
    public string? NodePath { get; private set; }
    public int? LineNumber { get; private set; }
    public string Message { get; private set; } = default!;
    public string? EvidenceJson { get; private set; }
    public bool IsSuppressed { get; private set; }
    public DateTimeOffset ObservedAt { get; private set; }

    private FindingOccurrence() { }

    public static FindingOccurrence Create(
        Guid projectId,
        Guid repositoryId,
        Guid snapshotId,
        Guid analysisRunId,
        string commitSha,
        string? branchName,
        string stableFindingKey,
        string ruleCode,
        string ruleVersion,
        string ruleSetVersion,
        string severity,
        string category,
        string? filePath,
        string? nodePath,
        int? lineNumber,
        string message,
        string? evidenceJson,
        bool isSuppressed,
        DateTimeOffset observedAt)
    {
        return new FindingOccurrence
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            SnapshotId = snapshotId,
            AnalysisRunId = analysisRunId,
            CommitSha = commitSha.Trim().ToLowerInvariant(),
            BranchName = string.IsNullOrWhiteSpace(branchName) ? null : branchName.Trim(),
            StableFindingKey = stableFindingKey.Trim(),
            RuleCode = ruleCode.Trim(),
            RuleVersion = string.IsNullOrWhiteSpace(ruleVersion) ? "1.0.0" : ruleVersion.Trim(),
            RuleSetVersion = string.IsNullOrWhiteSpace(ruleSetVersion) ? "1.0.0" : ruleSetVersion.Trim(),
            Severity = severity.Trim().ToLowerInvariant(),
            Category = category.Trim().ToLowerInvariant(),
            FilePath = filePath,
            NodePath = nodePath,
            LineNumber = lineNumber,
            Message = message,
            EvidenceJson = evidenceJson,
            IsSuppressed = isSuppressed,
            ObservedAt = observedAt
        };
    }
}

/// <summary>
/// Branch-specific remediation state for a stable finding identity.
/// Fixing a finding in a feature branch updates only that branch's state; the target/default
/// branch remains open until that branch's revision is analyzed and verified absent under
/// compatible rules.
/// </summary>
public sealed class BranchFindingState : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public string BranchName { get; private set; } = default!;
    public string StableFindingKey { get; private set; } = default!;
    public Guid? FindingStateId { get; private set; }
    public BranchFindingStatus Status { get; private set; } = BranchFindingStatus.Open;
    public string FirstObservedCommitSha { get; private set; } = default!;
    public string LastObservedCommitSha { get; private set; } = default!;
    public string LastEvaluatedCommitSha { get; private set; } = default!;
    public string? VerifiedFixedCommitSha { get; private set; }
    public string? VerifiedRuleSetVersion { get; private set; }
    public string? FixCommitSha { get; private set; }
    public Guid? LinkedPullRequestId { get; private set; }
    public string? SuppressionScope { get; private set; }
    public string? Reason { get; private set; }
    public int ReappearanceCount { get; private set; }
    public DateTimeOffset? LastEvaluatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    private BranchFindingState() { }

    public static BranchFindingState CreateObserved(
        Guid projectId,
        Guid repositoryId,
        string branchName,
        string stableFindingKey,
        Guid? findingStateId,
        string commitSha,
        bool isSuppressed,
        DateTimeOffset now,
        DateTimeOffset? evaluatedRevisionAt = null)
    {
        var sha = commitSha.Trim().ToLowerInvariant();
        return new BranchFindingState
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            BranchName = branchName.Trim(),
            StableFindingKey = stableFindingKey.Trim(),
            FindingStateId = findingStateId,
            Status = isSuppressed ? BranchFindingStatus.Suppressed : BranchFindingStatus.Open,
            FirstObservedCommitSha = sha,
            LastObservedCommitSha = sha,
            LastEvaluatedCommitSha = sha,
            LastEvaluatedAt = evaluatedRevisionAt ?? now,
            SuppressionScope = isSuppressed ? "project" : null,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public bool RecordObservedOnBranch(string commitSha, bool isSuppressed, DateTimeOffset now, DateTimeOffset? evaluatedRevisionAt = null)
    {
        var evalAt = evaluatedRevisionAt ?? now;
        // Never allow an older completed analysis run to overwrite newer branch-head finding state.
        if (LastEvaluatedAt.HasValue && evalAt < LastEvaluatedAt.Value)
            return false;

        var sha = commitSha.Trim().ToLowerInvariant();
        var reopened = false;
        LastObservedCommitSha = sha;
        LastEvaluatedCommitSha = sha;
        LastEvaluatedAt = evalAt;
        if (isSuppressed)
        {
            Status = BranchFindingStatus.Suppressed;
            SuppressionScope ??= "project";
        }
        else if (Status is BranchFindingStatus.VerifiedFixed or BranchFindingStatus.Absent)
        {
            Status = BranchFindingStatus.Reopened;
            VerifiedFixedCommitSha = null;
            ReappearanceCount++;
            reopened = true;
            Version++;
        }
        else if (Status == BranchFindingStatus.NotEvaluated)
        {
            Status = BranchFindingStatus.Open;
            Version++;
        }

        UpdatedAt = now;
        return reopened;
    }

    public void MarkVerifiedAbsentOnBranch(string commitSha, string ruleSetVersion, bool regionEvaluated, DateTimeOffset now, DateTimeOffset? evaluatedRevisionAt = null)
    {
        var evalAt = evaluatedRevisionAt ?? now;
        // Never allow an older completed analysis run to overwrite newer branch-head finding state.
        if (LastEvaluatedAt.HasValue && evalAt < LastEvaluatedAt.Value)
            return;

        var sha = commitSha.Trim().ToLowerInvariant();
        LastEvaluatedCommitSha = sha;
        LastEvaluatedAt = evalAt;
        if (!regionEvaluated)
        {
            // Unindexed or unsupported code regions must never be treated as proof of resolution.
            Status = BranchFindingStatus.NotEvaluated;
            Version++;
            UpdatedAt = now;
            return;
        }

        if (Status is BranchFindingStatus.Ignored or BranchFindingStatus.FalsePositive or BranchFindingStatus.Suppressed)
        {
            UpdatedAt = now;
            return;
        }

        Status = BranchFindingStatus.VerifiedFixed;
        VerifiedFixedCommitSha = sha;
        VerifiedRuleSetVersion = ruleSetVersion;
        Version++;
        UpdatedAt = now;
    }

    public void LinkFixContext(string? fixCommitSha, Guid? pullRequestId, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(fixCommitSha))
            FixCommitSha = fixCommitSha.Trim().ToLowerInvariant();
        if (pullRequestId.HasValue)
            LinkedPullRequestId = pullRequestId;
        Version++;
        UpdatedAt = now;
    }

    public void SetManualDisposition(BranchFindingStatus status, string? reason, string? suppressionScope, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(status, nameof(status));
        if (status is BranchFindingStatus.Ignored or BranchFindingStatus.FalsePositive && string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reason is required for ignored or false_positive findings.", nameof(reason));
        Status = status;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        SuppressionScope = string.IsNullOrWhiteSpace(suppressionScope) ? null : suppressionScope.Trim();
        Version++;
        UpdatedAt = now;
    }
}
