using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// Detailed execution metrics for the GDScript code intelligence pipeline (Level 1 cache observability).
/// </summary>
public sealed record CodeIntelligenceMetrics(
    int FilesDiscovered,
    int FilesTokenized,
    int FilesExtracted,
    int CacheHits,
    int CacheMisses,
    int ReferencesResolved,
    double TokenizeAndExtractMs,
    double ResolveMs,
    double ModuleProjectionMs);

/// <summary>
/// Per-file immutable artifact cached by `(FilePath, ContentHash, PipelineVersion, TokenizerVersion, ExtractionVersion)`.
/// </summary>
public sealed record CachedGdscriptFileArtifact(
    string FilePath,
    string ContentHash,
    GdscriptFileExtraction Extraction,
    IReadOnlyList<ParsedCodeReference> RawReferences,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Bounded thread-safe Level-1 per-file extraction cache.
/// Reuses tokenized symbols, scopes, and raw references for unchanged `.gd` files across
/// incremental revisions while still re-running global resolution over the full index.
/// </summary>
public sealed class GdscriptFileArtifactCache(int maxEntries = 8192)
{
    private readonly ConcurrentDictionary<string, CachedGdscriptFileArtifact> _entries = new(StringComparer.Ordinal);
    private readonly int _maxEntries = Math.Max(64, maxEntries);

    public bool TryGet(string cacheKey, out CachedGdscriptFileArtifact artifact)
        => _entries.TryGetValue(cacheKey, out artifact!);

    public void Set(string cacheKey, CachedGdscriptFileArtifact artifact)
    {
        if (_entries.Count >= _maxEntries)
            _entries.Clear();
        _entries[cacheKey] = artifact;
    }

    public static string BuildKey(string filePath, string contentHash, string? projectRootPath)
        => $"{GdscriptCodeIntelligencePipeline.CurrentPipelineVersion}|{GdscriptTokenizer.CurrentTokenizerVersion}|{GdscriptSymbolExtractor.CurrentExtractionVersion}|{projectRootPath ?? ""}|{filePath}|{contentHash}";
}

/// <summary>
/// The canonical code intelligence analysis for one revision.
/// </summary>
public sealed record CodeIntelligenceResult(
    string ParserVersion,
    string ResolverVersion,
    IReadOnlyList<ParsedCodeSymbol> Symbols,
    IReadOnlyList<ParsedCodeReference> References,
    IReadOnlyList<ParsedCodeModule> Modules,
    IReadOnlyList<ParsedCodeModuleEdge> ModuleEdges,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, IReadOnlyList<GdResourceLiteral>>? ResourceLiteralsByFile = null,
    CodeIntelligenceMetrics? Metrics = null)
{
    public static CodeIntelligenceResult Empty { get; } = new(
        "2.0.0", GdscriptSymbolResolver.CurrentResolverVersion, [], [], [], [], []);
}

/// <summary>
/// Single-pass, deterministic GDScript code intelligence pipeline:
///   1. Tokenizes each file ONCE (or reuses its Level-1 cached per-file artifact).
///   2. Extracts declarations, lexical scopes, inheritance targets, preload aliases, and resource literals.
///   3. Extracts expression-aware references from the SAME token stream.
///   4. Builds O(1) global symbol + inheritance index and resolves all references deterministically.
///   5. Projects architecture modules and module edges.
/// </summary>
public sealed class GdscriptCodeIntelligencePipeline
{
    public const string CurrentPipelineVersion = "2.0.0";

    private readonly GdscriptFileArtifactCache? _artifactCache;

    public GdscriptCodeIntelligencePipeline(GdscriptFileArtifactCache? artifactCache = null)
    {
        _artifactCache = artifactCache;
    }

    public CodeIntelligenceResult Analyze(
        IReadOnlyDictionary<string, string> files,
        string? projectRootPath,
        IReadOnlyCollection<string>? autoloadNames,
        IReadOnlyDictionary<string, string>? autoloadFiles,
        IReadOnlyCollection<string>? allFilePaths = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? additionalResourceTargets = null,
        IReadOnlyDictionary<string, string>? uidTargets = null,
        IReadOnlyDictionary<(string ScriptFilePath, string NodePath), IReadOnlyList<string>>? sceneNodeScripts = null,
        IReadOnlyDictionary<string, string>? precomputedContentHashes = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        var swExtract = Stopwatch.StartNew();
        var warnings = new List<string>();
        var symbols = new List<ParsedCodeSymbol>();
        var rawReferences = new List<ParsedCodeReference>();
        var symbolsByFile = new Dictionary<string, IReadOnlyList<ParsedCodeSymbol>>(files.Count, StringComparer.Ordinal);
        var scopePathsByFile = new Dictionary<string, IReadOnlyDictionary<int, string>>(files.Count, StringComparer.Ordinal);
        var fileContexts = new Dictionary<string, GdFileResolutionContext>(files.Count, StringComparer.Ordinal);
        var resourceLiteralsByFile = new Dictionary<string, IReadOnlyList<GdResourceLiteral>>(files.Count, StringComparer.Ordinal);

        // Build canonical resource target map from the FULL project file inventory (scripts + scenes + resources + assets + protected manifest!),
        // NOT just `.gd` files!
        var resourceTargets = BuildCanonicalResourceTargets(files.Keys, allFilePaths, additionalResourceTargets, projectRootPath);

        var filesTokenized = 0;
        var filesExtracted = 0;
        var cacheHits = 0;
        var cacheMisses = 0;

        // Reuse single-threaded extractor instances across files in deterministic order
        var tokenizer = new GdscriptTokenizer();
        var symbolExtractor = new GdscriptSymbolExtractor();
        var referenceExtractor = new GdscriptReferenceExtractor();

        foreach (var (filePath, source) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            CachedGdscriptFileArtifact? cached = null;
            string? contentHash = null;

            if (_artifactCache is not null)
            {
                if (precomputedContentHashes is null || !precomputedContentHashes.TryGetValue(filePath, out contentHash))
                    contentHash = ComputeSha256(source);

                // Cache key includes resourceTargets/uidTargets validity: raw resource references are re-checked during Stage 4!
                var cacheKey = GdscriptFileArtifactCache.BuildKey(filePath, contentHash, projectRootPath);
                if (_artifactCache.TryGet(cacheKey, out var hit))
                {
                    cached = hit;
                    cacheHits++;
                }
                else
                {
                    cacheMisses++;
                }
            }

            GdscriptFileExtraction extraction;
            IReadOnlyList<ParsedCodeReference> fileReferences;

            if (cached is not null)
            {
                extraction = cached.Extraction;
                fileReferences = RebindCachedResourceLoads(cached.RawReferences, resourceTargets, uidTargets);
                foreach (var w in cached.Warnings) warnings.Add(w);
            }
            else
            {
                // SINGLE tokenization pass shared by diagnostics, symbol extraction, scope extraction, reference extraction & resource literals!
                var tokens = tokenizer.Tokenize(source, cancellationToken);
                filesTokenized++;

                var fileWarnings = new List<string>();
                if (tokenizer.Errors.Count > 0)
                {
                    foreach (var error in tokenizer.Errors)
                    {
                        var formatted = $"{filePath}: {error}";
                        warnings.Add(formatted);
                        fileWarnings.Add(formatted);
                    }
                }

                extraction = symbolExtractor.ExtractDetailedFromTokens(filePath, tokens, contentHash, cancellationToken);
                filesExtracted++;

                Func<int, string?> scopeResolver = line =>
                    extraction.LineEnclosingSymbolIds.TryGetValue(line, out var sid) ? sid : null;
                Func<int, string> scopePathResolver = line =>
                    extraction.LineScopes.TryGetValue(line, out var sp) ? sp : GdScopePath.FileScope;

                var extractedRefs = referenceExtractor.ExtractFromTokens(
                    filePath,
                    tokens,
                    scopeResolver,
                    resourceTargets,
                    scopePathResolver,
                    uidTargets,
                    cancellationToken);
                fileReferences = extractedRefs.ToArray();

                if (_artifactCache is not null && contentHash is not null)
                {
                    var cacheKey = GdscriptFileArtifactCache.BuildKey(filePath, contentHash, projectRootPath);
                    _artifactCache.Set(cacheKey, new CachedGdscriptFileArtifact(filePath, contentHash, extraction, fileReferences, fileWarnings));
                }
            }

            symbols.AddRange(extraction.Symbols);
            symbolsByFile[filePath] = extraction.Symbols;
            scopePathsByFile[filePath] = extraction.LineScopes;
            resourceLiteralsByFile[filePath] = extraction.ResourceLiterals;
            fileContexts[filePath] = new GdFileResolutionContext(
                filePath,
                extraction.DeclaredClassName,
                extraction.ClassSymbolId,
                extraction.FileExtendsTarget,
                extraction.InnerClassExtends,
                extraction.PreloadAliases,
                extraction.NodePathInitializers,
                extraction.VariableReassignmentLines);

            rawReferences.AddRange(fileReferences);
        }
        swExtract.Stop();

        // Stage 4: Build global O(1) index + inheritance graph and resolve every reference
        var swResolve = Stopwatch.StartNew();
        var resolver = new GdscriptSymbolResolver();
        resolver.BuildIndex(
            symbols,
            autoloadNames,
            autoloadFiles,
            scopePathsByFile,
            fileContexts,
            resourceTargets,
            sceneNodeScripts,
            cancellationToken);

        foreach (var inhWarning in resolver.Warnings)
            warnings.Add(inhWarning);

        var references = new List<ParsedCodeReference>(rawReferences.Count);
        foreach (var reference in rawReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceSymbols = symbolsByFile.GetValueOrDefault(reference.SourceFilePath, []);
            references.Add(resolver.Resolve(reference, sourceSymbols, cancellationToken));
        }
        swResolve.Stop();

        // Stage 5: Module projection
        var swModules = Stopwatch.StartNew();
        var modules = CodeModuleProjection.Project(
            allFilePaths ?? files.Keys.ToList(), symbols, references, projectRootPath);
        var moduleEdges = CodeModuleProjection.ProjectEdges(symbols, references, modules, projectRootPath);
        swModules.Stop();

        var metrics = new CodeIntelligenceMetrics(
            files.Count,
            filesTokenized,
            filesExtracted,
            cacheHits,
            cacheMisses,
            references.Count,
            swExtract.Elapsed.TotalMilliseconds,
            swResolve.Elapsed.TotalMilliseconds,
            swModules.Elapsed.TotalMilliseconds);

        return new CodeIntelligenceResult(
            CurrentPipelineVersion,
            GdscriptSymbolResolver.CurrentResolverVersion,
            symbols,
            references,
            modules,
            moduleEdges,
            warnings,
            resourceLiteralsByFile,
            metrics);
    }

    /// <summary>
    /// When a file artifact is reused from the Level-1 cache, re-check its `ResourceLoad` and
    /// path-based `Inheritance` targets against the CURRENT revision's resource & UID inventory
    /// so adding/deleting a scene, texture, or `.uid` never produces stale resource resolution.
    /// </summary>
    private static IReadOnlyList<ParsedCodeReference> RebindCachedResourceLoads(
        IReadOnlyList<ParsedCodeReference> cachedRefs,
        IReadOnlyDictionary<string, string> resourceTargets,
        IReadOnlyDictionary<string, string>? uidTargets)
    {
        List<ParsedCodeReference>? rebound = null;
        for (var i = 0; i < cachedRefs.Count; i++)
        {
            var r = cachedRefs[i];
            if (r.ReferenceKind is not (CodeReferenceKinds.ResourceLoad or CodeReferenceKinds.Inheritance))
                continue;
            if (string.IsNullOrEmpty(r.TargetName) ||
                (!r.TargetName.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal) &&
                 !r.TargetName.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal)))
                continue;

            string? resolved = null;
            if (r.TargetName.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
                resourceTargets.TryGetValue(r.TargetName, out resolved);
            else if (uidTargets is not null)
                uidTargets.TryGetValue(r.TargetName, out resolved);

            var status = resolved is not null ? CodeResolutionStatuses.Resolved : CodeResolutionStatuses.Unresolved;
            if (status == r.ResolutionStatus && string.Equals(resolved, r.TargetFilePath, StringComparison.Ordinal))
                continue;

            rebound ??= [.. cachedRefs];
            rebound[i] = r with
            {
                ResolutionStatus = status,
                TargetFilePath = resolved,
                CandidateCount = resolved is not null ? 1 : 0
            };
        }
        return rebound ?? cachedRefs;
    }

    internal static IReadOnlyDictionary<string, string> BuildCanonicalResourceTargets(
        IEnumerable<string> scriptPaths,
        IReadOnlyCollection<string>? allFilePaths,
        IReadOnlyDictionary<string, string>? additionalResourceTargets,
        string? projectRootPath)
    {
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);

        void Register(string repoRelPath)
        {
            var resUri = GodotPathIdentity.ToResPath(repoRelPath, projectRootPath);
            targets[resUri] = repoRelPath;
        }

        if (allFilePaths is not null)
        {
            foreach (var p in allFilePaths) Register(p);
        }

        foreach (var p in scriptPaths) Register(p);

        if (additionalResourceTargets is not null)
        {
            foreach (var (resUri, repoPath) in additionalResourceTargets)
                targets[resUri] = repoPath;
        }

        return targets;
    }

    private static string ComputeSha256(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
}
