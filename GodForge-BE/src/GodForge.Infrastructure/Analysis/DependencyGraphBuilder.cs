using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GodForge.Application.Common.Interfaces;
using GodForge.Domain.Entities.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Analysis;

public sealed class DependencyGraphBuilder : IDependencyGraphBuilder
{
    private const int DefaultMaxGraphNodes = 50_000;
    private const int DefaultMaxGraphEdges = 250_000;

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".godot", ".import", "node_modules", "bin", "obj", "dist", "build", "vendor", ".cache"
    };

    private static readonly Regex ExtResourceRegex = new(
        @"\[ext_resource\s+[^\]]*\bpath=""(?<path>res://[^""]+)""[^\]]*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private readonly RepositoryProcessingSettings _settings;
    private readonly IClock _clock;

    public DependencyGraphBuilder(IOptions<RepositoryProcessingSettings> settings, IClock clock)
    {
        _settings = settings.Value;
        _clock = clock;
    }

    public async Task<(DependencyGraphSnapshot Snapshot, IReadOnlyList<DependencyGraphNode> Nodes, IReadOnlyList<DependencyGraphEdge> Edges)> BuildAsync(
        Guid projectId,
        Guid repositoryId,
        Guid snapshotId,
        Guid analysisRunId,
        string workspacePath,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Repository workspace does not exist.");

        var projectRoot = GodotProjectRootDiscovery.Discover(
            root,
            maxManifestBytes: Math.Min(GodotManifestParser.DefaultMaxManifestBytes, _settings.MaxTextFileBytes),
            cancellationToken: cancellationToken);
        var projectRootPath = projectRoot.HasProject ? projectRoot.ProjectRootPath : null;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var files = Directory.EnumerateFiles(root, "*", options)
            .Where(path => !IsIgnored(root, path) && IsTrackedFile(path))
            .Where(path =>
            {
                var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                return !projectRoot.HasProject || GodotPathIdentity.BelongsToProject(rel, projectRootPath, projectRoot.CandidateRoots);
            })
            .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.Ordinal)
            .Take(Math.Min(_settings.MaxFiles, DefaultMaxGraphNodes))
            .ToList();

        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var existingResPaths = new HashSet<string>(
            files.Select(f => GodotPathIdentity.ToResPath(Path.GetRelativePath(root, f).Replace('\\', '/'), projectRootPath)),
            pathComparer);

        var graphSnapshotId = Guid.NewGuid();
        var nodes = new Dictionary<string, (string Type, string RelativePath, string Label, bool IsMissing)>(pathComparer);
        var rawEdges = new List<(string Source, string Target, string Relation)>();
        var tokenizer = new GdscriptTokenizer();
        var symbolExtractor = new GdscriptSymbolExtractor();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(root, file).Replace('\\', '/');
            var nodeKey = GodotPathIdentity.ToResPath(relativePath, projectRootPath);
            var nodeType = GetNodeType(file);

            if (!nodes.ContainsKey(nodeKey))
                nodes[nodeKey] = (nodeType, relativePath, Path.GetFileName(file), false);

            if (new FileInfo(file).Length > _settings.MaxTextFileBytes) continue;

            try
            {
                var content = await File.ReadAllTextAsync(file, cancellationToken);
                if (nodeType is "scene" or "resource")
                {
                    foreach (Match match in ExtResourceRegex.Matches(content))
                    {
                        var targetPath = match.Groups["path"].Value;
                        var targetRel = GodotPathIdentity.ResolveResPath(targetPath, projectRootPath);
                        if (targetRel is null || !GodotPathIdentity.IsSafeWorkspaceRelativePath(root, targetRel)) continue;
                        EnsureTargetNode(nodes, targetPath, targetRel, existingResPaths);
                        rawEdges.Add((nodeKey, targetPath, GetRelation(nodeType, nodes[targetPath].Type)));
                    }
                }
                else if (file.EndsWith(".gd", StringComparison.OrdinalIgnoreCase))
                {
                    // Token-based GDScript dependency extraction (ignores comments & non-load string literals!)
                    var tokens = tokenizer.Tokenize(content, cancellationToken);
                    var extraction = symbolExtractor.ExtractDetailedFromTokens(relativePath, tokens, null, cancellationToken);
                    foreach (var lit in extraction.ResourceLiterals)
                    {
                        if (!lit.LiteralPath.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal)) continue;
                        var targetRel = GodotPathIdentity.ResolveResPath(lit.LiteralPath, projectRootPath);
                        if (targetRel is null || !GodotPathIdentity.IsSafeWorkspaceRelativePath(root, targetRel)) continue;
                        EnsureTargetNode(nodes, lit.LiteralPath, targetRel, existingResPaths);
                        rawEdges.Add((nodeKey, lit.LiteralPath, NormalizeScriptRelation(lit.Operation)));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                // Ignore read errors for dependency extraction
            }
        }

        var uniqueEdges = new List<DependencyGraphEdge>();
        var edgeKeys = new HashSet<string>(pathComparer);
        var adjacency = new Dictionary<string, List<string>>(pathComparer);
        var inDegree = new Dictionary<string, int>(pathComparer);
        var outDegree = new Dictionary<string, int>(pathComparer);

        foreach (var (src, tgt, rel) in rawEdges
            .OrderBy(e => e.Source, StringComparer.Ordinal)
            .ThenBy(e => e.Target, StringComparer.Ordinal)
            .ThenBy(e => e.Relation, StringComparer.Ordinal))
        {
            if (uniqueEdges.Count >= DefaultMaxGraphEdges) break;
            var key = $"{src}|{tgt}|{rel}";
            if (!edgeKeys.Add(key)) continue;
            uniqueEdges.Add(DependencyGraphEdge.Create(graphSnapshotId, src, tgt, rel, 1.0m));
            if (!adjacency.TryGetValue(src, out var list)) adjacency[src] = list = [];
            list.Add(tgt);
            outDegree[src] = outDegree.GetValueOrDefault(src) + 1;
            inDegree[tgt] = inDegree.GetValueOrDefault(tgt) + 1;
        }

        // Iterative Tarjan's Strongly Connected Components (stack-safe for deep graphs)
        var orderedNodeKeys = nodes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var cycles = DetectCycles(orderedNodeKeys, adjacency, cancellationToken);
        var cyclicNodes = new HashSet<string>(cycles.SelectMany(c => c), pathComparer);

        var finalNodes = nodes
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv =>
            {
                var metrics = JsonSerializer.Serialize(new
                {
                    inDegree = inDegree.GetValueOrDefault(kv.Key),
                    outDegree = outDegree.GetValueOrDefault(kv.Key),
                    isMissing = kv.Value.IsMissing,
                    inCycle = cyclicNodes.Contains(kv.Key)
                });
                return DependencyGraphNode.Create(
                    graphSnapshotId,
                    kv.Key,
                    kv.Value.Type,
                    kv.Value.RelativePath,
                    kv.Value.Label,
                    metrics);
            })
            .ToList();

        // Full canonical graph fingerprint reflecting nodes, types, missing status, cycles, AND edges
        var fingerprint = new StringBuilder(finalNodes.Count * 48 + uniqueEdges.Count * 48);
        fingerprint.Append("nodes:").Append(finalNodes.Count).Append("|edges:").Append(uniqueEdges.Count).Append("|cycles:").Append(cycles.Count).Append('\n');
        foreach (var n in finalNodes)
            fingerprint.Append('N').Append('|').Append(n.NodeKey).Append('|').Append(n.NodeType).Append('|').Append(n.MetricsJson).Append('\n');
        foreach (var e in uniqueEdges)
            fingerprint.Append('E').Append('|').Append(e.SourceNodeKey).Append('|').Append(e.TargetNodeKey).Append('|').Append(e.Relation).Append('\n');

        var graphHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint.ToString()))).ToLowerInvariant();

        var snapshot = DependencyGraphSnapshot.Create(
            projectId,
            repositoryId,
            snapshotId,
            analysisRunId,
            graphHash,
            finalNodes.Count,
            uniqueEdges.Count,
            cycles.Count,
            _clock.UtcNow,
            graphSnapshotId);

        return (snapshot, finalNodes, uniqueEdges);
    }

    /// <summary>
    /// Iterative Tarjan's Strongly Connected Components algorithm with explicit stack,
    /// deterministic vertex ordering, self-loop detection, and cancellation support.
    /// Never overflows the call stack on deep dependency chains.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> DetectCycles(
        IReadOnlyList<string> allNodes,
        IReadOnlyDictionary<string, List<string>> adjacency,
        CancellationToken cancellationToken = default)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var index = 0;
        var indices = new Dictionary<string, int>(allNodes.Count, comparer);
        var lowLink = new Dictionary<string, int>(allNodes.Count, comparer);
        var onStack = new HashSet<string>(comparer);
        var tarjanStack = new Stack<string>();
        var callStack = new Stack<(string Node, IReadOnlyList<string>? Neighbors, int NeighborIndex)>();
        var cycles = new List<IReadOnlyList<string>>();

        foreach (var startNode in allNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (indices.ContainsKey(startNode)) continue;

            indices[startNode] = index;
            lowLink[startNode] = index;
            index++;
            tarjanStack.Push(startNode);
            onStack.Add(startNode);
            adjacency.TryGetValue(startNode, out var startNeighbors);
            callStack.Push((startNode, startNeighbors, 0));

            while (callStack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (v, neighbors, cursor) = callStack.Pop();

                if (neighbors is not null && cursor < neighbors.Count)
                {
                    // Resume v at next neighbor after processing w
                    callStack.Push((v, neighbors, cursor + 1));
                    var w = neighbors[cursor];

                    if (!indices.ContainsKey(w))
                    {
                        indices[w] = index;
                        lowLink[w] = index;
                        index++;
                        tarjanStack.Push(w);
                        onStack.Add(w);
                        adjacency.TryGetValue(w, out var wNeighbors);
                        callStack.Push((w, wNeighbors, 0));
                    }
                    else if (onStack.Contains(w))
                    {
                        lowLink[v] = Math.Min(lowLink[v], indices[w]);
                    }
                }
                else
                {
                    // Propagate lowLink back to caller on explicit stack
                    if (callStack.Count > 0)
                    {
                        var parent = callStack.Peek().Node;
                        lowLink[parent] = Math.Min(lowLink[parent], lowLink[v]);
                    }

                    if (lowLink[v] == indices[v])
                    {
                        var scc = new List<string>();
                        while (true)
                        {
                            var w = tarjanStack.Pop();
                            onStack.Remove(w);
                            scc.Add(w);
                            if (comparer.Equals(w, v)) break;
                        }

                        if (scc.Count > 1)
                        {
                            scc.Sort(StringComparer.Ordinal);
                            cycles.Add(scc);
                        }
                        else if (scc.Count == 1 && neighbors is not null && neighbors.Any(e => comparer.Equals(e, v)))
                        {
                            cycles.Add(scc);
                        }
                    }
                }
            }
        }

        cycles.Sort((a, b) => string.CompareOrdinal(a[0], b[0]));
        return cycles;
    }

    /// <summary>
    /// Extracts an actual directed witness cycle path inside a strongly connected component
    /// (verifying every step corresponds to a real edge in <paramref name="adjacency"/>).
    /// </summary>
    public static IReadOnlyList<string> ExtractCycleWitness(
        IReadOnlyList<string> scc,
        IReadOnlyDictionary<string, List<string>> adjacency)
    {
        if (scc.Count == 0) return [];
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var memberSet = new HashSet<string>(scc, comparer);
        var start = scc[0];

        if (scc.Count == 1)
            return [start, start];

        // BFS shortest cycle from start back to start strictly inside the SCC
        var parent = new Dictionary<string, string>(comparer);
        var queue = new Queue<string>();
        if (adjacency.TryGetValue(start, out var firstNeighbors))
        {
            foreach (var n in firstNeighbors.Where(memberSet.Contains).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (comparer.Equals(n, start)) return [start, start];
                if (parent.TryAdd(n, start)) queue.Enqueue(n);
            }
        }

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (!adjacency.TryGetValue(curr, out var nexts)) continue;
            foreach (var n in nexts.Where(memberSet.Contains).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (comparer.Equals(n, start))
                {
                    var path = new List<string> { start };
                    var trace = curr;
                    while (!comparer.Equals(trace, start))
                    {
                        path.Add(trace);
                        trace = parent[trace];
                    }
                    path.Add(start);
                    path.Reverse();
                    return path;
                }
                if (parent.TryAdd(n, curr)) queue.Enqueue(n);
            }
        }

        return scc;
    }

    private static void EnsureTargetNode(
        Dictionary<string, (string Type, string RelativePath, string Label, bool IsMissing)> nodes,
        string targetPath,
        string targetRelative,
        HashSet<string> existingResPaths)
    {
        if (nodes.ContainsKey(targetPath)) return;
        nodes[targetPath] = (GetNodeType(targetRelative), targetRelative, Path.GetFileName(targetRelative), !existingResPaths.Contains(targetPath));
    }

    private static bool IsIgnored(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(IgnoredDirectories.Contains);
    }

    private static bool IsTrackedFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".tscn" or ".gd" or ".cs" or ".tres" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".wav" or ".ogg" or ".mp3" or ".glb" or ".gltf" or ".gdshader" or ".json";
    }

    private static string GetNodeType(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".tscn" => "scene",
            ".gd" or ".cs" => "script",
            ".tres" or ".gdshader" => "resource",
            _ => "asset"
        };
    }

    private static string GetRelation(string sourceType, string targetType)
    {
        if (sourceType == "scene" && targetType == "scene") return "instances";
        if (sourceType == "scene" && targetType == "script") return "attaches";
        if (sourceType == "scene" && targetType == "resource") return "uses";
        if (sourceType == "scene" && targetType == "asset") return "references";
        return "references";
    }

    private static string NormalizeScriptRelation(string operation)
        => operation.ToLowerInvariant() switch
        {
            "extends" => "extends",
            "preload" => "preload",
            _ => "load"
        };
}
