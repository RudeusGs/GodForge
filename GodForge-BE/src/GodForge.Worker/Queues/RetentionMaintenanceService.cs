using GodForge.Application.Common.Interfaces;
using GodForge.Domain.Entities.Governance;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Observability;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GodForge.Worker.Queues;

/// <summary>
/// Periodic governance retention sweep (M10). Evaluates enabled RetentionPolicy rows,
/// honors active LegalHold records, purges only expired non-held records (e.g. expired sessions
/// or expired report exports), and logs auditable RetentionRun / RetentionRunItem entries.
/// </summary>
public sealed class RetentionMaintenanceService(
    IServiceScopeFactory scopeFactory,
    ILogger<RetentionMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Delay initial sweep so startup remains fast and non-blocking
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Governance retention sweep encountered an error and will retry next cycle.");
            }

            try { await Task.Delay(SweepInterval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<int> RunSweepAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GodForgeDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var now = clock.UtcNow;

        var policies = await db.RetentionPolicies
            .Where(p => p.IsEnabled)
            .OrderBy(p => p.Target)
            .ToListAsync(ct);

        if (policies.Count == 0)
            return 0;

        var activeHeldIds = await db.LegalHolds
            .Where(h => h.ReleasedAt == null)
            .Select(h => new { h.TargetType, h.TargetId })
            .ToListAsync(ct);

        var heldSet = activeHeldIds
            .Select(h => $"{h.TargetType}:{h.TargetId}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var totalAffected = 0;

        foreach (var policy in policies)
        {
            ct.ThrowIfCancellationRequested();
            var run = RetentionRun.Create(policy.Id, now);
            db.RetentionRuns.Add(run);
            var affected = 0;
            var cutoff = now.AddDays(-Math.Max(1, policy.RetentionDays));

            try
            {
                if (policy.Target.Equals("report_exports", StringComparison.OrdinalIgnoreCase))
                {
                    var expiredReports = await db.ReportExports
                        .Where(r => r.CreatedAt < cutoff)
                        .Take(100)
                        .ToListAsync(ct);

                    foreach (var report in expiredReports)
                    {
                        if (heldSet.Contains($"project:{report.ProjectId}") || heldSet.Contains($"report:{report.Id}"))
                        {
                            db.RetentionRunItems.Add(RetentionRunItem.Create(
                                run.Id, "report_exports", report.Id, policy.Action,
                                RetentionRunItemStatus.Skipped, "Skipped due to active legal hold."));
                            continue;
                        }

                        db.ReportExports.Remove(report);
                        db.RetentionRunItems.Add(RetentionRunItem.Create(
                            run.Id, "report_exports", report.Id, policy.Action,
                            RetentionRunItemStatus.Completed, null));
                        affected++;
                    }
                }
                else if (policy.Target.Equals("user_sessions", StringComparison.OrdinalIgnoreCase))
                {
                    var expiredSessions = await db.UserSessions
                        .Where(s => s.ExpiresAt < cutoff && s.RevokedAt != null)
                        .Take(200)
                        .ToListAsync(ct);

                    foreach (var session in expiredSessions)
                    {
                        db.UserSessions.Remove(session);
                        db.RetentionRunItems.Add(RetentionRunItem.Create(
                            run.Id, "user_sessions", session.Id, policy.Action,
                            RetentionRunItemStatus.Completed, null));
                        affected++;
                    }
                }

                run.MarkAsCompleted(affected, clock.UtcNow);
                totalAffected += affected;
                if (affected > 0)
                {
                    GodForgeMetrics.RetentionItemsProcessed.Add(affected, new KeyValuePair<string, object?>("target", policy.Target));
                }
            }
            catch (Exception ex)
            {
                run.MarkAsFailed(clock.UtcNow);
                logger.LogWarning(ex, "Retention policy {PolicyId} ({Target}) failed during sweep.", policy.Id, policy.Target);
            }

            await db.SaveChangesAsync(ct);
        }

        return totalAffected;
    }
}
