using System.Diagnostics.Metrics;

namespace GodForge.Infrastructure.Observability;

/// <summary>
/// OpenTelemetry-compatible .NET Meter instruments for GodForge operational visibility (M10).
/// Exposes latency histograms and lifecycle counters without capturing restricted payloads.
/// </summary>
public static class GodForgeMetrics
{
    public const string MeterName = "GodForge.Platform";

    public static readonly Meter Meter = new(MeterName, "1.0.0");

    public static readonly Counter<long> JobsCompleted =
        Meter.CreateCounter<long>("godforge.jobs.completed", unit: "{job}", description: "Total durable worker jobs completed.");

    public static readonly Counter<long> JobsFailed =
        Meter.CreateCounter<long>("godforge.jobs.failed", unit: "{job}", description: "Total durable worker jobs failed.");

    public static readonly Histogram<double> ParserDurationMs =
        Meter.CreateHistogram<double>("godforge.parser.duration", unit: "ms", description: "Deterministic Godot parser duration in milliseconds.");

    public static readonly Counter<long> IncrementalParseRuns =
        Meter.CreateCounter<long>("godforge.parser.incremental_runs", unit: "{run}", description: "Number of analysis runs executed incrementally vs full fallback.");

    public static readonly Counter<long> VaultDownloads =
        Meter.CreateCounter<long>("godforge.vault.downloads", unit: "{download}", description: "Authorized and denied Asset Vault download checks.");

    public static readonly Counter<long> ReportsExported =
        Meter.CreateCounter<long>("godforge.reports.exported", unit: "{report}", description: "Project health and comparison reports exported.");

    public static readonly Counter<long> RetentionItemsProcessed =
        Meter.CreateCounter<long>("godforge.retention.items_processed", unit: "{item}", description: "Governance retention maintenance items processed.");
}
