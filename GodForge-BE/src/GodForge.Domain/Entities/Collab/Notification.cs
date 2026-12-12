using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Collab;

public sealed class Notification : BaseEntity
{
    public Guid UserId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public string Type { get; private set; } = default!;
    public string Category { get; private set; } = "system";
    public string Severity { get; private set; } = "info";
    public string Title { get; private set; } = default!;
    public string Message { get; private set; } = default!;
    public string PayloadJson { get; private set; } = "{}";
    public string? Link { get; private set; }
    public string? DedupeKey { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public bool IsRead { get; private set; }
    public bool IsArchived { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private Notification() { } // EF Core

    public static Notification Create(
        Guid userId,
        Guid? projectId,
        string type,
        string title,
        string message,
        string? link,
        DateTimeOffset now,
        string? dedupeKey = null,
        string? category = null,
        string? severity = null,
        string? payloadJson = null,
        Guid? actorUserId = null)
    {
        return new Notification
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Type = type.Trim(),
            Category = NormalizeCategory(category),
            Severity = NormalizeSeverity(severity),
            Title = title,
            Message = message,
            PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson.Trim(),
            Link = link,
            DedupeKey = string.IsNullOrWhiteSpace(dedupeKey) ? null : dedupeKey.Trim(),
            ActorUserId = actorUserId,
            IsRead = false,
            IsArchived = false,
            CreatedAt = now
        };
    }

    public void MarkAsRead(DateTimeOffset? now = null)
    {
        if (IsRead) return;
        IsRead = true;
        ReadAt = now ?? DateTimeOffset.UtcNow;
    }

    public void MarkAsUnread()
    {
        IsRead = false;
        ReadAt = null;
    }

    public void Archive()
    {
        IsArchived = true;
    }

    public void Supersede(DateTimeOffset now)
    {
        if (SupersededAt is null)
            SupersededAt = now;
        IsArchived = true;
    }

    public static string NormalizeCategory(string? value) => (value ?? "system").Trim().ToLowerInvariant() switch
    {
        "work_item" => "work_item",
        "pull_request" => "pull_request",
        "review" => "pull_request",
        "mention" => "mention",
        "discussion" => "discussion",
        "analysis" => "analysis",
        "finding" => "analysis",
        "milestone" => "milestone",
        "planning" => "milestone",
        "system" => "system",
        _ => "system"
    };

    public static string NormalizeSeverity(string? value) => (value ?? "info").Trim().ToLowerInvariant() switch
    {
        "info" => "info",
        "success" => "success",
        "warning" => "warning",
        "critical" => "critical",
        _ => "info"
    };
}
