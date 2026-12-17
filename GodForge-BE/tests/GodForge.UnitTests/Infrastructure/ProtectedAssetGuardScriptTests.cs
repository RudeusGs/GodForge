using System.Diagnostics;
using System.Text;
using GodForge.Infrastructure.HostedGit;
using Xunit;

namespace GodForge.UnitTests.Infrastructure;

/// <summary>
/// Verifies the server-side protected-asset push guard that GodForge installs into a
/// hosted repository's <c>hooks/pre-receive.d</c> directory.
///
/// The tests execute the generated script against a REAL Git repository so the
/// enforcement decision is proven by observed Git behaviour, not by string matching on
/// the generated source. They are skipped when Git or a POSIX shell is unavailable
/// (Windows without WSL/Git Bash), because the guard is a POSIX shell script that only
/// ever runs on the Git server host.
/// </summary>
public sealed class ProtectedAssetGuardScriptTests
{
    [Fact]
    public void ScriptIsSelfContainedAndNetworkFree()
    {
        var script = ProtectedAssetGuardScript.Build(["assets/**"], ["png"], [], ".godforge/assets.json");

        // The guard must never reach the network and must never evaluate repository
        // content as code.
        Assert.DoesNotContain("curl", script, StringComparison.Ordinal);
        Assert.DoesNotContain("wget", script, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", script, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", script, StringComparison.Ordinal);
        Assert.DoesNotContain("eval ", script, StringComparison.Ordinal);
        Assert.DoesNotContain("source ", script, StringComparison.Ordinal);

        // It must inspect the FULL pushed object range, not only the branch tip tree.
        Assert.Contains("git rev-list --objects", script, StringComparison.Ordinal);
        Assert.Contains("--not --all", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptRejectsTheWholePushWhenAnyProtectedPathIsIntroduced()
    {
        if (!ShellAvailable()) return;
        using var repository = TestRepository.Create();
        repository.Write("assets/hero.png", "raw protected bytes");
        repository.Commit("add protected asset");

        var script = ProtectedAssetGuardScript.Build(["assets/**"], [], [], ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/main");

        Assert.False(result.ExitCode == 0, "The push containing a protected asset must be rejected.");
        Assert.Contains("protected asset", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScriptAcceptsAPushWithoutProtectedPaths()
    {
        if (!ShellAvailable()) return;
        using var repository = TestRepository.Create();
        repository.Write("src/main.tscn", "[node name=\"Root\"]");
        repository.Commit("add source");

        var script = ProtectedAssetGuardScript.Build(["assets/**"], [], [], ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/main");

        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public void ScriptRejectsAnIntermediateCommitThatIsDeletedInTheSamePush()
    {
        if (!ShellAvailable()) return;
        // This is the exact gap that Forgejo's native `protected_file_patterns` leaves
        // open: the branch TIP does not contain the protected file, but the blob is
        // reachable in history.
        using var repository = TestRepository.Create();
        var baseCommit = repository.HeadCommit();
        repository.Write("assets/hero.png", "raw protected bytes");
        repository.Commit("leak protected asset");
        repository.Delete("assets/hero.png");
        var tipCommit = repository.Commit("delete protected asset");

        var script = ProtectedAssetGuardScript.Build(["assets/**"], [], [], ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/main", baseCommit, tipCommit);

        Assert.False(result.ExitCode == 0, "An intermediate protected commit must still be rejected.");
    }

    [Fact]
    public void ScriptHonoursExplicitExclusions()
    {
        if (!ShellAvailable()) return;
        using var repository = TestRepository.Create();
        repository.Write("docs/diagram.png", "public documentation image");
        repository.Commit("add docs image");

        var script = ProtectedAssetGuardScript.Build(["assets/**"], ["png"], ["docs/**"], ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/main");

        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public void ScriptRejectsAPushThatReferencesAProtectedPathFromTheManifest()
    {
        if (!ShellAvailable()) return;
        using var repository = TestRepository.Create();
        repository.Write(
            ".godforge/assets.json",
            "{\"schemaVersion\":1,\"assets\":[{\"path\":\"assets/hero.png\"}]}");
        repository.Commit("add manifest");

        var script = ProtectedAssetGuardScript.Build(["assets/**"], [], [], ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/main");

        Assert.False(result.ExitCode == 0, "A manifest referencing a protected path must be rejected.");
    }

    [Fact]
    public void ScriptNamesTheOffendingFileAndNotTheContainingDirectory()
    {
        if (!ShellAvailable()) return;
        // `git rev-list --objects` reports TREE objects with their directory path.
        // A pattern such as "assets/**" matches that tree entry, so the guard must
        // evaluate only blobs. Otherwise the operator is told that the directory
        // "assets" is protected instead of the file that actually leaked.
        using var repository = TestRepository.Create();
        repository.Write("assets/hero.png", "raw protected bytes");
        repository.Commit("add protected asset");

        var script = ProtectedAssetGuardScript.Build(["assets/**"], [], [], ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/main");

        Assert.False(result.ExitCode == 0);
        Assert.Contains("assets/hero.png", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'assets' is a protected asset", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptRejectsDuplicateBlobCopiedFromExcludedPathIntoProtectedPath()
    {
        if (!ShellAvailable()) return;
        // Security regression D-011: when an identical blob already exists under an
        // excluded path, Git deduplicates the object SHA so `git rev-list --objects`
        // omits it. Checking added/modified/copied/renamed paths closes the bypass.
        using var repository = TestRepository.Create();
        const string sharedBytes = "identical binary texture payload";
        repository.Write("assets/textures/public_icon.png", sharedBytes);
        var baseWithExcluded = repository.Commit("seed excluded texture");
        repository.SetBaseCommit(baseWithExcluded);

        repository.Write("assets/protected/confidential_boss.png", sharedBytes);
        var pushedTip = repository.Commit("copy identical blob into protected path");

        var script = ProtectedAssetGuardScript.Build(
            ["assets/protected/**"],
            ["png"],
            ["assets/textures/**"],
            ".godforge/assets.json");
        var result = repository.RunPreReceive(script, "refs/heads/feature/copy-bypass", null, pushedTip);

        Assert.False(result.ExitCode == 0, "Copying an existing blob into a protected path must be rejected.");
        Assert.Contains("assets/protected/confidential_boss.png", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptNeutralizesHeredocDelimiterInjectionInPatterns()
    {
        var script = ProtectedAssetGuardScript.Build(
            ["GODFORGE_PATTERNS_EOF", "echo INJECTED", "assets/**"],
            [],
            [],
            ".godforge/assets.json");

        Assert.Contains("<<'GODFORGE_PATTERNS_EOF_0001'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("<<'GODFORGE_PATTERNS_EOF'\n", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptEnforcesBraceExpansionLastAlternativeAndTrailingSlashDirectories()
    {
        if (!ShellAvailable()) return;
        using var repoBrace = TestRepository.Create();
        repoBrace.Write("textures/boss.jpg", "raw protected bytes");
        repoBrace.Commit("add jpg");
        var braceScript = ProtectedAssetGuardScript.Build(["*.{png,jpg}"], [], [], ".godforge/assets.json");
        var braceResult = repoBrace.RunPreReceive(braceScript, "refs/heads/main");
        Assert.False(braceResult.ExitCode == 0, "Last alternative in brace pattern *.{png,jpg} must be rejected.");

        using var repoDir = TestRepository.Create();
        repoDir.Write("protected_art/hero.png", "raw protected bytes");
        repoDir.Commit("add protected dir file");
        var dirScript = ProtectedAssetGuardScript.Build(["protected_art/"], [], [], ".godforge/assets.json");
        var dirResult = repoDir.RunPreReceive(dirScript, "refs/heads/main");
        Assert.False(dirResult.ExitCode == 0, "Trailing-slash directory pattern protected_art/ must be rejected.");
    }

    private sealed record ProcessResult(int ExitCode, string Output);

    /// <summary>
    /// A throwaway Git repository that can execute the generated guard against a
    /// simulated push.
    /// </summary>
    private sealed class TestRepository : IDisposable
    {
        private readonly string _root;

        /// <summary>The commit the server-side branch is rewound to before a push.</summary>
        private string _baseCommit = "0000000000000000000000000000000000000000";

        private TestRepository(string root) => _root = root;

        public static TestRepository Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "godforge-guard-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var repository = new TestRepository(root);
            repository.Run("init", "--initial-branch=main");
            repository.Run("config", "user.email", "guard@test.local");
            repository.Run("config", "user.name", "Guard Test");
            repository.Run("config", "commit.gpgsign", "false");

            // Seed the repository with an empty commit so the server-side branch
            // exists. Every commit made afterwards is the content of a simulated push.
            repository.Write(".gitkeep", string.Empty);
            repository.Run("add", "-A");
            repository.Run("commit", "-m", "initial", "--no-gpg-sign");
            repository._baseCommit = repository.Run("rev-parse", "HEAD").Output.Trim();
            return repository;
        }

        public string Write(string relativePath, string content)
        {
            var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, new UTF8Encoding(false));
            return full;
        }

        public void Delete(string relativePath)
        {
            var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full)) File.Delete(full);
        }

        public string Commit(string message)
        {
            Run("add", "-A");
            Run("commit", "-m", message, "--no-gpg-sign");
            return Run("rev-parse", "HEAD").Output.Trim();
        }

        /// <summary>
        /// Executes the guard exactly the way Forgejo does: as a <c>pre-receive</c>
        /// hook reading <c>old new ref</c> lines from standard input.
        ///
        /// The simulated push is staged exactly like a real one. The branch that
        /// already exists on the server is rewound to the pre-push state, so the
        /// incoming commits are NOT reachable from any ref. This matters because the
        /// guard inspects the objects a push introduces: a repository whose branch
        /// already pointed at the new tip would legitimately introduce nothing.
        /// </summary>
        public ProcessResult RunPreReceive(string script, string refName, string? oldCommit = null, string? newCommit = null)
        {
            var hookPath = Path.Combine(_root, "pre-receive-test.sh");
            File.WriteAllText(hookPath, script, new UTF8Encoding(false));

            var @new = newCommit ?? Run("rev-parse", "HEAD").Output.Trim();
            var old = oldCommit ?? "0000000000000000000000000000000000000000";

            // Rewind the server-side branch to the pre-push state so the incoming
            // commits are reachable only through the pushed tip.
            Run("update-ref", "refs/heads/main", _baseCommit);

            var input = $"{old} {@new} {refName}\n";

            var startInfo = new ProcessStartInfo(ResolveShell()!)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = _root,
            };
            startInfo.ArgumentList.Add(hookPath);
            // The repository is a non-bare repository whose working tree is the project
            // root, so the guard runs against it directly. No GIT_DIR is set: Git
            // discovers the repository from the working directory, which is portable
            // across platforms (a Windows-style absolute path is not valid inside the
            // POSIX shell).

            using var process = Process.Start(startInfo)!;
            process.StandardInput.Write(input);
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(60_000);

            return new ProcessResult(process.ExitCode, stdout + stderr);
        }

        public string HeadCommit() => Run("rev-parse", "HEAD").Output.Trim();

        public void SetBaseCommit(string commit) => _baseCommit = commit;

        private (int ExitCode, string Output) Run(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = _root,
            };
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(60_000);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {stdout}{stderr}");
            return (process.ExitCode, stdout);
        }

        public void Dispose()
        {
            try
            {
                // Git object files are marked read-only. Clear that before deleting so
                // the temporary repository is always cleaned up, on every platform.
                foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var attributes = File.GetAttributes(file);
                        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                    }
                    catch (UnauthorizedAccessException) { /* best effort */ }
                    catch (IOException) { /* best effort */ }
                }
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException) { /* best effort cleanup */ }
            catch (UnauthorizedAccessException) { /* best effort cleanup */ }
        }
    }

    private static bool ShellAvailable() => ResolveShell() is not null;

    /// <summary>
    /// Resolves Bash, the interpreter selected by the generated hook shebang.
    /// </summary>
    private static string? ResolveShell()
    {
        if (!OperatingSystem.IsWindows())
            return File.Exists("/bin/bash") ? "/bin/bash" : null;

        foreach (var candidate in new[]
        {
            @"C:\Program Files\Git\bin\bash.exe",
            @"C:\Program Files\Git\usr\bin\bash.exe",
            @"C:\Program Files (x86)\Git\bin\bash.exe",
        })
        {
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}
