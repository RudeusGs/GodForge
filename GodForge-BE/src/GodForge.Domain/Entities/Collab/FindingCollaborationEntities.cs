using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Collab;

public sealed class FindingState : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public string StableFindingKey { get; private set; } = default!;
    public string RuleCode { get; private set; } = default!;
    public string? FilePath { get; private set; }
    public string? NodePath { get; private set; }
    public FindingWorkflowStatus Status { get; private set; } = FindingWorkflowStatus.Open;
    public string Priority { get; private set; } = "medium";
    public Guid? AssigneeUserId { get; private set; }
    public DateTimeOffset? DueDate { get; private set; }
    public string? ResolutionCommitSha { get; private set; }
    public string? ResolutionReason { get; private set; }
    public string? FirstSeenCommitSha { get; private set; }
    public string? LastSeenCommitSha { get; private set; }
    public int Version { get; private set; } = 1;

    private FindingState() { }

    public static FindingState Create(
        Guid projectId, string stableFindingKey, string ruleCode,
        string? filePath, string? nodePath, string? commitSha, string priority, DateTimeOffset now)
    {
        return new FindingState
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            StableFindingKey = stableFindingKey,
            RuleCode = ruleCode,
            FilePath = filePath,
            NodePath = nodePath,
            Status = FindingWorkflowStatus.Open,
            Priority = NormalizePriority(priority),
            FirstSeenCommitSha = commitSha,
            LastSeenCommitSha = commitSha,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Assign(Guid? assigneeUserId, string? priority, DateTimeOffset? dueDate, DateTimeOffset now)
    {
        AssigneeUserId = assigneeUserId;
        if (!string.IsNullOrWhiteSpace(priority)) Priority = NormalizePriority(priority);
        DueDate = dueDate;
        Version++;
        UpdatedAt = now;
    }

    public FindingWorkflowStatus TransitionStatus(FindingWorkflowStatus newStatus, string? reason, string? resolutionCommitSha, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(newStatus, nameof(newStatus));
        if (newStatus is FindingWorkflowStatus.Ignored or FindingWorkflowStatus.FalsePositive && string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reason is required for ignored or false_positive findings.", nameof(reason));
        var previous = Status;
        Status = newStatus;
        ResolutionReason = reason?.Trim();
        if (!string.IsNullOrWhiteSpace(resolutionCommitSha))
            ResolutionCommitSha = resolutionCommitSha.Trim();
        Version++;
        UpdatedAt = now;
        return previous;
    }

    public void RecordOccurrence(string commitSha, DateTimeOffset now)
    {
        LastSeenCommitSha = commitSha;
        if (Status == FindingWorkflowStatus.Resolved)
        {
            Status = FindingWorkflowStatus.Reopened;
            Version++;
        }
        UpdatedAt = now;
    }

    public static FindingWorkflowStatus ParseStatus(string status) => (status ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_") switch
    {
        "open" => FindingWorkflowStatus.Open,
        "in_progress" or "inprogress" => FindingWorkflowStatus.InProgress,
        "resolved" => FindingWorkflowStatus.Resolved,
        "ignored" => FindingWorkflowStatus.Ignored,
        "false_positive" or "falsepositive" => FindingWorkflowStatus.FalsePositive,
        "reopened" => FindingWorkflowStatus.Reopened,
        _ => throw new ArgumentException($"Invalid finding status '{status}'.", nameof(status))
    };

    public static string ToApiString(FindingWorkflowStatus status) => status switch
    {
        FindingWorkflowStatus.Open => "open",
        FindingWorkflowStatus.InProgress => "in_progress",
        FindingWorkflowStatus.Resolved => "resolved",
        FindingWorkflowStatus.Ignored => "ignored",
        FindingWorkflowStatus.FalsePositive => "false_positive",
        FindingWorkflowStatus.Reopened => "reopened",
        _ => "open"
    };

    public static string NormalizePriority(string priority)
    {
        var p = (priority ?? "medium").Trim().ToLowerInvariant();
        return p is "low" or "medium" or "high" or "critical" ? p : "medium";
    }
}

public sealed class FindingStatusHistory : BaseEntity
{
    public Guid FindingStateId { get; private set; }
    public string FromStatus { get; private set; } = default!;
    public string ToStatus { get; private set; } = default!;
    public Guid ChangedBy { get; private set; }
    public string? Reason { get; private set; }
    public string? CommitSha { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private FindingStatusHistory() { }

    public static FindingStatusHistory Create(
        Guid findingStateId, string fromStatus, string toStatus,
        Guid changedBy, string? reason, string? commitSha, DateTimeOffset now)
    {
        return new FindingStatusHistory
        {
            Id = Guid.NewGuid(),
            FindingStateId = findingStateId,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            ChangedBy = changedBy,
            Reason = reason,
            CommitSha = commitSha,
            CreatedAt = now
        };
    }
}
