using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Metadata;

/// <summary>
/// A derived architecture module.
/// </summary>
/// <remarks>
/// <para>
/// Modules are discovered from real project evidence - the Godot project root
/// and the directory structure underneath it. The label is a neutral folder
/// name; GodForge never asserts a business domain that the analyzed code does
/// not prove.
/// </para>
/// <para>
/// The module key is derived from the project-root-relative path, so it stays
/// stable across revisions as long as the directory layout does not change.
/// </para>
/// </remarks>
public sealed class CodeModule : BaseEntity
{
    public Guid RepositoryId { get; private set; }
    public Guid SnapshotId { get; private set; }
    public Guid MetadataRunId { get; private set; }

    /// <summary>Stable, project-root-relative identity of the module.</summary>
    public string ModuleKey { get; private set; } = default!;

    /// <summary>Neutral display label.</summary>
    public string Label { get; private set; } = default!;

    /// <summary>How the module was detected, e.g. <c>project_root_directory</c>.</summary>
    public string DetectionBasis { get; private set; } = default!;

    public int FileCount { get; private set; }
    public int SceneCount { get; private set; }
    public int ScriptCount { get; private set; }
    public int ResourceCount { get; private set; }
    public int AssetCount { get; private set; }
    public int SymbolCount { get; private set; }
    public int ReferenceCount { get; private set; }

    /// <summary>The Godot project root the module was derived from.</summary>
    public string? ProjectRootPath { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private CodeModule() { } // EF Core

    public static CodeModule Create(
        Guid repositoryId,
        Guid snapshotId,
        Guid metadataRunId,
        string moduleKey,
        string label,
        string detectionBasis,
        int fileCount,
        int sceneCount,
        int scriptCount,
        int resourceCount,
        int assetCount,
        int symbolCount,
        int referenceCount,
        string? projectRootPath)
    {
        return new CodeModule
        {
            Id = Guid.NewGuid(),
            RepositoryId = repositoryId,
            SnapshotId = snapshotId,
            MetadataRunId = metadataRunId,
            ModuleKey = moduleKey,
            Label = label,
            DetectionBasis = detectionBasis,
            FileCount = fileCount,
            SceneCount = sceneCount,
            ScriptCount = scriptCount,
            ResourceCount = resourceCount,
            AssetCount = assetCount,
            SymbolCount = symbolCount,
            ReferenceCount = referenceCount,
            ProjectRootPath = projectRootPath,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }
}
