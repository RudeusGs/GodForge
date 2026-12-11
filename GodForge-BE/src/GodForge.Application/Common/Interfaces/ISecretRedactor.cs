namespace GodForge.Application.Common.Interfaces;

public sealed record SecretRedactionResult(
    string RedactedContent,
    int RedactedCount,
    IReadOnlyList<string> MatchedCategories);

public interface ISecretRedactor
{
    string Redact(string content);

    SecretRedactionResult RedactWithReport(string content)
    {
        var redacted = Redact(content);
        var changed = !string.Equals(redacted, content, StringComparison.Ordinal);
        return new SecretRedactionResult(redacted, changed ? 1 : 0, changed ? ["secret_pattern"] : []);
    }
}
