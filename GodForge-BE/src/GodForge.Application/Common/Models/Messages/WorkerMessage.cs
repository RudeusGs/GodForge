using GodForge.Domain.Common;

namespace GodForge.Application.Common.Models.Messages;

public abstract record WorkerMessage
{
    public string SchemaVersion { get; init; } = "1.0";
    public Guid MessageId { get; init; } = Guid.NewGuid();
    public Guid JobId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid? RepositoryId { get; init; }
    public string CorrelationId { get; init; } = default!;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public int AttemptCount { get; init; }
    public string? InputHash { get; init; }
}

public sealed record RepositoryAnalysisJobMessage : WorkerMessage
{
    public string? TargetCommitSha { get; init; }
    public string Branch { get; init; } = "main";
    public string AnalysisProfile { get; init; } = "health_overview";
    public bool IncludeAi { get; init; }
    public string OutputLocale { get; init; } = OutputLocales.Default;
}

public sealed record HostedRepositoryProvisionJobMessage : WorkerMessage
{
    public string Owner { get; init; } = default!;
    public string Name { get; init; } = default!;
    public bool IsPrivate { get; init; } = true;
    public string DefaultBranch { get; init; } = "main";
    public long ProvisionGeneration { get; init; } = 1;
}

public sealed record ForgejoIdentityProvisionJobMessage : WorkerMessage
{
    public Guid UserId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string ProvisionMarker { get; init; } = string.Empty;
}

public sealed record HostedRepositoryReconcileJobMessage : WorkerMessage;
public sealed record RepositorySyncJobMessage : WorkerMessage
{
    public string Branch { get; init; } = "main";
    public bool IsDeletion { get; init; }
    public bool FullBackfill { get; init; }
}
public sealed record ReportExportJobMessage : WorkerMessage
{
    public Guid ReportExportId { get; init; }
    public string Format { get; init; } = "pdf";
    public string? BaseCommitSha { get; init; }
    public string? HeadCommitSha { get; init; }
    public Guid RequestedByUserId { get; init; }
    public string OutputLocale { get; init; } = OutputLocales.Default;
    public bool IncludeAiAdvisory { get; init; } = true;
}

public sealed record AiContextExportJobMessage : WorkerMessage
{
    public Guid ExportId { get; init; }
    public Guid RequestedByUserId { get; init; }
    public string RequestJson { get; init; } = "{}";
}
