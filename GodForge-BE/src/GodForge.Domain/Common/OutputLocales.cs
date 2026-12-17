namespace GodForge.Domain.Common;

/// <summary>
/// Authoritative registry of supported natural-language output locales for AI Advisory
/// and technical reports. Never pass arbitrary client strings to provider system prompts.
/// </summary>
public static class OutputLocales
{
    public const string Vietnamese = "vi-VN";
    public const string English = "en-US";
    public const string Default = English;
    public const string Legacy = "legacy";

    public static readonly IReadOnlyList<string> Supported = [Vietnamese, English];

    public static bool IsSupported(string? value)
        => string.Equals(value, Vietnamese, StringComparison.Ordinal) ||
           string.Equals(value, English, StringComparison.Ordinal);

    /// <summary>
    /// Normalizes a client-provided output locale into a canonical supported identifier.
    /// Null or whitespace resolves to <see cref="Default"/> for backward compatibility.
    /// Unsupported non-empty values return <c>false</c>.
    /// </summary>
    public static bool TryNormalize(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = Default;
            return true;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, Vietnamese, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Vietnamese;
            return true;
        }

        if (string.Equals(trimmed, English, StringComparison.OrdinalIgnoreCase))
        {
            normalized = English;
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    public static string NormalizeOrDefault(string? raw)
        => TryNormalize(raw, out var normalized) ? normalized : Default;
}
