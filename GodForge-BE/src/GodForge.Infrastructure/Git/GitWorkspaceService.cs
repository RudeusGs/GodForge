using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Git;

public sealed partial class GitWorkspaceService : IRepositoryWorkspaceService, ILinkedRepositoryBrowser
{
    private static readonly Dictionary<Guid, RepositoryLockEntry> RepositoryLocks = new();
    private static readonly object RepositoryLocksSync = new();
    private static readonly TimeSpan InitialLimitMonitorInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaximumLimitMonitorInterval = TimeSpan.FromSeconds(30);
    private const int MaximumCapturedGitOutputCharacters = 64 * 1024;
    internal const long DefaultMaximumChangedPathsBytes = 4 * 1024 * 1024;
    private const string LastSyncedRefName = "refs/godforge/last-synced";

    internal static int RepositoryLockCount
    {
        get
        {
            lock (RepositoryLocksSync)
                return RepositoryLocks.Count;
        }
    }

    private readonly RepositoryProcessingSettings _settings;
    private readonly IRepositoryLockProvider _repositoryLockProvider;
    private readonly ILogger<GitWorkspaceService> _logger;
    private readonly ForgejoSettings? _forgejoSettings;

    private sealed record GitExecutionContext(bool AllowHttp, string? AuthHeader);

    public GitWorkspaceService(
        IOptions<RepositoryProcessingSettings> settings,
        IRepositoryLockProvider repositoryLockProvider,
        ILogger<GitWorkspaceService> logger,
        IOptions<ForgejoSettings>? forgejoSettings = null)
    {
        _settings = settings.Value;
        _repositoryLockProvider = repositoryLockProvider;
        _logger = logger;
        _forgejoSettings = forgejoSettings?.Value;
    }

    public Task<WorkspaceSyncResult> SyncAsync(Guid repositoryId, string remoteUrl, string branch, CancellationToken cancellationToken = default)
        => SyncLinkedCoreAsync(repositoryId, remoteUrl, branch, cancellationToken);

    public Task<WorkspaceSyncResult> SyncRevisionAsync(Guid repositoryId, string remoteUrl, string branch, string commitSha, bool hosted, CancellationToken cancellationToken = default)
    {
        if (commitSha.Length != 40 || !commitSha.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid revision SHA.", nameof(commitSha));
        return hosted
            ? SyncHostedCoreAsync(repositoryId, remoteUrl, branch, cancellationToken, commitSha)
            : SyncLinkedCoreAsync(repositoryId, remoteUrl, branch, cancellationToken, commitSha);
    }

    private async Task<WorkspaceSyncResult> SyncLinkedCoreAsync(
        Guid repositoryId,
        string remoteUrl,
        string branch,
        CancellationToken cancellationToken, string? targetCommitSha = null)
    {
        _ = ParseRemoteUri(remoteUrl);
        ValidateBranch(branch);

        var gate = RentRepositoryLock(repositoryId);
        var lockTaken = false;
        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
            lockTaken = true;

            await using var distributedLock = await _repositoryLockProvider.AcquireAsync(
                repositoryId,
                TimeSpan.FromSeconds(_settings.GitCommandTimeoutSeconds),
                cancellationToken);
            return await SyncCoreAsync(repositoryId, remoteUrl, branch, isHostedForgejo: false, cancellationToken, targetCommitSha);
        }
        finally
        {
            if (lockTaken)
                gate.Semaphore.Release();
            ReturnRepositoryLock(repositoryId, gate);
        }
    }

    public Task<WorkspaceSyncResult> SyncHostedAsync(Guid repositoryId, string cloneUrl, string branch, CancellationToken cancellationToken = default)
        => SyncHostedCoreAsync(repositoryId, cloneUrl, branch, cancellationToken);

    private async Task<WorkspaceSyncResult> SyncHostedCoreAsync(
        Guid repositoryId,
        string cloneUrl,
        string branch,
        CancellationToken cancellationToken, string? targetCommitSha = null)
    {
        var internalCloneUrl = ResolveHostedCloneUrl(cloneUrl);
        ValidateBranch(branch);

        var gate = RentRepositoryLock(repositoryId);
        var lockTaken = false;
        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
            lockTaken = true;

            await using var distributedLock = await _repositoryLockProvider.AcquireAsync(
                repositoryId,
                TimeSpan.FromSeconds(_settings.GitCommandTimeoutSeconds),
                cancellationToken);
            return await SyncCoreAsync(repositoryId, internalCloneUrl, branch, isHostedForgejo: true, cancellationToken, targetCommitSha);
        }
        finally
        {
            if (lockTaken)
                gate.Semaphore.Release();
            ReturnRepositoryLock(repositoryId, gate);
        }
    }

    private static RepositoryLockEntry RentRepositoryLock(Guid repositoryId)
    {
        lock (RepositoryLocksSync)
        {
            if (!RepositoryLocks.TryGetValue(repositoryId, out var entry))
            {
                entry = new RepositoryLockEntry();
                RepositoryLocks.Add(repositoryId, entry);
            }

            entry.ReferenceCount++;
            return entry;
        }
    }

    private static void ReturnRepositoryLock(Guid repositoryId, RepositoryLockEntry entry)
    {
        var dispose = false;
        lock (RepositoryLocksSync)
        {
            entry.ReferenceCount--;
            if (entry.ReferenceCount < 0)
                throw new InvalidOperationException("Repository lock reference count became invalid.");

            if (entry.ReferenceCount == 0)
            {
                if (!RepositoryLocks.Remove(repositoryId, out var removed) || !ReferenceEquals(removed, entry))
                    throw new InvalidOperationException("Repository lock registry became inconsistent.");
                dispose = true;
            }
        }

        if (dispose)
            entry.Semaphore.Dispose();
    }

    private async Task<WorkspaceSyncResult> SyncCoreAsync(
        Guid repositoryId,
        string remoteUrl,
        string branch,
        bool isHostedForgejo,
        CancellationToken cancellationToken, string? targetCommitSha = null)
    {
        var workspaceRoot = Path.GetFullPath(_settings.WorkspaceRoot);
        Directory.CreateDirectory(workspaceRoot);
        var workspacePath = Path.GetFullPath(Path.Combine(workspaceRoot, repositoryId.ToString("N")));
        EnsureChildPath(workspaceRoot, workspacePath);

        var gitContext = isHostedForgejo
            ? new GitExecutionContext(
                AllowHttp: _forgejoSettings?.AllowLocalHttp == true,
                AuthHeader: string.IsNullOrWhiteSpace(_forgejoSettings?.ApiToken) ? null : $"Authorization: token {_forgejoSettings.ApiToken}")
            : null;

        var gitDirectory = Path.Combine(workspacePath, ".git");
        var isNewWorkspace = !Directory.Exists(gitDirectory);
        string? previousCommitSha = null;
        ValidatedRemote remote;
        try
        {
            if (isNewWorkspace)
            {
                if (Directory.Exists(workspacePath))
                    DeleteWorkspace(workspacePath);

                remote = isHostedForgejo
                    ? await ValidateHostedRemoteUrlAsync(remoteUrl, cancellationToken)
                    : await ValidateRemoteUrlAsync(remoteUrl, cancellationToken);
                var cloneArgs = isHostedForgejo
                    ? BuildNetworkArguments(remote,
                        "clone", "--no-tags", "--single-branch", "--depth", "50",
                        "--no-checkout", "--branch", branch, "--", remoteUrl, workspacePath)
                    : BuildNetworkArguments(remote,
                        "clone", "--no-tags", "--single-branch", "--depth", "1",
                        "--filter=blob:none", "--no-checkout",
                        "--branch", branch, "--", remoteUrl, workspacePath);
                await RunGitAsync(cloneArgs, cancellationToken, workspacePath, gitContext);
            }
            else
            {
                EnsureRepositoryLimits(workspacePath, deleteOnViolation: true);
                previousCommitSha = await TryResolveCommitShaAsync(workspacePath, LastSyncedRefName, cancellationToken)
                    ?? await TryResolveCommitShaAsync(workspacePath, "HEAD", cancellationToken);

                remote = isHostedForgejo
                    ? await ValidateHostedRemoteUrlAsync(remoteUrl, cancellationToken)
                    : await ValidateRemoteUrlAsync(remoteUrl, cancellationToken);
                await RunGitAsync(
                    new[] { "-C", workspacePath, "remote", "set-url", "origin", remoteUrl },
                    cancellationToken);
                var refspec = $"+refs/heads/{branch}:refs/remotes/origin/{branch}";
                var fetchArgs = isHostedForgejo
                    ? BuildNetworkArguments(remote,
                        "-C", workspacePath, "fetch", "--no-tags", "--depth", "50",
                        "origin", refspec)
                    : BuildNetworkArguments(remote,
                        "-C", workspacePath, "fetch", "--no-tags", "--depth", "50",
                        "--filter=blob:none", "origin", refspec);
                await RunGitAsync(fetchArgs, cancellationToken, workspacePath, gitContext);
            }

            if (targetCommitSha is not null)
            {
                await RunGitAsync(
                    BuildNetworkArguments(remote, "-C", workspacePath, "fetch", "--no-tags", "--depth", "50", "origin", targetCommitSha),
                    cancellationToken,
                    workspacePath,
                    gitContext);
            }

            var targetRef = targetCommitSha ?? (isNewWorkspace ? "HEAD" : $"origin/{branch}");
            await EnsureRemoteTreeLimitsAsync(workspacePath, targetRef, checkBlobSizes: isHostedForgejo, cancellationToken);

            var normalizedCommit = await TryResolveCommitShaAsync(workspacePath, $"{targetRef}^{{commit}}", cancellationToken)
                ?? throw new InvalidOperationException("Git returned an invalid commit identifier.");

            if (targetCommitSha is not null && !string.Equals(normalizedCommit, targetCommitSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Requested revision checkout did not match.");

            return await PrepareWorktreeCoreAsync(
                repositoryId,
                workspaceRoot,
                workspacePath,
                branch,
                normalizedCommit,
                previousCommitSha,
                remote,
                gitContext,
                cancellationToken);
        }
        catch
        {
            if (isNewWorkspace)
                DeleteWorkspace(workspacePath);
            throw;
        }
    }

    internal async Task<WorkspaceSyncResult> PrepareLocalWorktreeAsync(
        Guid repositoryId,
        string repositoryPath,
        string branch,
        string targetCommitSha,
        string? previousCommitSha,
        CancellationToken cancellationToken)
    {
        if (targetCommitSha.Length != 40 || !targetCommitSha.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid revision SHA.", nameof(targetCommitSha));
        ValidateBranch(branch);

        var workspaceRoot = Path.GetFullPath(_settings.WorkspaceRoot);
        Directory.CreateDirectory(workspaceRoot);
        var fullRepositoryPath = Path.GetFullPath(repositoryPath);

        var gate = RentRepositoryLock(repositoryId);
        var lockTaken = false;
        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
            lockTaken = true;

            await using var distributedLock = await _repositoryLockProvider.AcquireAsync(
                repositoryId,
                TimeSpan.FromSeconds(_settings.GitCommandTimeoutSeconds),
                cancellationToken);

            var resolvedPrevious = previousCommitSha
                ?? await TryResolveCommitShaAsync(fullRepositoryPath, LastSyncedRefName, cancellationToken);
            var normalizedCommit = await TryResolveCommitShaAsync(fullRepositoryPath, $"{targetCommitSha}^{{commit}}", cancellationToken)
                ?? throw new InvalidOperationException("Git returned an invalid commit identifier.");
            if (!string.Equals(normalizedCommit, targetCommitSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Requested revision checkout did not match.");

            return await PrepareWorktreeCoreAsync(
                repositoryId,
                workspaceRoot,
                fullRepositoryPath,
                branch,
                normalizedCommit,
                resolvedPrevious,
                remote: null,
                gitContext: null,
                cancellationToken);
        }
        finally
        {
            if (lockTaken)
                gate.Semaphore.Release();
            ReturnRepositoryLock(repositoryId, gate);
        }
    }

    private async Task<WorkspaceSyncResult> PrepareWorktreeCoreAsync(
        Guid repositoryId,
        string workspaceRoot,
        string repositoryPath,
        string branch,
        string normalizedCommit,
        string? previousCommitSha,
        ValidatedRemote? remote,
        GitExecutionContext? gitContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(previousCommitSha))
        {
            previousCommitSha = await TryResolveCommitShaAsync(repositoryPath, $"{normalizedCommit}~1^{{commit}}", cancellationToken);
        }

        IReadOnlyList<string>? changedPaths = null;
        if (!string.IsNullOrWhiteSpace(previousCommitSha) &&
            !string.Equals(previousCommitSha, normalizedCommit, StringComparison.OrdinalIgnoreCase))
        {
            changedPaths = await ReadChangedPathsAsync(
                repositoryPath,
                previousCommitSha,
                normalizedCommit,
                cancellationToken);
        }

        var worktreeRoot = Path.GetFullPath(Path.Combine(workspaceRoot, ".worktrees", repositoryId.ToString("N")));
        EnsureChildPath(workspaceRoot, worktreeRoot);
        Directory.CreateDirectory(worktreeRoot);

        var worktreePath = Path.GetFullPath(Path.Combine(worktreeRoot, Guid.NewGuid().ToString("N")));
        EnsureChildPath(worktreeRoot, worktreePath);

        try
        {
            var baseWorktreeArgs = new[] { "-C", repositoryPath, "worktree", "add", "--detach", "--force", worktreePath, normalizedCommit };
            var worktreeArgs = remote is not null
                ? BuildNetworkArguments(remote, baseWorktreeArgs)
                : baseWorktreeArgs;
            await RunGitAsync(worktreeArgs, cancellationToken, worktreePath, gitContext);

            var checkedOutSha = await TryResolveCommitShaAsync(worktreePath, "HEAD", cancellationToken);
            if (!string.Equals(checkedOutSha, normalizedCommit, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Isolated worktree checkout did not match the expected commit.");

            var repositoryMetrics = EnsureRepositoryLimits(worktreePath, deleteOnViolation: false);

            try
            {
                await RunGitAsync(
                    new[] { "-C", repositoryPath, "update-ref", LastSyncedRefName, normalizedCommit },
                    cancellationToken);
            }
            catch
            {
                // Best-effort tracking ref for subsequent incremental diffs; worktree itself is already verified.
            }

            var lease = new WorktreeLease(this, repositoryId, repositoryPath, worktreePath);
            return new WorkspaceSyncResult(
                worktreePath,
                normalizedCommit,
                branch,
                repositoryMetrics.SizeBytes,
                previousCommitSha,
                changedPaths,
                lease);
        }
        catch
        {
            await RemoveWorktreeBestEffortAsync(repositoryPath, worktreePath);
            throw;
        }
    }

    private async Task<string?> TryResolveCommitShaAsync(string repositoryPath, string revision, CancellationToken cancellationToken)
    {
        try
        {
            var resolved = (await RunGitAsync(
                new[] { "-C", repositoryPath, "rev-parse", "--verify", "--quiet", revision },
                cancellationToken)).Trim();
            if (resolved.Length == 40 && resolved.All(Uri.IsHexDigit))
                return resolved.ToLowerInvariant();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Revision does not exist yet or is unreachable in a shallow clone.
        }

        return null;
    }

    internal async Task<IReadOnlyList<string>?> ReadChangedPathsAsync(
        string repositoryPath,
        string previousCommitSha,
        string currentCommitSha,
        CancellationToken cancellationToken,
        int? maximumPathsOverride = null,
        long? maximumBytesOverride = null)
    {
        var maximumPaths = maximumPathsOverride ?? Math.Max(_settings.MaxFiles * 2, 20_000);
        var maximumBytes = maximumBytesOverride ?? DefaultMaximumChangedPathsBytes;

        // --no-renames lists both old and new paths; -z emits raw NUL-delimited UTF-8 paths without quoting.
        var arguments = new[]
        {
            "-C", repositoryPath,
            "-c", "core.quotepath=false",
            "diff", "--name-only", "--no-renames", "-z",
            previousCommitSha, currentCommitSha
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.GitCommandTimeoutSeconds));
        using var process = new Process { StartInfo = CreateGitStartInfo(arguments) };

        _logger.LogInformation("Executing managed Git operation: {Operation}", GetOperationName(arguments));
        if (!process.Start())
            return null;

        var stderrTask = ReadBoundedAsync(
            process.StandardError,
            MaximumCapturedGitOutputCharacters,
            CancellationToken.None);

        try
        {
            var parsed = await ParseNullDelimitedChangedPathsAsync(
                process.StandardOutput.BaseStream,
                maximumPaths,
                maximumBytes,
                timeout.Token);

            if (parsed is null)
            {
                TryKill(process);
                await WaitForExitAfterKillAsync(process);
                _ = await stderrTask;
                _logger.LogWarning("Git diff output exceeded bounds or was ambiguous; falling back to full parse.");
                return null;
            }

            await process.WaitForExitAsync(timeout.Token);
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                _logger.LogWarning(
                    "Managed Git operation {Operation} failed with exit code {ExitCode}. Error category: {ErrorCategory}",
                    GetOperationName(arguments),
                    process.ExitCode,
                    ClassifyGitError(stderr));
                return null;
            }

            return parsed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            _ = await stderrTask;
            throw;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            _ = await stderrTask;
            _logger.LogWarning("Git diff operation timed out; falling back to full parse.");
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            _ = await stderrTask;
            return null;
        }
    }

    internal static async Task<IReadOnlyList<string>?> ParseNullDelimitedChangedPathsAsync(
        Stream stream,
        int maximumPaths,
        long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maximumPaths < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumPaths));
        if (maximumBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));

        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        var record = new List<byte>(256);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        long totalBytes = 0;

        try
        {
            while (true)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (bytesRead == 0)
                {
                    // Every record in `git diff -z` must end with a NUL terminator.
                    // Trailing non-empty bytes indicate truncated or incomplete output.
                    return record.Count == 0 ? result : null;
                }

                totalBytes += bytesRead;
                if (totalBytes > maximumBytes)
                    return null;

                for (var index = 0; index < bytesRead; index++)
                {
                    var b = buffer[index];
                    if (b != 0)
                    {
                        if (record.Count >= 4096)
                            return null;
                        record.Add(b);
                        continue;
                    }

                    // Empty record (e.g. consecutive NUL bytes) is malformed/ambiguous.
                    if (record.Count == 0)
                        return null;

                    string path;
                    try
                    {
                        path = strictUtf8.GetString(record.ToArray());
                    }
                    catch (DecoderFallbackException)
                    {
                        return null;
                    }
                    finally
                    {
                        record.Clear();
                    }

                    if (seen.Add(path))
                    {
                        if (result.Count >= maximumPaths)
                            return null;
                        result.Add(path);
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task ReleaseWorktreeAsync(Guid repositoryId, string repositoryPath, string worktreePath)
    {
        var gate = RentRepositoryLock(repositoryId);
        var lockTaken = false;
        try
        {
            await gate.Semaphore.WaitAsync(CancellationToken.None);
            lockTaken = true;
            await RemoveWorktreeBestEffortAsync(repositoryPath, worktreePath);
        }
        finally
        {
            if (lockTaken)
                gate.Semaphore.Release();
            ReturnRepositoryLock(repositoryId, gate);
        }
    }

    private async Task RemoveWorktreeBestEffortAsync(string repositoryPath, string worktreePath)
    {
        try
        {
            if (Directory.Exists(repositoryPath))
            {
                await RunGitAsync(
                    new[] { "-C", repositoryPath, "worktree", "remove", "--force", worktreePath },
                    CancellationToken.None);
            }
        }
        catch
        {
            // Fall through to filesystem cleanup and prune.
        }

        DeleteWorkspace(worktreePath);

        try
        {
            if (Directory.Exists(repositoryPath))
            {
                await RunGitAsync(
                    new[] { "-C", repositoryPath, "worktree", "prune" },
                    CancellationToken.None);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class WorktreeLease : IAsyncDisposable
    {
        private readonly GitWorkspaceService _service;
        private readonly Guid _repositoryId;
        private readonly string _repositoryPath;
        private readonly string _worktreePath;
        private int _disposed;

        public WorktreeLease(GitWorkspaceService service, Guid repositoryId, string repositoryPath, string worktreePath)
        {
            _service = service;
            _repositoryId = repositoryId;
            _repositoryPath = repositoryPath;
            _worktreePath = worktreePath;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return ValueTask.CompletedTask;

            return new ValueTask(_service.ReleaseWorktreeAsync(_repositoryId, _repositoryPath, _worktreePath));
        }
    }

    private async Task EnsureRemoteTreeLimitsAsync(
        string workspacePath,
        string treeish,
        bool checkBlobSizes,
        CancellationToken cancellationToken)
    {
        // On partial clones (--filter=blob:none), asking Git for `ls-tree -l` would lazily fetch
        // omitted blobs and defeat the pre-check, so stream NUL-delimited paths for file counts
        // while the 250ms workspace monitor enforces size live during checkout. On hosted clones
        // (where objects are already fetched locally), inspect exact blob sizes BEFORE checkout
        // unpacks files onto disk so oversized working trees are aborted pre-checkout.
        var arguments = checkBlobSizes
            ? new[] { "-C", workspacePath, "ls-tree", "-r", "-l", "-z", treeish }
            : new[] { "-C", workspacePath, "ls-tree", "-r", "-z", "--name-only", treeish };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.GitCommandTimeoutSeconds));
        using var process = new Process { StartInfo = CreateGitStartInfo(arguments) };

        _logger.LogInformation("Executing managed Git operation: {Operation}", GetOperationName(arguments));
        if (!process.Start())
            throw new InvalidOperationException("Unable to start the Git process.");

        var stderrTask = ReadBoundedAsync(
            process.StandardError,
            MaximumCapturedGitOutputCharacters,
            CancellationToken.None);

        try
        {
            string? violationMessage = null;
            if (checkBlobSizes)
            {
                violationMessage = await CheckLsTreeLongLimitsAsync(
                    process.StandardOutput.BaseStream,
                    _settings.MaxFiles,
                    _settings.MaxRepositoryBytes,
                    timeout.Token);
            }
            else if (await ExceedsNullDelimitedEntryLimitAsync(
                         process.StandardOutput.BaseStream,
                         _settings.MaxFiles,
                         timeout.Token))
            {
                violationMessage = "Repository exceeds the configured file-count limit.";
            }

            if (violationMessage is not null)
            {
                TryKill(process);
                await WaitForExitAfterKillAsync(process);
                _ = await stderrTask;
                DeleteWorkspace(workspacePath);
                throw new RepositoryLimitExceededException(violationMessage);
            }

            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            _ = await stderrTask;
            throw new TimeoutException("Git operation exceeded the configured timeout.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            _ = await stderrTask;
            throw;
        }

        var stderr = await stderrTask;
        if (process.ExitCode != 0)
        {
            _logger.LogWarning(
                "Managed Git operation {Operation} failed with exit code {ExitCode}. Error category: {ErrorCategory}",
                GetOperationName(arguments),
                process.ExitCode,
                ClassifyGitError(stderr));
            throw new InvalidOperationException($"Git operation failed with exit code {process.ExitCode}.");
        }
    }

    private async Task<string> RunGitAsync(
        IReadOnlyCollection<string> arguments,
        CancellationToken cancellationToken,
        string? monitoredWorkspacePath = null,
        GitExecutionContext? gitContext = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.GitCommandTimeoutSeconds));
        using var monitorStop = new CancellationTokenSource();
        using var process = new Process { StartInfo = CreateGitStartInfo(arguments, gitContext) };

        _logger.LogInformation("Executing managed Git operation: {Operation}", GetOperationName(arguments));
        if (!process.Start())
            throw new InvalidOperationException("Unable to start the Git process.");

        var stdoutTask = ReadBoundedAsync(
            process.StandardOutput,
            MaximumCapturedGitOutputCharacters,
            CancellationToken.None);
        var stderrTask = ReadBoundedAsync(
            process.StandardError,
            MaximumCapturedGitOutputCharacters,
            CancellationToken.None);
        var monitorTask = monitoredWorkspacePath is null
            ? Task.CompletedTask
            : MonitorRepositoryLimitsAsync(monitoredWorkspacePath, process, monitorStop.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            monitorStop.Cancel();
            await ObserveMonitorShutdownAsync(monitorTask, monitorStop.Token);
            _ = await stdoutTask;
            _ = await stderrTask;
            throw new TimeoutException("Git operation exceeded the configured timeout.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await WaitForExitAfterKillAsync(process);
            monitorStop.Cancel();
            await ObserveMonitorShutdownAsync(monitorTask, monitorStop.Token);
            _ = await stdoutTask;
            _ = await stderrTask;
            throw;
        }
        finally
        {
            monitorStop.Cancel();
        }

        await ObserveMonitorShutdownAsync(monitorTask, monitorStop.Token);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
        {
            _logger.LogWarning(
                "Managed Git operation {Operation} failed with exit code {ExitCode}. Error category: {ErrorCategory}",
                GetOperationName(arguments),
                process.ExitCode,
                ClassifyGitError(stderr));
            throw new InvalidOperationException($"Git operation failed with exit code {process.ExitCode}.");
        }

        return stdout;
    }

    private async Task MonitorRepositoryLimitsAsync(
        string workspacePath,
        Process process,
        CancellationToken cancellationToken)
    {
        var interval = InitialLimitMonitorInterval;
        while (!process.HasExited)
        {
            await Task.Delay(interval, cancellationToken);
            if (process.HasExited)
                return;

            if (Directory.Exists(workspacePath))
            {
                try
                {
                    _ = CalculateRepositoryMetrics(workspacePath);
                }
                catch (RepositoryLimitExceededException)
                {
                    TryKill(process);
                    await WaitForExitAfterKillAsync(process);
                    DeleteWorkspace(workspacePath);
                    throw;
                }
            }

            interval = GetNextLimitMonitorInterval(interval);
        }
    }

    internal static async Task<string?> CheckLsTreeLongLimitsAsync(
        Stream stream,
        int maximumEntries,
        long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        var record = new List<byte>(256);
        try
        {
            var entryCount = 0;
            long totalBytes = 0;
            while (true)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (bytesRead == 0)
                    return null;

                for (var index = 0; index < bytesRead; index++)
                {
                    var b = buffer[index];
                    if (b != 0)
                    {
                        if (record.Count < 4096)
                            record.Add(b);
                        continue;
                    }

                    entryCount++;
                    if (entryCount > maximumEntries)
                        return "Repository exceeds the configured file-count limit.";

                    // Format: "<mode> <type> <object> <size>\t<path>"
                    var line = Encoding.UTF8.GetString(record.ToArray());
                    record.Clear();
                    var tabIndex = line.IndexOf('\t');
                    if (tabIndex > 0)
                    {
                        var meta = line[..tabIndex].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (meta.Length >= 4 &&
                            string.Equals(meta[1], "blob", StringComparison.Ordinal) &&
                            long.TryParse(meta[3], out var blobSize) &&
                            blobSize > 0)
                        {
                            try
                            {
                                totalBytes = checked(totalBytes + blobSize);
                            }
                            catch (OverflowException)
                            {
                                return "Repository exceeds the configured processing size limit.";
                            }

                            if (totalBytes > maximumBytes)
                                return "Repository exceeds the configured processing size limit.";
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static ProcessStartInfo CreateGitStartInfo(
        IReadOnlyCollection<string> arguments,
        GitExecutionContext? gitContext = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ConfigureGitEnvironment(startInfo, gitContext);

        // Enforce defense-in-depth safety flags on every managed Git invocation:
        // disable hooks, symlinks, submodule recursion, and file:// protocol traversal.
        var nullDevice = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var flag in new[]
                 {
                     "-c", "core.symlinks=false",
                     "-c", $"core.hooksPath={nullDevice}",
                     "-c", "submodule.recurse=false",
                     "-c", "protocol.file.allow=never",
                     "-c", "fetch.fsckObjects=true",
                     "-c", "transfer.fsckObjects=true",
                     "-c", "advice.detachedHead=false"
                 })
        {
            startInfo.ArgumentList.Add(flag);
        }

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    internal static async Task<bool> ExceedsNullDelimitedEntryLimitAsync(
        Stream stream,
        int maximumEntries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maximumEntries < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));

        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var entryCount = 0;
            while (true)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (bytesRead == 0)
                    return false;

                for (var index = 0; index < bytesRead; index++)
                {
                    if (buffer[index] != 0)
                        continue;

                    entryCount++;
                    if (entryCount > maximumEntries)
                        return true;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static TimeSpan GetNextLimitMonitorInterval(TimeSpan current)
    {
        var nextSeconds = Math.Min(current.TotalSeconds * 2, MaximumLimitMonitorInterval.TotalSeconds);
        return TimeSpan.FromSeconds(nextSeconds);
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        int maximumCharacters,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<char>.Shared.Rent(4096);
        try
        {
            var builder = new StringBuilder(Math.Min(maximumCharacters, buffer.Length));
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read == 0)
                    return builder.ToString();

                var remaining = maximumCharacters - builder.Length;
                if (remaining > 0)
                    builder.Append(buffer, 0, Math.Min(read, remaining));
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    private static async Task ObserveMonitorShutdownAsync(Task monitorTask, CancellationToken monitorStopToken)
    {
        try
        {
            await monitorTask;
        }
        catch (OperationCanceledException) when (monitorStopToken.IsCancellationRequested)
        {
            // Normal monitor shutdown after the Git process exits or is terminated.
        }
    }

    private static async Task WaitForExitAfterKillAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // Process already exited or was never associated with a process handle.
        }
    }

    private async Task<ValidatedRemote> ValidateRemoteUrlAsync(
        string remoteUrl,
        CancellationToken cancellationToken)
    {
        var uri = ParseRemoteUri(remoteUrl);
        var trustedHost = _settings.AllowedRemoteHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken);
        }
        catch (SocketException exception)
        {
            throw new InvalidOperationException("The Git remote host could not be resolved.", exception);
        }

        var normalizedAddresses = addresses
            .Select(NormalizeAddress)
            .Distinct()
            .ToArray();
        if (normalizedAddresses.Length == 0)
            throw new InvalidOperationException("The Git remote host could not be resolved.");

        if (!trustedHost && !_settings.AllowPrivateNetworkRemotes && normalizedAddresses.Any(IsRestrictedAddress))
            throw new InvalidOperationException("Private-network Git remotes are disabled.");

        var selectedAddress = normalizedAddresses
            .OrderBy(static address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(static address => address.ToString(), StringComparer.Ordinal)
            .First();

        return new ValidatedRemote(uri, selectedAddress);
    }

    private static Uri ParseRemoteUri(string remoteUrl)
    {
        if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Only absolute HTTPS Git URLs are supported for linked repositories.", nameof(remoteUrl));
        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            throw new ArgumentException("Git URLs must not contain embedded credentials.", nameof(remoteUrl));
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Git URLs must not contain query strings or fragments.", nameof(remoteUrl));

        return uri;
    }

    private static IReadOnlyCollection<string> BuildNetworkArguments(
        ValidatedRemote remote,
        params string[] operationArguments)
    {
        var arguments = new List<string>
        {
            "-c", "credential.helper=",
            "-c", "http.followRedirects=false",
            "-c", "http.proxy=",
            "-c", $"http.curloptResolve={remote.CurlResolveEntry}"
        };
        arguments.AddRange(operationArguments);
        return arguments;
    }

    private string ResolveHostedCloneUrl(string cloneUrl)
    {
        if (_forgejoSettings is not { Enabled: true, HasSafeEndpoints: true })
            throw new InvalidOperationException("Hosted Forgejo repository integration is not configured.");

        if (!Uri.TryCreate(cloneUrl, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("Hosted Git URL is invalid or contains disallowed components.", nameof(cloneUrl));
        }

        var baseUri = new Uri(_forgejoSettings.BaseUrl, UriKind.Absolute);
        var publicUri = new Uri(_forgejoSettings.PublicUrl, UriKind.Absolute);

        static bool MatchesAuthority(Uri left, Uri right) =>
            string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase) &&
            left.Port == right.Port;

        if (!MatchesAuthority(uri, publicUri) && !MatchesAuthority(uri, baseUri))
            throw new ArgumentException("Hosted Git URL does not match the configured Forgejo endpoint.", nameof(cloneUrl));

        var builder = new UriBuilder(baseUri)
        {
            Path = uri.AbsolutePath,
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri.ToString();
    }

    private async Task<ValidatedRemote> ValidateHostedRemoteUrlAsync(
        string internalRemoteUrl,
        CancellationToken cancellationToken)
    {
        if (_forgejoSettings is not { Enabled: true, HasSafeEndpoints: true })
            throw new InvalidOperationException("Hosted Forgejo repository integration is not configured.");

        if (!Uri.TryCreate(internalRemoteUrl, UriKind.Absolute, out var uri))
            throw new ArgumentException("Invalid hosted Git remote URL.", nameof(internalRemoteUrl));

        var baseUri = new Uri(_forgejoSettings.BaseUrl, UriKind.Absolute);
        if (!string.Equals(uri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != baseUri.Port)
        {
            throw new ArgumentException("Hosted remote URL must target the configured Forgejo BaseUrl.", nameof(internalRemoteUrl));
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !_forgejoSettings.AllowLocalHttp)
            throw new ArgumentException("HTTP hosted Git remotes require Forgejo:AllowLocalHttp.", nameof(internalRemoteUrl));

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken);
        }
        catch (SocketException exception)
        {
            throw new InvalidOperationException("The hosted Forgejo host could not be resolved.", exception);
        }

        var selectedAddress = addresses
            .Select(NormalizeAddress)
            .Distinct()
            .OrderBy(static address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(static address => address.ToString(), StringComparer.Ordinal)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("The hosted Forgejo host could not be resolved.");

        return new ValidatedRemote(uri, selectedAddress);
    }

    private static void ConfigureGitEnvironment(ProcessStartInfo startInfo, GitExecutionContext? gitContext = null)
    {
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        startInfo.Environment["GIT_PROTOCOL_FROM_USER"] = "0";
        startInfo.Environment["GIT_ALLOW_PROTOCOL"] = gitContext?.AllowHttp == true ? "https:http" : "https";

        if (!string.IsNullOrWhiteSpace(gitContext?.AuthHeader))
        {
            startInfo.Environment["GIT_CONFIG_COUNT"] = "1";
            startInfo.Environment["GIT_CONFIG_KEY_0"] = "http.extraHeader";
            startInfo.Environment["GIT_CONFIG_VALUE_0"] = gitContext.AuthHeader;
        }

        foreach (var variable in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
            startInfo.Environment.Remove(variable);
    }

    internal static bool IsRestrictedAddress(IPAddress address)
    {
        address = NormalizeAddress(address);
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 0 ||
                   bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0) ||
                   (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 2) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 198 && bytes[1] is 18 or 19) ||
                   (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) ||
                   (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113) ||
                   bytes[0] >= 224;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            return address.IsIPv6LinkLocal ||
                   address.IsIPv6Multicast ||
                   (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0xc0) ||
                   address.Equals(IPAddress.IPv6Loopback) ||
                   (bytes[0] & 0xfe) == 0xfc ||
                   (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8);
        }

        return true;
    }

    private static IPAddress NormalizeAddress(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static void ValidateBranch(string branch)
    {
        if (string.IsNullOrWhiteSpace(branch) ||
            branch.Length > 150 ||
            branch.StartsWith("-", StringComparison.Ordinal) ||
            branch.StartsWith("/", StringComparison.Ordinal) ||
            branch.EndsWith("/", StringComparison.Ordinal) ||
            branch.EndsWith(".", StringComparison.Ordinal) ||
            branch.Contains("..", StringComparison.Ordinal) ||
            branch.Contains("@{", StringComparison.Ordinal) ||
            branch.Contains("//", StringComparison.Ordinal) ||
            branch.Any(static character => char.IsControl(character) || character is ' ' or '~' or '^' or ':' or '?' or '*' or '[' or '\\'))
        {
            throw new ArgumentException("Branch name is not a safe Git branch reference.", nameof(branch));
        }
    }

    private static string ClassifyGitError(string stderr)
    {
        if (stderr.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("could not read Username", StringComparison.OrdinalIgnoreCase))
            return "authentication";
        if (stderr.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("Remote branch", StringComparison.OrdinalIgnoreCase))
            return "not_found";
        return "git_failure";
    }

    private static string GetOperationName(IReadOnlyCollection<string> arguments)
        => arguments.FirstOrDefault(argument => argument is "clone" or "fetch" or "checkout" or "reset" or "clean" or "rev-parse" or "remote" or "diff" or "worktree" or "update-ref")
           ?? "git";

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Process already exited.
        }
    }

    private static void EnsureChildPath(string root, string candidate)
    {
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!candidate.StartsWith(normalizedRoot, comparison))
            throw new InvalidOperationException("Workspace path escaped the configured root.");
    }

    private RepositoryMetrics EnsureRepositoryLimits(string workspacePath, bool deleteOnViolation)
    {
        try
        {
            return CalculateRepositoryMetrics(workspacePath);
        }
        catch (RepositoryLimitExceededException)
        {
            if (deleteOnViolation)
                DeleteWorkspace(workspacePath);
            throw;
        }
    }

    private RepositoryMetrics CalculateRepositoryMetrics(string path)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        long sizeBytes = 0;
        var fileCount = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", options))
        {
            fileCount++;
            if (fileCount > _settings.MaxFiles)
                throw new RepositoryLimitExceededException("Repository exceeds the configured file-count limit.");

            try
            {
                sizeBytes = checked(sizeBytes + new FileInfo(file).Length);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch (OverflowException)
            {
                throw new RepositoryLimitExceededException("Repository exceeds the configured processing size limit.");
            }

            if (sizeBytes > _settings.MaxRepositoryBytes)
                throw new RepositoryLimitExceededException("Repository exceeds the configured processing size limit.");
        }

        return new RepositoryMetrics(sizeBytes, fileCount);
    }

    private static void DeleteWorkspace(string workspacePath)
    {
        if (!Directory.Exists(workspacePath))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(workspacePath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            Directory.Delete(workspacePath, recursive: true);
        }
        catch (IOException)
        {
            // Cleanup is best effort; the processing error is preserved.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup is best effort; the processing error is preserved.
        }
    }

    private sealed record ValidatedRemote(Uri Uri, IPAddress Address)
    {
        private int Port => Uri.IsDefaultPort ? 443 : Uri.Port;
        private string AddressText => Address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{Address}]"
            : Address.ToString();

        public string CurlResolveEntry => $"{Uri.IdnHost}:{Port}:{AddressText}";
    }

    private sealed record RepositoryMetrics(long SizeBytes, int FileCount);

    private sealed class RepositoryLimitExceededException : InvalidOperationException
    {
        public RepositoryLimitExceededException(string message) : base(message) { }
    }

    private sealed class RepositoryLockEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int ReferenceCount { get; set; }
    }
}
