using System.Text.RegularExpressions;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Domain.Common;

namespace GodForge.Infrastructure.AI;

/// <summary>
/// Validates that natural-language prose returned by an AI provider actually matches
/// the requested output locale rather than blindly trusting provider claims or accepting
/// prompt-injected language switches. Technical tokens (file paths, rule codes, hashes,
/// inline code spans) are stripped before prose inspection.
/// </summary>
public static partial class AiOutputLanguageValidator
{
    [GeneratedRegex(@"`[^`]+`|res://[^\s""'`,;)\]]+|\b[a-zA-Z0-9_\-./\\]+\.(?:gd|cs|tscn|scn|tres|res|gdshader|shader|godot|png|jpg|webp|svg|wav|ogg|mp3|json|yml|yaml|md)\b|\bGODOT_[A-Z0-9_]+\b|\b[0-9a-f]{7,40}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TechnicalTokenRegex();

    [GeneratedRegex(@"[\u0102\u0103\u0110\u0111\u0128\u0129\u0168\u0169\u01A0\u01A1\u01AF\u01B0\u1EA0-\u1EF9]", RegexOptions.CultureInvariant)]
    private static partial Regex VietnameseExclusiveCharRegex();

    [GeneratedRegex(@"[\u00C0-\u00FF\u0102\u0103\u0110\u0111\u0128\u0129\u0168\u0169\u01A0\u01A1\u01AF\u01B0\u1EA0-\u1EF9]", RegexOptions.CultureInvariant)]
    private static partial Regex VietnameseDiacriticRegex();

    [GeneratedRegex(@"\b(?:của|và|các|không|được|trong|cho|với|này|khi|cần|nên|tệp|cảnh|lỗi|cảnh báo|tài nguyên|khuyến nghị|kiến trúc|phụ thuộc|dự án|tối ưu|xử lý|tránh)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VietnameseStopwordRegex();

    public static bool MatchesExpectedLocale(
        string outputLocale,
        string? summary,
        IReadOnlyList<AiFindingResult> findings)
    {
        var proseParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(summary))
            proseParts.Add(summary);

        foreach (var f in findings)
        {
            if (!string.IsNullOrWhiteSpace(f.Title)) proseParts.Add(f.Title);
            if (!string.IsNullOrWhiteSpace(f.Description)) proseParts.Add(f.Description);
            if (!string.IsNullOrWhiteSpace(f.Recommendation)) proseParts.Add(f.Recommendation);
        }

        var combined = string.Join(" ", proseParts);
        var cleaned = TechnicalTokenRegex().Replace(combined, " ").Trim();
        if (cleaned.Length < 12)
            return true;

        var viExclusiveCount = VietnameseExclusiveCharRegex().Matches(cleaned).Count;
        var viDiacriticCount = VietnameseDiacriticRegex().Matches(cleaned).Count;
        var viWordCount = VietnameseStopwordRegex().Matches(cleaned).Count;

        if (string.Equals(outputLocale, OutputLocales.Vietnamese, StringComparison.Ordinal))
        {
            // Genuine Vietnamese software-engineering prose reliably contains Vietnamese diacritics
            // (ă, â, đ, ê, ô, ơ, ư, tone marks) or Vietnamese function words.
            return viExclusiveCount >= 2 || (viDiacriticCount >= 3 && viWordCount >= 1) || viWordCount >= 2;
        }

        if (string.Equals(outputLocale, OutputLocales.English, StringComparison.Ordinal))
        {
            // Reject clearly Vietnamese prose when English output was requested.
            return viExclusiveCount < 3 && viWordCount < 2;
        }

        return false;
    }
}
