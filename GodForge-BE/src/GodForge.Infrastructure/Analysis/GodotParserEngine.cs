using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Analysis;

public sealed class GodotParserEngine(IOptions<RepositoryProcessingSettings> settings) : IGodotParserEngine
{
    public const string CurrentParserVersion = "1.0.0";

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", "dist", "build", "vendor", ".cache"
    };

    private static readonly HashSet<string> GeneratedCacheDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".godot", ".import"
    };

    private static readonly HashSet<string> DangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".so", ".dylib", ".bat", ".cmd", ".ps1", ".sh", ".msi", ".com"
    };

    private static readonly Dictionary<string, (string AssetType, string MimeType)> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = ("texture", "image/png"),
        [".jpg"] = ("texture", "image/jpeg"),
        [".jpeg"] = ("texture", "image/jpeg"),
        [".webp"] = ("texture", "image/webp"),
        [".svg"] = ("texture", "image/svg+xml"),
        [".bmp"] = ("texture", "image/bmp"),
        [".tga"] = ("texture", "image/x-tga"),
        [".exr"] = ("texture", "image/x-exr"),
        [".wav"] = ("audio", "audio/wav"),
        [".ogg"] = ("audio", "audio/ogg"),
        [".mp3"] = ("audio", "audio/mpeg"),
        [".glb"] = ("model", "model/gltf-binary"),
        [".gltf"] = ("model", "model/gltf+json"),
        [".obj"] = ("model", "model/obj"),
        [".fbx"] = ("model", "application/octet-stream"),
        [".ttf"] = ("font", "font/ttf"),
        [".otf"] = ("font", "font/otf"),
        [".woff2"] = ("font", "font/woff2"),
        [".gdshader"] = ("shader", "text/plain"),
        [".shader"] = ("shader", "text/plain")
    };

    private static readonly Regex GdSceneHeaderRegex = new(
        @"^\[gd_scene(?<attrs>[^\]]*)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex GdResourceHeaderRegex = new(
        @"^\[gd_resource(?<attrs>[^\]]*)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ExtResourceRegex = new(
        @"^\[ext_resource(?<attrs>[^\]]*)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex NodeHeaderRegex = new(
        @"^\[node(?<attrs>[^\]]*)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ConnectionHeaderRegex = new(
        @"^\[connection(?<attrs>[^\]]*)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex AttrRegex = new(
        @"(?<key>[a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""(?<str>[^""]*)""|ExtResource\(\s*""?(?<ext>[^""\)\s]+)""?\s*\)|\[(?<arr>[^\]]*)\]|(?<num>-?\d+))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PropExtResourceRegex = new(
        @"ExtResource\(\s*""?(?<id>[^""\)\s]+)""?\s*\)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ScriptRefRegex = new(
        @"(?<op>extends|preload|load)\s*\(?\s*""(?<path>res://[^""]+)""", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex SecretPatternRegex = new(
        @"(?:AKIA[0-9A-Z]{16}|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----|ghp_[A-Za-z0-9]{36}|AIza[0-9A-Za-z\-_]{35}|(?:api_key|secret_key|password|access_token)\s*=\s*""[^""\s]{12,}"")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly RepositoryProcessingSettings _settings = settings.Value;

    public async Task<GodotParseResult> ParseWorkspaceAsync(string workspacePath, CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Repository workspace does not exist.");

        var diagnostics = new List<ParsedDiagnostic>();
        var scenes = new List<ParsedScene>();
        var scripts = new List<ParsedScript>();
        var resources = new List<ParsedResource>();
        var assets = new List<ParsedAsset>();
        var dependencies = new List<ParsedDependency>();

        var safeFiles = new List<string>();
        var generatedCacheDetected = false;
        var symlinkEscapeDetected = false;

        // Walk safely without following reparse points / symlinks
        var dirStack = new Stack<string>();
        dirStack.Push(root);
        while (dirStack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = dirStack.Pop();
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(currentDir).OrderBy(d => d, StringComparer.Ordinal); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var dir in subDirs)
            {
                var name = Path.GetFileName(dir);
                if (IgnoredDirectories.Contains(name)) continue;
                var dirInfo = new DirectoryInfo(dir);
                if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0 || dirInfo.LinkTarget is not null)
                {
                    symlinkEscapeDetected = true;
                    diagnostics.Add(new(ToRelative(root, dir), "critical", "GODOT_SYMLINK_ESCAPE", "Symbolic link directory rejected for workspace safety.", null, null));
                    continue;
                }
                if (GeneratedCacheDirectories.Contains(name))
                {
                    generatedCacheDetected = true;
                    continue;
                }
                dirStack.Push(dir);
            }

            IEnumerable<string> filesInDir;
            try { filesInDir = Directory.EnumerateFiles(currentDir).OrderBy(f => f, StringComparer.Ordinal); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var file in filesInDir)
            {
                var fileInfo = new FileInfo(file);
                if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 || fileInfo.LinkTarget is not null)
                {
                    symlinkEscapeDetected = true;
                    diagnostics.Add(new(ToRelative(root, file), "critical", "GODOT_SYMLINK_ESCAPE", "Symbolic link file rejected for workspace safety.", null, null));
                    continue;
                }
                safeFiles.Add(file);
            }
        }

        if (generatedCacheDetected)
        {
            diagnostics.Add(new(".godot", "info", "GODOT_GENERATED_CACHE_COMMITTED", "Generated Godot cache directories (.godot or .import) appear committed in the repository.", null, null));
        }

        safeFiles.Sort((a, b) => string.CompareOrdinal(ToRelative(root, a), ToRelative(root, b)));
        if (safeFiles.Count > _settings.MaxFiles)
        {
            diagnostics.Add(new("", "warning", "REPOSITORY_FILE_LIMIT_EXCEEDED", $"Repository exceeds configured file limit ({_settings.MaxFiles}).", null, null));
            safeFiles = safeFiles.Take(_settings.MaxFiles).ToList();
        }

        long totalBytes = 0;
        var existingRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileHashes = new List<string>(safeFiles.Count);

        foreach (var file in safeFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rel = ToRelative(root, file);
            existingRelPaths.Add(rel);
            var info = new FileInfo(file);
            totalBytes += info.Length;
            var ext = Path.GetExtension(file);
            if (DangerousExtensions.Contains(ext))
            {
                diagnostics.Add(new(rel, "warning", "GODOT_DANGEROUS_FILE", $"Executable or native binary file detected ({ext}). Untrusted binaries are never executed.", null, null));
            }
        }

        if (totalBytes > _settings.MaxRepositoryBytes)
        {
            diagnostics.Add(new("", "critical", "REPOSITORY_SIZE_LIMIT_EXCEEDED", "Repository exceeds configured processing size limit.", null, null));
        }

        // 1. Parse project.godot
        var projectGodotPath = Path.Combine(root, "project.godot");
        var hasProjectGodot = File.Exists(projectGodotPath);
        string? projectName = null;
        string? godotVersion = null;
        string? mainScene = null;

        if (!hasProjectGodot)
        {
            diagnostics.Add(new("project.godot", "critical", "GODOT_PROJECT_FILE_MISSING", "project.godot was not found at the repository root.", null, null));
        }
        else
        {
            try
            {
                var content = await ReadBoundedTextAsync(projectGodotPath, _settings.MaxTextFileBytes, cancellationToken);
                var hash = ComputeSha256(content);
                fileHashes.Add($"project.godot:{hash}");
                ParseProjectGodot(content, out projectName, out godotVersion, out mainScene, diagnostics);
                if (!string.IsNullOrWhiteSpace(mainScene) && mainScene.StartsWith("res://", StringComparison.Ordinal))
                {
                    var relMain = mainScene["res://".Length..];
                    var exists = IsSafeRelativePath(root, relMain) && existingRelPaths.Contains(relMain);
                    dependencies.Add(new("project", "res://project.godot", "scene", mainScene, "main_scene", !exists));
                    if (!exists)
                    {
                        diagnostics.Add(new("project.godot", "critical", "GODOT_RESOURCE_MISSING", $"Configured main scene does not exist: {mainScene}", null, null));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                diagnostics.Add(new("project.godot", "critical", "GODOT_PROJECT_FILE_INVALID", "Could not read project.godot.", null, null));
            }
        }

        // 2. Parse each file by type in canonical order
        var importFiles = safeFiles
            .Where(f => f.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => ToRelative(root, f), f => f, StringComparer.OrdinalIgnoreCase);

        foreach (var file in safeFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rel = ToRelative(root, file);
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (rel.Equals("project.godot", StringComparison.OrdinalIgnoreCase) || ext == ".import") continue;

            var info = new FileInfo(file);
            if (ext == ".tscn")
            {
                if (info.Length > 1024 * 1024)
                    diagnostics.Add(new(rel, "warning", "GODOT_SCENE_OVERSIZED", "Scene file exceeds 1 MiB and may be difficult to review or maintain.", null, null));
                if (info.Length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Scene file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                fileHashes.Add($"{rel}:{hash}");
                ScanSecrets(rel, text, diagnostics);
                var parsed = ParseTscn(root, rel, text, hash, existingRelPaths, dependencies, diagnostics);
                if (parsed is not null) scenes.Add(parsed);
            }
            else if (ext == ".tres")
            {
                if (info.Length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Resource file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                fileHashes.Add($"{rel}:{hash}");
                ScanSecrets(rel, text, diagnostics);
                resources.Add(ParseTres(root, rel, text, hash, existingRelPaths, dependencies, diagnostics));
            }
            else if (ext is ".gd" or ".cs")
            {
                if (info.Length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Script file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                fileHashes.Add($"{rel}:{hash}");
                ScanSecrets(rel, text, diagnostics);
                scripts.Add(ParseScript(root, rel, ext, text, hash, existingRelPaths, dependencies, diagnostics));
            }
            else if (AssetExtensions.TryGetValue(ext, out var assetMeta))
            {
                var hash = await ComputeFileSha256Async(file, cancellationToken);
                fileHashes.Add($"{rel}:{hash}");
                if (ext is ".gdshader" or ".shader" && info.Length <= _settings.MaxTextFileBytes)
                {
                    var shaderText = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                    if (shaderText is not null)
                    {
                        ScanSecrets(rel, shaderText, diagnostics);
                        resources.Add(ParseShaderResource(rel, shaderText, hash));
                    }
                }
                ParsedAssetImport? importMeta = null;
                if (importFiles.TryGetValue($"{rel}.import", out var importFilePath))
                {
                    var importText = await TryReadTextAsync(importFilePath, $"{rel}.import", diagnostics, cancellationToken);
                    if (importText is not null) importMeta = ParseImportFile(importText);
                }
                assets.Add(new ParsedAsset(rel, Path.GetFileName(file), assetMeta.AssetType, info.Length, assetMeta.MimeType, hash, importMeta));
            }
            else if (ext is ".cfg" or ".json" or ".env" or ".ini" or ".txt" or ".md" && info.Length <= _settings.MaxTextFileBytes)
            {
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is not null)
                {
                    fileHashes.Add($"{rel}:{ComputeSha256(text)}");
                    ScanSecrets(rel, text, diagnostics);
                }
            }
        }

        if (hasProjectGodot && scenes.Count == 0)
        {
            diagnostics.Add(new("", "warning", "GODOT_SCENE_NOT_FOUND", "No .tscn scenes were found in the repository.", null, null));
        }

        // Canonical ordering
        var orderedScenes = scenes.OrderBy(s => s.FilePath, StringComparer.Ordinal).ToList();
        var orderedScripts = scripts.OrderBy(s => s.FilePath, StringComparer.Ordinal).ToList();
        var orderedResources = resources.OrderBy(r => r.FilePath, StringComparer.Ordinal).ToList();
        var orderedAssets = assets.OrderBy(a => a.FilePath, StringComparer.Ordinal).ToList();
        var orderedDeps = dependencies
            .DistinctBy(d => $"{d.SourcePath}|{d.TargetPath}|{d.Relation}", StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d.SourcePath, StringComparer.Ordinal)
            .ThenBy(d => d.TargetPath, StringComparer.Ordinal)
            .ThenBy(d => d.Relation, StringComparer.Ordinal)
            .ToList();
        var orderedDiags = diagnostics
            .DistinctBy(d => $"{d.Code}|{d.FilePath}|{d.Line}|{d.Message}", StringComparer.Ordinal)
            .OrderBy(d => d.FilePath, StringComparer.Ordinal)
            .ThenBy(d => d.Code, StringComparer.Ordinal)
            .ThenBy(d => d.Line ?? 0)
            .ToList();

        fileHashes.Sort(StringComparer.Ordinal);
        var inputHash = ComputeSha256(string.Join("\n", fileHashes));

        var validationStatus = !hasProjectGodot || totalBytes > _settings.MaxRepositoryBytes
            ? "invalid"
            : symlinkEscapeDetected || orderedDiags.Any(d => d.Code is "GODOT_SECRET_DETECTED" or "GODOT_RESOURCE_PATH_INVALID")
                ? "suspicious"
                : orderedDiags.Any(d => d.Severity is "critical" or "warning")
                    ? "warning"
                    : "valid";

        return new GodotParseResult(
            CurrentParserVersion,
            validationStatus,
            hasProjectGodot,
            projectName,
            godotVersion,
            mainScene,
            inputHash,
            safeFiles.Count,
            totalBytes,
            orderedScenes,
            orderedScripts,
            orderedResources,
            orderedAssets,
            orderedDeps,
            orderedDiags);
    }

    public async Task<IncrementalParseResult> ParseIncrementalAsync(
        string workspacePath,
        IReadOnlySet<string> changedRelativePaths,
        GodotParseResult? previousResult,
        CancellationToken cancellationToken = default)
    {
        // Safe fallback to full analysis when baseline is absent, parser version changed,
        // project.godot changed, or previous result had workspace-level anomalies/limits.
        if (previousResult is null ||
            !string.Equals(previousResult.ParserVersion, CurrentParserVersion, StringComparison.Ordinal) ||
            !previousResult.HasProjectGodot ||
            changedRelativePaths.Count == 0 ||
            changedRelativePaths.Any(p => p.Equals("project.godot", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".import", StringComparison.OrdinalIgnoreCase)) ||
            previousResult.Diagnostics.Any(d => d.Code is "GODOT_SYMLINK_ESCAPE" or "REPOSITORY_FILE_LIMIT_EXCEEDED" or "REPOSITORY_SIZE_LIMIT_EXCEEDED" or "GODOT_GENERATED_CACHE_COMMITTED" or "GODOT_SCENE_NOT_FOUND"))
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Repository workspace does not exist.");

        // 1. Discover current safe file list & sizes (fast metadata walk)
        var safeFiles = new List<string>();
        var dirStack = new Stack<string>();
        dirStack.Push(root);
        while (dirStack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = dirStack.Pop();
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(currentDir).OrderBy(d => d, StringComparer.Ordinal); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var dir in subDirs)
            {
                var name = Path.GetFileName(dir);
                if (IgnoredDirectories.Contains(name)) continue;
                var dirInfo = new DirectoryInfo(dir);
                if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0 || dirInfo.LinkTarget is not null || GeneratedCacheDirectories.Contains(name))
                {
                    var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
                    return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
                }
                dirStack.Push(dir);
            }

            IEnumerable<string> filesInDir;
            try { filesInDir = Directory.EnumerateFiles(currentDir).OrderBy(f => f, StringComparer.Ordinal); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var file in filesInDir)
            {
                var fileInfo = new FileInfo(file);
                if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 || fileInfo.LinkTarget is not null)
                {
                    var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
                    return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
                }
                safeFiles.Add(file);
            }
        }

        if (safeFiles.Count > _settings.MaxFiles)
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        long totalBytes = 0;
        var existingRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var relToFull = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in safeFiles)
        {
            var rel = ToRelative(root, file);
            existingRelPaths.Add(rel);
            relToFull[rel] = file;
            totalBytes += new FileInfo(file).Length;
        }

        if (totalBytes > _settings.MaxRepositoryBytes || !existingRelPaths.Contains("project.godot"))
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        // 2. Compute affected closure: changed files + reverse dependents whose missing-target status could flip
        var normalizedChanged = changedRelativePaths
            .Select(p => p.Replace('\\', '/').TrimStart('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var impacted = new HashSet<string>(normalizedChanged, StringComparer.OrdinalIgnoreCase);
        var reverseDependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var dep in previousResult.Dependencies)
        {
            var targetRel = dep.TargetPath.StartsWith("res://", StringComparison.Ordinal) ? dep.TargetPath["res://".Length..] : dep.TargetPath;
            var sourceRel = dep.SourcePath.StartsWith("res://", StringComparison.Ordinal) ? dep.SourcePath["res://".Length..] : dep.SourcePath;
            if (!reverseDependents.TryGetValue(targetRel, out var list))
            {
                list = [];
                reverseDependents[targetRel] = list;
            }
            list.Add(sourceRel);
        }

        var queue = new Queue<string>(normalizedChanged);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (reverseDependents.TryGetValue(current, out var revSources))
            {
                foreach (var src in revSources)
                {
                    if (src.Equals("project.godot", StringComparison.OrdinalIgnoreCase))
                    {
                        // Only fall back to full parse if the main scene file itself was deleted or newly created;
                        // editing a script or sub-scene inside an existing main scene does not change project.godot.
                        if (!existingRelPaths.Contains(current) || !previousResult.Scenes.Any(s => s.FilePath.Equals(current, StringComparison.OrdinalIgnoreCase)))
                        {
                            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
                            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
                        }
                        continue;
                    }
                    if (impacted.Add(src)) queue.Enqueue(src);
                }
            }
        }

        // 3. Carry forward unaffected parsed artifacts from previousResult
        var scenes = previousResult.Scenes
            .Where(s => existingRelPaths.Contains(s.FilePath) && !impacted.Contains(s.FilePath))
            .ToList();
        var scripts = previousResult.Scripts
            .Where(s => existingRelPaths.Contains(s.FilePath) && !impacted.Contains(s.FilePath))
            .ToList();
        var resources = previousResult.Resources
            .Where(r => existingRelPaths.Contains(r.FilePath) && !impacted.Contains(r.FilePath))
            .ToList();
        var assets = previousResult.Assets
            .Where(a => existingRelPaths.Contains(a.FilePath) && !impacted.Contains(a.FilePath))
            .ToList();
        var dependencies = previousResult.Dependencies
            .Where(d =>
            {
                var srcRel = d.SourcePath.StartsWith("res://", StringComparison.Ordinal) ? d.SourcePath["res://".Length..] : d.SourcePath;
                return existingRelPaths.Contains(srcRel) && !impacted.Contains(srcRel);
            })
            .ToList();
        var diagnostics = previousResult.Diagnostics
            .Where(d => !string.IsNullOrEmpty(d.FilePath) && existingRelPaths.Contains(d.FilePath) && !impacted.Contains(d.FilePath))
            .ToList();

        var importFiles = safeFiles
            .Where(f => f.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => ToRelative(root, f), f => f, StringComparer.OrdinalIgnoreCase);

        // 4. Reparse only impacted files that exist in the current workspace
        var reparsedCount = 0;
        foreach (var rel in impacted.OrderBy(p => p, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!relToFull.TryGetValue(rel, out var file)) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (rel.Equals("project.godot", StringComparison.OrdinalIgnoreCase) || ext == ".import") continue;

            reparsedCount++;
            var info = new FileInfo(file);
            if (DangerousExtensions.Contains(ext))
                diagnostics.Add(new(rel, "warning", "GODOT_DANGEROUS_FILE", $"Executable or native binary file detected ({ext}). Untrusted binaries are never executed.", null, null));

            if (ext == ".tscn")
            {
                if (info.Length > 1024 * 1024)
                    diagnostics.Add(new(rel, "warning", "GODOT_SCENE_OVERSIZED", "Scene file exceeds 1 MiB and may be difficult to review or maintain.", null, null));
                if (info.Length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Scene file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                ScanSecrets(rel, text, diagnostics);
                var parsed = ParseTscn(root, rel, text, hash, existingRelPaths, dependencies, diagnostics);
                if (parsed is not null) scenes.Add(parsed);
            }
            else if (ext == ".tres")
            {
                if (info.Length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Resource file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                ScanSecrets(rel, text, diagnostics);
                resources.Add(ParseTres(root, rel, text, hash, existingRelPaths, dependencies, diagnostics));
            }
            else if (ext is ".gd" or ".cs")
            {
                if (info.Length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Script file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                ScanSecrets(rel, text, diagnostics);
                scripts.Add(ParseScript(root, rel, ext, text, hash, existingRelPaths, dependencies, diagnostics));
            }
            else if (AssetExtensions.TryGetValue(ext, out var assetMeta))
            {
                var hash = await ComputeFileSha256Async(file, cancellationToken);
                if (ext is ".gdshader" or ".shader" && info.Length <= _settings.MaxTextFileBytes)
                {
                    var shaderText = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                    if (shaderText is not null)
                    {
                        ScanSecrets(rel, shaderText, diagnostics);
                        resources.Add(ParseShaderResource(rel, shaderText, hash));
                    }
                }
                ParsedAssetImport? importMeta = null;
                if (importFiles.TryGetValue($"{rel}.import", out var importFilePath))
                {
                    var importText = await TryReadTextAsync(importFilePath, $"{rel}.import", diagnostics, cancellationToken);
                    if (importText is not null) importMeta = ParseImportFile(importText);
                }
                assets.Add(new ParsedAsset(rel, Path.GetFileName(file), assetMeta.AssetType, info.Length, assetMeta.MimeType, hash, importMeta));
            }
            else if (ext is ".cfg" or ".json" or ".env" or ".ini" or ".txt" or ".md" && info.Length <= _settings.MaxTextFileBytes)
            {
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is not null) ScanSecrets(rel, text, diagnostics);
            }
        }

        if (scenes.Count == 0)
        {
            diagnostics.Add(new("", "warning", "GODOT_SCENE_NOT_FOUND", "No .tscn scenes were found in the repository.", null, null));
        }

        // Canonical ordering + exact input hash from all parsed/project hashes
        var orderedScenes = scenes.OrderBy(s => s.FilePath, StringComparer.Ordinal).ToList();
        var orderedScripts = scripts.OrderBy(s => s.FilePath, StringComparer.Ordinal).ToList();
        var orderedResources = resources.OrderBy(r => r.FilePath, StringComparer.Ordinal).ToList();
        var orderedAssets = assets.OrderBy(a => a.FilePath, StringComparer.Ordinal).ToList();
        var orderedDeps = dependencies
            .DistinctBy(d => $"{d.SourcePath}|{d.TargetPath}|{d.Relation}", StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d.SourcePath, StringComparer.Ordinal)
            .ThenBy(d => d.TargetPath, StringComparer.Ordinal)
            .ThenBy(d => d.Relation, StringComparer.Ordinal)
            .ToList();
        var orderedDiags = diagnostics
            .DistinctBy(d => $"{d.Code}|{d.FilePath}|{d.Line}|{d.Message}", StringComparer.Ordinal)
            .OrderBy(d => d.FilePath, StringComparer.Ordinal)
            .ThenBy(d => d.Code, StringComparer.Ordinal)
            .ThenBy(d => d.Line ?? 0)
            .ToList();

        // Compute deterministic input hash identically to full parse
        var projectText = await ReadBoundedTextAsync(relToFull["project.godot"], _settings.MaxTextFileBytes, cancellationToken);
        var hashMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["project.godot"] = ComputeSha256(projectText)
        };
        foreach (var s in orderedScenes) hashMap[s.FilePath] = s.FileHash;
        foreach (var s in orderedScripts) hashMap[s.FilePath] = s.FileHash;
        foreach (var r in orderedResources) hashMap[r.FilePath] = r.FileHash;
        foreach (var a in orderedAssets) hashMap[a.FilePath] = a.FileHash;
        foreach (var kv in relToFull)
        {
            if (hashMap.ContainsKey(kv.Key)) continue;
            var ext = Path.GetExtension(kv.Value).ToLowerInvariant();
            if (ext is ".cfg" or ".json" or ".env" or ".ini" or ".txt" or ".md" && new FileInfo(kv.Value).Length <= _settings.MaxTextFileBytes)
            {
                var txt = await File.ReadAllTextAsync(kv.Value, cancellationToken);
                hashMap[kv.Key] = ComputeSha256(txt);
            }
        }
        var fileHashes = hashMap.Select(kv => $"{kv.Key}:{kv.Value}").OrderBy(x => x, StringComparer.Ordinal).ToList();
        var inputHash = ComputeSha256(string.Join("\n", fileHashes));

        var validationStatus = orderedDiags.Any(d => d.Code is "GODOT_SECRET_DETECTED" or "GODOT_RESOURCE_PATH_INVALID")
            ? "suspicious"
            : orderedDiags.Any(d => d.Severity is "critical" or "warning")
                ? "warning"
                : "valid";

        var result = new GodotParseResult(
            CurrentParserVersion,
            validationStatus,
            true,
            previousResult.ProjectName,
            previousResult.GodotVersion,
            previousResult.MainScene,
            inputHash,
            safeFiles.Count,
            totalBytes,
            orderedScenes,
            orderedScripts,
            orderedResources,
            orderedAssets,
            orderedDeps,
            orderedDiags);

        var reusedCount = Math.Max(0, safeFiles.Count - reparsedCount);
        return new IncrementalParseResult(result, "incremental", reparsedCount, reusedCount);
    }

    private static void ParseProjectGodot(
        string content,
        out string? projectName,
        out string? godotVersion,
        out string? mainScene,
        List<ParsedDiagnostic> diagnostics)
    {
        projectName = null;
        godotVersion = null;
        mainScene = null;
        string? configVersion = null;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith("config_version=", StringComparison.Ordinal))
            {
                configVersion = line["config_version=".Length..].Trim();
            }
            else if (line.StartsWith("config/name=", StringComparison.Ordinal))
            {
                projectName = Unquote(line["config/name=".Length..].Trim());
            }
            else if (line.StartsWith("run/main_scene=", StringComparison.Ordinal))
            {
                mainScene = Unquote(line["run/main_scene=".Length..].Trim());
            }
            else if (line.StartsWith("config/features=", StringComparison.Ordinal))
            {
                var verMatch = Regex.Match(line, @"""(?<v>\d+\.\d+(?:\.\d+)?)""");
                if (verMatch.Success) godotVersion = verMatch.Groups["v"].Value;
            }
        }

        if (godotVersion is null && configVersion is not null)
        {
            godotVersion = configVersion switch
            {
                "5" => "4.x",
                "4" => "3.x",
                _ => null
            };
        }

        if (configVersion is null && projectName is null)
        {
            diagnostics.Add(new("project.godot", "critical", "GODOT_PROJECT_FILE_INVALID", "project.godot is missing expected config_version or config/name directives.", 1, null));
        }
    }

    private static ParsedScene? ParseTscn(
        string root,
        string relPath,
        string content,
        string fileHash,
        HashSet<string> existingRelPaths,
        List<ParsedDependency> dependencies,
        List<ParsedDiagnostic> diagnostics)
    {
        int? formatVersion = null;
        int? loadSteps = null;
        string? uid = null;
        var extResources = new Dictionary<string, (string Type, string Path, string? Uid)>(StringComparer.Ordinal);
        var nodes = new List<ParsedSceneNode>();
        var connections = new List<ParsedSceneConnection>();

        var lines = content.Replace("\r\n", "\n").Split('\n');
        var sawHeader = false;
        string? currentNodePath = null;
        string? currentNodeName = null;
        string? currentNodeType = null;
        string currentParentPath = "";
        int currentDepth = 0;
        string? currentScriptPath = null;
        var currentGroups = new List<string>();
        var currentProps = new Dictionary<string, string>(StringComparer.Ordinal);
        var currentRefs = new List<ParsedNodeReference>();
        var nodeOrder = 0;
        string? rootNodeName = null;
        string? rootNodeType = null;

        void FlushNode()
        {
            if (currentNodePath is null || currentNodeName is null) return;
            nodes.Add(new ParsedSceneNode(
                currentNodePath,
                currentNodeName,
                currentNodeType ?? "Node",
                currentParentPath,
                currentDepth,
                nodeOrder++,
                currentScriptPath,
                currentGroups.OrderBy(g => g, StringComparer.Ordinal).ToList(),
                new Dictionary<string, string>(currentProps, StringComparer.Ordinal),
                currentRefs.ToList()));
            currentNodePath = null;
            currentNodeName = null;
            currentNodeType = null;
            currentParentPath = "";
            currentDepth = 0;
            currentScriptPath = null;
            currentGroups.Clear();
            currentProps.Clear();
            currentRefs.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;

            if (line.StartsWith("[gd_scene", StringComparison.Ordinal))
            {
                var m = GdSceneHeaderRegex.Match(line);
                if (!m.Success)
                {
                    diagnostics.Add(new(relPath, "warning", "PARSER_MALFORMED_HEADER", "Malformed [gd_scene] header.", i + 1, null));
                    continue;
                }
                sawHeader = true;
                var attrs = ParseAttributes(m.Groups["attrs"].Value);
                if (attrs.TryGetValue("format", out var fv) && int.TryParse(fv, out var fvi)) formatVersion = fvi;
                if (attrs.TryGetValue("load_steps", out var ls) && int.TryParse(ls, out var lsi)) loadSteps = lsi;
                attrs.TryGetValue("uid", out uid);
            }
            else if (line.StartsWith("[ext_resource", StringComparison.Ordinal))
            {
                FlushNode();
                var m = ExtResourceRegex.Match(line);
                if (!m.Success) continue;
                var attrs = ParseAttributes(m.Groups["attrs"].Value);
                if (attrs.TryGetValue("id", out var id) && attrs.TryGetValue("path", out var resPath))
                {
                    var type = attrs.TryGetValue("type", out var t) ? t : "Resource";
                    attrs.TryGetValue("uid", out var resUid);
                    extResources[id] = (type, resPath, resUid);

                    ValidateAndRecordDependency(root, "scene", $"res://{relPath}", resPath, InferTargetType(resPath, type), InferRelation("scene", InferTargetType(resPath, type)), existingRelPaths, dependencies, diagnostics, relPath, i + 1);
                }
            }
            else if (line.StartsWith("[node", StringComparison.Ordinal))
            {
                FlushNode();
                var m = NodeHeaderRegex.Match(line);
                if (!m.Success)
                {
                    diagnostics.Add(new(relPath, "warning", "PARSER_MALFORMED_NODE", "Malformed [node] section header.", i + 1, null));
                    continue;
                }
                var attrs = ParseAttributes(m.Groups["attrs"].Value);
                currentNodeName = attrs.TryGetValue("name", out var n) ? n : $"Node{nodeOrder}";
                currentNodeType = attrs.TryGetValue("type", out var t) ? t : null;
                currentParentPath = attrs.TryGetValue("parent", out var p) ? p : "";

                if (string.IsNullOrEmpty(currentParentPath))
                {
                    currentNodePath = ".";
                    currentDepth = 0;
                    rootNodeName ??= currentNodeName;
                    rootNodeType ??= currentNodeType ?? "PackedScene";
                }
                else if (currentParentPath == ".")
                {
                    currentNodePath = currentNodeName;
                    currentDepth = 1;
                }
                else
                {
                    currentNodePath = $"{currentParentPath}/{currentNodeName}";
                    currentDepth = currentParentPath.Count(c => c == '/') + 2;
                }

                if (attrs.TryGetValue("instance", out var instId) && extResources.TryGetValue(instId, out var instRes))
                {
                    currentNodeType ??= $"Instance({Path.GetFileNameWithoutExtension(instRes.Path)})";
                    var exists = CheckResPathExists(root, instRes.Path, existingRelPaths);
                    currentRefs.Add(new("instance", "scene_instance", instRes.Path, instRes.Uid, exists));
                }

                if (attrs.TryGetValue("groups", out var groupsRaw))
                {
                    foreach (Match gm in Regex.Matches(groupsRaw, @"""([^""]+)"""))
                        currentGroups.Add(gm.Groups[1].Value);
                }
            }
            else if (line.StartsWith("[connection", StringComparison.Ordinal))
            {
                FlushNode();
                var m = ConnectionHeaderRegex.Match(line);
                if (!m.Success) continue;
                var attrs = ParseAttributes(m.Groups["attrs"].Value);
                if (attrs.TryGetValue("signal", out var sig) && attrs.TryGetValue("from", out var from) &&
                    attrs.TryGetValue("to", out var to) && attrs.TryGetValue("method", out var method))
                {
                    int? flags = attrs.TryGetValue("flags", out var fl) && int.TryParse(fl, out var fi) ? fi : null;
                    connections.Add(new(sig, from, to, method, flags));
                }
            }
            else if (line.StartsWith('['))
            {
                FlushNode();
            }
            else if (currentNodePath is not null)
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();
                if (currentProps.Count < 64)
                    currentProps[key] = val.Length > 300 ? val[..300] : val;

                var extMatch = PropExtResourceRegex.Match(val);
                if (extMatch.Success && extResources.TryGetValue(extMatch.Groups["id"].Value, out var extRes))
                {
                    var exists = CheckResPathExists(root, extRes.Path, existingRelPaths);
                    if (key == "script")
                    {
                        currentScriptPath = extRes.Path;
                        currentRefs.Add(new(key, "script", extRes.Path, extRes.Uid, exists));
                    }
                    else
                    {
                        currentRefs.Add(new(key, InferTargetType(extRes.Path, extRes.Type), extRes.Path, extRes.Uid, exists));
                    }
                }
            }
        }

        FlushNode();

        if (!sawHeader)
        {
            diagnostics.Add(new(relPath, "warning", "PARSER_MALFORMED_SCENE", "Scene file is missing a valid [gd_scene] header.", 1, null));
        }

        return new ParsedScene(
            relPath,
            Path.GetFileNameWithoutExtension(relPath),
            formatVersion,
            uid,
            loadSteps,
            rootNodeName,
            rootNodeType,
            fileHash,
            nodes,
            connections);
    }

    private static ParsedResource ParseTres(
        string root,
        string relPath,
        string content,
        string fileHash,
        HashSet<string> existingRelPaths,
        List<ParsedDependency> dependencies,
        List<ParsedDiagnostic> diagnostics)
    {
        var resourceType = "Resource";
        string? uid = null;
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        var inResourceSection = false;

        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith("[gd_resource", StringComparison.Ordinal))
            {
                var m = GdResourceHeaderRegex.Match(line);
                if (m.Success)
                {
                    var attrs = ParseAttributes(m.Groups["attrs"].Value);
                    if (attrs.TryGetValue("type", out var t)) resourceType = t;
                    attrs.TryGetValue("uid", out uid);
                }
            }
            else if (line.StartsWith("[ext_resource", StringComparison.Ordinal))
            {
                var m = ExtResourceRegex.Match(line);
                if (m.Success)
                {
                    var attrs = ParseAttributes(m.Groups["attrs"].Value);
                    if (attrs.TryGetValue("path", out var resPath))
                    {
                        var type = attrs.TryGetValue("type", out var t) ? t : "Resource";
                        ValidateAndRecordDependency(root, "resource", $"res://{relPath}", resPath, InferTargetType(resPath, type), "references", existingRelPaths, dependencies, diagnostics, relPath, i + 1);
                    }
                }
            }
            else if (line.Equals("[resource]", StringComparison.Ordinal))
            {
                inResourceSection = true;
            }
            else if (line.StartsWith('['))
            {
                inResourceSection = false;
            }
            else if (inResourceSection)
            {
                var eq = line.IndexOf('=');
                if (eq > 0 && props.Count < 64)
                {
                    var k = line[..eq].Trim();
                    var v = line[(eq + 1)..].Trim();
                    props[k] = v.Length > 300 ? v[..300] : v;
                }
            }
        }

        return new ParsedResource(relPath, resourceType, uid, fileHash, props);
    }

    private static ParsedScript ParseScript(
        string root,
        string relPath,
        string ext,
        string content,
        string fileHash,
        HashSet<string> existingRelPaths,
        List<ParsedDependency> dependencies,
        List<ParsedDiagnostic> diagnostics)
    {
        string? className = null;
        string? extendsType = null;
        var symbols = new List<ParsedScriptSymbol>();
        var publicMethods = 0;
        var signalCount = 0;
        var exportCount = 0;

        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal)) continue;

            if (ext == ".gd")
            {
                if (line.StartsWith("class_name ", StringComparison.Ordinal))
                {
                    className = line["class_name ".Length..].Split([' ', ':', '#'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                }
                else if (line.StartsWith("extends ", StringComparison.Ordinal) && extendsType is null)
                {
                    extendsType = Unquote(line["extends ".Length..].Split([' ', '#'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
                }
                else if (line.StartsWith("signal ", StringComparison.Ordinal))
                {
                    signalCount++;
                    var sigName = line["signal ".Length..].Split(['(', ' ', '#'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(sigName))
                        symbols.Add(new("signal", sigName, line, i + 1));
                }
                else if (line.StartsWith("@export", StringComparison.Ordinal))
                {
                    exportCount++;
                    var varMatch = Regex.Match(line, @"\bvar\s+(?<name>[a-zA-Z_][a-zA-Z0-9_]*)");
                    if (varMatch.Success)
                        symbols.Add(new("export", varMatch.Groups["name"].Value, line, i + 1));
                }
                else if (line.StartsWith("func ", StringComparison.Ordinal) || line.StartsWith("static func ", StringComparison.Ordinal))
                {
                    var funcMatch = Regex.Match(line, @"func\s+(?<name>[a-zA-Z_][a-zA-Z0-9_]*)\s*\((?<args>[^)]*)\)");
                    if (funcMatch.Success)
                    {
                        var fnName = funcMatch.Groups["name"].Value;
                        if (!fnName.StartsWith('_')) publicMethods++;
                        symbols.Add(new("function", fnName, $"{fnName}({funcMatch.Groups["args"].Value.Trim()})", i + 1));
                    }
                }
            }
            else if (ext == ".cs")
            {
                var classMatch = Regex.Match(line, @"\bclass\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?:\s*:\s*(?<base>[A-Za-z_][A-Za-z0-9_.<>]*))?");
                if (classMatch.Success && className is null)
                {
                    className = classMatch.Groups["name"].Value;
                    if (classMatch.Groups["base"].Success) extendsType = classMatch.Groups["base"].Value;
                }
                if (line.Contains("[Export", StringComparison.Ordinal)) exportCount++;
                if (line.Contains("[Signal]", StringComparison.Ordinal)) signalCount++;
                var methodMatch = Regex.Match(line, @"\bpublic\s+(?:override\s+|virtual\s+|async\s+|static\s+)*[\w<>\[\]?]+\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(");
                if (methodMatch.Success)
                {
                    publicMethods++;
                    symbols.Add(new("method", methodMatch.Groups["name"].Value, line, i + 1));
                }
            }

            foreach (Match depMatch in ScriptRefRegex.Matches(line))
            {
                var op = depMatch.Groups["op"].Value.ToLowerInvariant();
                var target = depMatch.Groups["path"].Value;
                ValidateAndRecordDependency(root, "script", $"res://{relPath}", target, InferTargetType(target, null), op, existingRelPaths, dependencies, diagnostics, relPath, i + 1);
            }
        }

        return new ParsedScript(relPath, className, extendsType, lines.Length, publicMethods, signalCount, exportCount, fileHash, symbols);
    }

    private static ParsedResource ParseShaderResource(string relPath, string content, string fileHash)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        var uniforms = new List<string>();
        foreach (var rawLine in content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("shader_type ", StringComparison.Ordinal))
                props["shader_type"] = line["shader_type ".Length..].TrimEnd(';').Trim();
            else if (line.StartsWith("uniform ", StringComparison.Ordinal) && uniforms.Count < 32)
                uniforms.Add(line.TrimEnd(';'));
        }
        if (uniforms.Count > 0) props["uniform_count"] = uniforms.Count.ToString();
        return new ParsedResource(relPath, "Shader", null, fileHash, props);
    }

    private static ParsedAssetImport ParseImportFile(string content)
    {
        string? importer = null;
        string? type = null;
        string? uid = null;
        string? sourceFile = null;
        var destFiles = new List<string>();

        foreach (var rawLine in content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("importer=", StringComparison.Ordinal)) importer = Unquote(line["importer=".Length..]);
            else if (line.StartsWith("type=", StringComparison.Ordinal)) type = Unquote(line["type=".Length..]);
            else if (line.StartsWith("uid=", StringComparison.Ordinal)) uid = Unquote(line["uid=".Length..]);
            else if (line.StartsWith("source_file=", StringComparison.Ordinal)) sourceFile = Unquote(line["source_file=".Length..]);
            else if (line.StartsWith("dest_files=", StringComparison.Ordinal))
            {
                foreach (Match m in Regex.Matches(line, @"""([^""]+)""")) destFiles.Add(m.Groups[1].Value);
            }
        }

        return new ParsedAssetImport(importer, type, uid, sourceFile, destFiles);
    }

    private static void ValidateAndRecordDependency(
        string root,
        string sourceType,
        string sourceResPath,
        string targetResPath,
        string targetType,
        string relation,
        HashSet<string> existingRelPaths,
        List<ParsedDependency> dependencies,
        List<ParsedDiagnostic> diagnostics,
        string sourceRelPath,
        int lineNumber)
    {
        if (!targetResPath.StartsWith("res://", StringComparison.Ordinal)) return;
        var targetRel = targetResPath["res://".Length..];
        if (!IsSafeRelativePath(root, targetRel))
        {
            diagnostics.Add(new(sourceRelPath, "critical", "GODOT_RESOURCE_PATH_INVALID", $"Resource path escapes repository root: {targetResPath}", lineNumber, null));
            dependencies.Add(new(sourceType, sourceResPath, targetType, targetResPath, relation, true));
            return;
        }

        var exists = existingRelPaths.Contains(targetRel);
        dependencies.Add(new(sourceType, sourceResPath, targetType, targetResPath, relation, !exists));
        if (!exists)
        {
            diagnostics.Add(new(sourceRelPath, "critical", "GODOT_RESOURCE_MISSING", $"Referenced resource does not exist: {targetResPath}", lineNumber, null));
        }
    }

    private static void ScanSecrets(string relPath, string content, List<ParsedDiagnostic> diagnostics)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (SecretPatternRegex.IsMatch(lines[i]))
            {
                diagnostics.Add(new(relPath, "critical", "GODOT_SECRET_DETECTED", "Potential credential or private key pattern detected (value redacted).", i + 1, null));
                return; // One diagnostic per file to avoid noise and never leak content
            }
        }
    }

    private static Dictionary<string, string> ParseAttributes(string raw)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in AttrRegex.Matches(raw))
        {
            var key = m.Groups["key"].Value;
            var value = m.Groups["str"].Success ? m.Groups["str"].Value
                : m.Groups["ext"].Success ? m.Groups["ext"].Value
                : m.Groups["arr"].Success ? m.Groups["arr"].Value
                : m.Groups["num"].Value;
            result[key] = value;
        }
        return result;
    }

    private static bool CheckResPathExists(string root, string resPath, HashSet<string> existingRelPaths)
    {
        if (!resPath.StartsWith("res://", StringComparison.Ordinal)) return false;
        var rel = resPath["res://".Length..];
        return IsSafeRelativePath(root, rel) && existingRelPaths.Contains(rel);
    }

    private static bool IsSafeRelativePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains("..", StringComparison.Ordinal)) return false;
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(normalizedRoot, cmp);
    }

    private static string InferTargetType(string resPath, string? godotType)
    {
        var ext = Path.GetExtension(resPath).ToLowerInvariant();
        if (ext == ".tscn") return "scene";
        if (ext is ".gd" or ".cs") return "script";
        if (ext == ".tres") return "resource";
        if (AssetExtensions.ContainsKey(ext)) return "asset";
        if (string.Equals(godotType, "PackedScene", StringComparison.OrdinalIgnoreCase)) return "scene";
        if (string.Equals(godotType, "Script", StringComparison.OrdinalIgnoreCase)) return "script";
        return "asset";
    }

    private static string InferRelation(string sourceType, string targetType) => (sourceType, targetType) switch
    {
        ("scene", "scene") => "instances",
        ("scene", "script") => "attaches",
        ("scene", "resource") => "uses",
        _ => "references"
    };

    private static string ToRelative(string root, string fullPath) => Path.GetRelativePath(root, fullPath).Replace('\\', '/');
    private static string Unquote(string s) => s.Trim().Trim('"');

    private static async Task<string?> TryReadTextAsync(string file, string rel, List<ParsedDiagnostic> diagnostics, CancellationToken ct)
    {
        try { return await File.ReadAllTextAsync(file, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            diagnostics.Add(new(rel, "warning", "PARSER_FILE_READ_FAILED", "Could not read file as UTF-8 text.", null, null));
            return null;
        }
    }

    private static async Task<string> ReadBoundedTextAsync(string file, long maxBytes, CancellationToken ct)
    {
        var info = new FileInfo(file);
        if (info.Length > maxBytes) throw new IOException("File exceeds configured parser limit.");
        return await File.ReadAllTextAsync(file, ct);
    }

    private static string ComputeSha256(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static async Task<string> ComputeFileSha256Async(string file, CancellationToken ct)
    {
        await using var stream = File.OpenRead(file);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
