using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Storage;

public sealed class ReportExport : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public string Type { get; private set; } = default!;
    public string Format { get; private set; } = "json";
    public string? BaseCommitSha { get; private set; }
    public string? HeadCommitSha { get; private set; }
    public string? OutputLocale { get; private set; }
    public bool IncludeAiAdvisory { get; private set; } = true;
    public Guid? JobId { get; private set; }
    public Guid? ArtifactId { get; private set; }
    public Guid? RequestedBy { get; private set; }
    public string? ProvenanceJson { get; private set; }
    public ProcessingStatus Status { get; private set; }
    public string? FilePath { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private ReportExport() { } // EF Core

    public static ReportExport Create(
        Guid projectId,
        string type,
        DateTimeOffset now,
        string format = "json",
        string? baseCommitSha = null,
        string? headCommitSha = null,
        Guid? jobId = null,
        Guid? requestedBy = null,
        string? provenanceJson = null,
        string? outputLocale = OutputLocales.Default,
        bool includeAiAdvisory = true)
    {
        if (outputLocale is not null && !OutputLocales.IsSupported(outputLocale))
            throw new ArgumentException($"Unsupported report output locale '{outputLocale}'.", nameof(outputLocale));

        return new ReportExport
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Type = type,
            Format = format,
            BaseCommitSha = baseCommitSha,
            HeadCommitSha = headCommitSha,
            OutputLocale = outputLocale,
            IncludeAiAdvisory = includeAiAdvisory,
            JobId = jobId,
            RequestedBy = requestedBy,
            ProvenanceJson = provenanceJson,
            Status = ProcessingStatus.Processing,
            CreatedAt = now
        };
    }

    public void MarkAsReady(string filePath, DateTimeOffset expiresAt, Guid? artifactId = null, string? provenanceJson = null)
    {
        FilePath = filePath;
        ExpiresAt = expiresAt;
        if (artifactId.HasValue) ArtifactId = artifactId;
        if (!string.IsNullOrWhiteSpace(provenanceJson)) ProvenanceJson = provenanceJson;
        Status = ProcessingStatus.Ready;
    }

    public void MarkAsFailed()
    {
        Status = ProcessingStatus.Failed;
    }

    public void AttachJob(Guid jobId)
    {
        JobId = jobId;
    }

    public void ResetForRetry()
    {
        Status = ProcessingStatus.Processing;
    }
}
