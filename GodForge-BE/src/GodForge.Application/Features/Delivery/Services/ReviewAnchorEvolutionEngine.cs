using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GodForge.Application.Common.Models;
using GodForge.Domain.Enums;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Deterministic Git unified-diff parser and comment anchor evolution engine (Parts 5 &amp; 6).
/// Never silently moves a comment onto unrelated code and never mutates the original anchor.
/// </summary>
public static partial class ReviewAnchorEvolutionEngine
{
    private const int MaxParsedFiles = 200;
    private const int MaxLinesPerFile = 4000;

    [GeneratedRegex(@"^@@ -(?<oldStart>\d+)(?:,(?<oldCount>\d+))? \+(?<newStart>\d+)(?:,(?<newCount>\d+))? @@", RegexOptions.Compiled)]
    private static partial Regex HunkHeaderRegex();

    public sealed record AnchorEvaluationInput(
        string OriginalCommitSha,
        string TargetCommitSha,
        string OriginalFilePath,
        int StartLine,
        int EndLine,
        string? OriginalFingerprint,
        string? OriginalSnippet,
        bool OriginalCommitAvailable,
        ParsedUnifiedDiffDto? DiffFromOriginalToTarget,
        string? TargetFileContent);

    public sealed record AnchorEvaluationResult(
        ReviewAnchorStatus Status,
        string? MappedFilePath,
        int? MappedStartLine,
        int? MappedEndLine,
        string Explanation);

    public static string ComputeContextFingerprint(string snippet)
    {
        var normalized = (snippet ?? string.Empty).Replace("\r\n", "\n").TrimEnd('\n');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static (string Snippet, string Fingerprint)? ExtractAndValidateSnippet(string fileContent, int startLine, int endLine)
    {
        if (startLine < 1 || endLine < startLine) return null;
        var lines = (fileContent ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        if (endLine > lines.Length) return null;
        var slice = string.Join('\n', lines.Skip(startLine - 1).Take(endLine - startLine + 1));
        if (slice.Length > 4000) slice = slice[..4000];
        return (slice, ComputeContextFingerprint(slice));
    }

    public static ParsedUnifiedDiffDto ParseUnifiedDiff(string baseCommitSha, string headCommitSha, string rawDiff)
    {
        if (string.IsNullOrWhiteSpace(rawDiff))
            return new ParsedUnifiedDiffDto(baseCommitSha, headCommitSha, false, []);

        var lines = rawDiff.Replace("\r\n", "\n").Split('\n');
        var files = new List<DiffFileDto>();
        var truncated = false;

        string? currentPath = null;
        string? previousPath = null;
        string status = "modified";
        bool isBinary = false;
        int additions = 0;
        int deletions = 0;
        var hunks = new List<DiffHunkDto>();

        string? hunkHeader = null;
        int oldStart = 0, oldCount = 0, newStart = 0, newCount = 0;
        int oldCursor = 0, newCursor = 0;
        var hunkLines = new List<DiffLineDto>();
        int fileLineBudget = 0;

        void FlushHunk()
        {
            if (hunkHeader is not null)
            {
                hunks.Add(new DiffHunkDto(hunkHeader, oldStart, oldCount, newStart, newCount, hunkLines.ToArray()));
                hunkHeader = null;
                hunkLines.Clear();
            }
        }

        void FlushFile()
        {
            FlushHunk();
            if (currentPath is not null)
            {
                files.Add(new DiffFileDto(currentPath, previousPath, status, isBinary, additions, deletions, hunks.ToArray()));
            }
            currentPath = null;
            previousPath = null;
            status = "modified";
            isBinary = false;
            additions = 0;
            deletions = 0;
            hunks.Clear();
            fileLineBudget = 0;
        }

        foreach (var rawLine in lines)
        {
            if (rawLine.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                FlushFile();
                if (files.Count >= MaxParsedFiles)
                {
                    truncated = true;
                    break;
                }

                // Parse "diff --git a/foo b/bar"
                var rest = rawLine["diff --git ".Length..];
                var bIndex = rest.LastIndexOf(" b/", StringComparison.Ordinal);
                if (bIndex > 0)
                {
                    var aPart = rest[..bIndex].Trim().Trim('"');
                    var bPart = rest[(bIndex + 1)..].Trim().Trim('"');
                    var aPath = aPart.StartsWith("a/", StringComparison.Ordinal) ? aPart[2..] : aPart;
                    var bPath = bPart.StartsWith("b/", StringComparison.Ordinal) ? bPart[2..] : bPart;
                    currentPath = bPath;
                    previousPath = string.Equals(aPath, bPath, StringComparison.Ordinal) ? null : aPath;
                }
                continue;
            }

            if (currentPath is null) continue;

            if (rawLine.StartsWith("new file mode ", StringComparison.Ordinal))
            {
                status = "added";
                continue;
            }
            if (rawLine.StartsWith("deleted file mode ", StringComparison.Ordinal))
            {
                status = "deleted";
                continue;
            }
            if (rawLine.StartsWith("rename from ", StringComparison.Ordinal))
            {
                previousPath = rawLine["rename from ".Length..].Trim();
                status = "renamed";
                continue;
            }
            if (rawLine.StartsWith("rename to ", StringComparison.Ordinal))
            {
                currentPath = rawLine["rename to ".Length..].Trim();
                status = "renamed";
                continue;
            }
            if (rawLine.StartsWith("Binary files ", StringComparison.Ordinal) || rawLine.StartsWith("GIT binary patch", StringComparison.Ordinal))
            {
                isBinary = true;
                continue;
            }
            if (rawLine.StartsWith("--- ", StringComparison.Ordinal) || rawLine.StartsWith("+++ ", StringComparison.Ordinal) ||
                rawLine.StartsWith("index ", StringComparison.Ordinal) || rawLine.StartsWith("similarity index ", StringComparison.Ordinal) ||
                rawLine.StartsWith("old mode ", StringComparison.Ordinal) || rawLine.StartsWith("new mode ", StringComparison.Ordinal))
            {
                continue;
            }

            if (rawLine.StartsWith("@@ ", StringComparison.Ordinal))
            {
                FlushHunk();
                var m = HunkHeaderRegex().Match(rawLine);
                if (m.Success)
                {
                    hunkHeader = rawLine;
                    oldStart = int.Parse(m.Groups["oldStart"].Value);
                    oldCount = m.Groups["oldCount"].Success ? int.Parse(m.Groups["oldCount"].Value) : 1;
                    newStart = int.Parse(m.Groups["newStart"].Value);
                    newCount = m.Groups["newCount"].Success ? int.Parse(m.Groups["newCount"].Value) : 1;
                    oldCursor = oldStart;
                    newCursor = newStart;
                }
                continue;
            }

            if (hunkHeader is null) continue;

            if (fileLineBudget >= MaxLinesPerFile)
            {
                truncated = true;
                continue;
            }

            if (rawLine.StartsWith('+'))
            {
                additions++;
                hunkLines.Add(new DiffLineDto("add", null, newCursor++, rawLine[1..]));
                fileLineBudget++;
            }
            else if (rawLine.StartsWith('-'))
            {
                deletions++;
                hunkLines.Add(new DiffLineDto("delete", oldCursor++, null, rawLine[1..]));
                fileLineBudget++;
            }
            else if (rawLine.StartsWith(' '))
            {
                hunkLines.Add(new DiffLineDto("context", oldCursor++, newCursor++, rawLine[1..]));
                fileLineBudget++;
            }
            else if (rawLine.StartsWith("\\ No newline", StringComparison.Ordinal))
            {
                // Ignore git no-newline marker.
            }
        }

        FlushFile();
        return new ParsedUnifiedDiffDto(baseCommitSha, headCommitSha, truncated, files);
    }

    public static AnchorEvaluationResult Evaluate(AnchorEvaluationInput input)
    {
        if (!input.OriginalCommitAvailable)
        {
            return new AnchorEvaluationResult(
                ReviewAnchorStatus.OriginalUnavailable,
                null,
                null,
                null,
                "Original anchored revision is unavailable (for example pruned after force-push or shallow history).");
        }

        if (string.Equals(input.OriginalCommitSha, input.TargetCommitSha, StringComparison.OrdinalIgnoreCase))
        {
            return new AnchorEvaluationResult(
                ReviewAnchorStatus.Current,
                input.OriginalFilePath,
                input.StartLine,
                input.EndLine,
                "Anchor matches the exact original revision.");
        }

        if (input.DiffFromOriginalToTarget is null)
        {
            return new AnchorEvaluationResult(
                ReviewAnchorStatus.OriginalUnavailable,
                null,
                null,
                null,
                "Git diff between original revision and target revision could not be resolved.");
        }

        // Locate file entry in diff (either same path or renamed from OriginalFilePath).
        var fileDiff = input.DiffFromOriginalToTarget.Files.FirstOrDefault(f =>
            string.Equals(f.PreviousFilePath, input.OriginalFilePath, StringComparison.Ordinal) ||
            (f.PreviousFilePath is null && string.Equals(f.FilePath, input.OriginalFilePath, StringComparison.Ordinal)));

        if (fileDiff is null)
        {
            // File was completely untouched between original and target commits.
            return new AnchorEvaluationResult(
                ReviewAnchorStatus.Current,
                input.OriginalFilePath,
                input.StartLine,
                input.EndLine,
                "File was unchanged between original and target revisions.");
        }

        if (string.Equals(fileDiff.Status, "deleted", StringComparison.OrdinalIgnoreCase))
        {
            return new AnchorEvaluationResult(
                ReviewAnchorStatus.Outdated,
                null,
                null,
                null,
                $"Anchored file '{input.OriginalFilePath}' was deleted in revision {Short(input.TargetCommitSha)}.");
        }

        var mappedPath = fileDiff.FilePath;
        var renamed = !string.Equals(mappedPath, input.OriginalFilePath, StringComparison.Ordinal);

        // Compute deterministic line delta across hunks strictly preceding StartLine, and check overlap with modified/deleted lines.
        int cumulativeDelta = 0;
        bool overlapsChange = false;
        bool deletedAnchorLine = false;

        foreach (var hunk in fileDiff.Hunks)
        {
            var hunkOldEnd = hunk.OldCount == 0 ? hunk.OldStart : hunk.OldStart + hunk.OldCount - 1;

            if (hunkOldEnd < input.StartLine)
            {
                cumulativeDelta += hunk.NewCount - hunk.OldCount;
                continue;
            }

            if (hunk.OldStart > input.EndLine)
            {
                break;
            }

            // Hunk overlaps [StartLine, EndLine] — inspect exact lines inside hunk.
            int localDeltaBeforeStart = 0;
            bool touchedAnchor = false;
            foreach (var dl in hunk.Lines)
            {
                if (dl.Kind == "delete" && dl.OldLineNumber.HasValue)
                {
                    if (dl.OldLineNumber.Value < input.StartLine)
                    {
                        localDeltaBeforeStart--;
                    }
                    else if (dl.OldLineNumber.Value >= input.StartLine && dl.OldLineNumber.Value <= input.EndLine)
                    {
                        touchedAnchor = true;
                        deletedAnchorLine = true;
                    }
                }
                else if (dl.Kind == "add")
                {
                    // Check whether insertion falls strictly before StartLine or inside the anchored range.
                    // In unified diff, an add preceding the first old line >= StartLine shifts StartLine down.
                    if (!touchedAnchor && (dl.NewLineNumber is null || (dl.NewLineNumber.Value - (cumulativeDelta + localDeltaBeforeStart)) <= input.StartLine))
                    {
                        localDeltaBeforeStart++;
                    }
                    else if (dl.NewLineNumber.HasValue)
                    {
                        var projectedStart = input.StartLine + cumulativeDelta + localDeltaBeforeStart;
                        var projectedEnd = input.EndLine + cumulativeDelta + localDeltaBeforeStart;
                        if (dl.NewLineNumber.Value > projectedStart && dl.NewLineNumber.Value <= projectedEnd)
                        {
                            overlapsChange = true;
                        }
                    }
                }
            }

            if (touchedAnchor)
            {
                overlapsChange = true;
                break;
            }

            cumulativeDelta += localDeltaBeforeStart;
        }

        if (deletedAnchorLine || overlapsChange)
        {
            if (input.TargetFileContent is not null && !string.IsNullOrWhiteSpace(input.OriginalSnippet))
            {
                var matches = FindSnippetOccurrences(input.TargetFileContent, input.OriginalSnippet);
                if (matches.Count > 1)
                {
                    return new AnchorEvaluationResult(
                        ReviewAnchorStatus.Ambiguous,
                        mappedPath,
                        null,
                        null,
                        $"Anchored snippet matched {matches.Count} locations in {Short(input.TargetCommitSha)}; refusing to guess.");
                }
            }

            return new AnchorEvaluationResult(
                ReviewAnchorStatus.Outdated,
                mappedPath,
                null,
                null,
                deletedAnchorLine
                    ? $"Anchored source lines ({input.StartLine}-{input.EndLine}) were modified or deleted in {Short(input.TargetCommitSha)}."
                    : $"Anchored source range ({input.StartLine}-{input.EndLine}) was altered in {Short(input.TargetCommitSha)}.");
        }

        var mappedStart = input.StartLine + cumulativeDelta;
        var mappedEnd = input.EndLine + cumulativeDelta;

        if (mappedStart < 1 || mappedEnd < mappedStart)
        {
            return new AnchorEvaluationResult(
                ReviewAnchorStatus.Ambiguous,
                mappedPath,
                null,
                null,
                "Computed line mapping fell outside valid file bounds.");
        }

        // Verify against target file content & context fingerprint when available so we never silently map onto unrelated code.
        if (input.TargetFileContent is not null && !string.IsNullOrWhiteSpace(input.OriginalFingerprint))
        {
            var extracted = ExtractAndValidateSnippet(input.TargetFileContent, mappedStart, mappedEnd);
            if (extracted is null || !string.Equals(extracted.Value.Fingerprint, input.OriginalFingerprint, StringComparison.Ordinal))
            {
                // Check if the exact snippet occurs multiple times (ambiguous) or zero times (outdated).
                if (!string.IsNullOrWhiteSpace(input.OriginalSnippet))
                {
                    var matches = FindSnippetOccurrences(input.TargetFileContent, input.OriginalSnippet);
                    if (matches.Count > 1)
                    {
                        return new AnchorEvaluationResult(
                            ReviewAnchorStatus.Ambiguous,
                            mappedPath,
                            null,
                            null,
                            $"Anchored snippet matched {matches.Count} locations in {Short(input.TargetCommitSha)}; refusing to guess.");
                    }
                }

                return new AnchorEvaluationResult(
                    ReviewAnchorStatus.Outdated,
                    mappedPath,
                    null,
                    null,
                    $"Target source at {mappedPath}:{mappedStart}-{mappedEnd} no longer matches the original context fingerprint.");
            }
        }

        var unchangedPosition = !renamed && mappedStart == input.StartLine && mappedEnd == input.EndLine;
        var reason = unchangedPosition
            ? "Anchored lines remained unchanged at their original position."
            : renamed
                ? $"Mapped across Git rename '{input.OriginalFilePath}' -> '{mappedPath}' to lines {mappedStart}-{mappedEnd}."
                : $"Mapped shifted lines {input.StartLine}-{input.EndLine} -> {mappedStart}-{mappedEnd} via deterministic diff hunks.";

        return new AnchorEvaluationResult(
            unchangedPosition ? ReviewAnchorStatus.Current : ReviewAnchorStatus.Mapped,
            mappedPath,
            mappedStart,
            mappedEnd,
            reason);
    }

    private static List<int> FindSnippetOccurrences(string content, string snippet)
    {
        var results = new List<int>();
        var targetLines = content.Replace("\r\n", "\n").Split('\n');
        var snippetLines = snippet.Replace("\r\n", "\n").Split('\n');
        if (snippetLines.Length == 0 || snippetLines.Length > targetLines.Length) return results;

        for (var i = 0; i <= targetLines.Length - snippetLines.Length; i++)
        {
            var match = true;
            for (var j = 0; j < snippetLines.Length; j++)
            {
                if (!string.Equals(targetLines[i + j], snippetLines[j], StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }
            if (match) results.Add(i + 1);
        }
        return results;
    }

    private static string Short(string sha) => sha.Length >= 8 ? sha[..8] : sha;
}
