using System.ComponentModel.DataAnnotations;

namespace GodForge.Infrastructure.Configuration;

/// <summary>
/// Configuration for the server-side protected-asset Git guard.
/// </summary>
public sealed class ProtectedAssetGuardSettings
{
    public const string SectionName = "ProtectedAssetGuard";

    /// <summary>
    /// Absolute path to the directory that contains the hosted Git repositories on the
    /// machine that runs the Git server. When set, GodForge installs the server-side
    /// <c>pre-receive</c> guard directly into each managed repository's hook directory.
    /// When empty, server-side enforcement is reported as unavailable rather than
    /// silently claimed.
    /// </summary>
    [MaxLength(500)]
    public string RepositoryRootPath { get; set; } = string.Empty;

    /// <summary>
    /// Optional owner directory name inside the repository root. GodForge hosted
    /// repositories are created under a single service owner account, so the guard can
    /// be installed without needing to guess the owner.
    /// </summary>
    [MaxLength(200)]
    public string ManagedOwnerName { get; set; } = string.Empty;

    /// <summary>
    /// When true, GodForge refuses to enable protected asset management for a managed
    /// repository unless the server-side guard could be installed and verified.
    /// </summary>
    public bool RequireVerifiedEnforcement { get; set; } = true;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(RepositoryRootPath);
}
