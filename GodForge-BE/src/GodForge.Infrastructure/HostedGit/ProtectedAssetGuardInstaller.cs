using System.Text;
using GodForge.Application.Features.AssetVault;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.HostedGit;

/// <summary>
/// Installs and verifies the server-side protected-asset Git guard for a managed
/// repository.
///
/// The guard lives in the repository's <c>hooks/pre-receive.d/</c> directory, which
/// Forgejo's generated <c>pre-receive</c> hook executes for every push. Installation is
/// idempotent and verified by reading the installed file back and comparing it with the
/// generated content, so "enforcement enabled" is only ever reported for a guard that
/// is actually present on disk.
///
/// When the guard cannot be installed (for example the Git server runs on a different
/// host, or the repository root is not mounted), the service reports the failure
/// explicitly. GodForge never claims per-file confidentiality over ordinary Git blobs
/// that it has not actually verified.
/// </summary>
public sealed class ProtectedAssetGuardInstaller(
    IOptions<ProtectedAssetGuardSettings> settings,
    ILogger<ProtectedAssetGuardInstaller> logger)
{
    private readonly ProtectedAssetGuardSettings _settings = settings.Value;

    /// <summary>
    /// Installs (or refreshes) the guard for a hosted repository.
    /// </summary>
    /// <param name="providerRepositoryId">The hosted provider's numeric repository id.</param>
    /// <param name="ownerName">The hosted repository owner login.</param>
    /// <param name="repositoryName">The hosted repository name.</param>
    /// <param name="protectedPatterns">Path patterns identifying protected assets.</param>
    /// <param name="protectedExtensions">Protected file extensions.</param>
    /// <param name="excludedPatterns">Path patterns explicitly never protected.</param>
    /// <param name="manifestPath">Repository-relative manifest path, or empty.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when the guard is present and verified on disk.</returns>
    public bool TryInstall(
        string providerRepositoryId,
        string ownerName,
        string repositoryName,
        IReadOnlyList<string> protectedPatterns,
        IReadOnlyList<string> protectedExtensions,
        IReadOnlyList<string> excludedPatterns,
        string manifestPath,
        out string errorCode,
        CancellationToken cancellationToken = default)
    {
        errorCode = string.Empty;

        if (!_settings.IsConfigured)
        {
            errorCode = "PROTECTED_ASSET_GUARD_NOT_CONFIGURED";
            return false;
        }

        var repositoryPath = ResolveRepositoryPath(ownerName, repositoryName);
        if (repositoryPath is null)
        {
            errorCode = "PROTECTED_ASSET_GUARD_REPOSITORY_NOT_FOUND";
            return false;
        }

        var hookDirectory = Path.Combine(repositoryPath, "hooks", ProtectedAssetGuardScript.HookDirectory);
        var hookPath = Path.Combine(hookDirectory, ProtectedAssetGuardScript.HookFileName);

        var script = ProtectedAssetGuardScript.Build(
            protectedPatterns, protectedExtensions, excludedPatterns, manifestPath);

        try
        {
            Directory.CreateDirectory(hookDirectory);

            // Write atomically so a concurrent push never observes a half-written guard.
            var temporaryPath = hookPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporaryPath, script, new UTF8Encoding(false));
            File.Move(temporaryPath, hookPath, overwrite: true);

            // The hook must be executable for Forgejo to run it.
            EnsureExecutable(hookPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Unable to install the protected-asset guard for repository {Repository}.", repositoryName);
            errorCode = "PROTECTED_ASSET_GUARD_INSTALL_FAILED";
            return false;
        }

        if (!Verify(hookPath, script, out errorCode)) return false;

        logger.LogInformation(
            "Installed the protected-asset guard for hosted repository {Owner}/{Repository}.",
            ownerName,
            repositoryName);
        return true;
    }

    /// <summary>
    /// Removes the guard from a repository. Used when protection is disabled so the
    /// repository returns to normal Git behaviour.
    /// </summary>
    public bool TryRemove(string ownerName, string repositoryName, out string errorCode)
    {
        errorCode = string.Empty;
        if (!_settings.IsConfigured)
        {
            errorCode = "PROTECTED_ASSET_GUARD_NOT_CONFIGURED";
            return false;
        }

        var repositoryPath = ResolveRepositoryPath(ownerName, repositoryName);
        if (repositoryPath is null)
        {
            errorCode = "PROTECTED_ASSET_GUARD_REPOSITORY_NOT_FOUND";
            return false;
        }

        var hookPath = Path.Combine(
            repositoryPath, "hooks", ProtectedAssetGuardScript.HookDirectory, ProtectedAssetGuardScript.HookFileName);
        try
        {
            if (File.Exists(hookPath)) File.Delete(hookPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Unable to remove the protected-asset guard for repository {Repository}.", repositoryName);
            errorCode = "PROTECTED_ASSET_GUARD_REMOVE_FAILED";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Verifies that an installed guard matches the expected generated content.
    /// </summary>
    public bool Verify(string hookPath, string expectedScript, out string errorCode)
    {
        errorCode = string.Empty;
        try
        {
            if (!File.Exists(hookPath))
            {
                errorCode = "PROTECTED_ASSET_GUARD_MISSING";
                return false;
            }

            var installed = File.ReadAllText(hookPath);
            if (!string.Equals(installed, expectedScript, StringComparison.Ordinal))
            {
                errorCode = "PROTECTED_ASSET_GUARD_STALE";
                return false;
            }

            if (!IsExecutable(hookPath))
            {
                errorCode = "PROTECTED_ASSET_GUARD_NOT_EXECUTABLE";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errorCode = "PROTECTED_ASSET_GUARD_UNREADABLE";
            return false;
        }
    }

    private string? ResolveRepositoryPath(string ownerName, string repositoryName)
    {
        if (string.IsNullOrWhiteSpace(ownerName) || string.IsNullOrWhiteSpace(repositoryName)) return null;
        if (ownerName.Contains('/') || ownerName.Contains('\\') || repositoryName.Contains('/') || repositoryName.Contains('\\'))
            return null;

        var root = Path.GetFullPath(_settings.RepositoryRootPath);
        var candidate = Path.GetFullPath(Path.Combine(root, ownerName, repositoryName + ".git"));
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!candidate.StartsWith(normalizedRoot, comparison)) return null;
        return Directory.Exists(candidate) ? candidate : null;
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        var mode = File.GetUnixFileMode(path);
        var updated = mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        if (updated != mode) File.SetUnixFileMode(path, updated);
    }

    private static bool IsExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return true;
        var mode = File.GetUnixFileMode(path);
        return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }
}
