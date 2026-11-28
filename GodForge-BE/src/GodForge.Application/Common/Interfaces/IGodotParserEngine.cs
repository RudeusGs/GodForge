using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Application.Common.Interfaces;

public interface IGodotParserEngine
{
    Task<GodotParseResult> ParseWorkspaceAsync(string workspacePath, CancellationToken cancellationToken = default);
    Task<IncrementalParseResult> ParseIncrementalAsync(
        string workspacePath,
        IReadOnlySet<string> changedRelativePaths,
        GodotParseResult? previousResult,
        CancellationToken cancellationToken = default);
}

public interface IDeterministicHealthEngine
{
    EvaluatedHealthResult Evaluate(
        GodotParseResult parseResult,
        int cycleCount,
        IReadOnlyList<IReadOnlyList<string>> detectedCycles,
        IReadOnlySet<string> activeSuppressionKeys);
}
