using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// Stable identity for a GDScript class or unnamed script container in the inheritance graph.
/// </summary>
internal sealed record GdClassIdentity(
    string Id,
    string FilePath,
    string DisplayName,
    string? SymbolId,
    bool IsInnerClass,
    string ScopePath);

/// <summary>
/// Per-file semantic metadata consumed by <see cref="GdscriptSymbolResolver"/> during resolution.
/// </summary>
public sealed record GdFileResolutionContext(
    string FilePath,
    string? DeclaredClassName,
    string? ClassSymbolId,
    string? FileExtendsTarget,
    IReadOnlyDictionary<string, string> InnerClassExtends,
    IReadOnlyDictionary<string, string> PreloadAliases,
    IReadOnlyDictionary<string, string> NodePathInitializers,
    IReadOnlyDictionary<string, int> VariableReassignmentLines);

/// <summary>
/// Indexed, deterministic, inheritance-aware and expression-chain-aware GDScript symbol resolver.
/// </summary>
public sealed class GdscriptSymbolResolver
{
    /// <summary>Version of the resolution algorithm. Bumping it invalidates incremental baselines.</summary>
    public const string CurrentResolverVersion = "3.0.0";

    private static readonly HashSet<string> EngineTypes = new(StringComparer.Ordinal)
    {
        "Node", "Node2D", "Node3D", "Control", "CanvasItem", "CanvasLayer", "CollisionObject2D",
        "CollisionObject3D", "Area2D", "Area3D", "CharacterBody2D", "CharacterBody3D",
        "PhysicsBody2D", "PhysicsBody3D", "RigidBody2D", "StaticBody2D",
        "Sprite2D", "Sprite3D", "AnimatedSprite2D", "TextureRect", "Label", "Button",
        "LineEdit", "Panel", "PanelContainer", "VBoxContainer", "HBoxContainer",
        "GridContainer", "MarginContainer", "CenterContainer", "ScrollContainer",
        "Resource", "RefCounted", "Object", "Camera2D", "Camera3D",
        "AnimationPlayer", "AnimationTree", "TileMap", "TileMapLayer", "AudioStreamPlayer",
        "AudioStreamPlayer2D", "AudioStreamPlayer3D", "Timer", "HTTPRequest", "SceneTree",
        "PackedScene", "PackedVector2Array", "PackedByteArray", "PackedStringArray",
        "Vector2", "Vector2i", "Vector3", "Vector3i", "Vector4", "Vector4i",
        "Transform2D", "Transform3D", "Basis", "Quaternion", "Color", "Rect2", "Rect2i", "AABB",
        "String", "StringName", "NodePath", "Dictionary", "Array", "Callable", "Signal",
        "int", "float", "bool", "void", "Variant", "RID", "Error", "Texture2D", "AudioStream",
        "MeshInstance3D", "NavigationAgent2D", "NavigationAgent3D", "RayCast2D", "RayCast3D"
    };

    private readonly Dictionary<(string FilePath, string Name), List<ParsedCodeSymbol>> _byFileAndName = [];
    private readonly Dictionary<(string OwnerId, string Name), List<ParsedCodeSymbol>> _byOwnerAndMember = [];
    private readonly Dictionary<string, List<string>> _callableNamesByOwner = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ParsedCodeSymbol>> _callableByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GdClassIdentity>> _classesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GdClassIdentity> _classByFilePath = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GdClassIdentity> _classById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ParsedCodeSymbol> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _declaredBaseClasses = new(StringComparer.Ordinal);
    private readonly HashSet<string> _autoloadNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _autoloadFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<(string FilePath, int Line), string> _lineScopePaths = [];
    private readonly Dictionary<string, string> _referenceScopePaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _scopePartsCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GdFileResolutionContext> _fileContexts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _resourceTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _overriddenMethodsByBase = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ScriptFilePath, string NodePath), List<string>> _sceneNodeScripts = [];
    private readonly List<string> _inheritanceWarnings = [];

    public IReadOnlyList<string> Warnings => _inheritanceWarnings;

    public void BuildIndex(
        IReadOnlyCollection<ParsedCodeSymbol> symbols,
        IReadOnlyCollection<string>? autoloadNames = null,
        IReadOnlyDictionary<string, string>? autoloadFiles = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>>? scopePaths = null,
        IReadOnlyDictionary<string, GdFileResolutionContext>? fileContexts = null,
        IReadOnlyDictionary<string, string>? resourceTargets = null,
        IReadOnlyDictionary<(string ScriptFilePath, string NodePath), IReadOnlyList<string>>? sceneNodeScripts = null,
        CancellationToken cancellationToken = default)
    {
        _byFileAndName.Clear();
        _byOwnerAndMember.Clear();
        _callableNamesByOwner.Clear();
        _callableByName.Clear();
        _classesByName.Clear();
        _classByFilePath.Clear();
        _classById.Clear();
        _byId.Clear();
        _declaredBaseClasses.Clear();
        _autoloadNames.Clear();
        _autoloadFiles.Clear();
        _lineScopePaths.Clear();
        _referenceScopePaths.Clear();
        _scopePartsCache.Clear();
        _fileContexts.Clear();
        _resourceTargets.Clear();
        _overriddenMethodsByBase.Clear();
        _sceneNodeScripts.Clear();
        _inheritanceWarnings.Clear();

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
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(file))
                    _autoloadFiles[name.Trim()] = file;
            }
        }

        if (resourceTargets is not null)
        {
            foreach (var (resUri, repoPath) in resourceTargets)
                _resourceTargets[resUri] = repoPath;
        }

        if (sceneNodeScripts is not null)
        {
            foreach (var (key, targets) in sceneNodeScripts)
                _sceneNodeScripts[key] = targets.Distinct(StringComparer.Ordinal).ToList();
        }

        if (scopePaths is not null)
        {
            foreach (var (filePath, lines) in scopePaths)
            {
                foreach (var (line, scopePath) in lines)
                {
                    _lineScopePaths[(filePath, line)] = scopePath;
                    GetScopeParts(scopePath);
                }
            }
        }

        // Register script-level class identities from file contexts (covers both `class_name` and unnamed scripts!)
        if (fileContexts is not null)
        {
            foreach (var (filePath, ctx) in fileContexts)
            {
                _fileContexts[filePath] = ctx;
                var ownerId = ctx.ClassSymbolId ?? ScriptClassId(filePath);
                var displayName = ctx.DeclaredClassName ?? Path.GetFileNameWithoutExtension(filePath);
                var identity = new GdClassIdentity(ownerId, filePath, displayName, ctx.ClassSymbolId, IsInnerClass: false, GdScopePath.FileScope);
                _classByFilePath[filePath] = identity;
                _classById[ownerId] = identity;
                if (!string.IsNullOrWhiteSpace(ctx.DeclaredClassName))
                    AddToList(_classesByName, ctx.DeclaredClassName, identity);

                if (!string.IsNullOrWhiteSpace(ctx.FileExtendsTarget))
                    _declaredBaseClasses[ownerId] = ctx.FileExtendsTarget;

                foreach (var (innerId, baseTarget) in ctx.InnerClassExtends)
                    _declaredBaseClasses[innerId] = baseTarget;
            }
        }

        // Index every symbol into O(1) lookup tables
        foreach (var symbol in symbols)
        {
            _byId[symbol.SymbolId] = symbol;
            GetScopeParts(symbol.ScopePath);
            AddToList(_byFileAndName, (symbol.FilePath, symbol.Name), symbol);

            if (symbol.Kind is CodeSymbolKinds.Function or CodeSymbolKinds.Method or CodeSymbolKinds.StaticMethod)
                AddToList(_callableByName, symbol.Name, symbol);

            // Ensure script container exists even if BuildIndex was called directly without fileContexts
            if (!_classByFilePath.ContainsKey(symbol.FilePath))
            {
                var fallbackId = symbol.Kind == CodeSymbolKinds.Class ? symbol.SymbolId : ScriptClassId(symbol.FilePath);
                var fallbackDisplay = symbol.Kind == CodeSymbolKinds.Class ? symbol.Name : Path.GetFileNameWithoutExtension(symbol.FilePath);
                var identity = new GdClassIdentity(fallbackId, symbol.FilePath, fallbackDisplay,
                    symbol.Kind == CodeSymbolKinds.Class ? symbol.SymbolId : null, IsInnerClass: false, GdScopePath.FileScope);
                _classByFilePath[symbol.FilePath] = identity;
                _classById[fallbackId] = identity;
            }

            if (symbol.Kind == CodeSymbolKinds.Class && !string.IsNullOrWhiteSpace(symbol.Name))
            {
                if (!_classById.TryGetValue(symbol.SymbolId, out var existing))
                {
                    var identity = new GdClassIdentity(symbol.SymbolId, symbol.FilePath, symbol.Name, symbol.SymbolId, IsInnerClass: false, GdScopePath.FileScope);
                    _classByFilePath[symbol.FilePath] = identity;
                    _classById[symbol.SymbolId] = identity;
                    AddToList(_classesByName, symbol.Name, identity);
                }
            }
            else if (symbol.Kind == CodeSymbolKinds.InnerClass && !string.IsNullOrWhiteSpace(symbol.Name))
            {
                var innerScope = string.IsNullOrEmpty(symbol.ScopePath) ? symbol.Name : $"{symbol.ScopePath}.{symbol.Name}";
                var innerIdentity = new GdClassIdentity(symbol.SymbolId, symbol.FilePath, symbol.QualifiedName, symbol.SymbolId, IsInnerClass: true, innerScope);
                _classById[symbol.SymbolId] = innerIdentity;
                AddToList(_classesByName, symbol.QualifiedName, innerIdentity);
            }

            // Index strictly class/file-level members under their owning class identity (NEVER local variables or parameters!)
            if (IsClassMemberKind(symbol.Kind))
            {
                var ownerId = DetermineMemberOwnerId(symbol);
                if (ownerId is not null)
                {
                    AddToList(_byOwnerAndMember, (ownerId, symbol.Name), symbol);
                    if (symbol.Kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function)
                        AddToList(_callableNamesByOwner, ownerId, symbol.Name);
                }
            }
        }

        // Detect inheritance cycles and record override map for virtual dispatch awareness
        BuildInheritanceDiagnosticsAndOverrideIndex(cancellationToken);
    }

    public void RegisterBaseClass(string classSymbolId, string baseClassName)
        => _declaredBaseClasses[classSymbolId] = baseClassName;

    public void RegisterReferenceScope(string referenceId, string scopePath)
        => _referenceScopePaths[referenceId] = scopePath;

    public ParsedCodeReference Resolve(
        ParsedCodeReference reference,
        IReadOnlyCollection<ParsedCodeSymbol> sourceSymbols,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(sourceSymbols);

        var targetName = reference.TargetName;
        if (string.IsNullOrWhiteSpace(targetName))
            return reference with { ResolutionStatus = CodeResolutionStatuses.Unresolved };

        // 1. ResourceLoad: already classified during extraction (Resolved / Dynamic / Unresolved)
        if (reference.ReferenceKind == CodeReferenceKinds.ResourceLoad)
        {
            if (reference.ResolutionStatus == CodeResolutionStatuses.Dynamic) return reference;
            return reference.TargetFilePath is not null
                ? reference with { ResolutionStatus = CodeResolutionStatuses.Resolved, CandidateCount = 1 }
                : reference with { ResolutionStatus = CodeResolutionStatuses.Unresolved, CandidateCount = 0 };
        }

        // 2. Inheritance: `extends CustomClass` or `extends "res://base.gd"`
        if (reference.ReferenceKind == CodeReferenceKinds.Inheritance)
        {
            return ResolveInheritanceTarget(reference, targetName);
        }

        var (receiver, chain) = ReadReceiverInfo(reference.EvidenceJson);

        // 3. Instantiation: `SomeClass.new()` or `PreloadAlias.new()`
        if (reference.ReferenceKind == CodeReferenceKinds.Instantiation)
        {
            return ResolveInstantiation(reference, targetName);
        }

        // 4. Signal emit / connect / disconnect
        if (reference.ReferenceKind is CodeReferenceKinds.SignalEmit
            or CodeReferenceKinds.SignalConnect
            or CodeReferenceKinds.SignalDisconnect)
        {
            return ResolveSignal(reference, chain, receiver, targetName, cancellationToken);
        }

        // 5. Callback reference (`signal.connect(_on_fn)` or `signal.connect(hud.update_health)`)
        if (reference.ReferenceKind == CodeReferenceKinds.CallbackReference)
        {
            return ResolveCallback(reference, chain, receiver, targetName, cancellationToken);
        }

        // 6. Member access on an explicit receiver or receiver chain
        if (chain is { Count: > 0 } || receiver is not null)
        {
            var effectiveChain = chain is { Count: > 0 } ? chain : [receiver!];
            return ResolveMemberChainAccess(reference, effectiveChain, targetName, cancellationToken);
        }

        // 7. Unqualified access (lexical scope -> enclosing class & inherited members)
        var scoped = ResolveUnqualified(reference, targetName, cancellationToken);
        if (scoped is not null) return scoped;

        // 8. Class reference
        if (reference.ReferenceKind == CodeReferenceKinds.ClassReference)
            return ResolveByClassName(reference, targetName);

        // 9. Unqualified call across revision: never falsely Resolved
        if (reference.ReferenceKind is CodeReferenceKinds.FunctionCall or CodeReferenceKinds.MethodCall)
            return ResolveUnqualifiedCallAcrossRevision(reference, targetName);

        return reference with { ResolutionStatus = CodeResolutionStatuses.Unresolved, CandidateCount = 0 };
    }

    private ParsedCodeReference ResolveInheritanceTarget(ParsedCodeReference reference, string targetName)
    {
        // Path-based `extends "res://scripts/entity.gd"`
        if (reference.TargetFilePath is not null &&
            _classByFilePath.TryGetValue(reference.TargetFilePath, out var pathClass))
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Resolved,
                TargetSymbolId = pathClass.SymbolId,
                TargetFilePath = pathClass.FilePath,
                TargetName = pathClass.DisplayName,
                CandidateCount = 1,
                EvidenceJson = Evidence("script_path_inheritance", targetName, pathClass.FilePath)
            };
        }

        if (targetName.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
        {
            if (_resourceTargets.TryGetValue(targetName, out var repoPath) &&
                _classByFilePath.TryGetValue(repoPath, out var resolvedClass))
            {
                return reference with
                {
                    ResolutionStatus = CodeResolutionStatuses.Resolved,
                    TargetSymbolId = resolvedClass.SymbolId,
                    TargetFilePath = resolvedClass.FilePath,
                    TargetName = resolvedClass.DisplayName,
                    CandidateCount = 1,
                    EvidenceJson = Evidence("script_path_inheritance", targetName, resolvedClass.FilePath)
                };
            }
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Unresolved,
                CandidateCount = 0,
                EvidenceJson = Evidence("missing_base_script", targetName, null)
            };
        }

        // Check inner class inside the same file first (e.g. `class Child extends Base:` where Base is inner class)
        if (_byFileAndName.TryGetValue((reference.SourceFilePath, targetName), out var sameFileSyms))
        {
            var innerBases = sameFileSyms.Where(s => s.Kind == CodeSymbolKinds.InnerClass).ToList();
            if (innerBases.Count == 1)
            {
                return Resolved(reference, innerBases[0], "inner_class_inheritance");
            }
        }

        return ResolveByClassName(reference, targetName);
    }

    private ParsedCodeReference ResolveInstantiation(ParsedCodeReference reference, string targetName)
    {
        // Check `const EnemyScript = preload("res://scripts/enemy.gd"); EnemyScript.new()`
        var preloadedClass = ResolvePreloadAliasToClass(reference.SourceFilePath, ScopePathOf(reference), targetName);
        if (preloadedClass is not null)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Resolved,
                TargetSymbolId = preloadedClass.SymbolId,
                TargetFilePath = preloadedClass.FilePath,
                TargetName = preloadedClass.DisplayName,
                CandidateCount = 1,
                EvidenceJson = Evidence("preload_script_instantiation", targetName, preloadedClass.FilePath)
            };
        }

        // Inner class instantiation in the same file
        if (_byFileAndName.TryGetValue((reference.SourceFilePath, targetName), out var sameFile))
        {
            var inners = sameFile.Where(s => s.Kind == CodeSymbolKinds.InnerClass).ToList();
            if (inners.Count == 1) return Resolved(reference, inners[0], "inner_class_instantiation");
        }

        return ResolveByClassName(reference, targetName);
    }

    private ParsedCodeReference ResolveCallback(
        ParsedCodeReference reference,
        List<string>? ownerChain,
        string? receiver,
        string callbackName,
        CancellationToken cancellationToken)
    {
        if (ownerChain is { Count: > 0 } || !string.IsNullOrWhiteSpace(receiver))
        {
            var chain = ownerChain is { Count: > 0 } ? ownerChain : [receiver!];
            return ResolveMemberChainAccess(reference, chain, callbackName, cancellationToken, expectCallable: true);
        }

        // Bare callback e.g. `GameManager.game_started.connect(_on_game_started)` -> method on enclosing class/script
        var selfClass = GetEnclosingClass(reference);
        if (selfClass is not null)
        {
            var members = FindMembersInHierarchy(selfClass, callbackName, MemberFilter.Callable, startFromBase: false, out var isInherited, out var hasOverride, cancellationToken);
            if (members.Count == 1)
                return Resolved(reference, members[0], isInherited ? "inherited_callback_method" : "same_file_callback_method", hasOverride);
            if (members.Count > 1)
                return MultipleCandidates(reference, callbackName, members.Count, "callback_multiple_candidates", selfClass.FilePath);
        }

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Unresolved,
            CandidateCount = 0,
            EvidenceJson = Evidence("callback_method_not_found", callbackName, reference.SourceFilePath)
        };
    }

    private ParsedCodeReference ResolveSignal(
        ParsedCodeReference reference,
        List<string>? ownerChain,
        string? receiver,
        string signalName,
        CancellationToken cancellationToken)
    {
        GdClassIdentity? targetClass;
        string? evidenceTag;

        if (ownerChain is { Count: > 0 } || !string.IsNullOrWhiteSpace(receiver))
        {
            var chain = ownerChain is { Count: > 0 } ? ownerChain : [receiver!];
            var resolved = ResolveChainToClass(reference, chain, cancellationToken);
            if (resolved.Status != ChainResolutionStatus.Resolved)
            {
                return MapChainFailure(reference, signalName, resolved);
            }
            targetClass = resolved.Class!;
            evidenceTag = resolved.EvidenceKind;
        }
        else
        {
            targetClass = GetEnclosingClass(reference);
            evidenceTag = "self_signal";
        }

        if (targetClass is null)
        {
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Unresolved,
                CandidateCount = 0,
                EvidenceJson = Evidence("signal_owner_unknown", signalName, reference.SourceFilePath)
            };
        }

        var signals = FindMembersInHierarchy(targetClass, signalName, MemberFilter.Signal, startFromBase: false, out var isInherited, out _, cancellationToken);
        if (signals.Count == 1)
        {
            var kind = isInherited ? "inherited_signal_declaration" : $"{evidenceTag}_signal";
            return Resolved(reference, signals[0], kind);
        }

        if (signals.Count > 1)
            return MultipleCandidates(reference, signalName, signals.Count, "signal_multiple_candidates", targetClass.FilePath);

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Unresolved,
            TargetFilePath = targetClass.FilePath,
            TargetName = signalName,
            CandidateCount = 0,
            EvidenceJson = Evidence("signal_not_declared_in_receiver", $"{targetClass.DisplayName}.{signalName}", targetClass.FilePath)
        };
    }

    private ParsedCodeReference ResolveMemberChainAccess(
        ParsedCodeReference reference,
        IReadOnlyList<string> chain,
        string targetName,
        CancellationToken cancellationToken,
        bool expectCallable = false)
    {
        var isSuper = chain.Count == 1 && chain[0] == "super";
        var chainResult = ResolveChainToClass(reference, chain, cancellationToken);
        if (chainResult.Status != ChainResolutionStatus.Resolved)
        {
            return MapChainFailure(reference, targetName, chainResult);
        }

        var owner = chainResult.Class!;
        var filter = expectCallable || reference.ReferenceKind is CodeReferenceKinds.MethodCall or CodeReferenceKinds.FunctionCall
            ? MemberFilter.Callable
            : reference.ReferenceKind is CodeReferenceKinds.PropertyWrite or CodeReferenceKinds.PropertyReadWrite
                ? MemberFilter.MutableProperty
                : MemberFilter.AnyMember;

        var members = FindMembersInHierarchy(
            owner,
            targetName,
            filter,
            startFromBase: isSuper,
            out var isInherited,
            out var hasVirtualOverride,
            cancellationToken);

        // Fallback: if accessing an enum member or constant through class name (`State.IDLE`)
        if (members.Count == 0 && filter == MemberFilter.AnyMember)
        {
            members = FindEnumMembers(owner, targetName);
        }

        // Static receiver check: calling non-static instance method directly on a class name (unless autoload/self)
        if (chainResult.IsStaticClassReceiver && members.Count == 1 &&
            members[0].Kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function)
        {
            // Keep accurate diagnostic evidence while still refusing to claim a valid static call on an instance method
            return reference with
            {
                ResolutionStatus = CodeResolutionStatuses.Unresolved,
                TargetFilePath = owner.FilePath,
                TargetName = targetName,
                CandidateCount = 0,
                EvidenceJson = Evidence("instance_member_accessed_on_class_type", $"{owner.DisplayName}.{targetName}", owner.FilePath)
            };
        }

        if (members.Count == 1)
        {
            var evidenceKind = isSuper
                ? "super_base_class_member"
                : isInherited
                    ? $"{chainResult.EvidenceKind}_inherited"
                    : chainResult.EvidenceKind;
            return Resolved(reference, members[0], evidenceKind, hasVirtualOverride);
        }

        if (members.Count > 1)
        {
            return MultipleCandidates(reference, targetName, members.Count, "member_multiple_candidates", owner.FilePath);
        }

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Unresolved,
            TargetFilePath = owner.FilePath,
            TargetName = targetName,
            CandidateCount = 0,
            EvidenceJson = Evidence("member_not_found_in_owner", $"{owner.DisplayName}.{targetName}", owner.FilePath)
        };
    }

    private enum ChainResolutionStatus
    {
        Resolved,
        Dynamic,
        External,
        MultipleCandidates,
        Unresolved
    }

    private readonly record struct ChainResolution(
        ChainResolutionStatus Status,
        GdClassIdentity? Class,
        string EvidenceKind,
        string Detail,
        int CandidateCount = 0,
        bool IsStaticClassReceiver = false,
        string? FilePath = null);

    private ChainResolution ResolveChainToClass(
        ParsedCodeReference reference,
        IReadOnlyList<string> chain,
        CancellationToken cancellationToken)
    {
        if (chain.Count == 0)
            return new(ChainResolutionStatus.Dynamic, null, "receiver_empty", string.Empty);

        var head = chain[0];
        if (head == "expr:dynamic")
            return new(ChainResolutionStatus.Dynamic, null, "receiver_dynamic_expression", head);

        GdClassIdentity? currentClass;
        string evidenceKind;
        var isStaticClassReceiver = false;

        if (head == "self" || head == "super")
        {
            currentClass = GetEnclosingClass(reference);
            if (currentClass is null)
                return new(ChainResolutionStatus.Unresolved, null, "enclosing_class_unknown", head);
            evidenceKind = head == "super" ? "super_receiver" : "self_receiver";
        }
        else if (head.StartsWith("call:", StringComparison.Ordinal))
        {
            var fnName = head[5..];
            var selfClass = GetEnclosingClass(reference);
            if (selfClass is null)
                return new(ChainResolutionStatus.Dynamic, null, "call_receiver_owner_unknown", fnName);

            var callTargets = FindMembersInHierarchy(selfClass, fnName, MemberFilter.Callable, startFromBase: false, out _, out _, cancellationToken);
            if (callTargets.Count != 1 || string.IsNullOrWhiteSpace(callTargets[0].DeclaredType))
                return new(ChainResolutionStatus.Dynamic, null, "call_return_type_unknown", fnName);

            var retRes = ResolveTypeNameToClass(callTargets[0].DeclaredType!, reference.SourceFilePath, ScopePathOf(reference));
            if (retRes.Status != ChainResolutionStatus.Resolved) return retRes;
            currentClass = retRes.Class;
            evidenceKind = "return_type_chain";
        }
        else if (head.StartsWith("index:", StringComparison.Ordinal))
        {
            var arrName = head[6..];
            var arrSym = FindVisibleLocalDeclaration(reference, arrName) ?? FindVisibleMemberVariable(reference, arrName, cancellationToken);
            if (arrSym is null || string.IsNullOrWhiteSpace(arrSym.DeclaredType))
                return new(ChainResolutionStatus.Dynamic, null, "indexed_receiver_type_unknown", arrName);

            var elementType = ExtractArrayElementType(arrSym.DeclaredType);
            if (elementType is null)
                return new(ChainResolutionStatus.Dynamic, null, "untyped_collection_element", arrSym.DeclaredType);

            var elemRes = ResolveTypeNameToClass(elementType, arrSym.FilePath, arrSym.ScopePath);
            if (elemRes.Status != ChainResolutionStatus.Resolved) return elemRes;
            currentClass = elemRes.Class;
            evidenceKind = "typed_array_element";
        }
        else
        {
            // Head is a plain identifier:
            // 1. Check local shadowing first (parameter / local variable / constant)
            var shadowedLocal = FindVisibleLocalDeclaration(reference, head);
            if (shadowedLocal is not null)
            {
                // If variable has an inferred type and was reassigned earlier in scope -> Dynamic!
                if (IsInferredTypeInvalidatedByReassignment(shadowedLocal, reference))
                    return new(ChainResolutionStatus.Dynamic, null, "receiver_reassigned_inferred_type", head, FilePath: shadowedLocal.FilePath);

                var localType = ResolveSymbolTypeToClass(shadowedLocal, reference);
                if (localType.Status != ChainResolutionStatus.Resolved) return localType;
                currentClass = localType.Class;
                evidenceKind = shadowedLocal.TypeOrigin == GdTypeOrigins.Inferred ? "inferred_type" : "declared_type";
            }
            else if (_autoloadNames.Contains(head))
            {
                // 2. Autoload singleton
                if (_autoloadFiles.TryGetValue(head, out var autoloadFile) &&
                    _classByFilePath.TryGetValue(autoloadFile, out var autoloadClass))
                {
                    currentClass = autoloadClass;
                    evidenceKind = "autoload_singleton";
                }
                else
                {
                    return new(ChainResolutionStatus.Unresolved, null, "autoload_target_missing", head, CandidateCount: 0);
                }
            }
            else
            {
                // 3. Same-file / inherited member variable or constant
                var memberSym = FindVisibleMemberVariable(reference, head, cancellationToken);
                if (memberSym is not null)
                {
                    if (IsInferredTypeInvalidatedByReassignment(memberSym, reference))
                        return new(ChainResolutionStatus.Dynamic, null, "receiver_reassigned_inferred_type", head, FilePath: memberSym.FilePath);

                    var memType = ResolveSymbolTypeToClass(memberSym, reference);
                    if (memType.Status != ChainResolutionStatus.Resolved) return memType;
                    currentClass = memType.Class;
                    evidenceKind = memberSym.TypeOrigin == GdTypeOrigins.Inferred ? "inferred_type" : "declared_type";
                }
                else
                {
                    // 4. Class name (`SomeClass.static_method()`) or Enum name (`State.IDLE`) or Preload alias
                    var classRes = ResolveTypeNameToClass(head, reference.SourceFilePath, ScopePathOf(reference));
                    if (classRes.Status == ChainResolutionStatus.Resolved)
                    {
                        currentClass = classRes.Class;
                        evidenceKind = "static_class_receiver";
                        isStaticClassReceiver = true;
                    }
                    else if (classRes.Status == ChainResolutionStatus.MultipleCandidates)
                    {
                        return classRes;
                    }
                    else if (classRes.Status == ChainResolutionStatus.External && IsEngineType(head))
                    {
                        return classRes;
                    }
                    else
                    {
                        return new(ChainResolutionStatus.Dynamic, null, "receiver_type_unknown", head);
                    }
                }
            }
        }

        // Walk intermediate hops `chain[1 .. chain.Count - 1]`
        for (var step = 1; step < chain.Count; step++)
        {
            if (currentClass is null)
                return new(ChainResolutionStatus.Dynamic, null, "chain_broken", chain[step]);

            var seg = chain[step];
            isStaticClassReceiver = false;

            if (seg == "expr:dynamic")
                return new(ChainResolutionStatus.Dynamic, null, "chain_dynamic_expression", seg);

            var isStepCall = seg.StartsWith("call:", StringComparison.Ordinal);
            var isStepIndex = seg.StartsWith("index:", StringComparison.Ordinal);
            var segName = isStepCall ? seg[5..] : isStepIndex ? seg[6..] : seg;
            var filter = isStepCall ? MemberFilter.Callable : MemberFilter.AnyMember;

            var hopMembers = FindMembersInHierarchy(currentClass, segName, filter, startFromBase: false, out _, out _, cancellationToken);
            if (hopMembers.Count == 0)
                return new(ChainResolutionStatus.Unresolved, null, "chain_member_not_found", $"{currentClass.DisplayName}.{segName}", FilePath: currentClass.FilePath);
            if (hopMembers.Count > 1)
                return new(ChainResolutionStatus.MultipleCandidates, null, "chain_member_ambiguous", segName, CandidateCount: hopMembers.Count, FilePath: currentClass.FilePath);

            var hopSym = hopMembers[0];
            if (string.IsNullOrWhiteSpace(hopSym.DeclaredType))
                return new(ChainResolutionStatus.Dynamic, null, "chain_member_type_unknown", hopSym.QualifiedName, FilePath: hopSym.FilePath);

            var rawType = isStepIndex ? ExtractArrayElementType(hopSym.DeclaredType) : hopSym.DeclaredType;
            if (string.IsNullOrWhiteSpace(rawType))
                return new(ChainResolutionStatus.Dynamic, null, "chain_element_type_unknown", hopSym.DeclaredType, FilePath: hopSym.FilePath);

            var nextClass = ResolveTypeNameToClass(rawType, hopSym.FilePath, hopSym.ScopePath);
            if (nextClass.Status != ChainResolutionStatus.Resolved) return nextClass;
            currentClass = nextClass.Class;
            evidenceKind = "chained_member_type";
        }

        return new(ChainResolutionStatus.Resolved, currentClass, evidenceKind, currentClass!.DisplayName, CandidateCount: 1, IsStaticClassReceiver: isStaticClassReceiver, FilePath: currentClass.FilePath);
    }

    private ChainResolution ResolveSymbolTypeToClass(ParsedCodeSymbol sym, ParsedCodeReference reference)
    {
        if (!string.IsNullOrWhiteSpace(sym.DeclaredType))
            return ResolveTypeNameToClass(sym.DeclaredType, sym.FilePath, sym.ScopePath);

        // Node path resolution for `@onready var hud = $HUD` when scene attachments exist
        if (_fileContexts.TryGetValue(sym.FilePath, out var ctx) &&
            ctx.NodePathInitializers.TryGetValue(sym.SymbolId, out var nodePath) &&
            _sceneNodeScripts.TryGetValue((sym.FilePath, nodePath), out var attachedScripts))
        {
            if (attachedScripts.Count == 1 && _classByFilePath.TryGetValue(attachedScripts[0], out var nodeClass))
            {
                return new(ChainResolutionStatus.Resolved, nodeClass, "scene_node_script_attachment", nodePath, CandidateCount: 1, FilePath: nodeClass.FilePath);
            }
            if (attachedScripts.Count > 1)
            {
                return new(ChainResolutionStatus.MultipleCandidates, null, "multi_scene_node_path_ambiguous", nodePath, CandidateCount: attachedScripts.Count, FilePath: sym.FilePath);
            }
        }

        return new(ChainResolutionStatus.Dynamic, null, "receiver_type_unknown", sym.Name, FilePath: sym.FilePath);
    }

    private ChainResolution ResolveTypeNameToClass(string typeName, string contextFilePath, string contextScopePath)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return new(ChainResolutionStatus.Dynamic, null, "receiver_type_unknown", typeName);

        // Direct preload script target `preload:res://scripts/enemy.gd`
        if (typeName.StartsWith("preload:", StringComparison.Ordinal))
        {
            var resUri = typeName["preload:".Length..];
            if (_resourceTargets.TryGetValue(resUri, out var repoPath) &&
                _classByFilePath.TryGetValue(repoPath, out var preloadedClass))
            {
                return new(ChainResolutionStatus.Resolved, preloadedClass, "preload_script_type", resUri, CandidateCount: 1, FilePath: preloadedClass.FilePath);
            }
            return new(ChainResolutionStatus.Unresolved, null, "preload_target_not_found", resUri);
        }

        // Check `const Alias = preload("res://...")` in context file
        var aliasClass = ResolvePreloadAliasToClass(contextFilePath, contextScopePath, typeName);
        if (aliasClass is not null)
        {
            return new(ChainResolutionStatus.Resolved, aliasClass, "preload_alias_type", typeName, CandidateCount: 1, FilePath: aliasClass.FilePath);
        }

        if (IsEngineType(typeName))
        {
            return new(ChainResolutionStatus.External, null, "receiver_type_is_engine_or_external", typeName);
        }

        // Same-file inner class
        if (_byFileAndName.TryGetValue((contextFilePath, typeName), out var localTypes))
        {
            var inners = localTypes.Where(s => s.Kind == CodeSymbolKinds.InnerClass).ToList();
            if (inners.Count == 1 && _classById.TryGetValue(inners[0].SymbolId, out var innerCls))
                return new(ChainResolutionStatus.Resolved, innerCls, "declared_type", typeName, CandidateCount: 1, FilePath: innerCls.FilePath);
        }

        if (_classesByName.TryGetValue(typeName, out var candidates))
        {
            if (candidates.Count == 1)
                return new(ChainResolutionStatus.Resolved, candidates[0], "declared_type", typeName, CandidateCount: 1, FilePath: candidates[0].FilePath);
            if (candidates.Count > 1)
                return new(ChainResolutionStatus.MultipleCandidates, null, "class_name_multiple_candidates", typeName, CandidateCount: candidates.Count);
        }

        return new(ChainResolutionStatus.External, null, "receiver_type_is_engine_or_external", typeName);
    }

    private GdClassIdentity? ResolvePreloadAliasToClass(string filePath, string scopePath, string aliasName)
    {
        if (!_fileContexts.TryGetValue(filePath, out var ctx)) return null;
        if (!ctx.PreloadAliases.TryGetValue(GdscriptSymbolExtractor.ScopedAliasKey(scopePath, aliasName), out var resUri) &&
            !ctx.PreloadAliases.TryGetValue(GdscriptSymbolExtractor.ScopedAliasKey(string.Empty, aliasName), out resUri))
        {
            return null;
        }
        if (_resourceTargets.TryGetValue(resUri, out var repoPath) &&
            _classByFilePath.TryGetValue(repoPath, out var targetClass))
        {
            return targetClass;
        }
        return null;
    }

    private bool IsInferredTypeInvalidatedByReassignment(ParsedCodeSymbol symbol, ParsedCodeReference reference)
    {
        if (symbol.TypeOrigin != GdTypeOrigins.Inferred) return false;
        if (!_fileContexts.TryGetValue(symbol.FilePath, out var ctx)) return false;

        var refScope = ScopePathOf(reference);
        if (ctx.VariableReassignmentLines.TryGetValue(GdscriptSymbolExtractor.ScopedAliasKey(refScope, symbol.Name), out var reassignLine) &&
            reassignLine < reference.Range.StartLine &&
            reassignLine > symbol.DeclarationRange.StartLine)
        {
            return true;
        }
        if (ctx.VariableReassignmentLines.TryGetValue(GdscriptSymbolExtractor.ScopedAliasKey(symbol.ScopePath, symbol.Name), out var declScopeLine) &&
            declScopeLine < reference.Range.StartLine &&
            declScopeLine > symbol.DeclarationRange.StartLine)
        {
            return true;
        }
        return false;
    }

    private ParsedCodeReference? ResolveUnqualified(
        ParsedCodeReference reference,
        string targetName,
        CancellationToken cancellationToken)
    {
        // 1. Visible local declaration (parameter, local variable, constant)
        var local = FindVisibleLocalDeclaration(reference, targetName);
        if (local is not null)
        {
            return Resolved(reference, local, "lexical_scope_declaration");
        }

        // 2. Same-file and inherited class members (variables, properties, methods, signals, constants, enums)
        var enclosing = GetEnclosingClass(reference);
        if (enclosing is not null)
        {
            var filter = reference.ReferenceKind is CodeReferenceKinds.FunctionCall or CodeReferenceKinds.MethodCall
                ? MemberFilter.Callable
                : reference.ReferenceKind is CodeReferenceKinds.PropertyWrite or CodeReferenceKinds.PropertyReadWrite
                    ? MemberFilter.MutableProperty
                    : MemberFilter.AnyMember;

            var members = FindMembersInHierarchy(enclosing, targetName, filter, startFromBase: false, out var isInherited, out var hasOverride, cancellationToken);
            if (members.Count == 1)
            {
                var ev = isInherited
                    ? "inherited_member_declaration"
                    : filter == MemberFilter.Callable
                        ? "same_file_declaration"
                        : "same_file_member_declaration";
                return Resolved(reference, members[0], ev, hasOverride);
            }
            if (members.Count > 1)
            {
                return MultipleCandidates(reference, targetName, members.Count, "same_file_member_multiple_candidates", reference.SourceFilePath);
            }
        }

        return null;
    }

    private enum MemberFilter
    {
        AnyMember,
        Callable,
        MutableProperty,
        Signal
    }

    /// <summary>
    /// Nearest-first member lookup along the verified inheritance chain:
    ///   1. Declaring class (unless <paramref name="startFromBase"/> is true for <c>super</c>)
    ///   2. Nearest base class
    ///   3. Further base classes
    /// Stops at the FIRST class declaring matching member(s) so overridden methods never create false MultipleCandidates.
    /// </summary>
    private List<ParsedCodeSymbol> FindMembersInHierarchy(
        GdClassIdentity owner,
        string targetName,
        MemberFilter filter,
        bool startFromBase,
        out bool isInherited,
        out bool hasSubclassOverride,
        CancellationToken cancellationToken)
    {
        isInherited = false;
        hasSubclassOverride = false;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        GdClassIdentity? current = owner;
        var depth = 0;

        if (startFromBase)
        {
            visited.Add(owner.Id);
            current = ResolveDirectBaseClass(owner);
            isInherited = true;
        }

        while (current is not null && depth++ < 32)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(current.Id)) break; // cycle guard

            if (_byOwnerAndMember.TryGetValue((current.Id, targetName), out var rawMembers))
            {
                var matched = FilterMembers(rawMembers, filter);
                if (matched.Count > 0)
                {
                    if (matched.Count == 1 &&
                        matched[0].Kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function &&
                        _overriddenMethodsByBase.TryGetValue(current.Id, out var overridden) &&
                        overridden.Contains(targetName))
                    {
                        hasSubclassOverride = true;
                    }
                    return matched;
                }
            }

            current = ResolveDirectBaseClass(current);
            isInherited = true;
        }

        return [];
    }

    private static List<ParsedCodeSymbol> FilterMembers(List<ParsedCodeSymbol> candidates, MemberFilter filter)
    {
        var list = new List<ParsedCodeSymbol>(candidates.Count);
        foreach (var sym in candidates)
        {
            var matches = filter switch
            {
                MemberFilter.Callable => sym.Kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function or CodeSymbolKinds.StaticMethod,
                MemberFilter.MutableProperty => sym.Kind is CodeSymbolKinds.MemberVariable or CodeSymbolKinds.ExportedProperty,
                MemberFilter.Signal => sym.Kind == CodeSymbolKinds.Signal,
                _ => IsClassMemberKind(sym.Kind)
            };
            if (matches) list.Add(sym);
        }
        return list;
    }

    private List<ParsedCodeSymbol> FindEnumMembers(GdClassIdentity owner, string memberName)
    {
        if (!_byFileAndName.TryGetValue((owner.FilePath, memberName), out var syms)) return [];
        return syms.Where(s => s.Kind == CodeSymbolKinds.EnumMember).ToList();
    }

    private GdClassIdentity? ResolveDirectBaseClass(GdClassIdentity cls)
    {
        if (!_declaredBaseClasses.TryGetValue(cls.Id, out var baseTarget) || string.IsNullOrWhiteSpace(baseTarget))
            return null;

        if (IsEngineType(baseTarget)) return null;

        // Path-based `extends "res://scripts/entity.gd"`
        if (baseTarget.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
        {
            return _resourceTargets.TryGetValue(baseTarget, out var repoPath) &&
                   _classByFilePath.TryGetValue(repoPath, out var pathBase)
                ? pathBase
                : null;
        }

        // Same-file inner class
        if (_byFileAndName.TryGetValue((cls.FilePath, baseTarget), out var localSyms))
        {
            var inners = localSyms.Where(s => s.Kind == CodeSymbolKinds.InnerClass).ToList();
            if (inners.Count == 1 && _classById.TryGetValue(inners[0].SymbolId, out var innerBase))
                return innerBase;
        }

        if (_classesByName.TryGetValue(baseTarget, out var candidates) && candidates.Count == 1)
            return candidates[0];

        return null;
    }

    private void BuildInheritanceDiagnosticsAndOverrideIndex(CancellationToken cancellationToken)
    {
        var reportedCycles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var cls in _classById.Values.OrderBy(c => c.FilePath, StringComparer.Ordinal).ThenBy(c => c.Id, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chainVisited = new HashSet<string>(StringComparer.Ordinal) { cls.Id };
            var chainOrder = new List<string> { cls.DisplayName };
            var curr = cls;
            var guard = 0;

            while (guard++ < 32)
            {
                var next = ResolveDirectBaseClass(curr);
                if (next is null) break;

                if (!chainVisited.Add(next.Id))
                {
                    var key = $"{cls.FilePath}:{cls.DisplayName}";
                    if (reportedCycles.Add(key))
                    {
                        chainOrder.Add(next.DisplayName);
                        _inheritanceWarnings.Add($"{cls.FilePath}: Cyclic inheritance detected ({string.Join(" -> ", chainOrder)}).");
                    }
                    break;
                }

                // O(methods_of_cls) instead of O(all_symbols_in_repo): record methods overriding a method in `next`
                if (_callableNamesByOwner.TryGetValue(cls.Id, out var clsCallables))
                {
                    for (var m = 0; m < clsCallables.Count; m++)
                    {
                        var methodName = clsCallables[m];
                        if (_byOwnerAndMember.TryGetValue((next.Id, methodName), out var baseSyms) &&
                            baseSyms.Any(s => s.Kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function))
                        {
                            if (!_overriddenMethodsByBase.TryGetValue(next.Id, out var set))
                                _overriddenMethodsByBase[next.Id] = set = new HashSet<string>(StringComparer.Ordinal);
                            set.Add(methodName);
                        }
                    }
                }

                chainOrder.Add(next.DisplayName);
                curr = next;
            }
        }
    }

    private ParsedCodeSymbol? FindVisibleLocalDeclaration(ParsedCodeReference reference, string name)
    {
        if (!_byFileAndName.TryGetValue((reference.SourceFilePath, name), out var candidates))
            return null;

        var refScopeParts = GetScopeParts(ScopePathOf(reference));
        ParsedCodeSymbol? best = null;
        var bestDepth = -1;
        var tieCount = 0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var s = candidates[i];
            if (s.Kind is not (CodeSymbolKinds.LocalVariable or CodeSymbolKinds.Parameter or CodeSymbolKinds.Constant))
                continue;

            var declParts = GetScopeParts(s.ScopePath);
            if (!IsAncestorOrSelf(declParts, refScopeParts)) continue;

            if (s.Kind != CodeSymbolKinds.Parameter && s.ScopePath != GdScopePath.FileScope)
            {
                if (s.DeclarationRange.StartLine > reference.Range.StartLine ||
                    (s.DeclarationRange.StartLine == reference.Range.StartLine && s.DeclarationRange.StartColumn >= reference.Range.StartColumn))
                {
                    continue;
                }
            }

            var depth = declParts.Length;
            if (depth > bestDepth)
            {
                best = s;
                bestDepth = depth;
                tieCount = 1;
            }
            else if (depth == bestDepth && best is not null)
            {
                // Parameter shadows local in same scope
                if (s.Kind == CodeSymbolKinds.Parameter && best.Kind != CodeSymbolKinds.Parameter)
                {
                    best = s;
                    tieCount = 1;
                }
                else if (s.Kind == best.Kind)
                {
                    tieCount++;
                }
            }
        }

        return tieCount == 1 ? best : null;
    }

    private ParsedCodeSymbol? FindVisibleMemberVariable(
        ParsedCodeReference reference,
        string name,
        CancellationToken cancellationToken)
    {
        var enclosing = GetEnclosingClass(reference);
        if (enclosing is null) return null;

        var members = FindMembersInHierarchy(enclosing, name, MemberFilter.MutableProperty, startFromBase: false, out _, out _, cancellationToken);
        return members.Count == 1 ? members[0] : null;
    }

    private GdClassIdentity? GetEnclosingClass(ParsedCodeReference reference)
    {
        // Check if reference is inside an inner class
        var refScopeParts = GetScopeParts(ScopePathOf(reference));
        if (refScopeParts.Length > 0 &&
            _byFileAndName.TryGetValue((reference.SourceFilePath, refScopeParts[0]), out var topSyms))
        {
            var inner = topSyms.FirstOrDefault(s => s.Kind == CodeSymbolKinds.InnerClass);
            if (inner is not null && _classById.TryGetValue(inner.SymbolId, out var innerIdentity))
                return innerIdentity;
        }

        return _classByFilePath.TryGetValue(reference.SourceFilePath, out var fileClass) ? fileClass : null;
    }

    private string? DetermineMemberOwnerId(ParsedCodeSymbol symbol)
    {
        if (symbol.ParentSymbolId is not null && _classById.ContainsKey(symbol.ParentSymbolId))
            return symbol.ParentSymbolId;

        if (symbol.ScopePath == GdScopePath.FileScope &&
            _classByFilePath.TryGetValue(symbol.FilePath, out var fileClass))
        {
            return fileClass.Id;
        }

        return null;
    }

    private ParsedCodeReference ResolveUnqualifiedCallAcrossRevision(
        ParsedCodeReference reference,
        string targetName)
    {
        if (_callableByName.TryGetValue(targetName, out var allCallables))
        {
            var otherFileCount = 0;
            ParsedCodeSymbol? firstOther = null;
            for (var i = 0; i < allCallables.Count; i++)
            {
                if (!string.Equals(allCallables[i].FilePath, reference.SourceFilePath, StringComparison.Ordinal))
                {
                    otherFileCount++;
                    firstOther ??= allCallables[i];
                }
            }

            if (otherFileCount == 1 && firstOther is not null)
            {
                return reference with
                {
                    ResolutionStatus = CodeResolutionStatuses.Unresolved,
                    TargetSymbolId = null,
                    TargetFilePath = null,
                    TargetName = targetName,
                    CandidateCount = 1,
                    EvidenceJson = Evidence("unique_revision_declaration_by_name", firstOther.QualifiedName, firstOther.FilePath)
                };
            }

            if (otherFileCount > 1)
            {
                return reference with
                {
                    ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
                    TargetName = targetName,
                    CandidateCount = otherFileCount,
                    EvidenceJson = Evidence("ambiguous_revision_declaration", targetName, null)
                };
            }
        }

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.External,
            CandidateCount = 0,
            EvidenceJson = Evidence("engine_or_external_symbol", targetName, null)
        };
    }

    private ParsedCodeReference ResolveByClassName(ParsedCodeReference reference, string baseType)
    {
        if (_classesByName.TryGetValue(baseType, out var candidates))
        {
            if (candidates.Count == 1)
            {
                return reference with
                {
                    ResolutionStatus = CodeResolutionStatuses.Resolved,
                    TargetSymbolId = candidates[0].SymbolId,
                    TargetFilePath = candidates[0].FilePath,
                    TargetName = candidates[0].DisplayName,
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
        }

        return reference with
        {
            ResolutionStatus = CodeResolutionStatuses.External,
            TargetName = baseType,
            CandidateCount = 0,
            EvidenceJson = Evidence("engine_base_class", baseType, null)
        };
    }

    private ParsedCodeReference MapChainFailure(ParsedCodeReference reference, string targetName, ChainResolution failure)
    {
        var status = failure.Status switch
        {
            ChainResolutionStatus.Dynamic => CodeResolutionStatuses.Dynamic,
            ChainResolutionStatus.External => CodeResolutionStatuses.External,
            ChainResolutionStatus.MultipleCandidates => CodeResolutionStatuses.MultipleCandidates,
            _ => CodeResolutionStatuses.Unresolved
        };
        return reference with
        {
            ResolutionStatus = status,
            TargetFilePath = failure.FilePath,
            TargetName = targetName,
            CandidateCount = failure.CandidateCount,
            EvidenceJson = Evidence(failure.EvidenceKind, failure.Detail, failure.FilePath)
        };
    }

    private static ParsedCodeReference Resolved(
        ParsedCodeReference reference,
        ParsedCodeSymbol target,
        string evidenceKind,
        bool hasVirtualOverride = false)
        => reference with
        {
            ResolutionStatus = CodeResolutionStatuses.Resolved,
            TargetSymbolId = target.SymbolId,
            TargetFilePath = target.FilePath,
            TargetName = target.QualifiedName,
            CandidateCount = 1,
            EvidenceJson = hasVirtualOverride
                ? JsonSerializer.Serialize(new { kind = evidenceKind, detail = target.QualifiedName, filePath = target.FilePath, virtualDispatch = true })
                : Evidence(evidenceKind, target.QualifiedName, target.FilePath)
        };

    private static ParsedCodeReference MultipleCandidates(
        ParsedCodeReference reference,
        string targetName,
        int candidateCount,
        string evidenceKind,
        string? filePath)
        => reference with
        {
            ResolutionStatus = CodeResolutionStatuses.MultipleCandidates,
            TargetFilePath = filePath,
            TargetName = targetName,
            CandidateCount = candidateCount,
            EvidenceJson = Evidence(evidenceKind, targetName, filePath)
        };

    private string ScopePathOf(ParsedCodeReference reference)
    {
        if (!string.IsNullOrEmpty(reference.ScopePath))
            return reference.ScopePath;

        if (_referenceScopePaths.TryGetValue(reference.ReferenceId, out var recorded) &&
            !string.IsNullOrEmpty(recorded))
            return recorded;

        if (reference.Range.StartLine > 0 &&
            _lineScopePaths.TryGetValue((reference.SourceFilePath, reference.Range.StartLine), out var lineScope))
            return lineScope;

        return GdScopePath.FileScope;
    }

    private string[] GetScopeParts(string? scopePath)
    {
        var key = scopePath ?? string.Empty;
        if (_scopePartsCache.TryGetValue(key, out var cached)) return cached;
        var parts = GdScopePath.Split(key);
        _scopePartsCache[key] = parts;
        return parts;
    }

    private static bool IsAncestorOrSelf(string[] ancestorParts, string[] descendantParts)
    {
        if (ancestorParts.Length > descendantParts.Length) return false;
        for (var i = 0; i < ancestorParts.Length; i++)
        {
            if (!string.Equals(ancestorParts[i], descendantParts[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static (string? Receiver, List<string>? Chain) ReadReceiverInfo(string? evidenceJson)
    {
        if (string.IsNullOrWhiteSpace(evidenceJson)) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(evidenceJson);
            string? receiver = null;
            List<string>? chain = null;

            if (doc.RootElement.TryGetProperty("receiver", out var recProp) &&
                recProp.ValueKind == JsonValueKind.String)
            {
                receiver = recProp.GetString();
            }

            if (doc.RootElement.TryGetProperty("chain", out var chainProp) &&
                chainProp.ValueKind == JsonValueKind.Array)
            {
                chain = [];
                foreach (var item in chainProp.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                        chain.Add(s);
                }
            }

            return (receiver, chain);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? ExtractArrayElementType(string typeName)
    {
        // `Array[Player]` -> `Player`
        if (typeName.StartsWith("Array[", StringComparison.Ordinal) && typeName.EndsWith(']'))
        {
            var inner = typeName[6..^1].Trim();
            return inner.Length > 0 ? inner : null;
        }
        return null;
    }

    private static bool IsClassMemberKind(string kind)
        => kind is CodeSymbolKinds.Method or CodeSymbolKinds.Function or CodeSymbolKinds.StaticMethod
            or CodeSymbolKinds.MemberVariable or CodeSymbolKinds.ExportedProperty
            or CodeSymbolKinds.Signal or CodeSymbolKinds.Constant
            or CodeSymbolKinds.Enum or CodeSymbolKinds.InnerClass;

    internal static bool IsEngineType(string typeName) => EngineTypes.Contains(typeName);

    private static string ScriptClassId(string filePath) => $"script:{filePath}";

    private static void AddToList<TKey, TVal>(Dictionary<TKey, List<TVal>> dict, TKey key, TVal value)
        where TKey : notnull
    {
        if (!dict.TryGetValue(key, out var list))
        {
            list = [];
            dict[key] = list;
        }
        list.Add(value);
    }

    private static string Evidence(string kind, string detail, string? filePath)
        => JsonSerializer.Serialize(new { kind, detail, filePath });
}
