using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Metadata;

/// <summary>
/// A revision-bound symbol usage produced by the deterministic code
/// intelligence pipeline.
/// </summary>
/// <remarks>
/// <para>
/// Every reference keeps its exact source location so the UI can highlight the
/// precise syntactic reference rather than the first textual occurrence of the
/// identifier.
/// </para>
/// <para>
/// The resolution state is one of the explicit statuses defined by
/// <c>CodeResolutionStatuses</c>. GodForge never fabricates a numeric
/// confidence value: an ambiguous reference stays ambiguous and a dynamic
/// reference stays dynamic.
/// </para>
/// </remarks>
public sealed class CodeReference : BaseEntity
{
    public Guid RepositoryId { get; private set; }
    public Guid SnapshotId { get; private set; }
    public Guid MetadataRunId { get; private set; }

    /// <summary>Stable identity of the reference within the revision.</summary>
    public string ReferenceId { get; private set; } = default!;

    /// <summary>Repository-relative path of the file that contains the usage.</summary>
    public string SourceFilePath { get; private set; } = default!;

    /// <summary>Stable identity of the enclosing declaration, when there is one.</summary>
    public string? SourceSymbolId { get; private set; }

    /// <summary>Stable identity of the resolved target, when it was resolved.</summary>
    public string? TargetSymbolId { get; private set; }

    /// <summary>Repository-relative path of the resolved target, when known.</summary>
    public string? TargetFilePath { get; private set; }

    /// <summary>Qualified name of the resolved target, when known.</summary>
    public string? TargetName { get; private set; }

    /// <summary>Canonical reference kind, e.g. <c>method_call</c>.</summary>
    public string ReferenceKind { get; private set; } = default!;

    /// <summary>Canonical resolution status, e.g. <c>resolved</c>.</summary>
    public string ResolutionStatus { get; private set; } = default!;

    /// <summary>Explainable, structured resolution evidence.</summary>
    public string? EvidenceJson { get; private set; }

    /// <summary>Number of valid targets when the reference is ambiguous.</summary>
    public int CandidateCount { get; private set; }

    public int RangeStartLine { get; private set; }
    public int RangeStartColumn { get; private set; }
    public int RangeEndLine { get; private set; }
    public int RangeEndColumn { get; private set; }

    public int IdentifierStartLine { get; private set; }
    public int IdentifierStartColumn { get; private set; }
    public int IdentifierEndLine { get; private set; }
    public int IdentifierEndColumn { get; private set; }

    /// <summary>The derived architecture module the usage was projected into.</summary>
    public string? ModuleKey { get; private set; }

    /// <summary>Version of the resolver that produced the resolution state.</summary>
    public string? ResolverVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private CodeReference() { } // EF Core

    public static CodeReference Create(
        Guid repositoryId,
        Guid snapshotId,
        Guid metadataRunId,
        string referenceId,
        string sourceFilePath,
        string? sourceSymbolId,
        string? targetSymbolId,
        string? targetFilePath,
        string? targetName,
        string referenceKind,
        string resolutionStatus,
        string? evidenceJson,
        int candidateCount,
        int rangeStartLine,
        int rangeStartColumn,
        int rangeEndLine,
        int rangeEndColumn,
        int identifierStartLine,
        int identifierStartColumn,
        int identifierEndLine,
        int identifierEndColumn,
        string? moduleKey,
        string? resolverVersion)
    {
        return new CodeReference
        {
            Id = Guid.NewGuid(),
            RepositoryId = repositoryId,
            SnapshotId = snapshotId,
            MetadataRunId = metadataRunId,
            ReferenceId = referenceId,
            SourceFilePath = sourceFilePath,
            SourceSymbolId = sourceSymbolId,
            TargetSymbolId = targetSymbolId,
            TargetFilePath = targetFilePath,
            TargetName = targetName,
            ReferenceKind = referenceKind,
            ResolutionStatus = resolutionStatus,
            EvidenceJson = evidenceJson,
            CandidateCount = candidateCount,
            RangeStartLine = rangeStartLine,
            RangeStartColumn = rangeStartColumn,
            RangeEndLine = rangeEndLine,
            RangeEndColumn = rangeEndColumn,
            IdentifierStartLine = identifierStartLine,
            IdentifierStartColumn = identifierStartColumn,
            IdentifierEndLine = identifierEndLine,
            IdentifierEndColumn = identifierEndColumn,
            ModuleKey = moduleKey,
            ResolverVersion = resolverVersion,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }
}
