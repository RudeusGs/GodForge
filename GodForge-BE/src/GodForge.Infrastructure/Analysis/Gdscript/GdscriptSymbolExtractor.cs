using System.Security.Cryptography;
using System.Text;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

public sealed record GdScope(
    string ScopePath,
    string NominalScopePath,
    string? ParentScopePath,
    string Kind,
    string? SymbolId);

public sealed record GdParameter(string Name, string? DeclaredType, CodeSourceRange Range);

/// <summary>
/// A literal resource reference (`extends`, `preload`, `load`) extracted directly from the GDScript token stream.
/// </summary>
public sealed record GdResourceLiteral(
    string Operation,
    string LiteralPath,
    int Line,
    int Column);

/// <summary>
/// Complete single-pass per-file extraction output for a GDScript source file.
/// Safe to cache by `(FilePath, ContentHash, ParserVersion, TokenizerVersion, ExtractionVersion)`.
/// </summary>
public sealed record GdscriptFileExtraction(
    string FilePath,
    string? DeclaredClassName,
    string? ClassSymbolId,
    string? FileExtendsTarget,
    IReadOnlyList<ParsedCodeSymbol> Symbols,
    IReadOnlyDictionary<int, string> LineScopes,
    IReadOnlyDictionary<string, string> InnerClassExtends,
    IReadOnlyDictionary<string, string> PreloadAliases,
    IReadOnlyDictionary<string, string> NodePathInitializers,
    IReadOnlyDictionary<string, int> VariableReassignmentLines,
    IReadOnlyList<GdResourceLiteral> ResourceLiterals,
    IReadOnlyDictionary<int, string?> LineEnclosingSymbolIds);

public static class GdTypeOrigins
{
    public const string Declared = "declared";
    public const string Inferred = "inferred";
    public const string None = "none";
}

/// <summary>
/// Extracts GDScript symbol declarations, lexical scopes, inheritance targets,
/// return types, preload aliases, node-path initializers, and resource literals
/// in a single pass over a pre-tokenized stream (zero duplicate tokenization, zero O(N) IndexOfToken).
/// </summary>
public sealed class GdscriptSymbolExtractor
{
    public const string CurrentExtractionVersion = "2.0.0";

    private static readonly HashSet<string> BuiltInValueConstructors = new(StringComparer.Ordinal)
    {
        "Vector2", "Vector2i", "Vector3", "Vector3i", "Vector4", "Vector4i",
        "Color", "Rect2", "Rect2i", "Transform2D", "Transform3D", "Basis", "Quaternion",
        "AABB", "Plane", "Projection", "StringName", "NodePath", "RID", "Callable", "Signal",
        "Array", "Dictionary", "PackedByteArray", "PackedInt32Array", "PackedInt64Array",
        "PackedFloat32Array", "PackedFloat64Array", "PackedStringArray",
        "PackedVector2Array", "PackedVector3Array", "PackedColorArray",
        "int", "float", "bool", "String"
    };

    private readonly List<ParsedCodeSymbol> _symbols = [];
    private readonly List<GdScope> _scopes = [];
    private readonly Dictionary<int, string> _lineScopes = [];
    private readonly Dictionary<string, int> _symbolIndexById = new(StringComparer.Ordinal);

    private string? _declaredClassName;

    public IReadOnlyList<ParsedCodeSymbol> Symbols => _symbols;
    public IReadOnlyList<GdScope> Scopes => _scopes;
    public IReadOnlyDictionary<int, string> LineScopes => _lineScopes;

    public IReadOnlyList<ParsedCodeSymbol> Extract(string filePath, string source, string? containerHash = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(source);

        var tokenizer = new GdscriptTokenizer();
        var tokens = tokenizer.Tokenize(source);
        return ExtractDetailedFromTokens(filePath, tokens, containerHash).Symbols;
    }

    public GdscriptFileExtraction ExtractDetailedFromTokens(
        string filePath,
        IReadOnlyList<GdToken> tokens,
        string? containerHash = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(tokens);

        _symbols.Clear();
        _scopes.Clear();
        _lineScopes.Clear();
        _symbolIndexById.Clear();

        var innerClassExtends = new Dictionary<string, string>(StringComparer.Ordinal);
        var preloadAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodePathInitializers = new Dictionary<string, string>(StringComparer.Ordinal);
        var variableReassignments = new Dictionary<string, int>(StringComparer.Ordinal);
        var resourceLiterals = new List<GdResourceLiteral>();

        _declaredClassName = ReadClassName(tokens);
        var declaresClassName = _declaredClassName is not null;
        var nominalFileScope = _declaredClassName ?? string.Empty;

        ParsedCodeSymbol? classSymbol = null;
        if (_declaredClassName is { } declaredClassName)
        {
            classSymbol = AddSymbol(
                filePath, CodeSymbolKinds.Class, declaredClassName,
                new GdScope(string.Empty, string.Empty, null, "file", null),
                null, null, CodeSourceRange.Empty, CodeSourceRange.Empty, containerHash,
                GdTypeOrigins.None, isNominalClassDeclaration: true);
        }

        string? fileExtendsTarget = null;
        var scopes = new List<GdScope>
        {
            new(string.Empty, nominalFileScope, null, "file", classSymbol?.SymbolId)
        };
        GdScope? pendingFunctionScope = null;
        GdScope? pendingClassScope = null;
        var blockCounter = 0;
        var scopeStartLines = new List<int> { 0 };
        var pendingExportAnnotation = false;
        var pendingOnreadyAnnotation = false;
        var pendingStaticModifier = false;
        var lastAnnotationLine = -1;

        for (var i = 0; i < tokens.Count; i++)
        {
            if ((i & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[i];

            if (token.Kind == GdTokenKind.Indent)
            {
                pendingExportAnnotation = false;
                pendingOnreadyAnnotation = false;
                pendingStaticModifier = false;

                if (pendingFunctionScope is not null)
                {
                    scopes.Add(pendingFunctionScope);
                    scopeStartLines.Add(LineOf(tokens, i));
                    pendingFunctionScope = null;
                }
                else if (pendingClassScope is not null)
                {
                    scopes.Add(pendingClassScope);
                    scopeStartLines.Add(LineOf(tokens, i));
                    pendingClassScope = null;
                }
                else
                {
                    var parent = scopes[^1];
                    var blockName = $"block{blockCounter++}";
                    var blockPath = string.IsNullOrEmpty(parent.ScopePath)
                        ? blockName
                        : $"{parent.ScopePath}/{blockName}";
                    var nominalBlockPath = ChildScopePath(parent.NominalScopePath, blockName);
                    scopes.Add(new GdScope(blockPath, nominalBlockPath, parent.ScopePath, "block", parent.SymbolId));
                    scopeStartLines.Add(LineOf(tokens, i));
                }
                continue;
            }

            if (token.Kind == GdTokenKind.Dedent)
            {
                pendingExportAnnotation = false;
                pendingOnreadyAnnotation = false;
                pendingStaticModifier = false;

                if (scopes.Count > 1)
                {
                    var closed = scopes[^1];
                    scopes.RemoveAt(scopes.Count - 1);
                    scopeStartLines.RemoveAt(scopeStartLines.Count - 1);

                    if (closed.Kind is "function" or "class" && closed.SymbolId is { } symbolId)
                    {
                        CloseDeclaration(symbolId, LineOf(tokens, i));
                    }
                }
                continue;
            }

            if (token.Kind is not (GdTokenKind.Newline or GdTokenKind.Comment or GdTokenKind.EndOfFile))
            {
                _lineScopes[token.Line] = scopes[^1].ScopePath;
            }

            // Reset stale modifiers if we moved past an unrelated non-annotation statement
            if (token.Kind == GdTokenKind.Newline && lastAnnotationLine > 0 && token.Line > lastAnnotationLine + 1)
            {
                pendingExportAnnotation = false;
                pendingOnreadyAnnotation = false;
            }

            var currentScope = scopes[^1];

            // Capture @export*, @onready annotations (even on preceding line)
            if (token.IsPunctuation("@"))
            {
                if (TryNextMeaningful(tokens, i + 1, out var annTok, out var annIdx) &&
                    annTok.Kind == GdTokenKind.Identifier)
                {
                    if (annTok.Text.StartsWith("export", StringComparison.Ordinal))
                    {
                        pendingExportAnnotation = true;
                        lastAnnotationLine = annTok.Line;
                    }
                    else if (annTok.Text == "onready")
                    {
                        pendingOnreadyAnnotation = true;
                        lastAnnotationLine = annTok.Line;
                    }
                    i = SkipOptionalCallParens(tokens, annIdx);
                }
                continue;
            }

            if (token.IsKeyword("static"))
            {
                pendingStaticModifier = true;
                continue;
            }

            // Capture token-based preload("...") / load("...") resource literals (never regex!)
            if (token.Kind == GdTokenKind.Identifier && token.Text is "preload" or "load")
            {
                if (TryNextMeaningful(tokens, i + 1, out var openTok, out var openIdx) &&
                    openTok.IsPunctuation("(") &&
                    TryNextMeaningful(tokens, openIdx + 1, out var argTok, out _) &&
                    argTok.Kind == GdTokenKind.StringLiteral)
                {
                    var lit = UnquoteStringLiteral(argTok.Text);
                    if (!string.IsNullOrEmpty(lit) &&
                        (lit.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal) ||
                         lit.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal)))
                    {
                        resourceLiterals.Add(new GdResourceLiteral(token.Text, lit, argTok.Line, argTok.Column));
                    }
                }
                continue;
            }

            switch (token.Kind)
            {
                case GdTokenKind.Keyword when token.Text == "extends":
                    {
                        if (TryNextMeaningful(tokens, i + 1, out var baseTok, out var baseIdx))
                        {
                            string? baseTarget = null;
                            if (baseTok.Kind == GdTokenKind.Identifier)
                            {
                                baseTarget = ReadDottedName(tokens, baseIdx, out _);
                            }
                            else if (baseTok.Kind == GdTokenKind.StringLiteral)
                            {
                                var lit = UnquoteStringLiteral(baseTok.Text);
                                if (!string.IsNullOrEmpty(lit))
                                {
                                    baseTarget = lit;
                                    if (lit.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal) ||
                                        lit.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
                                    {
                                        resourceLiterals.Add(new GdResourceLiteral("extends", lit, baseTok.Line, baseTok.Column));
                                    }
                                }
                            }

                            if (!string.IsNullOrEmpty(baseTarget))
                            {
                                if (currentScope.Kind == "file" && fileExtendsTarget is null)
                                    fileExtendsTarget = baseTarget;
                                else if (currentScope.Kind == "class" && currentScope.SymbolId is { } innerId)
                                    innerClassExtends[innerId] = baseTarget;
                            }
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "class_name":
                    {
                        // Also handle inline `class_name Foo extends Bar`
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "class":
                    {
                        if (TryNextIdentifier(tokens, i + 1, out var name, out var nameIdx))
                        {
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            var symbol = AddSymbol(filePath, CodeSymbolKinds.InnerClass, name.Text, currentScope, null, null, range, range, containerHash, GdTypeOrigins.None);

                            // Handle inline `class Sub extends Base:`
                            if (symbol is not null &&
                                TryNextMeaningful(tokens, nameIdx + 1, out var afterName, out var afterIdx) &&
                                afterName.IsKeyword("extends") &&
                                TryNextMeaningful(tokens, afterIdx + 1, out var baseTok, out var baseIdx))
                            {
                                if (baseTok.Kind == GdTokenKind.Identifier)
                                {
                                    innerClassExtends[symbol.SymbolId] = ReadDottedName(tokens, baseIdx, out _);
                                }
                                else if (baseTok.Kind == GdTokenKind.StringLiteral)
                                {
                                    var lit = UnquoteStringLiteral(baseTok.Text);
                                    if (!string.IsNullOrEmpty(lit))
                                        innerClassExtends[symbol.SymbolId] = lit;
                                }
                            }

                            if (HasBlockBody(tokens, nameIdx + 1))
                            {
                                pendingClassScope = new GdScope(
                                    ChildScopePath(currentScope.ScopePath, name.Text),
                                    symbol?.QualifiedName ?? ChildScopePath(currentScope.NominalScopePath, name.Text),
                                    currentScope.ScopePath,
                                    "class",
                                    symbol?.SymbolId);
                            }
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "signal":
                    {
                        if (TryNextIdentifier(tokens, i + 1, out var name, out var nameIdx))
                        {
                            // Parameter list ONLY if `(` immediately follows on the same statement!
                            var (parameters, _, _) = ReadParameterList(tokens, nameIdx + 1, stopAtNewlineBeforeOpenParen: true);
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            AddSymbol(filePath, CodeSymbolKinds.Signal, name.Text, currentScope, null, parameters, range, range, containerHash, GdTypeOrigins.None);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "enum":
                    {
                        string? enumName = null;
                        var searchIdx = i + 1;
                        GdScope memberScope = currentScope;

                        if (TryNextMeaningful(tokens, searchIdx, out var nextTok, out var nextIdx) &&
                            nextTok.Kind == GdTokenKind.Identifier)
                        {
                            enumName = nextTok.Text;
                            var range = new CodeSourceRange(nextTok.Line, nextTok.Column, nextTok.EndLine, nextTok.EndColumn);
                            var enumSym = AddSymbol(filePath, CodeSymbolKinds.Enum, enumName, currentScope, null, null, range, range, containerHash, GdTypeOrigins.None);
                            memberScope = new GdScope(
                                currentScope.ScopePath,
                                enumSym?.QualifiedName ?? ChildScopePath(currentScope.NominalScopePath, enumName),
                                currentScope.ScopePath,
                                currentScope.Kind,
                                enumSym?.SymbolId ?? currentScope.SymbolId);
                            searchIdx = nextIdx + 1;
                        }

                        // Extract enum members inside `{ A, B = 1, C }`
                        if (TryNextMeaningful(tokens, searchIdx, out var braceTok, out var braceIdx) &&
                            braceTok.IsPunctuation("{"))
                        {
                            var expectMemberName = true;
                            var depth = 1;
                            for (var j = braceIdx + 1; j < tokens.Count && depth > 0; j++)
                            {
                                var et = tokens[j];
                                if (et.IsPunctuation("{")) { depth++; continue; }
                                if (et.IsPunctuation("}")) { depth--; continue; }
                                if (depth != 1) continue;
                                if (et.IsPunctuation(",")) { expectMemberName = true; continue; }
                                if (expectMemberName && et.Kind == GdTokenKind.Identifier)
                                {
                                    var mRange = new CodeSourceRange(et.Line, et.Column, et.EndLine, et.EndColumn);
                                    AddSymbol(filePath, CodeSymbolKinds.EnumMember, et.Text, memberScope, enumName ?? "int", null, mRange, mRange, containerHash, GdTypeOrigins.Declared);
                                    expectMemberName = false;
                                }
                            }
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "const":
                    {
                        if (TryNextIdentifier(tokens, i + 1, out var name, out var nameIdx))
                        {
                            var declaredType = ReadTypeAnnotation(tokens, nameIdx + 1);
                            var preloadPath = ReadPreloadLiteral(tokens, nameIdx + 1);
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            var effectiveType = declaredType;
                            var typeOrigin = declaredType is not null ? GdTypeOrigins.Declared : GdTypeOrigins.None;

                            if (preloadPath is not null)
                            {
                                preloadAliases[ScopedAliasKey(currentScope.ScopePath, name.Text)] = preloadPath;
                                if (effectiveType is null)
                                {
                                    effectiveType = $"preload:{preloadPath}";
                                    typeOrigin = GdTypeOrigins.Inferred;
                                }
                            }

                            AddSymbol(filePath, CodeSymbolKinds.Constant, name.Text, currentScope, effectiveType, null, range, range, containerHash, typeOrigin);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "func":
                    {
                        // Lambda (`func(x): ...`) has `(` directly after `func`, no identifier.
                        if (TryNextMeaningful(tokens, i + 1, out var afterFunc, out var afterFuncIdx) &&
                            afterFunc.Kind == GdTokenKind.Identifier)
                        {
                            var name = afterFunc;
                            var (parameters, paramSymbols, closeParenIdx) = ReadParameterList(tokens, afterFuncIdx + 1, stopAtNewlineBeforeOpenParen: false);
                            var returnType = ReadReturnType(tokens, closeParenIdx >= 0 ? closeParenIdx + 1 : afterFuncIdx + 1);
                            var isStatic = pendingStaticModifier || PreviousMeaningfulIs(tokens, i, "static");
                            pendingStaticModifier = false;

                            var kind = isStatic
                                ? CodeSymbolKinds.StaticMethod
                                : currentScope.Kind is "class" or "function"
                                    ? CodeSymbolKinds.Method
                                    : declaresClassName && currentScope.Kind == "file"
                                        ? CodeSymbolKinds.Method
                                        : CodeSymbolKinds.Function;

                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            var symbol = AddSymbol(
                                filePath, kind, name.Text, currentScope,
                                returnType, parameters, range, range, containerHash,
                                returnType is not null ? GdTypeOrigins.Declared : GdTypeOrigins.None);

                            var functionScope = new GdScope(
                                ChildScopePath(currentScope.ScopePath, name.Text),
                                symbol?.QualifiedName ?? ChildScopePath(currentScope.NominalScopePath, name.Text),
                                currentScope.ScopePath,
                                "function",
                                symbol?.SymbolId);

                            if (symbol is not null)
                            {
                                foreach (var parameter in paramSymbols)
                                {
                                    AddSymbol(filePath, CodeSymbolKinds.Parameter, parameter.Name,
                                        functionScope,
                                        parameter.DeclaredType, null, parameter.Range, parameter.Range, containerHash,
                                        parameter.DeclaredType is null ? GdTypeOrigins.None : GdTypeOrigins.Declared);
                                }
                            }

                            _lineScopes[name.Line] = functionScope.ScopePath;

                            if (HasBlockBody(tokens, closeParenIdx >= 0 ? closeParenIdx + 1 : afterFuncIdx + 1))
                                pendingFunctionScope = functionScope;
                        }
                        else
                        {
                            pendingStaticModifier = false;
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "for":
                    {
                        if (TryNextIdentifier(tokens, i + 1, out var loopVar, out _))
                        {
                            var range = new CodeSourceRange(loopVar.Line, loopVar.Column, loopVar.EndLine, loopVar.EndColumn);
                            AddSymbol(filePath, CodeSymbolKinds.LocalVariable, loopVar.Text, currentScope, null, null, range, range, containerHash, GdTypeOrigins.None);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "var":
                    {
                        if (TryNextIdentifier(tokens, i + 1, out var name, out var nameIdx))
                        {
                            var declaredType = ReadTypeAnnotation(tokens, nameIdx + 1);
                            var isExported = pendingExportAnnotation || PreviousMeaningfulIs(tokens, i, "export");
                            var isStatic = pendingStaticModifier || PreviousMeaningfulIs(tokens, i, "static");
                            var isMember = currentScope.Kind is "file" or "class";
                            var kind = isExported
                                ? CodeSymbolKinds.ExportedProperty
                                : isMember
                                    ? CodeSymbolKinds.MemberVariable
                                    : CodeSymbolKinds.LocalVariable;

                            var isOnready = pendingOnreadyAnnotation;
                            pendingExportAnnotation = false;
                            pendingOnreadyAnnotation = false;
                            pendingStaticModifier = false;

                            var typeOrigin = GdTypeOrigins.None;
                            var effectiveType = declaredType;
                            string? nodePathInit = null;

                            if (effectiveType is null)
                            {
                                var inferred = ReadInferredType(tokens, nameIdx + 1, preloadAliases, currentScope.ScopePath, out nodePathInit);
                                if (inferred is not null)
                                {
                                    effectiveType = inferred;
                                    typeOrigin = GdTypeOrigins.Inferred;
                                }
                            }
                            else
                            {
                                typeOrigin = GdTypeOrigins.Declared;
                                nodePathInit = ReadNodePathInitializer(tokens, nameIdx + 1);
                            }

                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            var sym = AddSymbol(
                                filePath, kind, name.Text, currentScope, effectiveType,
                                isStatic ? "static" : isOnready ? "onready" : null,
                                range, range, containerHash, typeOrigin);

                            if (sym is not null && !string.IsNullOrEmpty(nodePathInit))
                            {
                                nodePathInitializers[sym.SymbolId] = nodePathInit;
                            }
                        }
                        break;
                    }

                case GdTokenKind.Identifier:
                    {
                        // Track plain variable reassignments (`x = expr`) inside executable scopes
                        // so inferred types are invalidated after reassignment to an unknown expression.
                        if (currentScope.Kind is "function" or "block" &&
                            TryNextMeaningful(tokens, i + 1, out var eqTok, out _) &&
                            eqTok.IsPunctuation("=") &&
                            !PreviousMeaningfulIsPunctuation(tokens, i, ".") &&
                            !PreviousMeaningfulIs(tokens, i, "var") &&
                            !PreviousMeaningfulIs(tokens, i, "const"))
                        {
                            var key = ScopedAliasKey(currentScope.ScopePath, token.Text);
                            if (!variableReassignments.TryGetValue(key, out var existingLine) || token.Line < existingLine)
                            {
                                variableReassignments[key] = token.Line;
                            }
                        }
                        break;
                    }
            }
        }

        // Precompute enclosing container symbol per line in O(lines) instead of scanning containers per reference!
        var lineEnclosing = BuildLineEnclosingSymbols(_symbols, _lineScopes);

        return new GdscriptFileExtraction(
            filePath,
            _declaredClassName,
            classSymbol?.SymbolId,
            fileExtendsTarget,
            _symbols.ToArray(),
            new Dictionary<int, string>(_lineScopes),
            innerClassExtends,
            preloadAliases,
            nodePathInitializers,
            variableReassignments,
            resourceLiterals,
            lineEnclosing);
    }

    public string ScopePathOfLine(int line)
        => _lineScopes.TryGetValue(line, out var scope) ? scope : GdScopePath.FileScope;

    public static string ScopedAliasKey(string scopePath, string name) => $"{scopePath}|{name}";

    private static IReadOnlyDictionary<int, string?> BuildLineEnclosingSymbols(
        IReadOnlyList<ParsedCodeSymbol> fileSymbols,
        IReadOnlyDictionary<int, string> lineScopes)
    {
        var containers = fileSymbols
            .Where(s => s.Kind is CodeSymbolKinds.Class or CodeSymbolKinds.InnerClass
                or CodeSymbolKinds.Function or CodeSymbolKinds.Method or CodeSymbolKinds.StaticMethod)
            .OrderBy(s => s.DeclarationRange.StartLine)
            .ThenBy(s => s.DeclarationRange.StartColumn)
            .ToList();

        var map = new Dictionary<int, string?>(lineScopes.Count);
        foreach (var line in lineScopes.Keys)
        {
            ParsedCodeSymbol? best = null;
            for (var c = 0; c < containers.Count; c++)
            {
                var container = containers[c];
                var range = container.DeclarationRange;
                if (line < range.StartLine) break;
                if (range.EndLine > 0 && line > range.EndLine) continue;

                if (best is null ||
                    range.StartLine > best.DeclarationRange.StartLine ||
                    (range.StartLine == best.DeclarationRange.StartLine && range.StartColumn > best.DeclarationRange.StartColumn))
                {
                    best = container;
                }
            }
            map[line] = best?.SymbolId;
        }
        return map;
    }

    private ParsedCodeSymbol? AddSymbol(
        string filePath,
        string kind,
        string name,
        GdScope scope,
        string? declaredType,
        string? signature,
        CodeSourceRange declarationRange,
        CodeSourceRange identifierRange,
        string? containerHash,
        string typeOrigin,
        bool isNominalClassDeclaration = false)
    {
        var scopePath = scope.ScopePath;
        var nominalScope = isNominalClassDeclaration ? string.Empty : scope.NominalScopePath;
        var qualifiedName = string.IsNullOrEmpty(nominalScope) ? name : $"{nominalScope}.{name}";
        var symbolId = BuildSymbolId(filePath, qualifiedName, kind);

        var symbol = new ParsedCodeSymbol(
            symbolId,
            filePath,
            kind,
            name,
            qualifiedName,
            scope.SymbolId,
            scopePath,
            declaredType,
            signature,
            declarationRange,
            identifierRange,
            IsDefinition: true,
            containerHash,
            typeOrigin);

        _symbolIndexById[symbolId] = _symbols.Count;
        _symbols.Add(symbol);
        _scopes.Add(new GdScope(scopePath, nominalScope, scope.ParentScopePath, scope.Kind, scope.SymbolId));
        return symbol;
    }

    private void CloseDeclaration(string symbolId, int endLine)
    {
        if (!_symbolIndexById.TryGetValue(symbolId, out var idx)) return;
        var symbol = _symbols[idx];
        var range = symbol.DeclarationRange;
        if (endLine <= range.EndLine) return;

        _symbols[idx] = symbol with
        {
            DeclarationRange = range with { EndLine = endLine, EndColumn = int.MaxValue }
        };
    }

    private static string? ReadClassName(IReadOnlyList<GdToken> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsKeyword("class_name") &&
                TryNextMeaningful(tokens, i + 1, out var name, out _) &&
                name.Kind == GdTokenKind.Identifier)
            {
                return name.Text;
            }
        }
        return null;
    }

    private static int LineOf(IReadOnlyList<GdToken> tokens, int index)
        => index >= 0 && index < tokens.Count ? tokens[index].Line : 0;

    private static string ChildScopePath(string parentScopePath, string name)
        => string.IsNullOrEmpty(parentScopePath) ? name : $"{parentScopePath}.{name}";

    public static string BuildSymbolId(string filePath, string qualifiedName, string kind)
    {
        var raw = $"{filePath}|{kind}|{qualifiedName}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"{kind}:{Convert.ToHexString(hash)[..24].ToLowerInvariant()}";
    }

    private static bool TryNextIdentifier(IReadOnlyList<GdToken> tokens, int startIndex, out GdToken token, out int foundIndex)
    {
        if (TryNextMeaningful(tokens, startIndex, out token, out foundIndex) &&
            token.Kind == GdTokenKind.Identifier)
        {
            return true;
        }
        token = default;
        foundIndex = -1;
        return false;
    }

    private static bool TryNextMeaningful(IReadOnlyList<GdToken> tokens, int startIndex, out GdToken token, out int foundIndex)
    {
        for (var i = startIndex; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.IsLayoutOrTrivia) continue;
            token = t;
            foundIndex = i;
            return true;
        }
        token = default;
        foundIndex = -1;
        return false;
    }

    private static int SkipOptionalCallParens(IReadOnlyList<GdToken> tokens, int identIdx)
    {
        if (!TryNextMeaningful(tokens, identIdx + 1, out var open, out var openIdx) || !open.IsPunctuation("("))
            return identIdx;

        var depth = 0;
        for (var i = openIdx; i < tokens.Count; i++)
        {
            if (tokens[i].IsPunctuation("(")) depth++;
            else if (tokens[i].IsPunctuation(")"))
            {
                depth--;
                if (depth <= 0) return i;
            }
        }
        return identIdx;
    }

    private static string ReadDottedName(IReadOnlyList<GdToken> tokens, int startIdx, out int lastIdx)
    {
        var sb = new StringBuilder(tokens[startIdx].Text);
        lastIdx = startIdx;
        var cursor = startIdx + 1;
        while (cursor + 1 < tokens.Count &&
               tokens[cursor].IsPunctuation(".") &&
               tokens[cursor + 1].Kind == GdTokenKind.Identifier)
        {
            sb.Append('.').Append(tokens[cursor + 1].Text);
            lastIdx = cursor + 1;
            cursor += 2;
        }
        return sb.ToString();
    }

    private static bool PreviousMeaningfulIs(IReadOnlyList<GdToken> tokens, int index, string text)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.IsLayoutOrTrivia) continue;
            return (token.Kind is GdTokenKind.Identifier or GdTokenKind.Keyword) &&
                   string.Equals(token.Text, text, StringComparison.Ordinal);
        }
        return false;
    }

    private static bool PreviousMeaningfulIsPunctuation(IReadOnlyList<GdToken> tokens, int index, string text)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.IsLayoutOrTrivia) continue;
            return token.IsPunctuation(text);
        }
        return false;
    }

    private static bool HasBlockBody(IReadOnlyList<GdToken> tokens, int index)
    {
        var cursor = index;
        var depth = 0;
        while (cursor < tokens.Count)
        {
            var token = tokens[cursor];
            if (token.IsPunctuation("(") || token.IsPunctuation("[")) depth++;
            else if (token.IsPunctuation(")") || token.IsPunctuation("]")) depth = Math.Max(0, depth - 1);
            else if (token.IsPunctuation(":") && depth == 0)
            {
                var sawLineBreak = false;
                for (var ahead = cursor + 1; ahead < tokens.Count; ahead++)
                {
                    var next = tokens[ahead];
                    if (next.Kind == GdTokenKind.Comment) continue;
                    if (next.Kind == GdTokenKind.Newline)
                    {
                        if (sawLineBreak) return false;
                        sawLineBreak = true;
                        continue;
                    }
                    if (next.Kind == GdTokenKind.Indent) return true;
                    return false;
                }
                return false;
            }
            else if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile)
            {
                return false;
            }
            cursor++;
        }
        return false;
    }

    private static (string? Parameters, IReadOnlyList<GdParameter> ParameterSymbols, int CloseParenIndex) ReadParameterList(
        IReadOnlyList<GdToken> tokens,
        int index,
        bool stopAtNewlineBeforeOpenParen)
    {
        var openIdx = -1;
        for (var i = index; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == GdTokenKind.Comment) continue;
            if (t.Kind == GdTokenKind.Newline)
            {
                if (stopAtNewlineBeforeOpenParen) return (null, [], -1);
                continue;
            }
            if (t.Kind is GdTokenKind.Indent or GdTokenKind.Dedent) continue;
            if (t.IsPunctuation("(")) { openIdx = i; break; }
            return (null, [], -1);
        }

        if (openIdx < 0) return (null, [], -1);

        var depth = 0;
        var parts = new List<string>();
        var current = new List<string>();
        var declared = new List<GdParameter>();

        GdToken? pendingName = null;
        string? pendingType = null;
        CodeSourceRange pendingRange = CodeSourceRange.Empty;

        void FlushParameter()
        {
            if (pendingName is { } name)
                declared.Add(new GdParameter(name.Text, pendingType, pendingRange));
            pendingName = null;
            pendingType = null;
            pendingRange = CodeSourceRange.Empty;
        }

        for (var i = openIdx; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsPunctuation("("))
            {
                depth++;
                if (depth == 1) continue;
            }
            else if (token.IsPunctuation(")"))
            {
                depth--;
                if (depth == 0)
                {
                    FlushParameter();
                    if (current.Count > 0) parts.Add(string.Join(' ', current));
                    return (parts.Count == 0 ? string.Empty : string.Join(", ", parts), declared, i);
                }
            }

            if (token.IsPunctuation(",") && depth == 1)
            {
                FlushParameter();
                if (current.Count > 0) parts.Add(string.Join(' ', current));
                current.Clear();
                continue;
            }

            if (token.Kind == GdTokenKind.Identifier && depth == 1 && pendingName is null && pendingType is null)
            {
                pendingName = token;
                pendingRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
                current.Add(token.Text);
                continue;
            }

            if (token.IsPunctuation(":") && depth == 1 && pendingName is not null && pendingType is null)
            {
                if (TryReadTypeExpression(tokens, i + 1, out var paramType, out var typeEndIdx))
                {
                    pendingType = paramType;
                    current.Add(":");
                    current.Add(paramType);
                    i = typeEndIdx;
                }
                continue;
            }

            if (token.Kind is GdTokenKind.Identifier or GdTokenKind.Keyword or GdTokenKind.Number or GdTokenKind.StringLiteral)
            {
                current.Add(token.Text);
            }
            else if (token.Kind == GdTokenKind.Punctuation && token.Text is "=" or ":=" or "." or "->")
            {
                current.Add(token.Text);
            }
        }

        FlushParameter();
        return (parts.Count == 0 ? string.Empty : string.Join(", ", parts), declared, -1);
    }

    private static string? ReadReturnType(IReadOnlyList<GdToken> tokens, int startIdx)
    {
        for (var i = startIdx; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return null;
            if (t.IsPunctuation(":")) return null;
            if (t.IsPunctuation("->"))
            {
                return TryReadTypeExpression(tokens, i + 1, out var retType, out _) ? retType : null;
            }
        }
        return null;
    }

    private static string? ReadTypeAnnotation(IReadOnlyList<GdToken> tokens, int index)
    {
        for (var i = index; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return null;
            if (token.Kind == GdTokenKind.Comment) continue;
            if (token.IsPunctuation(":"))
            {
                return TryReadTypeExpression(tokens, i + 1, out var typeName, out _) ? typeName : null;
            }
            return null;
        }
        return null;
    }

    private static bool TryReadTypeExpression(IReadOnlyList<GdToken> tokens, int startIndex, out string typeName, out int lastIndex)
    {
        typeName = string.Empty;
        lastIndex = startIndex;

        if (!TryNextMeaningful(tokens, startIndex, out var first, out var firstIdx))
            return false;
        if (first.Kind is not (GdTokenKind.Identifier or GdTokenKind.Keyword))
            return false;

        var sb = new StringBuilder(first.Text);
        var cursor = firstIdx;

        // Dotted inner type e.g. `Outer.Inner`
        while (cursor + 2 < tokens.Count &&
               tokens[cursor + 1].IsPunctuation(".") &&
               tokens[cursor + 2].Kind == GdTokenKind.Identifier)
        {
            sb.Append('.').Append(tokens[cursor + 2].Text);
            cursor += 2;
        }

        // Typed collection e.g. `Array[Player]` or `Dictionary[String, Player]`
        if (cursor + 1 < tokens.Count && tokens[cursor + 1].IsPunctuation("["))
        {
            var bracketDepth = 0;
            var j = cursor + 1;
            while (j < tokens.Count)
            {
                var bt = tokens[j];
                if (bt.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) break;
                if (bt.IsPunctuation("[")) bracketDepth++;
                else if (bt.IsPunctuation("]"))
                {
                    bracketDepth--;
                    sb.Append(']');
                    cursor = j;
                    if (bracketDepth <= 0) break;
                    j++;
                    continue;
                }
                if (!bt.IsLayoutOrTrivia)
                    sb.Append(bt.Text);
                j++;
            }
        }

        typeName = sb.ToString();
        lastIndex = cursor;
        return true;
    }

    private static string? ReadPreloadLiteral(IReadOnlyList<GdToken> tokens, int index)
    {
        var eqIdx = FindAssignmentOperator(tokens, index);
        if (eqIdx < 0) return null;

        if (TryNextMeaningful(tokens, eqIdx + 1, out var fnTok, out var fnIdx) &&
            fnTok.IsIdentifier("preload") &&
            TryNextMeaningful(tokens, fnIdx + 1, out var openTok, out var openIdx) &&
            openTok.IsPunctuation("(") &&
            TryNextMeaningful(tokens, openIdx + 1, out var argTok, out _) &&
            argTok.Kind == GdTokenKind.StringLiteral)
        {
            return UnquoteStringLiteral(argTok.Text);
        }
        return null;
    }

    private static string? ReadNodePathInitializer(IReadOnlyList<GdToken> tokens, int index)
    {
        var eqIdx = FindAssignmentOperator(tokens, index);
        if (eqIdx < 0) return null;

        if (!TryNextMeaningful(tokens, eqIdx + 1, out var first, out var firstIdx)) return null;
        if (first.IsPunctuation("$"))
        {
            var sb = new StringBuilder();
            for (var i = firstIdx + 1; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) break;
                if (t.Kind == GdTokenKind.Identifier || t.IsPunctuation("/"))
                    sb.Append(t.Text);
                else if (t.Kind == GdTokenKind.StringLiteral && sb.Length == 0)
                {
                    return UnquoteStringLiteral(t.Text);
                }
                else break;
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        return null;
    }

    /// <summary>
    /// Evidence-backed initializer type inference.
    /// ONLY infers from:
    ///   1. <c>ClassName.new()</c> or <c>PreloadAlias.new()</c>
    ///   2. <c>expr as SomeType</c>
    ///   3. Known Godot built-in value constructors (<c>Vector2(...)</c>, etc.)
    ///   4. <c>:=</c> literal types (<c>int</c>, <c>float</c>, <c>String</c>, <c>bool</c>)
    /// NEVER guesses that an arbitrary bare function call like <c>create_player()</c> constructs a type named <c>create_player</c>.
    /// </summary>
    private static string? ReadInferredType(
        IReadOnlyList<GdToken> tokens,
        int index,
        IReadOnlyDictionary<string, string> preloadAliases,
        string scopePath,
        out string? nodePathInit)
    {
        nodePathInit = null;
        var eqIdx = FindAssignmentOperator(tokens, index);
        if (eqIdx < 0) return null;

        var isColonEquals = tokens[eqIdx].IsPunctuation(":=");

        // Check for trailing `as ExplicitType` at depth 0 on the RHS
        var rhsDepth = 0;
        for (var i = eqIdx + 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) break;
            if (t.IsPunctuation("(") || t.IsPunctuation("[") || t.IsPunctuation("{")) { rhsDepth++; continue; }
            if (t.IsPunctuation(")") || t.IsPunctuation("]") || t.IsPunctuation("}")) { rhsDepth = Math.Max(0, rhsDepth - 1); continue; }
            if (rhsDepth == 0 && t.IsKeyword("as") && TryReadTypeExpression(tokens, i + 1, out var castType, out _))
            {
                return castType;
            }
        }

        if (!TryNextMeaningful(tokens, eqIdx + 1, out var valueToken, out var valueIdx))
            return null;

        if (valueToken.IsPunctuation("$"))
        {
            nodePathInit = ReadNodePathInitializer(tokens, index);
            return null;
        }

        if (valueToken.Kind == GdTokenKind.Identifier)
        {
            if (TryNextMeaningful(tokens, valueIdx + 1, out var after, out var afterIdx))
            {
                // `SomeClass.new()` or `PreloadAlias.new()` or `Vector2.ZERO`
                if (after.IsPunctuation(".") &&
                    TryNextMeaningful(tokens, afterIdx + 1, out var member, out var memberIdx) &&
                    member.Kind == GdTokenKind.Identifier)
                {
                    if (member.Text == "new" &&
                        TryNextMeaningful(tokens, memberIdx + 1, out var openParen, out _) &&
                        openParen.IsPunctuation("("))
                    {
                        // Check if receiver is a `const Alias = preload("res://...")`
                        if (TryResolvePreloadAlias(preloadAliases, scopePath, valueToken.Text, out var preloadedPath))
                            return $"preload:{preloadedPath}";
                        return valueToken.Text;
                    }

                    if (BuiltInValueConstructors.Contains(valueToken.Text))
                        return valueToken.Text;
                }

                // ONLY known Godot built-in constructors like `Vector2(1, 2)` — NEVER arbitrary function calls!
                if (after.IsPunctuation("(") && BuiltInValueConstructors.Contains(valueToken.Text))
                {
                    return valueToken.Text;
                }
            }
            return null;
        }

        if (isColonEquals)
        {
            if (valueToken.Kind == GdTokenKind.Number)
                return valueToken.Text.Contains('.', StringComparison.Ordinal) ? "float" : "int";
            if (valueToken.Kind == GdTokenKind.StringLiteral)
                return "String";
            if (valueToken.IsKeyword("true") || valueToken.IsKeyword("false"))
                return "bool";
            if (valueToken.IsPunctuation("["))
                return "Array";
            if (valueToken.IsPunctuation("{"))
                return "Dictionary";
        }

        return null;
    }

    private static bool TryResolvePreloadAlias(
        IReadOnlyDictionary<string, string> preloadAliases,
        string scopePath,
        string name,
        out string path)
    {
        if (preloadAliases.TryGetValue(ScopedAliasKey(scopePath, name), out path!))
            return true;
        if (!string.IsNullOrEmpty(scopePath) &&
            preloadAliases.TryGetValue(ScopedAliasKey(string.Empty, name), out path!))
        {
            return true;
        }
        path = string.Empty;
        return false;
    }

    private static int FindAssignmentOperator(IReadOnlyList<GdToken> tokens, int startIndex)
    {
        var depth = 0;
        for (var i = startIndex; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return -1;
            if (token.Kind != GdTokenKind.Punctuation) continue;

            if (token.Text is "(" or "[" or "{") { depth++; continue; }
            if (token.Text is ")" or "]" or "}") { depth = Math.Max(0, depth - 1); continue; }
            if (depth != 0) continue;

            if (token.Text is "=" or ":=") return i;
            if (token.Text == ":") continue; // skip type annotation colon
            return -1;
        }
        return -1;
    }

    internal static string? UnquoteStringLiteral(string literal)
    {
        if (string.IsNullOrEmpty(literal)) return null;
        var span = literal.AsSpan();
        if (span.Length >= 3 && (span[0] is 'r' or '&' or '^') && (span[1] is '"' or '\''))
            span = span[1..];
        if (span.Length >= 6 &&
            ((span.StartsWith("\"\"\"") && span.EndsWith("\"\"\"")) ||
             (span.StartsWith("'''") && span.EndsWith("'''"))))
        {
            return span[3..^3].ToString();
        }
        if (span.Length < 2) return null;
        var quote = span[0];
        if ((quote != '"' && quote != '\'') || span[^1] != quote) return null;
        return span[1..^1].ToString()
            .Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\'", "'", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);
    }
}
