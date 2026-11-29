using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Metadata;

/// <summary>
/// An aggregated relationship between two derived architecture modules.
/// </summary>
/// <remarks>
/// <para>
/// A module edge is a projection of real file-level and symbol-level
/// relationships. It never invents an edge to make a layout look attractive,
/// and it keeps the underlying reference and file counts so the relationship
/// can always be drilled down to the files and code that produced it.
/// </para>
/// <para>
/// A cycle in the aggregated module graph does not prove that a cycle exists
/// in the underlying file graph; the two graphs are deliberately kept apart.
/// </para>
/// </remarks>
public sealed class CodeModuleEdge : BaseEntity
{
    public Guid RepositoryId { get; private set; }
    public Guid SnapshotId { get; private set; }
    public Guid MetadataRunId { get; private set; }

    public string SourceModuleKey { get; private set; } = default!;
    public string TargetModuleKey { get; private set; } = default!;

    /// <summary>The relationship kind shared by the aggregated file relationships.</summary>
    public string RelationKind { get; private set; } = default!;

    /// <summary>Number of symbol-level references that back this edge.</summary>
    public int ReferenceCount { get; private set; }

    /// <summary>Number of distinct file relationships that back this edge.</summary>
    public int FileEdgeCount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private CodeModuleEdge() { } // EF Core

    public static CodeModuleEdge Create(
        Guid repositoryId,
        Guid snapshotId,
        Guid metadataRunId,
        string sourceModuleKey,
        string targetModuleKey,
        string relationKind,
        int referenceCount,
        int fileEdgeCount)
    {
        return new CodeModuleEdge
        {
            Id = Guid.NewGuid(),
            RepositoryId = repositoryId,
            SnapshotId = snapshotId,
            MetadataRunId = metadataRunId,
            SourceModuleKey = sourceModuleKey,
            TargetModuleKey = targetModuleKey,
            RelationKind = relationKind,
            ReferenceCount = referenceCount,
            FileEdgeCount = fileEdgeCount,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }
}
