using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Storage;

/// <summary>
/// Repository-scoped protected asset configuration.
///
/// This is the authoritative source of truth for which paths may contain raw protected
/// binary bytes in Git, and which paths are governed by the Asset Vault. The Git server
/// side guard (Forgejo <c>pre-receive</c> hook) is provisioned from this record, and the
/// Godot parser uses it to avoid false "missing resource" diagnostics for protected
/// references whose bytes live in object storage rather than in Git.
///
/// Policy precedence, from weakest to strongest:
/// <list type="number">
///   <item>repository default visibility</item>
///   <item>path/folder rule (most specific matching rule wins)</item>
///   <item>individual asset override</item>
/// </list>
/// A path rule may never widen beyond the repository default; per-asset overrides may
/// narrow it. Mandatory organization and platform restrictions always win.
/// </summary>
public sealed class RepositoryAssetPolicy : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public bool Enabled { get; private set; }
    public string DefaultVisibility { get; private set; } = "project";

    /// <summary>Newline-separated Git-style path patterns that identify protected assets.</summary>
    public string ProtectedPatterns { get; private set; } = default!;

    /// <summary>Newline-separated protected file extensions (for example <c>.png</c>).</summary>
    public string ProtectedExtensions { get; private set; } = default!;

    /// <summary>Newline-separated path patterns that are explicitly never protected.</summary>
    public string ExcludedPatterns { get; private set; } = default!;

    /// <summary>When true, the Git server side guard must be installed and verified.</summary>
    public bool ServerEnforcementEnabled { get; private set; }

    public DateTimeOffset? EnforcementVerifiedAt { get; private set; }
    public string? EnforcementErrorCode { get; private set; }
    public long EnforcementGeneration { get; private set; }
    public long EnforcementConfirmedGeneration { get; private set; }

    private RepositoryAssetPolicy() { }

    public static RepositoryAssetPolicy Create(
        Guid projectId,
        Guid repositoryId,
        bool enabled,
        string defaultVisibility,
        string protectedPatterns,
        string protectedExtensions,
        string excludedPatterns,
        bool serverEnforcementEnabled,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultVisibility);
        return new RepositoryAssetPolicy
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            Enabled = enabled,
            DefaultVisibility = defaultVisibility.Trim().ToLowerInvariant(),
            ProtectedPatterns = protectedPatterns ?? string.Empty,
            ProtectedExtensions = protectedExtensions ?? string.Empty,
            ExcludedPatterns = excludedPatterns ?? string.Empty,
            ServerEnforcementEnabled = serverEnforcementEnabled,
            EnforcementGeneration = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(
        bool enabled,
        string defaultVisibility,
        string protectedPatterns,
        string protectedExtensions,
        string excludedPatterns,
        bool serverEnforcementEnabled,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultVisibility);
        Enabled = enabled;
        DefaultVisibility = defaultVisibility.Trim().ToLowerInvariant();
        ProtectedPatterns = protectedPatterns ?? string.Empty;
        ProtectedExtensions = protectedExtensions ?? string.Empty;
        ExcludedPatterns = excludedPatterns ?? string.Empty;
        ServerEnforcementEnabled = serverEnforcementEnabled;
        EnforcementGeneration = checked(EnforcementGeneration + 1);
        EnforcementErrorCode = null;
        UpdatedAt = now;
    }

    public void RequestEnforcementVerification(DateTimeOffset now)
    {
        EnforcementGeneration = checked(EnforcementGeneration + 1);
        EnforcementErrorCode = null;
        UpdatedAt = now;
    }

    public void CompleteEnforcementVerification(DateTimeOffset now)
    {
        EnforcementConfirmedGeneration = EnforcementGeneration;
        EnforcementVerifiedAt = now;
        EnforcementErrorCode = null;
        UpdatedAt = now;
    }

    public void FailEnforcementVerification(string errorCode, DateTimeOffset now)
    {
        EnforcementErrorCode = errorCode.Trim();
        UpdatedAt = now;
    }
}
