using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class AnalysisRunRepository : IAnalysisRunRepository
{
    private readonly GodForgeDbContext _context;

    public AnalysisRunRepository(GodForgeDbContext context)
    {
        _context = context;
    }

    public Task<AnalysisRun?> GetByJobIdAsync(Guid jobId, CancellationToken cancellationToken)
        => _context.AnalysisRuns.FirstOrDefaultAsync(run => run.JobId == jobId, cancellationToken);

    public async Task<(AnalysisRun Run, string? CommitSha)?> GetByJobIdWithCommitAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var row = await (
            from run in _context.AnalysisRuns
            join snapshot in _context.RepositorySnapshots on run.SnapshotId equals snapshot.Id into snapGroup
            from snapshot in snapGroup.DefaultIfEmpty()
            where run.JobId == jobId
            select new { Run = run, CommitSha = snapshot != null ? snapshot.CommitHash : null }
        ).FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : (row.Run, row.CommitSha);
    }

    public async Task<IReadOnlyList<AnalysisRun>> GetRunningByJobIdAsync(Guid jobId, CancellationToken cancellationToken)
        => await _context.AnalysisRuns
            .Where(run => run.JobId == jobId && run.Status == RunStatus.Running)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(AnalysisRun run, CancellationToken cancellationToken)
    {
        await _context.AnalysisRuns.AddAsync(run, cancellationToken);
    }
}
