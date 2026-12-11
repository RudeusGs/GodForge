using System.Text.RegularExpressions;
using GodForge.Domain.Entities.Delivery;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Extracts validated project-local work item identifiers from branch names, commit messages,
/// and PR titles/descriptions (Part 14). Strictly scoped to the project's configured key prefix.
/// Closing keywords are recorded as informational provenance only — never used to bypass
/// review, verification, or acceptance gates.
/// </summary>
public static partial class GitWorkItemKeyParser
{
    public sealed record ExtractedKeyMatch(string Key, bool HasClosingKeyword, string MatchedExcerpt);

    [GeneratedRegex(@"(?:(?<kw>fix(?:es|ed)?|close[sd]?|resolve[sd]?|refs?)[:\s]+)?(?<key>[A-Z]{2,8}-\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex WorkItemKeyRegex();

    public static IReadOnlyList<ExtractedKeyMatch> ExtractForPrefix(string? text, string projectPrefix)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var normalizedPrefix = ProjectDeliveryPolicy.NormalizePrefix(projectPrefix);
        var seen = new Dictionary<string, ExtractedKeyMatch>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in WorkItemKeyRegex().Matches(text))
        {
            var rawKey = match.Groups["key"].Value.ToUpperInvariant();
            var dash = rawKey.IndexOf('-');
            if (dash <= 0) continue;
            var prefix = rawKey[..dash];
            if (!string.Equals(prefix, normalizedPrefix, StringComparison.Ordinal))
                continue;

            if (!int.TryParse(rawKey[(dash + 1)..], out var number) || number <= 0)
                continue;

            var canonicalKey = $"{normalizedPrefix}-{number:D3}";
            var kw = match.Groups["kw"].Value;
            var hasClosing = !string.IsNullOrWhiteSpace(kw) &&
                !kw.StartsWith("ref", StringComparison.OrdinalIgnoreCase);

            var excerpt = match.Value.Trim();
            if (!seen.TryGetValue(canonicalKey, out var existing) || (hasClosing && !existing.HasClosingKeyword))
            {
                seen[canonicalKey] = new ExtractedKeyMatch(canonicalKey, hasClosing, excerpt);
            }
        }

        return seen.Values.ToArray();
    }

    public static string BuildSuggestedBranchName(string workItemKey, string title, string workItemType)
    {
        var prefix = (workItemType ?? "task").Trim().ToLowerInvariant() switch
        {
            "bug" => "fix",
            "refactoring" => "refactor",
            "documentation" => "docs",
            "asset" => "asset",
            _ => "feature"
        };

        var slug = Regex.Replace((title ?? string.Empty).ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        if (string.IsNullOrWhiteSpace(slug)) slug = "work";

        return $"{prefix}/{workItemKey.ToUpperInvariant()}-{slug}";
    }

    public static bool MatchesBranchPattern(string branchName, string pattern)
    {
        if (string.IsNullOrWhiteSpace(branchName) || string.IsNullOrWhiteSpace(pattern)) return false;
        var p = pattern.Trim();
        var b = branchName.Trim();
        if (string.Equals(p, b, StringComparison.Ordinal)) return true;
        if (p == "*") return true;
        var regexPattern = "^" + Regex.Escape(p).Replace(@"\*", ".*") + "$";
        return Regex.IsMatch(b, regexPattern, RegexOptions.None, TimeSpan.FromMilliseconds(50));
    }
}
