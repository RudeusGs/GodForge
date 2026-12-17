using GodForge.Domain.Entities.Analysis;

namespace GodForge.Application.Common.Interfaces.Repositories;

public interface IAnalysisRunRepository
{
    Task<AnalysisRun?> GetByJobIdAsync(Guid jobId, CancellationToken cancellationToken);
    async Task<(AnalysisRun Run, string? CommitSha)?> GetByJobIdWithCommitAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var run = await GetByJobIdAsync(jobId, cancellationToken);
        return run is null ? null : (run, null);
    }
    Task<IReadOnlyList<AnalysisRun>> GetRunningByJobIdAsync(Guid jobId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<AnalysisRun>>(Array.Empty<AnalysisRun>());
    Task AddAsync(AnalysisRun run, CancellationToken cancellationToken);
}
