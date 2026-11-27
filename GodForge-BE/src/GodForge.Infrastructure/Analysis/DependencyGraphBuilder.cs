using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GodForge.Application.Common.Interfaces;
using GodForge.Domain.Entities.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Analysis;

public sealed class DependencyGraphBuilder : IDependencyGraphBuilder
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".godot", ".import", "node_modules", "bin", "obj", "dist", "build", "vendor", ".cache"
    };

    private static readonly Regex ExtResourceRegex = new(
        @"\[ext_resource\s+[^\]]*\bpath=""(?<path>res://[^""]+)""[^\]]*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex ScriptDependenciesRegex = new(
        @"(?<operation>extends|preload|load)\s*\(?\s*""(?<path>res://[^""]+)""",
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

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var files = Directory.EnumerateFiles(root, "*", options)
            .Where(path => !IsIgnored(root, path) && IsTrackedFile(path))
            .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.Ordinal)
            .Take(_settings.MaxFiles + 1)
            .ToList();

        var existingPaths = new HashSet<string>(
            files.Select(f => $"res://{Path.GetRelativePath(root, f).Replace('\\', '/')}"),
            StringComparer.OrdinalIgnoreCase);

        var graphSnapshotId = Guid.NewGuid();
        var nodes = new Dictionary<string, (string Type, string RelativePath, string Label, bool IsMissing)>(StringComparer.OrdinalIgnoreCase);
        var rawEdges = new List<(string Source, string Target, string Relation)>();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(root, file).Replace('\\', '/');
            var nodeKey = $"res://{relativePath}";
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
                        EnsureTargetNode(nodes, targetPath, existingPaths);
                        rawEdges.Add((nodeKey, targetPath, GetRelation(nodeType, nodes[targetPath].Type)));
                    }
                }
                else if (nodeType == "script")
                {
                    foreach (Match match in ScriptDependenciesRegex.Matches(content))
                    {
                        var targetPath = match.Groups["path"].Value;
                        EnsureTargetNode(nodes, targetPath, existingPaths);
                        rawEdges.Add((nodeKey, targetPath, NormalizeScriptRelation(match.Groups["operation"].Value)));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                // Ignore read errors for dependency extraction
            }
        }

        var uniqueEdges = new List<DependencyGraphEdge>();
        var edgeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var adjacency = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var outDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var (src, tgt, rel) in rawEdges.OrderBy(e => e.Source, StringComparer.Ordinal).ThenBy(e => e.Target, StringComparer.Ordinal).ThenBy(e => e.Relation, StringComparer.Ordinal))
        {
            var key = $"{src}|{tgt}|{rel}";
            if (!edgeKeys.Add(key)) continue;
            uniqueEdges.Add(DependencyGraphEdge.Create(graphSnapshotId, src, tgt, rel, 1.0m));
            if (!adjacency.TryGetValue(src, out var list)) adjacency[src] = list = new List<string>();
            list.Add(tgt);
            outDegree[src] = outDegree.GetValueOrDefault(src) + 1;
            inDegree[tgt] = inDegree.GetValueOrDefault(tgt) + 1;
        }

        // Tarjan's Strongly Connected Components algorithm for deterministic cycle detection
        var cycles = DetectCycles(nodes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), adjacency);
        var cyclicNodes = new HashSet<string>(cycles.SelectMany(c => c), StringComparer.OrdinalIgnoreCase);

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

        var graphHashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", edgeKeys.OrderBy(k => k, StringComparer.Ordinal))));
        var graphHash = Convert.ToHexString(graphHashBytes).ToLowerInvariant();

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

    public static IReadOnlyList<IReadOnlyList<string>> DetectCycles(
        IReadOnlyList<string> allNodes,
        IReadOnlyDictionary<string, List<string>> adjacency)
    {
        var index = 0;
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lowLink = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var onStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        var cycles = new List<IReadOnlyList<string>>();

        void StrongConnect(string v)
        {
            indices[v] = index;
            lowLink[v] = index;
            index++;
            stack.Push(v);
            onStack.Add(v);

            if (adjacency.TryGetValue(v, out var neighbors))
            {
                foreach (var w in neighbors)
                {
                    if (!indices.ContainsKey(w))
                    {
                        StrongConnect(w);
                        lowLink[v] = Math.Min(lowLink[v], lowLink[w]);
                    }
                    else if (onStack.Contains(w))
                    {
                        lowLink[v] = Math.Min(lowLink[v], indices[w]);
                    }
                }
            }

            if (lowLink[v] == indices[v])
            {
                var scc = new List<string>();
                while (true)
                {
                    var w = stack.Pop();
                    onStack.Remove(w);
                    scc.Add(w);
                    if (string.Equals(w, v, StringComparison.OrdinalIgnoreCase)) break;
                }

                if (scc.Count > 1)
                {
                    scc.Sort(StringComparer.Ordinal);
                    cycles.Add(scc);
                }
                else if (scc.Count == 1 && adjacency.TryGetValue(v, out var selfEdges) && selfEdges.Any(e => string.Equals(e, v, StringComparison.OrdinalIgnoreCase)))
                {
                    cycles.Add(scc);
                }
            }
        }

        foreach (var node in allNodes)
        {
            if (!indices.ContainsKey(node))
                StrongConnect(node);
        }

        return cycles;
    }

    private static void EnsureTargetNode(
        Dictionary<string, (string Type, string RelativePath, string Label, bool IsMissing)> nodes,
        string targetPath,
        HashSet<string> existingPaths)
    {
        if (nodes.ContainsKey(targetPath)) return;
        var targetRelative = targetPath.StartsWith("res://", StringComparison.Ordinal) ? targetPath["res://".Length..] : targetPath;
        nodes[targetPath] = (GetNodeType(targetRelative), targetRelative, Path.GetFileName(targetRelative), !existingPaths.Contains(targetPath));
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
