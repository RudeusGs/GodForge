using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Application.Features.Repositories;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService
{
    public async Task<Result<PagedResult<ReviewThreadDto>>> ListDiscussionsAsync(
        Guid projectId, Guid actorId, string? contextType, string? targetId, string? branchName,
        string? commitSha, string? filePath, Guid? pullRequestId, string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var query = db.ReviewThreads.AsNoTracking().Where(t => t.ProjectId == projectId);

        if (!string.IsNullOrWhiteSpace(contextType) && TryParseContextType(contextType, out var parsedCtx))
            query = query.Where(t => t.ContextType == parsedCtx);
        if (!string.IsNullOrWhiteSpace(targetId))
            query = query.Where(t => t.TargetId == targetId.Trim());
        if (!string.IsNullOrWhiteSpace(branchName))
            query = query.Where(t => t.BranchName == branchName.Trim());
        if (!string.IsNullOrWhiteSpace(commitSha))
            query = query.Where(t => t.CommitSha == commitSha.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(filePath))
            query = query.Where(t => t.FilePath == filePath.Trim());
        if (pullRequestId.HasValue)
            query = query.Where(t => t.PullRequestId == pullRequestId.Value);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ReviewThreadStatus>(status, true, out var parsedStatus))
            query = query.Where(t => t.Status == parsedStatus);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var total = await query.CountAsync(ct);
        var threads = await query
            .OrderByDescending(t => t.UpdatedAt)
            .ThenBy(t => t.Id)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        var dtos = await ProjectThreadDtosAsync(projectId, threads, ct);
        return new PagedResult<ReviewThreadDto>(dtos, safePage, safeSize, total);
    }

    public async Task<Result<ReviewThreadDetailDto>> GetDiscussionDetailAsync(Guid projectId, Guid actorId, Guid threadId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        var thread = await db.ReviewThreads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewThreadDetailDto>> CreateDiscussionAsync(
        Guid projectId, Guid actorId, CreateDiscussionThreadRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.DiscussionsCreate, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (!TryParseContextType(request.ContextType, out var contextType))
            return ApplicationError.Validation("VALIDATION_ERROR", "Unsupported discussion contextType.");
        if (string.IsNullOrWhiteSpace(request.TargetId) || request.TargetId.Trim().Length > 200)
            return ApplicationError.Validation("VALIDATION_ERROR", "TargetId is required (1-200 chars).");
        if (string.IsNullOrWhiteSpace(request.Content) || request.Content.Trim().Length > 8000)
            return ApplicationError.Validation("VALIDATION_ERROR", "Comment content must be between 1 and 8000 characters.");

        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);

        string? validatedSnippet = null;
        string? validatedFingerprint = null;
        string? canonicalPath = string.IsNullOrWhiteSpace(request.FilePath) ? null : request.FilePath.Trim().TrimStart('/');
        string? normalizedSha = string.IsNullOrWhiteSpace(request.CommitSha) ? null : request.CommitSha.Trim().ToLowerInvariant();
        string? normalizedDiffSide = string.IsNullOrWhiteSpace(request.DiffSide) ? null : request.DiffSide.Trim().ToLowerInvariant();
        var trimmedTargetId = request.TargetId.Trim();

        // Strict server-side validation of ALL 7 contextual discussion targets (Section 7).
        if (contextType == ReviewContextType.Branch)
        {
            if (repo is null)
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is required for branch discussions.");
            var targetBranch = string.IsNullOrWhiteSpace(request.BranchName) ? trimmedTargetId : request.BranchName.Trim();
            if (!RepositoryInput.ValidBranch(targetBranch) || !await BranchExistsInRepositoryAsync(repo, targetBranch, ct))
                return ApplicationError.NotFound("DISCUSSION_TARGET_INVALID", $"Branch '{targetBranch}' does not exist in this project's repository.");
        }
        else if (contextType == ReviewContextType.Commit)
        {
            if (repo is null)
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is required for commit discussions.");
            var targetCommit = normalizedSha ?? trimmedTargetId.ToLowerInvariant();
            if (!RepositoryInput.ValidSha(targetCommit) || !await CommitExistsInRepositoryAsync(repo, targetCommit, ct))
                return ApplicationError.NotFound("DISCUSSION_TARGET_INVALID", "Commit SHA does not exist in this project's repository.");
            normalizedSha = targetCommit;
        }
        else if (contextType == ReviewContextType.PullRequest)
        {
            var prId = request.PullRequestId ?? (Guid.TryParse(trimmedTargetId, out var parsedPrId) ? parsedPrId : (Guid?)null);
            if (!prId.HasValue || !await db.PullRequests.AsNoTracking().AnyAsync(p => p.Id == prId.Value && p.ProjectId == projectId, ct))
                return ApplicationError.NotFound("DISCUSSION_TARGET_INVALID", "Pull request target does not exist in this project.");
        }
        else if (contextType == ReviewContextType.Finding)
        {
            var existsInLegacy = await db.FindingStates.AsNoTracking().AnyAsync(f => f.ProjectId == projectId && f.StableFindingKey == trimmedTargetId, ct);
            var existsInBranch = existsInLegacy || await db.BranchFindingStates.AsNoTracking().AnyAsync(b => b.ProjectId == projectId && b.StableFindingKey == trimmedTargetId, ct);
            if (!existsInBranch)
                return ApplicationError.NotFound("DISCUSSION_TARGET_INVALID", "Finding target does not exist in this project.");
        }
        else if (contextType == ReviewContextType.WorkItem)
        {
            var workItemTarget = await FindWorkItemAsync(projectId, trimmedTargetId, ct);
            if (workItemTarget is null)
                return ApplicationError.NotFound("DISCUSSION_TARGET_INVALID", "Work item target does not exist in this project.");
            trimmedTargetId = workItemTarget.Key;
        }
        else if (contextType is ReviewContextType.SourceRange or ReviewContextType.File)
        {
            if (repo is null)
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is required for source discussions.");
            if (string.IsNullOrWhiteSpace(normalizedSha) || !RepositoryInput.ValidSha(normalizedSha))
                return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Source discussions require a valid 40-character immutable commit SHA.");
            if (string.IsNullOrWhiteSpace(canonicalPath) || !RepositoryInput.ValidPath(canonicalPath, false))
                return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Canonical repository file path is invalid.");

            var blobContent = await TryReadBlobContentAsync(repo, normalizedSha, canonicalPath, ct);
            if (blobContent is null)
                return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Anchored file does not exist or is not readable UTF-8 text at the specified commit SHA.");

            if (contextType == ReviewContextType.SourceRange)
            {
                if (!request.StartLine.HasValue || request.StartLine.Value < 1)
                    return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "StartLine must be >= 1 for inline source reviews.");
                var endLine = request.EndLine ?? request.StartLine.Value;
                if (endLine < request.StartLine.Value || endLine - request.StartLine.Value > 200)
                    return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Line range is invalid or exceeds 200 lines.");

                var extracted = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(blobContent, request.StartLine.Value, endLine);
                if (extracted is null)
                    return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Selected line range falls outside the actual source file line bounds.");

                // Validate optional column bounds against the actual source lines.
                if (request.StartColumn.HasValue || request.EndColumn.HasValue)
                {
                    var fileLines = blobContent.Replace("\r\n", "\n").Split('\n');
                    var firstLineLen = fileLines[request.StartLine.Value - 1].Length;
                    var lastLineLen = fileLines[endLine - 1].Length;
                    if (request.StartColumn is < 1 || (request.StartColumn.HasValue && request.StartColumn.Value > firstLineLen + 1))
                        return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "StartColumn falls outside the anchored line bounds.");
                    if (request.EndColumn is < 1 || (request.EndColumn.HasValue && request.EndColumn.Value > lastLineLen + 1))
                        return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "EndColumn falls outside the anchored line bounds.");
                    if (request.StartLine.Value == endLine && request.StartColumn.HasValue && request.EndColumn.HasValue && request.EndColumn.Value < request.StartColumn.Value)
                        return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "EndColumn cannot precede StartColumn on the same line.");
                }

                validatedSnippet = extracted.Value.Snippet;
                validatedFingerprint = extracted.Value.Fingerprint;
            }
        }

        if (normalizedDiffSide is not null && normalizedDiffSide is not ("old" or "new"))
            return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "DiffSide must be 'old' or 'new'.");

        if (request.PullRequestId.HasValue)
        {
            var pr = await db.PullRequests.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PullRequestId.Value && p.ProjectId == projectId, ct);
            if (pr is null)
                return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Pull request was not found.");

            var isInlinePrComment =
                contextType is ReviewContextType.SourceRange or ReviewContextType.File ||
                !string.IsNullOrWhiteSpace(canonicalPath) ||
                request.StartLine.HasValue;

            if (isInlinePrComment)
            {
                if (repo is null)
                    return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is required for inline pull request discussions.");
                if (string.IsNullOrWhiteSpace(canonicalPath) || !RepositoryInput.ValidPath(canonicalPath, false))
                    return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Inline pull request discussions require a valid canonical file path.");

                // Resolve and strictly validate commit SHA against PR side/history (defaulting commitSha to Base/Head only when omitted for PullRequest context).
                normalizedSha ??= normalizedDiffSide == "old" ? pr.BaseCommitSha : pr.HeadCommitSha;
                if (!RepositoryInput.ValidSha(normalizedSha))
                    return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Inline pull request anchor requires a valid 40-character commit SHA.");

                var isHosted = repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured;
                var effectiveSide = normalizedDiffSide ?? "new";

                var matchesSideSha =
                    (effectiveSide == "old" && string.Equals(normalizedSha, pr.BaseCommitSha, StringComparison.OrdinalIgnoreCase)) ||
                    (effectiveSide == "new" && string.Equals(normalizedSha, pr.HeadCommitSha, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(normalizedSha, pr.MergeCommitSha, StringComparison.OrdinalIgnoreCase);

                if (!matchesSideSha && isHosted)
                {
                    try
                    {
                        var prCommitsRes = await FetchAllPullRequestCommitsAsync(repo.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                        matchesSideSha = prCommitsRes.Items.Any(c => string.Equals(c.Sha, normalizedSha, StringComparison.OrdinalIgnoreCase));
                        if (!matchesSideSha && !prCommitsRes.IsComplete)
                            return ApplicationError.Conflict("PR_HISTORY_TRUNCATED", $"Pull request #{pr.ProviderPrNumber} exceeds the maximum retrievable commit window ({prCommitsRes.MaxItems} commits); commit SHA cannot be verified.");
                    }
                    catch (HostedGitException ex)
                    {
                        // Fail closed: never silently accept an unverified PR inline anchor when provider retrieval fails!
                        return ApplicationError.Conflict(ex.Code, "Unable to verify pull request commit history against Forgejo; retry once provider is reachable.");
                    }
                }

                if (!matchesSideSha)
                    return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "PR inline anchor commit SHA does not match the pull request's base, head, or commit history.");

                // Validate file identity and changed diff hunk lines against Forgejo (fail closed on provider failure).
                if (isHosted)
                {
                    PagedRetrievalResult<ProviderPullRequestFileDto> prFilesRes;
                    string rawDiff;
                    try
                    {
                        prFilesRes = await FetchAllPullRequestFilesAsync(repo.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                        rawDiff = await hostedGit.GetPullRequestRawDiffAsync(repo.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                    }
                    catch (HostedGitException ex)
                    {
                        return ApplicationError.Conflict(ex.Code, "Unable to verify pull request diff and changed files against Forgejo; retry once provider is reachable.");
                    }

                    var matchedFile = prFilesRes.Items.FirstOrDefault(f =>
                        effectiveSide == "old"
                            ? string.Equals(f.PreviousFilePath ?? f.FilePath, canonicalPath, StringComparison.Ordinal)
                            : string.Equals(f.FilePath, canonicalPath, StringComparison.Ordinal));

                    if (matchedFile is null)
                    {
                        if (!prFilesRes.IsComplete)
                            return ApplicationError.Conflict("PR_DIFF_TRUNCATED", $"Pull request #{pr.ProviderPrNumber} exceeds the maximum retrievable changed-file window ({prFilesRes.MaxItems} files); cannot verify inline file anchor.");
                        return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", $"File '{canonicalPath}' on '{effectiveSide}' side is not part of Pull Request #{pr.ProviderPrNumber}'s changed files.");
                    }

                    if (request.StartLine.HasValue)
                    {
                        var startLine = request.StartLine.Value;
                        var endLine = request.EndLine ?? startLine;
                        if (startLine < 1 || endLine < startLine || endLine - startLine > 200)
                            return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Inline PR line range is invalid or exceeds 200 lines.");

                        var parsedDiff = ReviewAnchorEvolutionEngine.ParseUnifiedDiff(pr.BaseCommitSha, pr.HeadCommitSha, rawDiff);
                        var diffFile = parsedDiff.Files.FirstOrDefault(f =>
                            effectiveSide == "old"
                                ? string.Equals(f.PreviousFilePath ?? f.FilePath, canonicalPath, StringComparison.Ordinal)
                                : string.Equals(f.FilePath, canonicalPath, StringComparison.Ordinal));

                        if (diffFile is null)
                            return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", $"Diff hunks for '{canonicalPath}' are unavailable in Pull Request #{pr.ProviderPrNumber}.");
                        if (diffFile.IsBinary)
                            return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", $"Cannot anchor line-level review comments on binary file '{canonicalPath}'.");

                        var validLinesInDiff = diffFile.Hunks
                            .SelectMany(h => h.Lines)
                            .Select(l => effectiveSide == "old" ? l.OldLineNumber : l.NewLineNumber)
                            .Where(n => n.HasValue)
                            .Select(n => n!.Value)
                            .ToHashSet();

                        for (var ln = startLine; ln <= endLine; ln++)
                        {
                            if (!validLinesInDiff.Contains(ln))
                                return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", $"Line {ln} on '{effectiveSide}' side of '{canonicalPath}' is not within Pull Request #{pr.ProviderPrNumber}'s diff hunks.");
                        }

                        // Populate authentic snippet & fingerprint from the actual source blob when not already extracted above.
                        if (validatedSnippet is null)
                        {
                            var prBlob = await TryReadBlobContentAsync(repo, normalizedSha, canonicalPath, ct);
                            if (prBlob is null)
                                return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Anchored file does not exist or is not readable UTF-8 text at the specified commit SHA.");

                            var extracted = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(prBlob, startLine, endLine);
                            if (extracted is null)
                                return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "Selected line range falls outside the actual source file line bounds.");

                            validatedSnippet = extracted.Value.Snippet;
                            validatedFingerprint = extracted.Value.Fingerprint;
                        }
                    }
                }
            }
        }

        var now = clock.UtcNow;
        var thread = ReviewThread.CreateContextual(
            projectId,
            repo?.Id,
            contextType,
            trimmedTargetId,
            actorId,
            now,
            request.Title,
            request.BranchName,
            normalizedSha,
            canonicalPath,
            request.StartLine,
            request.EndLine,
            request.StartColumn,
            request.EndColumn,
            normalizedDiffSide,
            validatedSnippet,
            validatedFingerprint,
            request.PullRequestId,
            request.ReviewRevisionSha ?? normalizedSha);

        var mentionedIds = await ResolveMentionedActiveMembersAsync(projectId, request.Content, ct);
        var comment = ReviewThreadComment.Create(thread.Id, actorId, request.Content.Trim(), now, null, SerializeJson(mentionedIds));

        db.ReviewThreads.Add(thread);
        db.ReviewThreadComments.Add(comment);

        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var threadTarget = BuildThreadNotificationTarget(orgId, projectId, thread);
        var notifiedMentions = new List<Guid>();
        foreach (var mentioned in mentionedIds.Where(id => id != actorId))
        {
            if (await SendAuthorizedNotificationAsync(
                mentioned,
                projectId,
                "discussion_mentioned",
                "You were mentioned in a discussion",
                $"Mentioned in {contextType.ToString().ToLowerInvariant()} discussion: {request.Title ?? request.FilePath ?? request.TargetId}",
                BuildThreadPermalink(projectId, thread, orgId),
                $"mention:{comment.Id:N}:{mentioned:N}",
                actorId,
                new Dictionary<string, string>
                {
                    ["context"] = FormatContextType(contextType),
                    ["target"] = request.Title ?? request.FilePath ?? request.TargetId
                },
                threadTarget,
                "open_discussion",
                ct: ct))
            {
                notifiedMentions.Add(mentioned);
            }
        }

        await activity.WriteAsync(projectId, actorId, ActivityActions.ReviewThreadCreated, contextType.ToString().ToLowerInvariant(), thread.Id.ToString("D"), ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);

        foreach (var mentioned in notifiedMentions)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: mentioned, ct: ct);
        await PublishRealtimeAsync("discussion.updated", projectId: projectId, ct: ct);

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewThreadDetailDto>> AddDiscussionCommentAsync(
        Guid projectId, Guid actorId, Guid threadId, AddThreadCommentRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.DiscussionsCreate, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        if (string.IsNullOrWhiteSpace(request.Content) || request.Content.Trim().Length > 8000)
            return ApplicationError.Validation("VALIDATION_ERROR", "Comment content must be between 1 and 8000 characters.");

        var thread = await db.ReviewThreads.FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");

        if (request.ParentCommentId.HasValue)
        {
            var parentExists = await db.ReviewThreadComments.AsNoTracking()
                .AnyAsync(c => c.Id == request.ParentCommentId.Value && c.ThreadId == thread.Id, ct);
            if (!parentExists)
                return ApplicationError.Validation("VALIDATION_ERROR", "Parent comment was not found in this thread.");
        }

        var now = clock.UtcNow;
        var mentionedIds = await ResolveMentionedActiveMembersAsync(projectId, request.Content, ct);
        var comment = ReviewThreadComment.Create(thread.Id, actorId, request.Content.Trim(), now, request.ParentCommentId, SerializeJson(mentionedIds));
        db.ReviewThreadComments.Add(comment);

        var participants = await db.ReviewThreadComments.AsNoTracking()
            .Where(c => c.ThreadId == thread.Id)
            .Select(c => c.AuthorId)
            .Distinct()
            .ToListAsync(ct);
        participants.Add(thread.CreatedBy);

        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var notifyTargets = participants.Concat(mentionedIds).Where(id => id != actorId).Distinct().ToList();
        var link = BuildThreadPermalink(projectId, thread, orgId);
        var threadTarget = BuildThreadNotificationTarget(orgId, projectId, thread);
        var notifiedUsers = new List<Guid>();
        foreach (var target in notifyTargets)
        {
            var isMention = mentionedIds.Contains(target);
            if (await SendAuthorizedNotificationAsync(
                target,
                projectId,
                isMention ? "discussion_mentioned" : "discussion_replied",
                isMention ? "You were mentioned in a reply" : "New discussion reply",
                $"New activity on discussion '{thread.Title ?? thread.FilePath ?? thread.TargetId}'.",
                link,
                $"reply:{comment.Id:N}:{target:N}",
                actorId,
                new Dictionary<string, string>
                {
                    ["context"] = FormatContextType(thread.ContextType),
                    ["target"] = thread.Title ?? thread.FilePath ?? thread.TargetId
                },
                threadTarget,
                "open_discussion",
                ct: ct))
            {
                notifiedUsers.Add(target);
            }
        }

        await activity.WriteAsync(projectId, actorId, ActivityActions.ReviewCommentCreated, "review_thread", thread.Id.ToString("D"), ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);

        foreach (var target in notifiedUsers)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: target, ct: ct);
        await PublishRealtimeAsync("discussion.updated", projectId: projectId, ct: ct);

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewThreadDetailDto>> EditDiscussionCommentAsync(
        Guid projectId, Guid actorId, Guid threadId, Guid commentId, EditThreadCommentRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        if (string.IsNullOrWhiteSpace(request.Content) || request.Content.Trim().Length > 8000)
            return ApplicationError.Validation("VALIDATION_ERROR", "Comment content must be between 1 and 8000 characters.");

        var thread = await db.ReviewThreads.FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");

        var comment = await db.ReviewThreadComments.FirstOrDefaultAsync(c => c.Id == commentId && c.ThreadId == thread.Id, ct);
        if (comment is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Comment was not found.");

        var canModerate = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.DiscussionsModerate, ct);
        if (comment.AuthorId != actorId && !canModerate)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only the author or a moderator can edit this comment.");
        if (request.ExpectedVersion.HasValue && request.ExpectedVersion.Value != comment.Version)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Comment was updated concurrently. Reload and retry.");
        if (comment.IsDeleted)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Deleted comments cannot be edited.");

        var now = clock.UtcNow;
        var mentionedIds = await ResolveMentionedActiveMembersAsync(projectId, request.Content, ct);
        var history = comment.UpdateContent(request.Content, now, actorId, SerializeJson(mentionedIds));
        db.ReviewCommentEditHistories.Add(history);

        await audit.WriteAuditAsync(actorId, projectId, "discussion.comment_edited", "review_comment", comment.Id, "succeeded",
            new { threadId, comment.EditCount }, ct);
        await db.SaveChangesAsync(ct);
        await PublishRealtimeAsync("discussion.updated", projectId: projectId, ct: ct);

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewThreadDetailDto>> DeleteDiscussionCommentAsync(
        Guid projectId, Guid actorId, Guid threadId, Guid commentId, ModerateCommentRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        var thread = await db.ReviewThreads.FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");

        var comment = await db.ReviewThreadComments.FirstOrDefaultAsync(c => c.Id == commentId && c.ThreadId == thread.Id, ct);
        if (comment is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Comment was not found.");

        var canModerate = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.DiscussionsModerate, ct);
        if (comment.AuthorId != actorId && !canModerate)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to delete this comment.");

        var now = clock.UtcNow;
        comment.SoftDelete(actorId, request.Reason ?? (comment.AuthorId == actorId ? "Removed by author" : "Removed by moderator"), now);
        await audit.WriteAuditAsync(actorId, projectId, "discussion.comment_deleted", "review_comment", comment.Id, "succeeded",
            new { threadId, reason = comment.ModerationReason }, ct);
        await db.SaveChangesAsync(ct);
        await PublishRealtimeAsync("discussion.updated", projectId: projectId, ct: ct);

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewThreadDetailDto>> ResolveDiscussionAsync(Guid projectId, Guid actorId, Guid threadId, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.DiscussionsCreate, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        var thread = await db.ReviewThreads.FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");

        thread.Resolve(clock.UtcNow, actorId);
        await activity.WriteAsync(projectId, actorId, ActivityActions.ReviewThreadResolved, "review_thread", thread.Id.ToString("D"), ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);
        await PublishRealtimeAsync("discussion.updated", projectId: projectId, ct: ct);

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewThreadDetailDto>> ReopenDiscussionAsync(Guid projectId, Guid actorId, Guid threadId, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.DiscussionsCreate, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        var thread = await db.ReviewThreads.FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");

        thread.Reopen(actorId, clock.UtcNow);
        await activity.WriteAsync(projectId, actorId, ActivityActions.ReviewThreadReopened, "review_thread", thread.Id.ToString("D"), ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);
        await PublishRealtimeAsync("discussion.updated", projectId: projectId, ct: ct);

        return await BuildThreadDetailAsync(projectId, thread, ct);
    }

    public async Task<Result<ReviewAnchorMappingDto>> EvaluateAnchorAsync(
        Guid projectId, Guid actorId, Guid threadId, EvaluateAnchorRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "DISCUSSION_NOT_FOUND", ct);
        if (err is not null) return err;

        if (!RepositoryInput.ValidSha(request.TargetCommitSha))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "TargetCommitSha must be a 40-character hexadecimal SHA.");

        var thread = await db.ReviewThreads.FirstOrDefaultAsync(t => t.Id == threadId && t.ProjectId == projectId, ct);
        if (thread is null) return ApplicationError.NotFound("DISCUSSION_NOT_FOUND", "Discussion thread was not found.");
        if (string.IsNullOrWhiteSpace(thread.CommitSha) || string.IsNullOrWhiteSpace(thread.FilePath) || !thread.StartLine.HasValue)
            return ApplicationError.Validation("REVIEW_ANCHOR_INVALID", "This discussion thread is not anchored to source lines.");

        var targetSha = request.TargetCommitSha.Trim().ToLowerInvariant();
        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null) return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");

        // Check original commit availability & fetch unified diff.
        var originalBlob = await TryReadBlobContentAsync(repo, thread.CommitSha, thread.FilePath, ct);
        ParsedUnifiedDiffDto? diff = null;
        if (originalBlob is not null && !string.Equals(thread.CommitSha, targetSha, StringComparison.OrdinalIgnoreCase))
        {
            var diffRes = await GetRevisionDiffAsync(projectId, actorId, thread.CommitSha, targetSha, ct);
            if (diffRes.IsSuccess) diff = diffRes.Value;
        }

        // Determine candidate target path (handle renames) and load target content for fingerprint verification.
        var candidatePath = thread.FilePath;
        if (diff is not null)
        {
            var renamed = diff.Files.FirstOrDefault(f => string.Equals(f.PreviousFilePath, thread.FilePath, StringComparison.Ordinal));
            if (renamed is not null) candidatePath = renamed.FilePath;
        }
        var targetBlob = await TryReadBlobContentAsync(repo, targetSha, candidatePath, ct);

        var eval = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            thread.CommitSha,
            targetSha,
            thread.FilePath,
            thread.StartLine.Value,
            thread.EndLine ?? thread.StartLine.Value,
            thread.ContextFingerprint,
            thread.ContextSnippet,
            OriginalCommitAvailable: originalBlob is not null,
            DiffFromOriginalToTarget: diff,
            TargetFileContent: targetBlob));

        var now = clock.UtcNow;
        var mapping = await db.ReviewAnchorMappings.FirstOrDefaultAsync(m => m.ThreadId == thread.Id && m.TargetCommitSha == targetSha, ct);
        if (mapping is null)
        {
            mapping = ReviewAnchorMapping.Create(
                thread.Id, projectId, targetSha, eval.MappedFilePath, eval.MappedStartLine, eval.MappedEndLine, eval.Status, eval.Explanation, now);
            db.ReviewAnchorMappings.Add(mapping);
        }
        else
        {
            mapping.Update(eval.MappedFilePath, eval.MappedStartLine, eval.MappedEndLine, eval.Status, eval.Explanation, now);
        }

        thread.UpdateAnchorStatus(eval.Status, now);
        await db.SaveChangesAsync(ct);

        return new ReviewAnchorMappingDto(
            mapping.Id,
            mapping.TargetCommitSha,
            mapping.MappedFilePath,
            mapping.MappedStartLine,
            mapping.MappedEndLine,
            FormatAnchorStatus(mapping.MappingStatus),
            mapping.Explanation,
            mapping.CreatedAt);
    }

    private async Task<string?> TryReadBlobContentAsync(Domain.Entities.Repo.GitRepository repo, string commitSha, string path, CancellationToken ct)
    {
        try
        {
            if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
            {
                var blob = await hostedGit.BlobAsync(repo.HostedRepositoryId, commitSha, path, ct);
                return blob.Content;
            }
            if (repo.Mode == RepositoryMode.ExternalLinked)
            {
                var blob = await linkedBrowser.BlobAsync(repo.Id, commitSha, path, ct);
                return blob.Content;
            }
        }
        catch (HostedGitException)
        {
            return null;
        }
        return null;
    }

    private async Task<List<ReviewThreadDto>> ProjectThreadDtosAsync(Guid projectId, IReadOnlyList<ReviewThread> threads, CancellationToken ct)
    {
        if (threads.Count == 0) return [];
        var threadIds = threads.Select(t => t.Id).ToList();
        var counts = await db.ReviewThreadComments.AsNoTracking()
            .Where(c => threadIds.Contains(c.ThreadId))
            .GroupBy(c => c.ThreadId)
            .Select(g => new { ThreadId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ThreadId, x => x.Count, ct);

        var mappings = await db.ReviewAnchorMappings.AsNoTracking()
            .Where(m => threadIds.Contains(m.ThreadId))
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync(ct);
        var latestByThread = mappings.GroupBy(m => m.ThreadId).ToDictionary(g => g.Key, g => g.First());

        var names = await LoadUserNamesAsync(threads.Select(t => (Guid?)t.CreatedBy), ct);
        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);

        return threads.Select(t =>
        {
            latestByThread.TryGetValue(t.Id, out var latestMap);
            return new ReviewThreadDto(
                t.Id,
                t.ProjectId,
                t.RepositoryId,
                FormatContextType(t.ContextType),
                t.TargetId,
                t.Title,
                t.BranchName,
                t.CommitSha,
                t.FilePath,
                t.StartLine,
                t.EndLine,
                t.StartColumn,
                t.EndColumn,
                t.DiffSide,
                t.ContextSnippet,
                t.ContextFingerprint,
                t.PullRequestId,
                t.ReviewRevisionSha,
                FormatAnchorStatus(t.AnchorStatus),
                t.Status.ToString().ToLowerInvariant(),
                t.CreatedBy,
                names.GetValueOrDefault(t.CreatedBy, "Member"),
                t.ResolvedBy,
                t.ResolvedAt,
                counts.GetValueOrDefault(t.Id, 0),
                BuildThreadPermalink(projectId, t, orgId),
                t.Version,
                t.CreatedAt,
                t.UpdatedAt,
                latestMap is null ? null : new ReviewAnchorMappingDto(
                    latestMap.Id,
                    latestMap.TargetCommitSha,
                    latestMap.MappedFilePath,
                    latestMap.MappedStartLine,
                    latestMap.MappedEndLine,
                    FormatAnchorStatus(latestMap.MappingStatus),
                    latestMap.Explanation,
                    latestMap.CreatedAt));
        }).ToList();
    }

    private async Task<ReviewThreadDetailDto> BuildThreadDetailAsync(Guid projectId, ReviewThread thread, CancellationToken ct)
    {
        var threadDto = (await ProjectThreadDtosAsync(projectId, [thread], ct)).Single();
        var comments = await db.ReviewThreadComments.AsNoTracking()
            .Where(c => c.ThreadId == thread.Id)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

        var commentIds = comments.Select(c => c.Id).ToList();
        var edits = commentIds.Count == 0
            ? []
            : await db.ReviewCommentEditHistories.AsNoTracking()
                .Where(e => commentIds.Contains(e.CommentId))
                .OrderByDescending(e => e.EditedAt)
                .ToListAsync(ct);

        var userIds = comments.Select(c => (Guid?)c.AuthorId)
            .Concat(edits.Select(e => (Guid?)e.EditedBy));
        var names = await LoadUserNamesAsync(userIds, ct);

        var editsByComment = edits.GroupBy(e => e.CommentId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<ReviewCommentEditDto>)g.Select(e => new ReviewCommentEditDto(
                e.Id, e.PreviousContent, e.EditedBy, names.GetValueOrDefault(e.EditedBy, "Member"), e.EditedAt)).ToList());

        var commentDtos = comments.Select(c => new ReviewThreadCommentDto(
            c.Id,
            c.ThreadId,
            c.AuthorId,
            names.GetValueOrDefault(c.AuthorId, "Member"),
            c.ParentCommentId,
            c.Content,
            c.EditedAt,
            c.EditedBy,
            c.EditCount,
            c.IsDeleted,
            c.DeletedAt,
            c.ModerationReason,
            DeserializeGuidList(c.MentionedUserIdsJson),
            c.Version,
            c.CreatedAt,
            editsByComment.GetValueOrDefault(c.Id, []))).ToList();

        var mappings = await db.ReviewAnchorMappings.AsNoTracking()
            .Where(m => m.ThreadId == thread.Id)
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => new ReviewAnchorMappingDto(
                m.Id, m.TargetCommitSha, m.MappedFilePath, m.MappedStartLine, m.MappedEndLine,
                FormatAnchorStatus(m.MappingStatus), m.Explanation, m.CreatedAt))
            .ToListAsync(ct);

        return new ReviewThreadDetailDto(threadDto, commentDtos, mappings);
    }

    private static CanonicalNotificationCatalog.NotificationTargetDto BuildThreadNotificationTarget(Guid? orgId, Guid projectId, ReviewThread thread)
        => thread.ContextType switch
        {
            ReviewContextType.PullRequest when thread.PullRequestId.HasValue =>
                new("pull_request", orgId, projectId, thread.PullRequestId.Value.ToString(), FilePath: thread.FilePath, StartLine: thread.StartLine, EndLine: thread.EndLine, ThreadId: thread.Id),
            ReviewContextType.WorkItem =>
                new("work_item", orgId, projectId, thread.TargetId, thread.TargetId, ThreadId: thread.Id, Tab: "discussions"),
            ReviewContextType.Finding =>
                new("finding", orgId, projectId, thread.TargetId, thread.TargetId, BranchName: thread.BranchName, ThreadId: thread.Id),
            ReviewContextType.Branch =>
                new("branch", orgId, projectId, thread.BranchName ?? thread.TargetId, thread.BranchName ?? thread.TargetId, BranchName: thread.BranchName ?? thread.TargetId, ThreadId: thread.Id),
            ReviewContextType.Commit =>
                new("commit", orgId, projectId, thread.CommitSha ?? thread.TargetId, CommitSha: thread.CommitSha ?? thread.TargetId, BranchName: thread.BranchName, ThreadId: thread.Id),
            ReviewContextType.SourceRange =>
                new("source_range", orgId, projectId, thread.FilePath, BranchName: thread.BranchName, CommitSha: thread.CommitSha, FilePath: thread.FilePath, StartLine: thread.StartLine, EndLine: thread.EndLine, ThreadId: thread.Id),
            _ =>
                new("file", orgId, projectId, thread.FilePath ?? thread.TargetId, BranchName: thread.BranchName, CommitSha: thread.CommitSha, FilePath: thread.FilePath, StartLine: thread.StartLine, EndLine: thread.EndLine, ThreadId: thread.Id)
        };

    private static string BuildThreadPermalink(Guid projectId, ReviewThread thread, Guid? orgId = null)
        => CanonicalNotificationCatalog.BuildCanonicalLink(BuildThreadNotificationTarget(orgId, projectId, thread))
           ?? $"/projects/{projectId}/repository?thread={thread.Id}";

    private static bool TryParseContextType(string? raw, out ReviewContextType result)
    {
        switch ((raw ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_"))
        {
            case "branch": result = ReviewContextType.Branch; return true;
            case "commit": result = ReviewContextType.Commit; return true;
            case "file": result = ReviewContextType.File; return true;
            case "source_range" or "sourcerange" or "inline": result = ReviewContextType.SourceRange; return true;
            case "pull_request" or "pullrequest" or "pr": result = ReviewContextType.PullRequest; return true;
            case "finding": result = ReviewContextType.Finding; return true;
            case "work_item" or "workitem": result = ReviewContextType.WorkItem; return true;
            default: result = default; return false;
        }
    }

    private static string FormatContextType(ReviewContextType ct) => ct switch
    {
        ReviewContextType.Branch => "branch",
        ReviewContextType.Commit => "commit",
        ReviewContextType.File => "file",
        ReviewContextType.SourceRange => "source_range",
        ReviewContextType.PullRequest => "pull_request",
        ReviewContextType.Finding => "finding",
        ReviewContextType.WorkItem => "work_item",
        _ => "file"
    };

    private static string FormatAnchorStatus(ReviewAnchorStatus status) => status switch
    {
        ReviewAnchorStatus.Current => "current",
        ReviewAnchorStatus.Mapped => "mapped",
        ReviewAnchorStatus.Outdated => "outdated",
        ReviewAnchorStatus.Ambiguous => "ambiguous",
        ReviewAnchorStatus.OriginalUnavailable => "original_unavailable",
        _ => "current"
    };
}
