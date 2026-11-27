using GodForge.Domain.Entities.Analysis;

namespace GodForge.Application.Common.Interfaces.Repositories;

public interface IAiAnalysisRepository
{
    Task<AiAnalysisRun?> GetCompletedAsync(
        Guid repositoryId,
        string commitSha,
        string analysisProfile,
        string provider,
        string model,
        string promptVersion,
        string outputLocale,
        string inputHash,
        CancellationToken cancellationToken = default);

    Task<AiAnalysisRun?> GetLatestByProjectAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiAnalysisRun>> GetCompletedByProjectAsync(
        Guid projectId,
        string? commitSha,
        CancellationToken cancellationToken = default);

    Task<AiAnalysisRun?> GetLatestCompletedByCommitAndLocaleAsync(
        Guid projectId,
        string commitSha,
        string outputLocale,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiFinding>> GetFindingsByRunAsync(Guid runId, CancellationToken cancellationToken = default);

    Task AddRunAsync(AiAnalysisRun run, CancellationToken cancellationToken = default);
    Task AddFindingAsync(AiFinding finding, CancellationToken cancellationToken = default);
}
