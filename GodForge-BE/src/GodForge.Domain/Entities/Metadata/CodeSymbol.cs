using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Metadata;

/// <summary>
/// A revision-bound symbol declaration produced by the deterministic code
/// intelligence pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="StableSymbolId"/> is the identity of the symbol. It is
/// derived from the repository-relative file path, the qualified name and the
/// symbol kind, never from the bare symbol name. Two functions called
/// <c>add_item</c> in different files therefore keep distinct identities and
/// can never be merged by accident.
/// </para>
/// <para>
/// All source ranges use the 1-based, UTF-16 column convention documented on
/// the analysis models, so a range maps back onto the exact source the
/// developer sees in the repository.
/// </para>
/// </remarks>
public sealed class CodeSymbol : BaseEntity
{
    public Guid RepositoryId { get; private set; }
    public Guid SnapshotId { get; private set; }
    public Guid MetadataRunId { get; private set; }

    /// <summary>Stable, revision-independent identity of the declaration.</summary>
    public string StableSymbolId { get; private set; } = default!;

    /// <summary>Repository-relative path of the declaring file.</summary>
    public string FilePath { get; private set; } = default!;

    /// <summary>The Godot project root the declaration belongs to.</summary>
    public string? ProjectRootPath { get; private set; }

    /// <summary>Canonical symbol kind, e.g. <c>method</c>.</summary>
    public string SymbolKind { get; private set; } = default!;

    public string Name { get; private set; } = default!;

    /// <summary>Dotted qualified name, e.g. <c>Inventory.add_item</c>.</summary>
    public string QualifiedName { get; private set; } = default!;

    /// <summary>Stable identity of the lexical parent, when there is one.</summary>
    public string? ParentSymbolId { get; private set; }

    /// <summary>The lexical scope path the declaration lives in.</summary>
    public string ScopePath { get; private set; } = default!;

    public string? DeclaredType { get; private set; }

    public string? Signature { get; private set; }

    public int DeclarationStartLine { get; private set; }
    public int DeclarationStartColumn { get; private set; }
    public int DeclarationEndLine { get; private set; }
    public int DeclarationEndColumn { get; private set; }

    public int IdentifierStartLine { get; private set; }
    public int IdentifierStartColumn { get; private set; }
    public int IdentifierEndLine { get; private set; }
    public int IdentifierEndColumn { get; private set; }

    public bool IsDefinition { get; private set; }

    /// <summary>Content hash of the declaring file, bound to the revision.</summary>
    public string? ContainerHash { get; private set; }

    /// <summary>The derived architecture module the declaration was projected into.</summary>
    public string? ModuleKey { get; private set; }

    /// <summary>Version of the parser that produced the declaration.</summary>
    public string? ParserVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private CodeSymbol() { } // EF Core

    public static CodeSymbol Create(
        Guid repositoryId,
        Guid snapshotId,
        Guid metadataRunId,
        string stableSymbolId,
        string filePath,
        string? projectRootPath,
        string symbolKind,
        string name,
        string qualifiedName,
        string? parentSymbolId,
        string scopePath,
        string? declaredType,
        string? signature,
        int declarationStartLine,
        int declarationStartColumn,
        int declarationEndLine,
        int declarationEndColumn,
        int identifierStartLine,
        int identifierStartColumn,
        int identifierEndLine,
        int identifierEndColumn,
        bool isDefinition,
        string? containerHash,
        string? moduleKey,
        string? parserVersion)
    {
        return new CodeSymbol
        {
            Id = Guid.NewGuid(),
            RepositoryId = repositoryId,
            SnapshotId = snapshotId,
            MetadataRunId = metadataRunId,
            StableSymbolId = stableSymbolId,
            FilePath = filePath,
            ProjectRootPath = projectRootPath,
            SymbolKind = symbolKind,
            Name = name,
            QualifiedName = qualifiedName,
            ParentSymbolId = parentSymbolId,
            ScopePath = scopePath,
            DeclaredType = declaredType,
            Signature = signature,
            DeclarationStartLine = declarationStartLine,
            DeclarationStartColumn = declarationStartColumn,
            DeclarationEndLine = declarationEndLine,
            DeclarationEndColumn = declarationEndColumn,
            IdentifierStartLine = identifierStartLine,
            IdentifierStartColumn = identifierStartColumn,
            IdentifierEndLine = identifierEndLine,
            IdentifierEndColumn = identifierEndColumn,
            IsDefinition = isDefinition,
            ContainerHash = containerHash,
            ModuleKey = moduleKey,
            ParserVersion = parserVersion,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }
}
