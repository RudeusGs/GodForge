using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.AssetVault;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Analysis;

public sealed class GodotParserEngine(IOptions<RepositoryProcessingSettings> settings) : IGodotParserEngine
{
    public const string CurrentParserVersion = "2.0.0";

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
    private static readonly Regex SecretPatternRegex = new(
        @"(?:AKIA[0-9A-Z]{16}|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----|ghp_[A-Za-z0-9]{36}|AIza[0-9A-Za-z\-_]{35}|(?:api_key|secret_key|password|access_token)\s*=\s*""[^""\s]{12,}"")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private const long ManifestMaxBytes = 1024 * 1024;

    private readonly RepositoryProcessingSettings _settings = settings.Value;
    // Level-1 per-file extraction cache reused across incremental analyses of the same engine instance.
    private readonly GdscriptFileArtifactCache _gdscriptCache = new();

    /// <summary>Metrics from the most recent code intelligence execution (for benchmarks & observability).</summary>
    public CodeIntelligenceMetrics? LastCodeIntelligenceMetrics { get; private set; }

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
        var gdscriptSources = new Dictionary<string, string>(StringComparer.Ordinal);
        var gdscriptHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var uidTargets = new Dictionary<string, string>(StringComparer.Ordinal);

        var (safeFiles, generatedCacheDetected, symlinkEscapeDetected, fileLimitExceeded) = WalkSafeFiles(root, diagnostics, cancellationToken);

        if (generatedCacheDetected)
        {
            diagnostics.Add(new(".godot", "info", "GODOT_GENERATED_CACHE_COMMITTED", "Generated Godot cache directories (.godot or .import) appear committed in the repository.", null, null));
        }

        if (fileLimitExceeded)
        {
            diagnostics.Add(new("", "warning", "REPOSITORY_FILE_LIMIT_EXCEEDED", $"Repository exceeds configured file limit ({_settings.MaxFiles}).", null, null));
        }

        long totalBytes = 0;
        var existingRelPaths = new HashSet<string>(PathComparer());
        var relToLength = new Dictionary<string, long>(PathComparer());
        var fileHashes = new List<string>(safeFiles.Count);

        foreach (var (file, rel, length) in safeFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            existingRelPaths.Add(rel);
            relToLength[rel] = length;
            totalBytes += length;
            var ext = Path.GetExtension(file);
            if (DangerousExtensions.Contains(ext))
            {
                diagnostics.Add(new(rel, "warning", "GODOT_DANGEROUS_FILE", $"Executable or native binary file detected ({ext}). Untrusted binaries are never executed.", null, null));
            }
        }

        var (protectedAssetPaths, protectedManifestHash) = await LoadProtectedAssetManifestPathsAsync(root, diagnostics, cancellationToken);
        if (protectedManifestHash is not null)
            fileHashes.Add($".godforge/assets.json:{protectedManifestHash}");

        if (totalBytes > _settings.MaxRepositoryBytes)
        {
            diagnostics.Add(new("", "critical", "REPOSITORY_SIZE_LIMIT_EXCEEDED", "Repository exceeds configured processing size limit.", null, null));
        }

        // 1. Discover Godot project root using segment-accurate depth and bounded section-aware manifest parser
        var projectRoot = GodotProjectRootDiscovery.Discover(
            root,
            maxManifestBytes: Math.Min(ManifestMaxBytes, _settings.MaxTextFileBytes),
            cancellationToken: cancellationToken);
        var projectRootPath = projectRoot.ProjectRootPath;
        var hasProjectGodot = projectRoot.HasProject;
        var projectName = projectRoot.ProjectName;
        var godotVersion = projectRoot.GodotVersion;
        var mainScene = projectRoot.MainScene;

        // Multi-project isolation: restrict analysis namespace strictly to files inside the selected project root
        // and outside any independent nested Godot sub-projects.
        var scopedRelPaths = new HashSet<string>(PathComparer());
        foreach (var rel in existingRelPaths)
        {
            if (!hasProjectGodot || GodotPathIdentity.BelongsToProject(rel, projectRootPath, projectRoot.CandidateRoots))
                scopedRelPaths.Add(rel);
        }

        var pathIndex = new ResourcePathIndex(scopedRelPaths, protectedAssetPaths, projectRootPath);

        if (!hasProjectGodot)
        {
            diagnostics.Add(new("project.godot", "critical", "GODOT_PROJECT_FILE_MISSING", "project.godot was not found in the repository.", null, null));
        }
        else if (projectRoot.IsAmbiguous)
        {
            diagnostics.Add(new(
                projectRoot.ProjectFilePath ?? "project.godot",
                "warning",
                "GODOT_PROJECT_ROOT_AMBIGUOUS",
                $"Multiple Godot projects were found ({string.Join(", ", projectRoot.CandidateRoots)}). The analysis used '{projectRootPath}'.",
                null,
                null));
        }

        if (hasProjectGodot && projectRoot.ProjectFilePath is { } manifestRelativePath)
        {
            try
            {
                var manifestFullPath = Path.Combine(root, manifestRelativePath.Replace('/', Path.DirectorySeparatorChar));
                var content = await ReadBoundedTextAsync(manifestFullPath, _settings.MaxTextFileBytes, cancellationToken);
                var hash = ComputeSha256(content);
                fileHashes.Add($"{manifestRelativePath}:{hash}");
                var parsedManifest = GodotManifestParser.ParseContent(content, projectRootPath);
                if (!parsedManifest.IsValidHeader)
                {
                    diagnostics.Add(new(manifestRelativePath, "critical", "GODOT_PROJECT_FILE_INVALID", "project.godot is missing expected config_version or config/name directives.", 1, null));
                }

                var manifestResPath = GodotPathIdentity.ToResPath(manifestRelativePath, projectRootPath);

                if (!string.IsNullOrWhiteSpace(mainScene) && mainScene.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
                {
                    var relMain = GodotPathIdentity.ResolveResPath(mainScene, projectRootPath);
                    var exists = relMain is not null && GodotPathIdentity.IsSafeWorkspaceRelativePath(root, relMain) && pathIndex.Exists(relMain);
                    dependencies.Add(new("project", manifestResPath, "scene", mainScene, "main_scene", !exists));
                    if (!exists)
                    {
                        diagnostics.Add(new(manifestRelativePath, "critical", "GODOT_RESOURCE_MISSING", $"Configured main scene does not exist: {mainScene}", null, null));
                    }
                }

                if (!string.IsNullOrWhiteSpace(parsedManifest.ProjectIcon) && parsedManifest.ProjectIcon.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
                {
                    var relIcon = GodotPathIdentity.ResolveResPath(parsedManifest.ProjectIcon, projectRootPath);
                    var iconExists = relIcon is not null && GodotPathIdentity.IsSafeWorkspaceRelativePath(root, relIcon) && pathIndex.Exists(relIcon);
                    dependencies.Add(new("project", manifestResPath, "asset", parsedManifest.ProjectIcon, "project_icon", !iconExists));
                }

                foreach (var al in parsedManifest.Autoloads)
                {
                    var alExists = al.RepositoryRelativePath is not null &&
                                   GodotPathIdentity.IsSafeWorkspaceRelativePath(root, al.RepositoryRelativePath) &&
                                   pathIndex.Exists(al.RepositoryRelativePath);
                    dependencies.Add(new("project", manifestResPath, al.IsScene ? "scene" : "script", al.ResPath, "autoload", !alExists));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                diagnostics.Add(new(manifestRelativePath, "warning", "GODOT_PROJECT_FILE_INVALID", "Could not read project.godot.", null, null));
            }
        }

        // 2. Index .import and .uid sidecar files for deterministic UID resolution & hash inclusion
        var importFiles = new Dictionary<string, string>(PathComparer());
        var uidSidecarFiles = new List<(string RelPath, string FullPath)>();
        foreach (var (file, rel, length) in safeFiles)
        {
            if (!scopedRelPaths.Contains(rel)) continue;
            if (rel.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
            {
                importFiles[rel] = file;
            }
            else if (rel.EndsWith(".uid", StringComparison.OrdinalIgnoreCase) && length <= _settings.MaxTextFileBytes)
            {
                uidSidecarFiles.Add((rel, file));
            }
        }

        foreach (var (uidRel, uidFull) in uidSidecarFiles)
        {
            var uidText = await TryReadTextAsync(uidFull, uidRel, diagnostics, cancellationToken);
            if (uidText is null) continue;
            fileHashes.Add($"{uidRel}:{ComputeSha256(uidText)}");
            var trimmedUid = uidText.Trim();
            if (trimmedUid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
            {
                var targetRel = uidRel[..^".uid".Length];
                if (scopedRelPaths.Contains(targetRel))
                    uidTargets[trimmedUid] = targetRel;
            }
        }

        // 3. Parse each file in canonical order (scoped to selected project root)
        var manifestRel = projectRoot.ProjectFilePath ?? "project.godot";
        foreach (var (file, rel, length) in safeFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!scopedRelPaths.Contains(rel)) continue;

            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (rel.Equals(manifestRel, StringComparison.OrdinalIgnoreCase) || ext is ".import" or ".uid") continue;

            if (ext is ".scn" or ".res")
            {
                var binHash = await ComputeFileSha256Async(file, cancellationToken);
                fileHashes.Add($"{rel}:{binHash}");
                diagnostics.Add(new(rel, "info", "GODOT_BINARY_FORMAT_UNSUPPORTED", $"Binary Godot format '{ext}' is not parsed statically; metadata may be incomplete.", null, null));
                continue;
            }

            if (ext == ".tscn")
            {
                if (length > 1024 * 1024)
                    diagnostics.Add(new(rel, "warning", "GODOT_SCENE_OVERSIZED", "Scene file exceeds 1 MiB and may be difficult to review or maintain.", null, null));
                if (length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Scene file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                fileHashes.Add($"{rel}:{hash}");
                ScanSecrets(rel, text, diagnostics);
                var parsed = ParseTscn(root, rel, text, hash, pathIndex, dependencies, diagnostics);
                if (parsed is not null)
                {
                    scenes.Add(parsed);
                    if (!string.IsNullOrWhiteSpace(parsed.Uid) && parsed.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                        uidTargets[parsed.Uid] = rel;
                }
            }
            else if (ext == ".tres")
            {
                if (length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Resource file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                fileHashes.Add($"{rel}:{hash}");
                ScanSecrets(rel, text, diagnostics);
                var res = ParseTres(root, rel, text, hash, pathIndex, dependencies, diagnostics);
                resources.Add(res);
                if (!string.IsNullOrWhiteSpace(res.Uid) && res.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                    uidTargets[res.Uid] = rel;
            }
            else if (ext is ".gd" or ".cs")
            {
                if (length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Script file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                fileHashes.Add($"{rel}:{hash}");
                ScanSecrets(rel, text, diagnostics);
                scripts.Add(ParseScriptMetadata(rel, ext, text, hash));

                if (ext == ".gd")
                {
                    gdscriptSources[rel] = text;
                    gdscriptHashes[rel] = hash;
                }
            }
            else if (AssetExtensions.TryGetValue(ext, out var assetMeta))
            {
                var hash = await ComputeFileSha256Async(file, cancellationToken);
                fileHashes.Add($"{rel}:{hash}");
                if (ext is ".gdshader" or ".shader" && length <= _settings.MaxTextFileBytes)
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
                    if (importText is not null)
                    {
                        fileHashes.Add($"{rel}.import:{ComputeSha256(importText)}");
                        importMeta = ParseImportFile(importText);
                        if (!string.IsNullOrWhiteSpace(importMeta.Uid) &&
                            importMeta.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                        {
                            uidTargets[importMeta.Uid] = rel;
                        }
                    }
                }
                var dimensionsJson = TryIdentifyImageDimensionsJson(file, assetMeta.AssetType, length);
                assets.Add(new ParsedAsset(rel, Path.GetFileName(file), assetMeta.AssetType, length, assetMeta.MimeType, hash, importMeta, dimensionsJson));
            }
            else if (ext is ".cfg" or ".json" or ".env" or ".ini" or ".txt" or ".md" && length <= _settings.MaxTextFileBytes)
            {
                if (rel.Equals(".godforge/assets.json", StringComparison.OrdinalIgnoreCase)) continue;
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

        // 4. Build autoload script map (script autoloads + scene autoload root script attachments),
        //    protected resource targets, and scene node script attachment map.
        var autoloadFiles = BuildAutoloadFiles(projectRoot, scenes, pathIndex, root);
        var protectedResTargets = BuildProtectedResourceTargets(protectedAssetPaths, projectRootPath);
        var sceneNodeScripts = BuildSceneNodeScriptMap(scenes, projectRootPath);

        // 5. Run single-pass canonical GDScript code intelligence pipeline over the FULL project inventory
        var codeIntelligence = new GdscriptCodeIntelligencePipeline(_gdscriptCache).Analyze(
            gdscriptSources,
            projectRootPath,
            projectRoot.AutoloadNames,
            autoloadFiles,
            scopedRelPaths,
            cancellationToken,
            protectedResTargets,
            uidTargets,
            sceneNodeScripts,
            gdscriptHashes);
        LastCodeIntelligenceMetrics = codeIntelligence.Metrics;

        // Record GDScript extends/preload/load dependencies strictly from the single-pass token stream (ZERO regex on comments/strings!)
        RecordGdscriptTokenDependencies(root, codeIntelligence.ResourceLiteralsByFile, pathIndex, uidTargets, dependencies, diagnostics);

        foreach (var warning in codeIntelligence.Warnings)
        {
            var separator = warning.IndexOf(':', StringComparison.Ordinal);
            var warningPath = separator > 0 ? warning[..separator] : string.Empty;
            var warningMessage = separator > 0 ? warning[(separator + 1)..].Trim() : warning;
            diagnostics.Add(new(warningPath, "warning", "GODOT_SCRIPT_PARSE_WARNING", warningMessage, null, null));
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

        fileHashes.Add($"__meta__:parser={CurrentParserVersion}|pipeline={GdscriptCodeIntelligencePipeline.CurrentPipelineVersion}|resolver={GdscriptSymbolResolver.CurrentResolverVersion}|root={projectRootPath ?? ""}");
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
            orderedDiags,
            projectRootPath,
            projectRoot.CandidateRoots,
            projectRoot.IsAmbiguous,
            codeIntelligence.Symbols,
            codeIntelligence.References,
            codeIntelligence.Modules,
            codeIntelligence.ModuleEdges,
            projectRoot.AutoloadNames,
            codeIntelligence.ResolverVersion);
    }

    public async Task<IncrementalParseResult> ParseIncrementalAsync(
        string workspacePath,
        IReadOnlySet<string> changedRelativePaths,
        GodotParseResult? previousResult,
        CancellationToken cancellationToken = default)
    {
        // Safe fallback to full analysis when baseline is absent/incompatible, manifest/protected-manifest/import/uid changed,
        // or previous result had workspace-level limits or anomalies.
        if (previousResult is null ||
            !string.Equals(previousResult.ParserVersion, CurrentParserVersion, StringComparison.Ordinal) ||
            (previousResult.ResolverVersion is not null &&
             !string.Equals(previousResult.ResolverVersion, GdscriptSymbolResolver.CurrentResolverVersion, StringComparison.Ordinal)) ||
            !previousResult.HasProjectGodot ||
            changedRelativePaths.Count == 0 ||
            changedRelativePaths.Any(RequiresFullFallbackPath) ||
            previousResult.Diagnostics.Any(d => d.Code is
                "GODOT_SYMLINK_ESCAPE" or "REPOSITORY_FILE_LIMIT_EXCEEDED" or "REPOSITORY_SIZE_LIMIT_EXCEEDED"
                or "GODOT_GENERATED_CACHE_COMMITTED" or "GODOT_SCENE_NOT_FOUND" or "GODOT_PROJECT_ROOT_AMBIGUOUS"
                or "GODOT_BINARY_FORMAT_UNSUPPORTED"))
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Repository workspace does not exist.");

        // 1. Discover current safe file list & sizes (single metadata walk)
        var probeDiags = new List<ParsedDiagnostic>();
        var (safeFiles, generatedCacheDetected, symlinkEscapeDetected, fileLimitExceeded) = WalkSafeFiles(root, probeDiags, cancellationToken);
        if (generatedCacheDetected || symlinkEscapeDetected || fileLimitExceeded)
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        long totalBytes = 0;
        var existingRelPaths = new HashSet<string>(PathComparer());
        var relToFull = new Dictionary<string, string>(PathComparer());
        var relToLength = new Dictionary<string, long>(PathComparer());
        foreach (var (file, rel, length) in safeFiles)
        {
            existingRelPaths.Add(rel);
            relToFull[rel] = file;
            relToLength[rel] = length;
            totalBytes += length;
        }

        // FIXED: Separate quota enforcement from project manifest existence so MaxRepositoryBytes can NEVER be bypassed!
        if (totalBytes > _settings.MaxRepositoryBytes)
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        var projectRoot = GodotProjectRootDiscovery.Discover(
            root,
            maxManifestBytes: Math.Min(ManifestMaxBytes, _settings.MaxTextFileBytes),
            cancellationToken: cancellationToken);
        if (!projectRoot.HasProject ||
            projectRoot.IsAmbiguous ||
            !string.Equals(projectRoot.ProjectRootPath ?? string.Empty, previousResult.ProjectRootPath ?? string.Empty, StringComparison.Ordinal))
        {
            var full = await ParseWorkspaceAsync(workspacePath, cancellationToken);
            return new IncrementalParseResult(full, "full", full.TotalFileCount, 0);
        }

        var projectRootPath = projectRoot.ProjectRootPath;
        var manifestRel = projectRoot.ProjectFilePath ?? "project.godot";

        var scopedRelPaths = new HashSet<string>(PathComparer());
        foreach (var rel in existingRelPaths)
        {
            if (GodotPathIdentity.BelongsToProject(rel, projectRootPath, projectRoot.CandidateRoots))
                scopedRelPaths.Add(rel);
        }

        // Check if any binary .scn/.res or .uid file exists -> fallback if newly introduced
        var manifestDiagnostics = new List<ParsedDiagnostic>();
        var (protectedAssetPaths, protectedManifestHash) = await LoadProtectedAssetManifestPathsAsync(root, manifestDiagnostics, cancellationToken);
        var pathIndex = new ResourcePathIndex(scopedRelPaths, protectedAssetPaths, projectRootPath);

        // 2. Compute affected closure using exact path identity (no lossy trimming or case folding)
        var normalizedChanged = changedRelativePaths
            .Select(NormalizeExactChangedPath)
            .Where(static p => p.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

        var impacted = new HashSet<string>(normalizedChanged, PathComparer());
        var reverseDependents = new Dictionary<string, List<string>>(PathComparer());
        foreach (var dep in previousResult.Dependencies)
        {
            var targetRel = GodotPathIdentity.ToRepositoryRelative(dep.TargetPath, projectRootPath);
            var sourceRel = GodotPathIdentity.ToRepositoryRelative(dep.SourcePath, projectRootPath);
            if (!reverseDependents.TryGetValue(targetRel, out var list))
            {
                list = [];
                reverseDependents[targetRel] = list;
            }
            list.Add(sourceRel);
        }

        var queue = new Queue<string>(impacted);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (reverseDependents.TryGetValue(current, out var revSources))
            {
                foreach (var src in revSources)
                {
                    if (src.Equals(manifestRel, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!scopedRelPaths.Contains(current) ||
                            (!previousResult.Scenes.Any(s => s.FilePath.Equals(current, StringComparison.OrdinalIgnoreCase)) &&
                             !previousResult.Scripts.Any(s => s.FilePath.Equals(current, StringComparison.OrdinalIgnoreCase)) &&
                             !previousResult.Assets.Any(a => a.FilePath.Equals(current, StringComparison.OrdinalIgnoreCase))))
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

        // 3. Carry forward unaffected parsed artifacts
        var scenes = previousResult.Scenes
            .Where(s => scopedRelPaths.Contains(s.FilePath) && !impacted.Contains(s.FilePath))
            .ToList();
        var scripts = previousResult.Scripts
            .Where(s => scopedRelPaths.Contains(s.FilePath) && !impacted.Contains(s.FilePath))
            .ToList();
        var resources = previousResult.Resources
            .Where(r => scopedRelPaths.Contains(r.FilePath) && !impacted.Contains(r.FilePath))
            .ToList();
        var assets = previousResult.Assets
            .Where(a => scopedRelPaths.Contains(a.FilePath) && !impacted.Contains(a.FilePath))
            .ToList();
        var dependencies = previousResult.Dependencies
            .Where(d =>
            {
                var srcRel = GodotPathIdentity.ToRepositoryRelative(d.SourcePath, projectRootPath);
                return scopedRelPaths.Contains(srcRel) && !impacted.Contains(srcRel);
            })
            .ToList();

        // Separate diagnostics by producer: never carry forward stale manifest or semantic code-intel diagnostics!
        var diagnostics = previousResult.Diagnostics
            .Where(d =>
                !string.IsNullOrEmpty(d.FilePath) &&
                d.Code != "GODOT_SCRIPT_PARSE_WARNING" &&
                d.Code != "GODOT_ASSET_MANIFEST_UNREADABLE" &&
                d.Code != "GODOT_ASSET_MANIFEST_INVALID" &&
                scopedRelPaths.Contains(d.FilePath) &&
                !impacted.Contains(d.FilePath))
            .ToList();
        diagnostics.AddRange(manifestDiagnostics);

        var importFiles = new Dictionary<string, string>(PathComparer());
        var uidTargets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (file, rel, _) in safeFiles)
        {
            if (!scopedRelPaths.Contains(rel)) continue;
            if (rel.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
                importFiles[rel] = file;
            else if (rel.EndsWith(".uid", StringComparison.OrdinalIgnoreCase) && relToLength.GetValueOrDefault(rel, long.MaxValue) <= _settings.MaxTextFileBytes)
            {
                var uidText = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (uidText is not null && uidText.Trim().StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                {
                    var targetRel = rel[..^".uid".Length];
                    if (scopedRelPaths.Contains(targetRel))
                        uidTargets[uidText.Trim()] = targetRel;
                }
            }
        }

        // Retain UIDs from carried-forward scenes, resources, and assets
        foreach (var s in scenes)
            if (!string.IsNullOrWhiteSpace(s.Uid) && s.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                uidTargets[s.Uid] = s.FilePath;
        foreach (var r in resources)
            if (!string.IsNullOrWhiteSpace(r.Uid) && r.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                uidTargets[r.Uid] = r.FilePath;
        foreach (var a in assets)
            if (a.ImportMetadata?.Uid is { } aUid && aUid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                uidTargets[aUid] = a.FilePath;

        // 4. Reparse only impacted files within the project scope using exact on-disk canonical paths
        var reparsedCount = 0;
        var reparsedGdSources = new Dictionary<string, string>(StringComparer.Ordinal);
        var reparsedGdHashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (file, rel, length) in safeFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!scopedRelPaths.Contains(rel) || !impacted.Contains(rel)) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (rel.Equals(manifestRel, StringComparison.OrdinalIgnoreCase) || ext is ".import" or ".uid") continue;

            reparsedCount++;
            if (DangerousExtensions.Contains(ext))
                diagnostics.Add(new(rel, "warning", "GODOT_DANGEROUS_FILE", $"Executable or native binary file detected ({ext}). Untrusted binaries are never executed.", null, null));

            if (ext is ".scn" or ".res")
            {
                diagnostics.Add(new(rel, "info", "GODOT_BINARY_FORMAT_UNSUPPORTED", $"Binary Godot format '{ext}' is not parsed statically; metadata may be incomplete.", null, null));
                continue;
            }

            if (ext == ".tscn")
            {
                if (length > 1024 * 1024)
                    diagnostics.Add(new(rel, "warning", "GODOT_SCENE_OVERSIZED", "Scene file exceeds 1 MiB and may be difficult to review or maintain.", null, null));
                if (length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Scene file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                ScanSecrets(rel, text, diagnostics);
                var parsed = ParseTscn(root, rel, text, hash, pathIndex, dependencies, diagnostics);
                if (parsed is not null)
                {
                    scenes.Add(parsed);
                    if (!string.IsNullOrWhiteSpace(parsed.Uid) && parsed.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                        uidTargets[parsed.Uid] = rel;
                }
            }
            else if (ext == ".tres")
            {
                if (length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Resource file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                ScanSecrets(rel, text, diagnostics);
                var res = ParseTres(root, rel, text, hash, pathIndex, dependencies, diagnostics);
                resources.Add(res);
                if (!string.IsNullOrWhiteSpace(res.Uid) && res.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                    uidTargets[res.Uid] = rel;
            }
            else if (ext is ".gd" or ".cs")
            {
                if (length > _settings.MaxTextFileBytes)
                {
                    diagnostics.Add(new(rel, "warning", "GODOT_TEXT_FILE_TOO_LARGE", "Script file exceeded text parser limit and was skipped.", null, null));
                    continue;
                }
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is null) continue;
                var hash = ComputeSha256(text);
                ScanSecrets(rel, text, diagnostics);
                scripts.Add(ParseScriptMetadata(rel, ext, text, hash));
                if (ext == ".gd")
                {
                    reparsedGdSources[rel] = text;
                    reparsedGdHashes[rel] = hash;
                }
            }
            else if (AssetExtensions.TryGetValue(ext, out var assetMeta))
            {
                var hash = await ComputeFileSha256Async(file, cancellationToken);
                if (ext is ".gdshader" or ".shader" && length <= _settings.MaxTextFileBytes)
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
                    if (importText is not null)
                    {
                        importMeta = ParseImportFile(importText);
                        if (!string.IsNullOrWhiteSpace(importMeta.Uid) && importMeta.Uid.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                            uidTargets[importMeta.Uid] = rel;
                    }
                }
                var dimensionsJson = TryIdentifyImageDimensionsJson(file, assetMeta.AssetType, length);
                assets.Add(new ParsedAsset(rel, Path.GetFileName(file), assetMeta.AssetType, length, assetMeta.MimeType, hash, importMeta, dimensionsJson));
            }
            else if (ext is ".cfg" or ".json" or ".env" or ".ini" or ".txt" or ".md" && length <= _settings.MaxTextFileBytes)
            {
                var text = await TryReadTextAsync(file, rel, diagnostics, cancellationToken);
                if (text is not null) ScanSecrets(rel, text, diagnostics);
            }
        }

        if (scenes.Count == 0)
        {
            diagnostics.Add(new("", "warning", "GODOT_SCENE_NOT_FOUND", "No .tscn scenes were found in the repository.", null, null));
        }

        // 5. Semantic code intelligence update with Level-1 per-file extraction cache:
        //    - When NO `.gd` file changed AND no resource target added/removed/renamed AND no scene attachment changed,
        //      reuse previous symbols & references directly in O(N) without touching `.gd` files on disk!
        //    - Otherwise, run single-pass pipeline backed by `_gdscriptCache` so ONLY modified `.gd` files are
        //      re-tokenized & re-extracted while unchanged files hit the per-file cache!
        var previousGdHashes = previousResult.Scripts
            .Where(s => s.FilePath.EndsWith(".gd", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(s => s.FilePath, s => s.FileHash, StringComparer.Ordinal);
        var currentGdEntries = relToFull
            .Where(kv => scopedRelPaths.Contains(kv.Key) &&
                         kv.Key.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) &&
                         relToLength.GetValueOrDefault(kv.Key, long.MaxValue) <= _settings.MaxTextFileBytes)
            .ToList();
        var gdFileSetUnchanged = currentGdEntries.Count == previousGdHashes.Count &&
                                 currentGdEntries.All(kv => previousGdHashes.ContainsKey(kv.Key));
        var anyGdImpacted = impacted.Any(p => p.EndsWith(".gd", StringComparison.OrdinalIgnoreCase));
        var previousKnownPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in previousResult.Scenes) previousKnownPaths.Add(s.FilePath);
        foreach (var s in previousResult.Scripts) previousKnownPaths.Add(s.FilePath);
        foreach (var r in previousResult.Resources) previousKnownPaths.Add(r.FilePath);
        foreach (var a in previousResult.Assets) previousKnownPaths.Add(a.FilePath);
        var currentScopedOrdinal = new HashSet<string>(scopedRelPaths, StringComparer.Ordinal);
        var anyResourceAddedOrRemoved = normalizedChanged.Any(c =>
            !previousKnownPaths.Contains(c) || !currentScopedOrdinal.Contains(c));

        CodeIntelligenceResult codeIntelligence;
        if (!anyGdImpacted &&
            !anyResourceAddedOrRemoved &&
            gdFileSetUnchanged &&
            previousResult.Symbols is not null &&
            previousResult.References is not null)
        {
            // Re-carry semantic warnings if any existed on unchanged `.gd` files
            foreach (var prevWarn in previousResult.Diagnostics.Where(d => d.Code == "GODOT_SCRIPT_PARSE_WARNING"))
                diagnostics.Add(prevWarn);

            var reusedModules = CodeModuleProjection.Project(
                scopedRelPaths, previousResult.Symbols, previousResult.References, projectRootPath);
            var reusedEdges = CodeModuleProjection.ProjectEdges(
                previousResult.Symbols, previousResult.References, reusedModules, projectRootPath);
            codeIntelligence = new CodeIntelligenceResult(
                GdscriptCodeIntelligencePipeline.CurrentPipelineVersion,
                GdscriptSymbolResolver.CurrentResolverVersion,
                previousResult.Symbols,
                previousResult.References,
                reusedModules,
                reusedEdges,
                []);
            LastCodeIntelligenceMetrics = new CodeIntelligenceMetrics(currentGdEntries.Count, 0, 0, currentGdEntries.Count, 0, previousResult.References.Count, 0, 0, 0);
        }
        else
        {
            var gdscriptSources = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            var gdscriptHashes = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            var readDiags = new ConcurrentBag<ParsedDiagnostic>();
            var filesNeedingDiskRead = new List<KeyValuePair<string, string>>();

            foreach (var entry in currentGdEntries)
            {
                if (reparsedGdSources.TryGetValue(entry.Key, out var alreadyRead))
                {
                    gdscriptSources[entry.Key] = alreadyRead;
                    gdscriptHashes[entry.Key] = reparsedGdHashes[entry.Key];
                }
                else if (previousGdHashes.TryGetValue(entry.Key, out var prevHash) &&
                         _gdscriptCache.TryGet(GdscriptFileArtifactCache.BuildKey(entry.Key, prevHash, projectRootPath), out _))
                {
                    // Cache HIT for unchanged `.gd` file — ZERO disk read, ZERO re-hashing, ZERO re-tokenization!
                    gdscriptSources[entry.Key] = string.Empty;
                    gdscriptHashes[entry.Key] = prevHash;
                }
                else
                {
                    filesNeedingDiskRead.Add(entry);
                }
            }

            if (filesNeedingDiskRead.Count > 0)
            {
                await Parallel.ForEachAsync(
                    filesNeedingDiskRead,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Min(8, Math.Max(2, Environment.ProcessorCount)),
                        CancellationToken = cancellationToken
                    },
                    async (entry, ct) =>
                    {
                        var localDiags = new List<ParsedDiagnostic>();
                        var text = await TryReadTextAsync(entry.Value, entry.Key, localDiags, ct);
                        foreach (var d in localDiags) readDiags.Add(d);
                        if (text is not null)
                        {
                            gdscriptSources[entry.Key] = text;
                            gdscriptHashes[entry.Key] = previousGdHashes.TryGetValue(entry.Key, out var h) ? h : ComputeSha256(text);
                        }
                    });
                diagnostics.AddRange(readDiags);
            }

            var autoloadFiles = BuildAutoloadFiles(projectRoot, scenes, pathIndex, root);
            var protectedResTargets = BuildProtectedResourceTargets(protectedAssetPaths, projectRootPath);
            var sceneNodeScripts = BuildSceneNodeScriptMap(scenes, projectRootPath);

            codeIntelligence = new GdscriptCodeIntelligencePipeline(_gdscriptCache).Analyze(
                gdscriptSources,
                projectRootPath,
                projectRoot.AutoloadNames,
                autoloadFiles,
                scopedRelPaths,
                cancellationToken,
                protectedResTargets,
                uidTargets,
                sceneNodeScripts,
                gdscriptHashes);
            LastCodeIntelligenceMetrics = codeIntelligence.Metrics;

            // Record token-based GDScript dependencies ONLY for impacted `.gd` files (unaffected were carried forward)
            if (codeIntelligence.ResourceLiteralsByFile is not null)
            {
                var impactedLiterals = codeIntelligence.ResourceLiteralsByFile
                    .Where(kv => impacted.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                RecordGdscriptTokenDependencies(root, impactedLiterals, pathIndex, uidTargets, dependencies, diagnostics);
            }

            foreach (var warning in codeIntelligence.Warnings)
            {
                var separator = warning.IndexOf(':', StringComparison.Ordinal);
                var warningPath = separator > 0 ? warning[..separator] : string.Empty;
                var warningMessage = separator > 0 ? warning[(separator + 1)..].Trim() : warning;
                diagnostics.Add(new(warningPath, "warning", "GODOT_SCRIPT_PARSE_WARNING", warningMessage, null, null));
            }
        }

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

        // Compute deterministic input hash IDENTICALLY to ParseWorkspaceAsync
        var projectText = await ReadBoundedTextAsync(relToFull[manifestRel], _settings.MaxTextFileBytes, cancellationToken);
        var hashMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [manifestRel] = ComputeSha256(projectText)
        };
        if (protectedManifestHash is not null)
            hashMap[".godforge/assets.json"] = protectedManifestHash;
        foreach (var s in orderedScenes) hashMap[s.FilePath] = s.FileHash;
        foreach (var s in orderedScripts) hashMap[s.FilePath] = s.FileHash;
        foreach (var r in orderedResources) hashMap[r.FilePath] = r.FileHash;
        foreach (var a in orderedAssets)
        {
            hashMap[a.FilePath] = a.FileHash;
            if (importFiles.TryGetValue($"{a.FilePath}.import", out var importFilePath))
            {
                var importText = await TryReadTextAsync(importFilePath, $"{a.FilePath}.import", [], cancellationToken);
                if (importText is not null)
                    hashMap[$"{a.FilePath}.import"] = ComputeSha256(importText);
            }
        }
        foreach (var kv in relToFull)
        {
            if (!scopedRelPaths.Contains(kv.Key)) continue;
            if (hashMap.ContainsKey(kv.Key)) continue;
            var ext = Path.GetExtension(kv.Value).ToLowerInvariant();
            if (ext is ".cfg" or ".json" or ".env" or ".ini" or ".txt" or ".md" or ".uid" &&
                relToLength.GetValueOrDefault(kv.Key, long.MaxValue) <= _settings.MaxTextFileBytes)
            {
                if (kv.Key.Equals(".godforge/assets.json", StringComparison.OrdinalIgnoreCase)) continue;
                var txt = await File.ReadAllTextAsync(kv.Value, cancellationToken);
                hashMap[kv.Key] = ComputeSha256(txt);
            }
        }
        hashMap["__meta__"] = $"parser={CurrentParserVersion}|pipeline={GdscriptCodeIntelligencePipeline.CurrentPipelineVersion}|resolver={GdscriptSymbolResolver.CurrentResolverVersion}|root={projectRootPath ?? ""}";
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
            projectRoot.ProjectName,
            projectRoot.GodotVersion,
            projectRoot.MainScene,
            inputHash,
            safeFiles.Count,
            totalBytes,
            orderedScenes,
            orderedScripts,
            orderedResources,
            orderedAssets,
            orderedDeps,
            orderedDiags,
            projectRootPath,
            projectRoot.CandidateRoots,
            projectRoot.IsAmbiguous,
            codeIntelligence.Symbols,
            codeIntelligence.References,
            codeIntelligence.Modules,
            codeIntelligence.ModuleEdges,
            projectRoot.AutoloadNames,
            codeIntelligence.ResolverVersion);

        var reusedCount = Math.Max(0, safeFiles.Count - reparsedCount);
        return new IncrementalParseResult(result, "incremental", reparsedCount, reusedCount);
    }

    private static string NormalizeExactChangedPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        var normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        normalized = normalized.TrimStart('/');
        return normalized == "." ? string.Empty : normalized;
    }

    private static bool RequiresFullFallbackPath(string path)
    {
        var norm = NormalizeExactChangedPath(path);
        return norm.EndsWith("project.godot", StringComparison.OrdinalIgnoreCase) ||
               norm.EndsWith(".import", StringComparison.OrdinalIgnoreCase) ||
               norm.EndsWith(".uid", StringComparison.OrdinalIgnoreCase) ||
               norm.EndsWith(".scn", StringComparison.OrdinalIgnoreCase) ||
               norm.EndsWith(".res", StringComparison.OrdinalIgnoreCase) ||
               norm.Equals(".godforge/assets.json", StringComparison.OrdinalIgnoreCase);
    }

    private (List<(string FullPath, string RelPath, long Length)> SafeFiles, bool GeneratedCacheDetected, bool SymlinkEscapeDetected, bool FileLimitExceeded) WalkSafeFiles(
        string root,
        List<ParsedDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var safeFiles = new List<(string FullPath, string RelPath, long Length)>();
        var generatedCacheDetected = false;
        var symlinkEscapeDetected = false;
        var fileLimitExceeded = false;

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
                if (string.Equals(Path.GetFileName(file), ".git", StringComparison.OrdinalIgnoreCase))
                    continue;
                var fileInfo = new FileInfo(file);
                var rel = ToRelative(root, file);
                if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 || fileInfo.LinkTarget is not null)
                {
                    symlinkEscapeDetected = true;
                    diagnostics.Add(new(rel, "critical", "GODOT_SYMLINK_ESCAPE", "Symbolic link file rejected for workspace safety.", null, null));
                    continue;
                }
                safeFiles.Add((file, rel, fileInfo.Length));
            }
        }

        safeFiles.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
        if (safeFiles.Count > _settings.MaxFiles)
        {
            fileLimitExceeded = true;
            safeFiles = safeFiles.Take(_settings.MaxFiles).ToList();
        }

        return (safeFiles, generatedCacheDetected, symlinkEscapeDetected, fileLimitExceeded);
    }

    /// <summary>
    /// Maps every <c>[autoload]</c> singleton declared in <c>project.godot</c> onto the repository-relative path
    /// of the script implementing it (supporting both direct `.gd` script autoloads and `.tscn` scene autoloads
    /// whose root node attaches a script).
    /// </summary>
    private static IReadOnlyDictionary<string, string> BuildAutoloadFiles(
        GodotProjectRootResult projectRoot,
        IReadOnlyList<ParsedScene> scenes,
        ResourcePathIndex pathIndex,
        string workspaceRoot)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!projectRoot.HasProject || projectRoot.AutoloadEntries is null || projectRoot.AutoloadEntries.Count == 0)
            return files;

        var sceneByPath = scenes.ToDictionary(s => s.FilePath, s => s, PathComparer());

        foreach (var entry in projectRoot.AutoloadEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.RepositoryRelativePath)) continue;
            if (!GodotPathIdentity.IsSafeWorkspaceRelativePath(workspaceRoot, entry.RepositoryRelativePath)) continue;
            if (!pathIndex.Exists(entry.RepositoryRelativePath)) continue;

            if (!entry.IsScene)
            {
                files[entry.Name] = entry.RepositoryRelativePath;
            }
            else if (sceneByPath.TryGetValue(entry.RepositoryRelativePath, out var autoloadScene))
            {
                // Resolve root node script attachment for scene autoloads
                var rootNode = autoloadScene.Nodes.FirstOrDefault(n => n.NodePath == ".") ?? autoloadScene.Nodes.FirstOrDefault();
                if (rootNode?.ScriptPath is { } scriptResPath)
                {
                    var scriptRel = GodotPathIdentity.ResolveResPath(scriptResPath, projectRoot.ProjectRootPath);
                    if (scriptRel is not null &&
                        GodotPathIdentity.IsSafeWorkspaceRelativePath(workspaceRoot, scriptRel) &&
                        pathIndex.Exists(scriptRel))
                    {
                        files[entry.Name] = scriptRel;
                    }
                }
            }
        }

        return files;
    }

    private static IReadOnlyDictionary<string, string> BuildProtectedResourceTargets(
        HashSet<string> protectedAssetPaths,
        string? projectRootPath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rel in protectedAssetPaths)
        {
            var resUri = GodotPathIdentity.ToResPath(rel, projectRootPath);
            map[resUri] = rel;
        }
        return map;
    }

    private static IReadOnlyDictionary<(string ScriptFilePath, string NodePath), IReadOnlyList<string>> BuildSceneNodeScriptMap(
        IReadOnlyList<ParsedScene> scenes,
        string? projectRootPath)
    {
        var map = new Dictionary<(string ScriptFilePath, string NodePath), HashSet<string>>();

        foreach (var scene in scenes)
        {
            var nodeScriptsByPath = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in scene.Nodes)
            {
                if (node.ScriptPath is null) continue;
                var resolved = GodotPathIdentity.ResolveResPath(node.ScriptPath, projectRootPath);
                if (resolved is not null)
                    nodeScriptsByPath[node.NodePath] = resolved;
            }

            foreach (var ownerNode in scene.Nodes)
            {
                if (!nodeScriptsByPath.TryGetValue(ownerNode.NodePath, out var ownerScriptRel)) continue;

                foreach (var childNode in scene.Nodes)
                {
                    if (!nodeScriptsByPath.TryGetValue(childNode.NodePath, out var childScriptRel)) continue;
                    string? relativeChildPath = null;
                    if (ownerNode.NodePath == "." && childNode.NodePath != ".")
                    {
                        relativeChildPath = childNode.NodePath;
                    }
                    else if (childNode.NodePath.StartsWith(ownerNode.NodePath + "/", StringComparison.Ordinal))
                    {
                        relativeChildPath = childNode.NodePath[(ownerNode.NodePath.Length + 1)..];
                    }

                    if (relativeChildPath is null) continue;
                    var key = (ownerScriptRel, relativeChildPath);
                    if (!map.TryGetValue(key, out var set))
                        map[key] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(childScriptRel);
                }
            }
        }

        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value.OrderBy(v => v, StringComparer.Ordinal).ToList());
    }

    private static void RecordGdscriptTokenDependencies(
        string root,
        IReadOnlyDictionary<string, IReadOnlyList<GdResourceLiteral>>? literalsByFile,
        ResourcePathIndex pathIndex,
        IReadOnlyDictionary<string, string> uidTargets,
        List<ParsedDependency> dependencies,
        List<ParsedDiagnostic> diagnostics)
    {
        if (literalsByFile is null) return;

        foreach (var (relPath, literals) in literalsByFile.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var sourceResPath = ToProjectResPath(relPath, pathIndex);
            foreach (var lit in literals)
            {
                if (lit.LiteralPath.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                {
                    if (uidTargets.TryGetValue(lit.LiteralPath, out var targetRel))
                    {
                        var targetRes = GodotPathIdentity.ToResPath(targetRel, pathIndex.ProjectRootPath);
                        dependencies.Add(new("script", sourceResPath, InferTargetType(targetRes, null), targetRes, lit.Operation, false));
                    }
                    continue;
                }

                ValidateAndRecordDependency(
                    root,
                    "script",
                    sourceResPath,
                    lit.LiteralPath,
                    InferTargetType(lit.LiteralPath, null),
                    lit.Operation,
                    pathIndex,
                    dependencies,
                    diagnostics,
                    relPath,
                    lit.Line);
            }
        }
    }

    private static string ToProjectResPath(string repositoryRelativePath, ResourcePathIndex pathIndex)
        => GodotPathIdentity.ToResPath(repositoryRelativePath, pathIndex.ProjectRootPath);

    private static ParsedScene? ParseTscn(
        string root,
        string relPath,
        string content,
        string fileHash,
        ResourcePathIndex pathIndex,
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
        var currentPropertyKey = string.Empty;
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
            currentPropertyKey = string.Empty;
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

                    ValidateAndRecordDependency(root, "scene", ToProjectResPath(relPath, pathIndex), resPath, InferTargetType(resPath, type), InferRelation("scene", InferTargetType(resPath, type)), pathIndex, dependencies, diagnostics, relPath, i + 1);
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
                    var exists = CheckResPathExists(root, instRes.Path, pathIndex);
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
                string key;
                string val;
                if (eq > 0 && !line.StartsWith('"') && !line.StartsWith('[') && !line.StartsWith('{'))
                {
                    key = line[..eq].Trim();
                    val = line[(eq + 1)..].Trim();
                    currentPropertyKey = key;
                    // Bounded display preview (64 props x 300 chars), completely separated from semantic ExtResource extraction!
                    if (currentProps.Count < 64)
                        currentProps[key] = val.Length > 300 ? val[..300] : val;
                }
                else
                {
                    // Multiline array/dict continuation line: still scan all ExtResource(...) references!
                    key = string.IsNullOrEmpty(currentPropertyKey) ? "property" : currentPropertyKey;
                    val = line;
                }

                foreach (Match extMatch in PropExtResourceRegex.Matches(val))
                {
                    if (extResources.TryGetValue(extMatch.Groups["id"].Value, out var extRes))
                    {
                        var exists = CheckResPathExists(root, extRes.Path, pathIndex);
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
        ResourcePathIndex pathIndex,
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
                        ValidateAndRecordDependency(root, "resource", ToProjectResPath(relPath, pathIndex), resPath, InferTargetType(resPath, type), "references", pathIndex, dependencies, diagnostics, relPath, i + 1);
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

    private static ParsedScript ParseScriptMetadata(string relPath, string ext, string content, string fileHash)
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

    private static string? TryIdentifyImageDimensionsJson(string fullPath, string assetType, long fileSizeBytes)
    {
        if (!string.Equals(assetType, "texture", StringComparison.OrdinalIgnoreCase) || fileSizeBytes <= 0 || fileSizeBytes > 25 * 1024 * 1024)
            return null;
        try
        {
            using var stream = File.OpenRead(fullPath);
            using var codec = SkiaSharp.SKCodec.Create(stream);
            if (codec is not null && codec.Info.Width > 0 && codec.Info.Height > 0)
                return $"{{\"width\":{codec.Info.Width},\"height\":{codec.Info.Height}}}";
        }
        catch { /* non-raster or malformed image */ }
        return null;
    }

    private static void ValidateAndRecordDependency(
        string root,
        string sourceType,
        string sourceResPath,
        string targetResPath,
        string targetType,
        string relation,
        ResourcePathIndex pathIndex,
        List<ParsedDependency> dependencies,
        List<ParsedDiagnostic> diagnostics,
        string sourceRelPath,
        int lineNumber)
    {
        if (!targetResPath.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal)) return;

        var targetRel = GodotPathIdentity.ResolveResPath(targetResPath, pathIndex.ProjectRootPath);
        if (targetRel is null || !GodotPathIdentity.IsSafeWorkspaceRelativePath(root, targetRel))
        {
            diagnostics.Add(new(sourceRelPath, "critical", "GODOT_RESOURCE_PATH_INVALID", $"Resource path escapes repository root: {targetResPath}", lineNumber, null));
            dependencies.Add(new(sourceType, sourceResPath, targetType, targetResPath, relation, true));
            return;
        }

        var exists = pathIndex.Exists(targetRel);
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
                return;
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

    private static bool CheckResPathExists(string root, string resPath, ResourcePathIndex pathIndex)
    {
        if (!resPath.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal)) return false;
        var rel = GodotPathIdentity.ResolveResPath(resPath, pathIndex.ProjectRootPath);
        return rel is not null && GodotPathIdentity.IsSafeWorkspaceRelativePath(root, rel) && pathIndex.Exists(rel);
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

    private static StringComparer PathComparer()
        => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string ToRelative(string root, string fullPath) => Path.GetRelativePath(root, fullPath).Replace('\\', '/');
    private static string Unquote(string s) => s.Trim().Trim('"');

    private sealed class ResourcePathIndex(
        HashSet<string> workspacePaths,
        HashSet<string> protectedAssetPaths,
        string? projectRootPath)
    {
        public string? ProjectRootPath => projectRootPath;

        public bool Exists(string relativePath) =>
            workspacePaths.Contains(relativePath) || protectedAssetPaths.Contains(relativePath);
    }

    private static async Task<(HashSet<string> Paths, string? ManifestHash)> LoadProtectedAssetManifestPathsAsync(
        string root,
        List<ParsedDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var empty = new HashSet<string>(PathComparer());
        var manifestPath = Path.Combine(root, ".godforge", "assets.json");
        if (!File.Exists(manifestPath)) return (empty, null);

        string content;
        try
        {
            content = await ReadBoundedTextAsync(manifestPath, ManifestMaxBytes, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            diagnostics.Add(new(".godforge/assets.json", "warning", "GODOT_ASSET_MANIFEST_UNREADABLE", "The protected asset manifest could not be read.", null, null));
            return (empty, null);
        }

        var manifestHash = ComputeSha256(content);
        var paths = RevisionAssetManifest.TryExtractPaths(content);
        if (paths.Count == 0 && !string.IsNullOrWhiteSpace(content) && !IsValidEmptyAssetManifest(content))
        {
            diagnostics.Add(new(".godforge/assets.json", "warning", "GODOT_ASSET_MANIFEST_INVALID", "The protected asset manifest could not be parsed; protected asset references may be reported as missing.", null, null));
        }
        return (paths.ToHashSet(PathComparer()), manifestHash);
    }

    private static bool IsValidEmptyAssetManifest(string content)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("assets", out var assets) &&
                   assets.ValueKind == System.Text.Json.JsonValueKind.Array &&
                   assets.GetArrayLength() == 0;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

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
