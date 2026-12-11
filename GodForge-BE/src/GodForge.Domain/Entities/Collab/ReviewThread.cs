using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Collab;

public sealed class ReviewThread : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid? RepositoryId { get; private set; }
    public string TargetId { get; private set; } = default!;
    public ReviewContextType ContextType { get; private set; } = ReviewContextType.File;
    public string? Title { get; private set; }
    public string? BranchName { get; private set; }
    public string? CommitSha { get; private set; }
    public string? FilePath { get; private set; }
    public int? StartLine { get; private set; }
    public int? EndLine { get; private set; }
    public int? StartColumn { get; private set; }
    public int? EndColumn { get; private set; }
    public string? DiffSide { get; private set; }
    public string? ContextSnippet { get; private set; }
    public string? ContextFingerprint { get; private set; }
    public Guid? PullRequestId { get; private set; }
    public string? ReviewRevisionSha { get; private set; }
    public ReviewAnchorStatus AnchorStatus { get; private set; } = ReviewAnchorStatus.Current;
    public ReviewThreadStatus Status { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? ResolvedBy { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public Guid? ReopenedBy { get; private set; }
    public DateTimeOffset? ReopenedAt { get; private set; }
    public int Version { get; private set; } = 1;

    private ReviewThread() { } // EF Core

    public static ReviewThread Create(Guid projectId, Guid repositoryId, string targetId, Guid createdBy, DateTimeOffset now)
        => CreateContextual(
            projectId,
            repositoryId,
            ReviewContextType.File,
            targetId,
            createdBy,
            now);

    public static ReviewThread CreateContextual(
        Guid projectId,
        Guid? repositoryId,
        ReviewContextType contextType,
        string targetId,
        Guid createdBy,
        DateTimeOffset now,
        string? title = null,
        string? branchName = null,
        string? commitSha = null,
        string? filePath = null,
        int? startLine = null,
        int? endLine = null,
        int? startColumn = null,
        int? endColumn = null,
        string? diffSide = null,
        string? contextSnippet = null,
        string? contextFingerprint = null,
        Guid? pullRequestId = null,
        string? reviewRevisionSha = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        EnumGuard.ThrowIfUndefined(contextType, nameof(contextType));
        if (startLine.HasValue && startLine.Value < 1)
            throw new ArgumentOutOfRangeException(nameof(startLine), "StartLine must be >= 1.");
        if (endLine.HasValue && startLine.HasValue && endLine.Value < startLine.Value)
            throw new ArgumentOutOfRangeException(nameof(endLine), "EndLine must be >= StartLine.");

        return new ReviewThread
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            ContextType = contextType,
            TargetId = targetId.Trim(),
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            BranchName = string.IsNullOrWhiteSpace(branchName) ? null : branchName.Trim(),
            CommitSha = string.IsNullOrWhiteSpace(commitSha) ? null : commitSha.Trim().ToLowerInvariant(),
            FilePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath.Trim(),
            StartLine = startLine,
            EndLine = endLine ?? startLine,
            StartColumn = startColumn,
            EndColumn = endColumn,
            DiffSide = NormalizeDiffSide(diffSide),
            ContextSnippet = contextSnippet,
            ContextFingerprint = contextFingerprint,
            PullRequestId = pullRequestId,
            ReviewRevisionSha = string.IsNullOrWhiteSpace(reviewRevisionSha) ? null : reviewRevisionSha.Trim().ToLowerInvariant(),
            AnchorStatus = ReviewAnchorStatus.Current,
            Status = ReviewThreadStatus.Open,
            CreatedBy = createdBy,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Resolve(DateTimeOffset now, Guid? resolvedBy = null)
    {
        if (Status == ReviewThreadStatus.Open)
        {
            Status = ReviewThreadStatus.Resolved;
            ResolvedBy = resolvedBy;
            ResolvedAt = now;
            Version++;
            UpdatedAt = now;
        }
    }

    public void Reopen(Guid reopenedBy, DateTimeOffset now)
    {
        if (Status != ReviewThreadStatus.Open)
        {
            Status = ReviewThreadStatus.Open;
            ReopenedBy = reopenedBy;
            ReopenedAt = now;
            Version++;
            UpdatedAt = now;
        }
    }

    public void Close(DateTimeOffset now)
    {
        if (Status != ReviewThreadStatus.Closed)
        {
            Status = ReviewThreadStatus.Closed;
            Version++;
            UpdatedAt = now;
        }
    }

    public void UpdateAnchorStatus(ReviewAnchorStatus status, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(status, nameof(status));
        if (AnchorStatus != status)
        {
            AnchorStatus = status;
            UpdatedAt = now;
        }
    }

    private static string? NormalizeDiffSide(string? diffSide)
    {
        if (string.IsNullOrWhiteSpace(diffSide)) return null;
        var norm = diffSide.Trim().ToLowerInvariant();
        return norm is "old" or "new" or "file" ? norm : null;
    }
}

public sealed class ReviewAnchorMapping : BaseEntity
{
    public Guid ThreadId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string TargetCommitSha { get; private set; } = default!;
    public string? MappedFilePath { get; private set; }
    public int? MappedStartLine { get; private set; }
    public int? MappedEndLine { get; private set; }
    public ReviewAnchorStatus MappingStatus { get; private set; }
    public string Explanation { get; private set; } = default!;
    public DateTimeOffset CreatedAt { get; private set; }

    private ReviewAnchorMapping() { }

    public static ReviewAnchorMapping Create(
        Guid threadId,
        Guid projectId,
        string targetCommitSha,
        string? mappedFilePath,
        int? mappedStartLine,
        int? mappedEndLine,
        ReviewAnchorStatus mappingStatus,
        string explanation,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetCommitSha);
        EnumGuard.ThrowIfUndefined(mappingStatus, nameof(mappingStatus));
        return new ReviewAnchorMapping
        {
            Id = Guid.NewGuid(),
            ThreadId = threadId,
            ProjectId = projectId,
            TargetCommitSha = targetCommitSha.Trim().ToLowerInvariant(),
            MappedFilePath = string.IsNullOrWhiteSpace(mappedFilePath) ? null : mappedFilePath.Trim(),
            MappedStartLine = mappedStartLine,
            MappedEndLine = mappedEndLine,
            MappingStatus = mappingStatus,
            Explanation = string.IsNullOrWhiteSpace(explanation) ? mappingStatus.ToString() : explanation.Trim(),
            CreatedAt = now
        };
    }

    public void Update(
        string? mappedFilePath,
        int? mappedStartLine,
        int? mappedEndLine,
        ReviewAnchorStatus mappingStatus,
        string explanation,
        DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(mappingStatus, nameof(mappingStatus));
        MappedFilePath = string.IsNullOrWhiteSpace(mappedFilePath) ? null : mappedFilePath.Trim();
        MappedStartLine = mappedStartLine;
        MappedEndLine = mappedEndLine;
        MappingStatus = mappingStatus;
        Explanation = string.IsNullOrWhiteSpace(explanation) ? mappingStatus.ToString() : explanation.Trim();
        CreatedAt = now;
    }
}
