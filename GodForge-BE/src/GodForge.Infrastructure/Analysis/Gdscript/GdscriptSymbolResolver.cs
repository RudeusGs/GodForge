using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// The deterministic symbol resolver.
///
/// <para>
/// The resolver turns extracted references into target declarations using only
/// evidence that is statically available in the analyzed revision. It never
/// selects a candidate arbitrarily: when several targets remain plausible the
/// reference is reported as <c>multiple_candidates</c>, and when the runtime
/// behaviour is decisive it is reported as <c>dynamic</c>.
/// </para>
///
/// <para>
/// <b>Hard rule.</b> A name match alone is never sufficient to declare a
/// relationship. A method called <c>add_item</c> in an unrelated class is not
/// the same symbol as <c>add_item</c> in another class, and GodForge must not
/// pretend otherwise. Name-only matches across files are therefore reported as
/// <c>inferred</c> at best, and never as <c>resolved</c>.
/// </para>
///
/// <para>
/// <b>Visibility rule.</b> A declaration is visible from a reference only when
/// the reference's lexical scope chain contains the declaration's scope chain.
/// The comparison is component-wise, never a string prefix test, so a
/// declaration in one function is never visible from another function that
/// happens to share a name prefix.
/// </para>
///
/// <para>
/// The evidence chain for each resolution is recorded so the UI can explain
/// <em>why</em> two code locations are related.
/// </para>
/// </summary>
public sealed class GdscriptSymbolResolver
{
    /// <summary>Version of the resolution algorithm. Bumping it invalidates incremental baselines.</summary>
    public const string CurrentResolverVersion = "2.0.1";

    private readonly Dictionary<string, List<ParsedCodeSymbol>> _byFileAndName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ParsedCodeSymbol>> _byClassName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ParsedCodeSymbol>> _byQualifiedName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ParsedCodeSymbol> _byId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _autoloadNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _autoloadFiles = new(StringComparer.Ordinal);

    /// <summary>
    /// The lexical scope chain of every line of every analyzed file.
    /// </summary>
    /// <remarks>
    /// The chain is what makes block-level visibility decidable. A reference in
    /// a nested block carries the block scope, so a declaration in a sibling
    /// block is provably not visible to it.
    /// </remarks>
    private readonly Dictionary<string, string> _lineScopePaths = new(StringComparer.Ordinal);

    /// <summary>
    /// The lexical scope chain of every reference, keyed by reference identity.
    /// </summary>
    private readonly Dictionary<string, string> _referenceScopePaths = new(StringComparer.Ordinal);

    /// <summary>
    /// Builds the resolution index from all symbols of the revision.
    /// </summary>
    /// <param name="symbols">Every symbol discovered in the revision.</param>
    /// <param name="autoloadNames">Names declared as autoloads in <c>project.godot</c>.</param>
    /// <param name="autoloadFiles">Maps an autoload name onto the script that implements it.</param>
    /// <param name="scopePaths">
    /// Maps a file path onto the lexical scope chain of each of its lines.
    /// </param>
    public void BuildIndex(
        IReadOnlyCollection<ParsedCodeSymbol> symbols,
        IReadOnlyCollection<string>? autoloadNames = null,
        IReadOnlyDictionary<string, string>? autoloadFiles = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>>? scopePaths = null)
    {
        _byFileAndName.Clear();
        _byClassName.Clear();
        _byQualifiedName.Clear();
        _byId.Clear();
        _autoloadNames.Clear();
        _autoloadFiles.Clear();
        _lineScopePaths.Clear();
        _referenceScopePaths.Clear();

        if (autoloadNames is not null)
        {
            foreach (var name in autoloadNames)
            {
                if (!string.IsNullOrWhiteSpace(name)) _autoloadNames.Add(name.Trim());
            }
        }

        if (autoloadFiles is not null)
        {
            foreach (var (name, file) in autoloadFiles)
            {
                if (!string.IsNullOrWhiteSpace(name)) _autoloadFiles[name.Trim()] = file;
            }
        }

        if (scopePaths is not null)
        {
            foreach (var (filePath, lines) in scopePaths)
            {
                foreach (var (line, scopePath) in lines)
                {
                    _lineScopePaths[ScopeKey(filePath, line)] = scopePath;
                }
            }
        }

        foreach (var symbol in symbols)
        {
            _byId[symbol.SymbolId] = symbol;

            Add(_byFileAndName, symbol.FilePath, symbol.Name, symbol);
            Add(_byQualifiedName, symbol.QualifiedName, symbol.Name, symbol);

            if (symbol.Kind == CodeSymbolKinds.Class && !string.IsNullOrWhiteSpace(symbol.Name))
                Add(_byClassName, symbol.Name, symbol.Name, symbol);
        }
    }

    /// <summary>
    /// Records the lexical scope chain of a reference.
    /// </summary>
    /// <remarks>
    /// The reference extractor knows the exact scope chain of every reference
    /// it produces, because it walks the same token stream that produced the
    /// scopes. Recording it here keeps the resolver free of any guessing.
    /// </remarks>
    public void RegisterReferenceScope(string referenceId, string scopePath)
        => _referenceScopePaths[referenceId] = scopePath;

    /// <summary>
    /// Resolves a single reference to a target declaration.
    /// </summary>
    /// <param name="reference">The reference to resolve.</param>
    /// <param name="sourceSymbols">All symbols declared in the source file.</param>
    /// <returns>
    /// The resolved reference. When the target cannot be determined with
    /// certainty, the resolution status states exactly why.
    /// </returns>
    public ParsedCodeReference Resolve(ParsedCodeReference reference, IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(sourceSymbols);

        var targetName = reference.TargetName;
        if (string.IsNullOrWhiteSpace(targetName))
            return reference with { ResolutionStatus = CodeResolutionStatuses.Unresolved };

        // 1. Resource load: the target path is already exact.
        if (reference.ReferenceKind == CodeReferenceKinds.ResourceLoad)
        {
            return reference.TargetFilePath is not null
                ? reference with { ResolutionStatus = CodeResolutionStatuses.Resolved, CandidateCount = 1 }
                : reference with { ResolutionStatus = CodeResolutionStatuses.Unresolved };
        }

        // 2. Inheritance: resolve the base class by its declared name.
        if (reference.ReferenceKind == CodeReferenceKinds.Inheritance)
        {
            return ResolveByClassName(reference, targetName);
        }

        var receiver = ReadReceiverName(reference.EvidenceJson);

        // 3. Object instantiation: `SomeClass.new()` targets the class
        //    declaration named by the receiver.
        if (reference.ReferenceKind == CodeReferenceKinds.Instantiation)
        {
            return ResolveByClassName(reference, targetName);
        }

        // 4. Signal emission and connection: the signal name identifies the
        //    declaration, and the receiver identifies the owning script.
        if (reference.ReferenceKind is CodeReferenceKinds.SignalEmit or CodeReferenceKinds.SignalConnect)
        {
            return ResolveSignal(reference, receiver, targetName, sourceSymbols);
        }

        // 5. Member access on a receiver whose static type is known.
        //    This is the strongest evidence chain GodForge can offer and it is
        //    the only path that may report a cross-file member access as fully
        //    resolved.
        if (receiver is not null)
        {
            return ResolveMemberAccess(reference, receiver, targetName, sourceSymbols);
        }

        // 6. Unqualified access: resolve against the lexical scope of the
        //    source file. A local declaration shadows a member declaration.
        var scoped = ResolveUnqualified(reference, targetName, sourceSymbols);
        if (scoped is not null) return scoped;

        // 7. Class name reference: a declared <c>class_name</c> anywhere in the revision.
        if (reference.ReferenceKind == CodeReferenceKinds.ClassReference)
        {
            return ResolveByClassName(reference, targetName);
        }

        // 8. Unqualified call with no lexical declaration in the source file.
        //    A name-only match in another file is never a resolved relationship;
        //    it is reported as inferred so the UI can present it as a candidate.
        if (reference.ReferenceKind is CodeReferenceKinds.FunctionCall or CodeReferenceKinds.MethodCall)
        {
            return ResolveUnqualifiedCallAcrossRevision(reference, targetName);
        }

        return reference with { ResolutionStatus = CodeResolutionStatuses.Unresolved };
    }

    /// <summary>
    /// The lexical scope chain that contains a reference.
    /// </summary>
    /// <remarks>
    /// The chain is the one recorded by the extractor. When it is unknown, the
    /// file scope is used, which is the outermost scope and therefore the most
    /// permissive — the resolver still refuses to resolve a local declaration
    /// that is provably out of scope.
    /// </remarks>
    private string ScopePathOf(ParsedCodeReference reference)
    {
        if (_referenceScopePaths.TryGetValue(reference.ReferenceId, out var recorded) &&
            !string.IsNullOrEmpty(recorded))
        {
            return recorded;
        }

        if (reference.Range.StartLine > 0 &&
            _lineScopePaths.TryGetValue(ScopeKey(reference.SourceFilePath, reference.Range.StartLine), out var lineScope))
        {
            return lineScope;
        }

        return GdScopePath.FileScope;
    }

    private static string ScopeKey(string filePath, int line) => $"{filePath}|{line}";

    /// <summary>
    /// Resolves an access that carries an explicit receiver.
    /// </summary>
    private ParsedCodeReference ResolveMemberAccess(
        ParsedCodeReference reference,
        string receiver,
        string targetName,
        IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols)
    {
        // An autoload singleton is globally reachable by name — unless a local
        // declaration of the same name shadows it in the current scope. A
        // shadowed local always wins, because the source states it explicitly.
        var shadowed = FindVisibleLocalDeclaration(reference, receiver, sourceSymbols);
        if (shadowed is not null && string.IsNullOrWhiteSpace(shadowed.DeclaredType))
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Dynamic,
                CandidateCount = 0,
                EvidenceJson = Evidence("receiver_shadowed_by_local_declaration", receiver, shadowed.FilePath)
            };
        }

        // An autoload singleton is globally reachable by name.
        if (shadowed is null && _autoloadNames.Contains(receiver))
        {
            if (_autoloadFiles.TryGetValue(receiver, out var autoloadFile))
            {
                var autoloadMembers = _byFileAndName
                    .GetValueOrDefault(autoloadFile, [])
                    .Where(s => s.Name == targetName)
                    .ToList();

                if (autoloadMembers.Count == 1)
                {
                    return reference with
                    {
                        ResolutionStatus = CodeResolutionStatuses.Resolved,
                        TargetSymbolId = autoloadMembers[0].SymbolId,
                        TargetFilePath = autoloadMembers[0].FilePath,
                        TargetName = autoloadMembers[0].QualifiedName,
                        CandidateCount = 1,
                        EvidenceJson = Evidence("autoload_singleton_member", $"{receiver}.{targetName}", autoloadFile)
                    };
                }
            }

            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Inferred,
                CandidateCount = 1,
                EvidenceJson = Evidence("autoload_singleton", receiver, _autoloadFiles.GetValueOrDefault(receiver))
            };
        }

        // A receiver typed as a known project class resolves through that class.
        var receiverType = ResolveReceiverType(reference, receiver, sourceSymbols);
        if (receiverType is null)
        {
            // The receiver has no declared type. The runtime instance decides
            // the target, so the relationship cannot be resolved statically.
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Dynamic,
                CandidateCount = 0,
                EvidenceJson = Evidence("receiver_type_unknown", receiver, null)
            };
        }

        var owner = FindClassSymbol(receiverType);
        if (owner is null)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.External,
                CandidateCount = 0,
                EvidenceJson = Evidence("receiver_type_is_engine_or_external", receiverType, null)
            };
        }

        var members = FindMembersOf(owner, targetName);

        if (members.Count == 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Resolved,
                TargetSymbolId = members[0].SymbolId,
                TargetFilePath = members[0].FilePath,
                TargetName = members[0].QualifiedName,
                CandidateCount = 1,
                EvidenceJson = Evidence("declared_type", $"{receiverType}.{targetName}", owner.FilePath)
            };
        }

        if (members.Count > 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                TargetFilePath = owner.FilePath,
                TargetName = targetName,
                CandidateCount = members.Count,
                EvidenceJson = Evidence("declared_type_multiple_candidates", $"{receiverType}.{targetName}", owner.FilePath)
            };
        }

        // The owner class is known but does not declare the member. The member
        // may still be inherited, so the relationship is unresolved rather than
        // falsely resolved to something else.
        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Unresolved,
            TargetFilePath = owner.FilePath,
            TargetName = targetName,
            CandidateCount = 0,
            EvidenceJson = Evidence("declared_type_member_not_found", $"{receiverType}.{targetName}", owner.FilePath)
        };
    }

    /// <summary>
    /// Finds the members a class declares, including the members it inherits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lookup walks the supported inheritance chain: the class itself, then
    /// the class it extends, and so on. A member declared by a base class is a
    /// legitimate target, and the evidence states which class declares it.
    /// </para>
    /// <para>
    /// When a derived class and a base class both declare the same member, the
    /// derived declaration wins — that is the member the runtime dispatches to
    /// unless the instance is of the base type. The base declaration is reported
    /// separately as a potential override target.
    /// </para>
    /// </remarks>
    private List<ParsedCodeSymbol> FindMembersOf(ParsedCodeSymbol owner, string targetName)
    {
        var result = new List<ParsedCodeSymbol>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        // The declaring class itself.
        var declared = _byFileAndName
            .GetValueOrDefault(owner.FilePath, [])
            .Where(s => s.Name == targetName && IsMemberKind(s.Kind) &&
                (s.ParentSymbolId == owner.SymbolId || (owner.Kind == CodeSymbolKinds.Class && s.ScopePath == GdScopePath.FileScope)))
            .ToList();

        if (declared.Count > 0)
        {
            result.AddRange(declared);
        }

        // The supported inheritance chain.
        foreach (var baseClass in InheritanceChain(owner))
        {
            if (!visited.Add(baseClass)) continue;

            var baseOwner = FindClassSymbol(baseClass);
            if (baseOwner is null) continue;

            var inherited = _byFileAndName
                .GetValueOrDefault(baseOwner.FilePath, [])
                .Where(s => s.Name == targetName && IsMemberKind(s.Kind))
                .ToList();

            // A member that the derived class already declares is not a second
            // candidate: the derived declaration is the effective target.
            if (declared.Count > 0 && inherited.Count > 0) continue;

            result.AddRange(inherited);
        }

        return result;
    }

    private static bool IsMemberKind(string kind)
        => kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function or CodeSymbolKinds.StaticMethod
            or CodeSymbolKinds.MemberVariable or CodeSymbolKinds.ExportedProperty or CodeSymbolKinds.Signal;

    /// <summary>
    /// The supported inheritance chain of a class, nearest base first.
    /// </summary>
    /// <remarks>
    /// The chain is derived from the <c>extends</c> declarations of the
    /// revision. A base class that is not declared in the analyzed source is an
    /// engine class and terminates the chain.
    /// </remarks>
    private IEnumerable<string> InheritanceChain(ParsedCodeSymbol owner)
    {
        var current = owner;
        var guard = 0;

        while (guard++ < 16)
        {
            var baseClass = FindDeclaredBaseClass(current);
            if (string.IsNullOrEmpty(baseClass)) yield break;
            if (IsEngineType(baseClass)) yield break;

            yield return baseClass;

            var baseOwner = FindClassSymbol(baseClass);
            if (baseOwner is null) yield break;
            current = baseOwner;
        }
    }

    /// <summary>
    /// The base class a class extends, when the analyzed source states it.
    /// </summary>
    private string? FindDeclaredBaseClass(ParsedCodeSymbol classSymbol)
        => _declaredBaseClasses.TryGetValue(classSymbol.SymbolId, out var baseClass) ? baseClass : null;

    /// <summary>
    /// The base class declared by each class of the revision.
    /// </summary>
    private readonly Dictionary<string, string> _declaredBaseClasses = new(StringComparer.Ordinal);

    /// <summary>
    /// Registers the base class declared by a class.
    /// </summary>
    public void RegisterBaseClass(string classSymbolId, string baseClassName)
        => _declaredBaseClasses[classSymbolId] = baseClassName;

    /// <summary>
    /// Resolves an unqualified access against the lexical scope of the source file.
    ///
    /// <para>
    /// The lexical scope chain of the reference decides which declarations are
    /// visible. A declaration is visible when the reference's scope chain
    /// contains the declaration's scope chain — compared component by component,
    /// never by string prefix. A declaration in a different function is
    /// therefore never visible, even when it is the only declaration of that
    /// name in the file.
    /// </para>
    /// </summary>
    private ParsedCodeReference? ResolveUnqualified(
        ParsedCodeReference reference,
        string targetName,
        IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols)
    {
        var referenceScope = ScopePathOf(reference);

        // A local declaration (parameter, local variable or constant) shadows a
        // member declaration of the same name.
        var localCandidates = sourceSymbols
            .Where(s => s.Name == targetName &&
                        s.Kind is CodeSymbolKinds.LocalVariable or CodeSymbolKinds.Parameter or CodeSymbolKinds.Constant)
            .ToList();

        // Only the declarations that are lexically visible to the reference are
        // candidates at all. A declaration in an unrelated function is not a
        // candidate — it is provably not the target.
        var visible = localCandidates
            .Where(s => GdScopePath.IsAncestorOrSelf(s.ScopePath, referenceScope))
            .Where(s => s.Kind == CodeSymbolKinds.Parameter || s.ScopePath == GdScopePath.FileScope ||
                s.DeclarationRange.StartLine < reference.Range.StartLine ||
                (s.DeclarationRange.StartLine == reference.Range.StartLine && s.DeclarationRange.StartColumn < reference.Range.StartColumn))
            .ToList();

        if (visible.Count > 0)
        {
            // The declaration that is lexically closest to the reference wins.
            // A parameter shadows a local of the same name in the same scope,
            // and a local shadows a constant declared further out.
            var nearest = visible
                .OrderByDescending(s => GdScopePath.Depth(s.ScopePath))
                .ThenBy(s => s.Kind == CodeSymbolKinds.Parameter ? 0 : 1)
                .ToList();

            var bestDepth = GdScopePath.Depth(nearest[0].ScopePath);
            var closest = nearest
                .Where(s => GdScopePath.Depth(s.ScopePath) == bestDepth)
                .ToList();

            if (closest.Count == 1)
            {
                return Resolved(reference, closest[0], "lexical_scope_declaration");
            }

            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                TargetName = targetName,
                CandidateCount = closest.Count,
                EvidenceJson = Evidence("lexical_scope_multiple_candidates", targetName, reference.SourceFilePath)
            };
        }

        // A member declaration of the same file. A member is visible from every
        // scope of the file, so it is a candidate only when it is declared by
        // the class that owns the reference, or by a class the file declares.
        var memberCandidates = _byFileAndName
            .GetValueOrDefault(reference.SourceFilePath, [])
            .Where(s => s.Name == targetName &&
                        s.Kind is CodeSymbolKinds.MemberVariable or CodeSymbolKinds.ExportedProperty)
            .Where(s => GdScopePath.IsAncestorOrSelf(s.ScopePath, referenceScope))
            .ToList();
        if (memberCandidates.Count == 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Resolved,
                TargetSymbolId = memberCandidates[0].SymbolId,
                TargetFilePath = memberCandidates[0].FilePath,
                TargetName = memberCandidates[0].QualifiedName,
                CandidateCount = 1,
                EvidenceJson = Evidence("same_file_member_declaration", memberCandidates[0].QualifiedName, memberCandidates[0].FilePath)
            };
        }

        if (memberCandidates.Count > 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                TargetName = targetName,
                CandidateCount = memberCandidates.Count,
                EvidenceJson = Evidence("same_file_member_multiple_candidates", targetName, reference.SourceFilePath)
            };
        }

        // A callable declared in the same file.
        if (reference.ReferenceKind is CodeReferenceKinds.FunctionCall or CodeReferenceKinds.MethodCall)
        {
            var sameFile = _byFileAndName
                .GetValueOrDefault(reference.SourceFilePath, [])
                .Where(s => s.Name == targetName &&
                            s.Kind is CodeSymbolKinds.Function or CodeSymbolKinds.Method or CodeSymbolKinds.StaticMethod)
                .Where(s => GdScopePath.IsAncestorOrSelf(s.ScopePath, referenceScope))
                .ToList();
            if (sameFile.Count == 1)
            {
                return reference with
                {
                    ResolutionStatus = CodeResolutionStatuses.Resolved,
                    TargetSymbolId = sameFile[0].SymbolId,
                    TargetFilePath = sameFile[0].FilePath,
                    TargetName = sameFile[0].QualifiedName,
                    CandidateCount = 1,
                    EvidenceJson = Evidence("same_file_declaration", sameFile[0].QualifiedName, sameFile[0].FilePath)
                };
            }
        }

        return null;
    }

    /// <summary>
    /// Finds a local declaration that shadows a name in the reference's scope.
    /// </summary>
    private ParsedCodeSymbol? FindVisibleLocalDeclaration(
        ParsedCodeReference reference,
        string name,
        IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols)
    {
        var referenceScope = ScopePathOf(reference);

        return sourceSymbols
            .Where(s => s.Name == name &&
                        s.Kind is CodeSymbolKinds.LocalVariable or CodeSymbolKinds.Parameter or CodeSymbolKinds.Constant)
            .Where(s => GdScopePath.IsAncestorOrSelf(s.ScopePath, referenceScope))
            .Where(s => s.Kind == CodeSymbolKinds.Parameter || s.ScopePath == GdScopePath.FileScope ||
                s.DeclarationRange.StartLine < reference.Range.StartLine ||
                (s.DeclarationRange.StartLine == reference.Range.StartLine && s.DeclarationRange.StartColumn < reference.Range.StartColumn))
            .OrderByDescending(s => GdScopePath.Depth(s.ScopePath))
            .FirstOrDefault();
    }

    /// <summary>
    /// Resolves an unqualified call against the rest of the revision.
    ///
    /// <para>
    /// A name-only match is deliberately <b>not</b> reported as resolved. The
    /// reference is reported as inferred so the UI can present it as a
    /// plausible but unproven relationship.
    /// </para>
    /// </summary>
    private ParsedCodeReference ResolveUnqualifiedCallAcrossRevision(
        ParsedCodeReference reference,
        string targetName)
    {
        var global = _byFileAndName
            .Where(kv => kv.Key != reference.SourceFilePath)
            .SelectMany(kv => kv.Value)
            .Where(s => s.Name == targetName &&
                        s.Kind is CodeSymbolKinds.Function or CodeSymbolKinds.Method or CodeSymbolKinds.StaticMethod)
            .ToList();

        if (global.Count == 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Unresolved,
                TargetSymbolId = null,
                TargetFilePath = null,
                TargetName = targetName,
                CandidateCount = 1,
                EvidenceJson = Evidence("unique_revision_declaration_by_name", global[0].QualifiedName, global[0].FilePath)
            };
        }

        if (global.Count > 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                TargetName = targetName,
                CandidateCount = global.Count,
                EvidenceJson = Evidence("ambiguous_revision_declaration", targetName, null)
            };
        }

        // The identifier is not declared anywhere in the revision. When it is
        // a known engine member the reference points outside the analyzed source.
        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.External,
            CandidateCount = 0,
            EvidenceJson = Evidence("engine_or_external_symbol", targetName, null)
        };
    }

    /// <summary>
    /// Resolves a signal emission or connection.
    ///
    /// <para>
    /// The signal is resolved against the declaring script of the receiver when
    /// that script is known. Otherwise the signal stays unresolved, because a
    /// signal name alone does not identify a declaration.
    /// </para>
    /// </summary>
    private ParsedCodeReference ResolveSignal(
        ParsedCodeReference reference,
        string? receiver,
        string signalName,
        IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols)
    {
        // A qualified receiver identifies the owning script exactly.
        var candidateFiles = new List<string>();

        if (!string.IsNullOrWhiteSpace(receiver))
        {
            // A local declaration of the same name shadows the receiver. The
            // signal therefore belongs to the local's type, not to the class
            // that happens to share the name.
            var shadowed = FindVisibleLocalDeclaration(reference, receiver, sourceSymbols);
            if (shadowed is not null)
            {
                var shadowedType = shadowed.DeclaredType;
                if (string.IsNullOrWhiteSpace(shadowedType))
                {
                    return reference with
                    {
                        ResolutionStatus = CodeResolutionStatuses.Dynamic,
                        TargetName = signalName,
                        CandidateCount = 0,
                        EvidenceJson = Evidence("signal_receiver_shadowed_local_without_type", receiver, shadowed.FilePath)
                    };
                }

                var shadowedOwner = FindClassSymbol(shadowedType);
                if (shadowedOwner is null)
                {
                    return reference with
                    {
                        ResolutionStatus = CodeResolutionStatuses.External,
                        TargetName = signalName,
                        CandidateCount = 0,
                        EvidenceJson = Evidence("signal_receiver_type_is_external", shadowedType, null)
                    };
                }

                candidateFiles.Add(shadowedOwner.FilePath);
            }
            else if (_autoloadFiles.TryGetValue(receiver, out var autoloadFile))
            {
                candidateFiles.Add(autoloadFile);
            }
            else
            {
                var receiverType = ResolveReceiverType(reference, receiver, sourceSymbols);
                var owner = receiverType is null ? null : FindClassSymbol(receiverType);
                if (owner is not null) candidateFiles.Add(owner.FilePath);
            }
        }

        // The receiver may be the script itself.
        if (string.IsNullOrWhiteSpace(receiver) || receiver == "self")
            candidateFiles.Add(reference.SourceFilePath);

        var candidates = candidateFiles
            .Distinct(StringComparer.Ordinal)
            .SelectMany(file => _byFileAndName.GetValueOrDefault(file, []))
            .Where(s => s.Name == signalName && s.Kind == CodeSymbolKinds.Signal)
            .ToList();

        if (candidates.Count == 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Resolved,
                TargetSymbolId = candidates[0].SymbolId,
                TargetFilePath = candidates[0].FilePath,
                TargetName = candidates[0].QualifiedName,
                CandidateCount = 1,
                EvidenceJson = Evidence("signal_declaration", candidates[0].QualifiedName, candidates[0].FilePath)
            };
        }

        if (candidates.Count > 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                TargetName = signalName,
                CandidateCount = candidates.Count,
                EvidenceJson = Evidence("signal_multiple_candidates", signalName, null)
            };
        }

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Unresolved,
            TargetName = signalName,
            CandidateCount = 0,
            EvidenceJson = Evidence("signal_not_declared_in_receiver", signalName, receiver)
        };
    }

    /// <summary>
    /// Builds a resolved reference for a declaration.
    /// </summary>
    private static ParsedCodeReference Resolved(
        ParsedCodeReference reference,
        ParsedCodeSymbol target,
        string evidenceKind)
        => reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Resolved,
            TargetSymbolId = target.SymbolId,
            TargetFilePath = target.FilePath,
            TargetName = target.QualifiedName,
            CandidateCount = 1,
            EvidenceJson = Evidence(evidenceKind, target.QualifiedName, target.FilePath)
        };

    /// <summary>
    /// Resolves the static type of the receiver of a member access.
    /// </summary>
    /// <para>
    /// The receiver declaration is resolved first, and only then is its type
    /// inspected. The declaration is looked up in the lexical scope of the
    /// reference, so a local variable shadows a member variable of the same
    /// name and a declaration in another function is never considered.
    /// </para>
    /// <para>
    /// A receiver without a declared or reliably inferred type never yields a
    /// type, because assuming one would be a guess.
    /// </para>
    /// </summary>
    private string? ResolveReceiverType(
        ParsedCodeReference reference,
        string receiver,
        IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols)
    {
        var referenceScope = ScopePathOf(reference);

        // The receiver may itself be a known class name. This is only true when
        // no local declaration shadows it in the current scope.
        var shadowed = FindVisibleLocalDeclaration(reference, receiver, sourceSymbols);
        if (shadowed is null && _byClassName.ContainsKey(receiver)) return receiver;

        var candidates = sourceSymbols
            .Where(s => s.Name == receiver &&
                        s.Kind is CodeSymbolKinds.MemberVariable or CodeSymbolKinds.LocalVariable
                            or CodeSymbolKinds.Parameter or CodeSymbolKinds.ExportedProperty)
            .Where(s => GdScopePath.IsAncestorOrSelf(s.ScopePath, referenceScope))
            .Where(s => s.Kind == CodeSymbolKinds.Parameter || s.ScopePath == GdScopePath.FileScope ||
                s.DeclarationRange.StartLine < reference.Range.StartLine ||
                (s.DeclarationRange.StartLine == reference.Range.StartLine && s.DeclarationRange.StartColumn < reference.Range.StartColumn))
            .ToList();

        if (candidates.Count == 0) return null;

        // The declaration that is lexically closest wins. A parameter shadows a
        // member variable, and a local shadows both.
        var nearest = candidates
            .OrderByDescending(s => GdScopePath.Depth(s.ScopePath))
            .ThenBy(s => s.Kind == CodeSymbolKinds.Parameter ? 0 : 1)
            .ToList();

        var bestDepth = GdScopePath.Depth(nearest[0].ScopePath);
        var closest = nearest
            .Where(s => GdScopePath.Depth(s.ScopePath) == bestDepth)
            .ToList();

        // More than one declaration of the same name in the same scope means the
        // receiver type cannot be determined unambiguously.
        if (closest.Count != 1) return null;

        var declaredType = closest[0].DeclaredType;
        if (string.IsNullOrWhiteSpace(declaredType)) return null;

        // A type annotation naming a built-in Godot type is an engine type, not
        // an analyzed script.
        if (IsEngineType(declaredType)) return null;

        return declaredType;
    }

    /// <summary>
    /// Reads the receiver name that the reference extractor recorded.
    /// </summary>
    private static string? ReadReceiverName(string? evidenceJson)
    {
        if (string.IsNullOrWhiteSpace(evidenceJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(evidenceJson);
            if (doc.RootElement.TryGetProperty("receiver", out var receiver) &&
                receiver.ValueKind == JsonValueKind.String)
            {
                return receiver.GetString();
            }
        }
        catch (JsonException) { }
        return null;
    }

    private ParsedCodeReference ResolveByClassName(ParsedCodeReference reference, string baseType)
    {
        var candidates = _byClassName.GetValueOrDefault(baseType, []);
        if (candidates.Count == 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Resolved,
                TargetSymbolId = candidates[0].SymbolId,
                TargetFilePath = candidates[0].FilePath,
                TargetName = candidates[0].QualifiedName,
                CandidateCount = 1,
                EvidenceJson = Evidence("class_name_declaration", baseType, candidates[0].FilePath)
            };
        }

        if (candidates.Count > 1)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                TargetName = baseType,
                CandidateCount = candidates.Count,
                EvidenceJson = Evidence("class_name_multiple_candidates", baseType, null)
            };
        }

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.External,
            TargetName = baseType,
            EvidenceJson = Evidence("engine_base_class", baseType, null)
        };
    }

    private ParsedCodeSymbol? FindClassSymbol(string className)
    {
        var candidates = _byClassName.GetValueOrDefault(className, []);
        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// <summary>
    /// Godot built-in types are not part of the analyzed source, so a receiver
    /// typed with them cannot be resolved to a project declaration.
    /// </summary>
    internal static bool IsEngineType(string typeName)
    {
        var known = new HashSet<string>(StringComparer.Ordinal)
        {
            "Node", "Node2D", "Node3D", "Control", "CanvasItem", "CollisionObject2D",
            "CollisionObject3D", "Area2D", "Area3D", "CharacterBody2D", "CharacterBody3D",
            "PhysicsBody2D", "PhysicsBody3D", "RigidBody2D", "StaticBody2D",
            "Sprite2D", "Sprite3D", "AnimatedSprite2D", "TextureRect", "Label", "Button",
            "LineEdit", "Panel", "PanelContainer", "VBoxContainer", "HBoxContainer",
            "GridContainer", "MarginContainer", "CenterContainer", "ScrollContainer",
            "Resource", "RefCounted", "Object", "Camera2D", "Camera3D",
            "AnimationPlayer", "AnimationTree", "TileMap", "TileMapLayer", "AudioStreamPlayer",
            "AudioStreamPlayer2D", "AudioStreamPlayer3D", "Timer", "HTTPRequest", "SceneTree",
            "PackedScene", "PackedVector2Array", "Vector2", "Vector3", "Vector2i", "Vector3i",
            "Transform2D", "Transform3D", "Quaternion", "Color", "Rect2", "Rect2i", "AABB",
            "String", "StringName", "NodePath", "Dictionary", "Array", "Callable", "Signal",
            "int", "float", "bool", "void", "Variant", "RID", "Error"
        };
        return known.Contains(typeName);
    }

    private static void Add(
        IDictionary<string, List<ParsedCodeSymbol>> index,
        string key,
        string value,
        ParsedCodeSymbol symbol)
    {
        if (!index.TryGetValue(key, out var list))
        {
            list = [];
            index[key] = list;
        }
        list.Add(symbol);
    }

    private static string Evidence(string kind, string detail, string? filePath)
        => JsonSerializer.Serialize(new { kind, detail, filePath });
}
