using System.Security.Cryptography;
using System.Text;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// A lexical scope discovered while walking the token stream.
/// </summary>
/// <param name="ScopePath">
/// The <em>lexical</em> scope chain of the scope, encoded as a path whose
/// components are separated by <c>.</c> (declaration scopes) or <c>/</c>
/// (block scopes). A GDScript identifier can never contain either character,
/// so the chain is unambiguous and can be compared component by component.
/// </para>
/// <para>
/// The lexical chain is deliberately independent of the nominal class name: a
/// file that declares <c>class_name Player</c> still has a lexical file scope.
/// Keeping the two apart is what allows the resolver to reason about
/// visibility without confusing a class alias with a lexical scope.
/// </param>
/// </param>
/// <param name="NominalScopePath">
/// The <em>nominal</em> scope chain, which prefixes the declared class name.
/// It is used to build qualified names and never to decide visibility.
/// </param>
/// <param name="ParentScopePath">Parent scope path, or <c>null</c> for the file scope.</param>
/// <param name="Kind">One of <c>file</c>, <c>class</c>, <c>function</c> or <c>block</c>.</param>
/// <param name="SymbolId">Symbol declared by this scope, when the scope is a declaration.</param>
public sealed record GdScope(
    string ScopePath,
    string NominalScopePath,
    string? ParentScopePath,
    string Kind,
    string? SymbolId);

/// <summary>
/// A function parameter declaration.
/// </summary>
public sealed record GdParameter(string Name, string? DeclaredType, CodeSourceRange Range);

/// <summary>
/// How the type of a declaration was established.
/// </summary>
/// <remarks>
/// The origin of a type is part of the evidence of every relationship that
/// relies on it, so it is never inferred from the resolver alone.
/// </remarks>
public static class GdTypeOrigins
{
    /// <summary>The declaration carries an explicit type annotation.</summary>
    public const string Declared = "declared";

    /// <summary>The type was inferred from the initializer expression.</summary>
    public const string Inferred = "inferred";

    /// <summary>The declaration has no type.</summary>
    public const string None = "none";
}

/// <summary>
/// Extracts GDScript symbol declarations with lexical scopes.
///
/// <para>
/// The extractor is deterministic and single-pass. It records declarations with
/// their exact source ranges, the scope they belong to and a stable identity
/// that combines the file path, the qualified name and the symbol kind. Two
/// functions with the same name in different files or scopes therefore never
/// share an identity.
/// </para>
/// </summary>
public sealed class GdscriptSymbolExtractor
{
    private readonly List<ParsedCodeSymbol> _symbols = [];
    private readonly List<GdScope> _scopes = [];

    /// <summary>
    /// The lexical scope chain of every physical line of the analyzed file.
    /// </summary>
    /// <remarks>
    /// The map is what makes block-level visibility decidable: a reference in a
    /// nested block carries the block scope in its chain, so a declaration in a
    /// sibling block is provably not visible to it.
    /// </remarks>
    private readonly Dictionary<int, string> _lineScopes = [];

    /// <summary>
    /// The class name declared by the file, when the file declares one.
    /// </summary>
    /// <remarks>
    /// A file that declares a <c>class_name</c> defines that class, so the
    /// qualified name of its members is prefixed with the class name.
    /// </remarks>
    private string? _declaredClassName;

    /// <summary>Symbols discovered in the analyzed file.</summary>
    public IReadOnlyList<ParsedCodeSymbol> Symbols => _symbols;

    /// <summary>Scopes discovered in the analyzed file.</summary>
    public IReadOnlyList<GdScope> Scopes => _scopes;

    /// <summary>
    /// The lexical scope chain of every physical line of the analyzed file.
    /// </summary>
    public IReadOnlyDictionary<int, string> LineScopes => _lineScopes;

    /// <summary>
    /// Extracts the declarations of a GDScript file.
    /// </summary>
    /// <param name="filePath">Repository-relative path, used as part of the symbol identity.</param>
    /// <param name="source">Raw file content.</param>
    /// <param name="containerHash">Content hash of the file, stored on every symbol.</param>
    public IReadOnlyList<ParsedCodeSymbol> Extract(string filePath, string source, string? containerHash = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(source);

        _symbols.Clear();
        _scopes.Clear();
        _lineScopes.Clear();

        var tokenizer = new GdscriptTokenizer();
        var tokens = tokenizer.Tokenize(source);

        // A file that declares a `class_name` defines a class. Its top-level
        // functions are therefore methods of that class, not free functions.
        var declaresClassName = HasClassNameDeclaration(tokens);
        _declaredClassName = declaresClassName ? ReadClassName(tokens) : null;

        // The nominal scope of the file scope is the declared class name. It is
        // used for qualified names only; the lexical scope of the file scope
        // is always empty.
        var nominalFileScope = _declaredClassName ?? string.Empty;

        // The class symbol is registered before the body is walked so every
        // member of the file can be attributed to it.
        ParsedCodeSymbol? classSymbol = null;
        if (_declaredClassName is { } declaredClassName)
        {
            classSymbol = AddSymbol(
                filePath, CodeSymbolKinds.Class, declaredClassName,
                new GdScope(string.Empty, string.Empty, null, "file", null),
                null, null, CodeSourceRange.Empty, CodeSourceRange.Empty, containerHash,
                GdTypeOrigins.None, isNominalClassDeclaration: true);
        }

        // Scope stack. Index 0 is always the file scope. The file scope has an
        // empty lexical path so a qualified name never carries a "<file>" prefix.
        var scopes = new List<GdScope>
        {
            new(string.Empty, nominalFileScope, null, "file", classSymbol?.SymbolId)
        };
        // Pending scope pushed when the next Indent token arrives.
        GdScope? pendingFunctionScope = null;
        GdScope? pendingClassScope = null;
        var blockCounter = 0;
        // The line each open scope started on, so the body extent of a
        // declaration can be recorded when the scope closes.
        var scopeStartLines = new List<int> { 0 };

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            if (token.Kind == GdTokenKind.Indent)
            {
                if (pendingFunctionScope is not null)
                {
                    scopes.Add(pendingFunctionScope);
                    scopeStartLines.Add(lineOf(tokens, i));
                    pendingFunctionScope = null;
                }
                else if (pendingClassScope is not null)
                {
                    scopes.Add(pendingClassScope);
                    scopeStartLines.Add(lineOf(tokens, i));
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
                    scopes.Add(new GdScope(blockPath, nominalBlockPath, parent.ScopePath, "block", null));
                    scopeStartLines.Add(lineOf(tokens, i));
                }
                continue;
            }

            if (token.Kind == GdTokenKind.Dedent)
            {
                if (scopes.Count > 1)
                {
                    var closed = scopes[^1];
                    var startLine = scopeStartLines[^1];
                    scopes.RemoveAt(scopes.Count - 1);
                    scopeStartLines.RemoveAt(scopes.Count - 1);

                    // Close the body extent of the declaration that owned the scope.
                    if (closed.SymbolId is { } symbolId)
                    {
                        CloseDeclaration(symbolId, lineOf(tokens, i));
                    }
                }
                continue;
            }

            // Every line that carries code belongs to the scope that is active
            // for it. The map is what makes a block-level scope decidable.
            if (token.Kind is not (GdTokenKind.Newline or GdTokenKind.Comment or GdTokenKind.EndOfFile))
            {
                _lineScopes[token.Line] = scopes[^1].ScopePath;
            }

            var currentScope = scopes[^1];

            switch (token.Kind)
            {
                case GdTokenKind.Keyword when token.Text == "class_name":
                    {
                        // The class symbol was registered before the walk.
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "class":
                    {
                        var nameToken = PeekIdentifier(tokens, i + 1);
                        if (nameToken is { } name)
                        {
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            var symbol = AddSymbol(filePath, CodeSymbolKinds.InnerClass, name.Text, currentScope, null, null, range, range, containerHash, GdTypeOrigins.None);
                            if (HasBlockBody(tokens, i + 2))
                                pendingClassScope = new GdScope(
                                    ChildScopePath(currentScope.ScopePath, name.Text),
                                    symbol?.QualifiedName ?? ChildScopePath(currentScope.NominalScopePath, name.Text),
                                    currentScope.ScopePath,
                                    "class",
                                    symbol?.SymbolId);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "signal":
                    {
                        var nameToken = PeekIdentifier(tokens, i + 1);
                        if (nameToken is { } name)
                        {
                            var (parameters, _) = ReadParameterList(tokens, i + 2);
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            AddSymbol(filePath, CodeSymbolKinds.Signal, name.Text, currentScope, null, parameters, range, range, containerHash, GdTypeOrigins.None);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "enum":
                    {
                        var nameToken = PeekIdentifier(tokens, i + 1);
                        if (nameToken is { } name)
                        {
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            AddSymbol(filePath, CodeSymbolKinds.Enum, name.Text, currentScope, null, null, range, range, containerHash, GdTypeOrigins.None);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "const":
                    {
                        var nameToken = PeekIdentifier(tokens, i + 1);
                        if (nameToken is { } name)
                        {
                            var declaredType = ReadTypeAnnotation(tokens, i + 2);
                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            AddSymbol(filePath, CodeSymbolKinds.Constant, name.Text, currentScope, declaredType, null, range, range, containerHash,
                                declaredType is null ? GdTypeOrigins.None : GdTypeOrigins.Declared);
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "func":
                    {
                        var nameToken = PeekIdentifier(tokens, i + 1);
                        if (nameToken is { } name)
                        {
                            var (parameters, paramSymbols) = ReadParameterList(tokens, i + 2);
                            var isStatic = PreviousMeaningfulIs(tokens, i, "static");
                            var kind = isStatic
                                ? CodeSymbolKinds.StaticMethod
                                : currentScope.Kind is "class" or "function"
                                    ? CodeSymbolKinds.Method
                                    : declaresClassName && currentScope.Kind == "file"
                                        ? CodeSymbolKinds.Method
                                        : CodeSymbolKinds.Function;

                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            var symbol = AddSymbol(filePath, kind, name.Text, currentScope, null, parameters, range, range, containerHash, GdTypeOrigins.None);

                            // The lexical scope of the function body. It is recorded
                            // before the body is walked so a reference on the
                            // declaration line already carries the function scope.
                            var functionScope = new GdScope(
                                ChildScopePath(currentScope.ScopePath, name.Text),
                                symbol?.QualifiedName ?? ChildScopePath(currentScope.NominalScopePath, name.Text),
                                currentScope.ScopePath,
                                "function",
                                symbol?.SymbolId);

                            // Parameters are declared symbols in their own right so the
                            // resolver can infer receiver types from typed arguments.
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

                            if (HasBlockBody(tokens, i + 2))
                                pendingFunctionScope = functionScope;
                        }
                        break;
                    }

                case GdTokenKind.Keyword when token.Text == "var":
                    {
                        var nameToken = PeekIdentifier(tokens, i + 1);
                        if (nameToken is { } name)
                        {
                            var declaredType = ReadTypeAnnotation(tokens, i + 2);
                            var isExported = PreviousMeaningfulIs(tokens, i, "export");
                            var isMember = scopes.Count == 1;
                            var kind = isExported
                                ? CodeSymbolKinds.ExportedProperty
                                : isMember
                                    ? CodeSymbolKinds.MemberVariable
                                    : CodeSymbolKinds.LocalVariable;

                            // When the declaration carries no annotation, the type can
                            // still be established from the initializer. The origin of
                            // the type is recorded so the resolver can state it.
                            var typeOrigin = GdTypeOrigins.None;
                            var effectiveType = declaredType;
                            if (effectiveType is null)
                            {
                                var inferred = ReadInferredType(tokens, i + 2);
                                if (inferred is not null)
                                {
                                    effectiveType = inferred;
                                    typeOrigin = GdTypeOrigins.Inferred;
                                }
                            }
                            else
                            {
                                typeOrigin = GdTypeOrigins.Declared;
                            }

                            var range = new CodeSourceRange(name.Line, name.Column, name.EndLine, name.EndColumn);
                            AddSymbol(filePath, kind, name.Text, currentScope, effectiveType, null, range, range, containerHash, typeOrigin);
                        }
                        break;
                    }
            }
        }

        return _symbols;
    }

    /// <summary>
    /// The lexical scope chain of a physical line, or the file scope when the
    /// line is not part of the analyzed body.
    /// </summary>
    public string ScopePathOfLine(int line)
        => _lineScopes.TryGetValue(line, out var scope) ? scope : GdScopePath.FileScope;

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
        // The lexical scope of the declaration is the scope it was written in.
        // It is never the nominal class alias, so visibility decisions can be
        // made on real lexical ancestry.
        var scopePath = scope.ScopePath;

        // The nominal scope prefixes the qualified name. A `class_name`
        // declaration names the class itself, so it is never prefixed.
        var nominalScope = isNominalClassDeclaration
            ? string.Empty
            : scope.NominalScopePath;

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

        _symbols.Add(symbol);
        _scopes.Add(new GdScope(scopePath, nominalScope, scope.ParentScopePath, scope.Kind, scope.SymbolId));
        return symbol;
    }

    /// <summary>
    /// Extends the declaration range of a symbol to cover the end of its body.
    ///
    /// <para>
    /// The body extent is what allows a reference to be attributed to the
    /// declaration that contains it, which is the basis of correct scope
    /// resolution.
    /// </para>
    /// </summary>
    private void CloseDeclaration(string symbolId, int endLine)
    {
        for (var i = 0; i < _symbols.Count; i++)
        {
            var symbol = _symbols[i];
            if (symbol.SymbolId != symbolId) continue;

            var range = symbol.DeclarationRange;
            if (endLine <= range.EndLine) break;

            _symbols[i] = symbol with
            {
                DeclarationRange = range with { EndLine = endLine, EndColumn = int.MaxValue }
            };
            return;
        }
    }

    /// <summary>
    /// True when the file declares a <c>class_name</c>.
    /// </summary>
    private static bool HasClassNameDeclaration(IReadOnlyList<GdToken> tokens)
    {
        foreach (var token in tokens)
        {
            if (token.Kind == GdTokenKind.Keyword && token.Text == "class_name") return true;
        }
        return false;
    }

    /// <summary>
    /// Reads the class name declared by the file.
    /// </summary>
    private static string? ReadClassName(IReadOnlyList<GdToken> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind != GdTokenKind.Keyword || token.Text != "class_name") continue;

            var name = NextMeaningful(tokens, i + 1);
            return name is { Kind: GdTokenKind.Identifier } ? name.Value.Text : null;
        }
        return null;
    }

    /// <summary>
    /// The physical line of a token.
    /// </summary>
    private static int lineOf(IReadOnlyList<GdToken> tokens, int index)
        => index >= 0 && index < tokens.Count ? tokens[index].Line : 0;

    /// <summary>
    /// Builds the scope path of a declaration nested inside a scope.
    ///
    /// <para>
    /// The file scope has an empty path, so a top-level declaration produces a
    /// qualified name of just its own name and a nested one is prefixed with
    /// the enclosing scope.
    /// </para>
    /// </summary>
    private static string ChildScopePath(string parentScopePath, string name)
        => string.IsNullOrEmpty(parentScopePath) ? name : $"{parentScopePath}.{name}";

    /// <summary>
    /// Builds the stable identity of a symbol.
    ///
    /// The identity combines the repository-relative file path, the qualified
    /// name and the symbol kind. The symbol name alone is never the identity,
    /// so identically named declarations in different files or scopes stay
    /// distinct.
    /// </summary>
    public static string BuildSymbolId(string filePath, string qualifiedName, string kind)
    {
        var raw = $"{filePath}|{kind}|{qualifiedName}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"{kind}:{Convert.ToHexString(hash)[..24].ToLowerInvariant()}";
    }

    private static GdToken? PeekIdentifier(IReadOnlyList<GdToken> tokens, int index)
    {
        var token = NextMeaningful(tokens, index);
        return token is { Kind: GdTokenKind.Identifier } ? token : null;
    }

    private static GdToken? NextMeaningful(IReadOnlyList<GdToken> tokens, int index)
    {
        for (var i = index; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.Indent or GdTokenKind.Dedent or GdTokenKind.Comment)
                continue;
            return token;
        }
        return null;
    }

    /// <summary>
    /// True when the token immediately before <paramref name="index"/> is the
    /// given keyword or identifier (ignoring layout tokens).
    /// </summary>
    private static bool PreviousMeaningfulIs(IReadOnlyList<GdToken> tokens, int index, string text)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.Indent or GdTokenKind.Dedent or GdTokenKind.Comment)
                continue;
            return (token.Kind == GdTokenKind.Identifier || token.Kind == GdTokenKind.Keyword) &&
                   string.Equals(token.Text, text, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>
    /// True when the construct starting at <paramref name="index"/> is followed by
    /// an indented block. A single-line body (<c>func f(): pass</c>) has no block.
    /// </summary>
    private static bool HasBlockBody(IReadOnlyList<GdToken> tokens, int index)
    {
        var cursor = index;
        var depth = 0;
        while (cursor < tokens.Count)
        {
            var token = tokens[cursor];
            if (token.Kind == GdTokenKind.Punctuation && token.Text == "(") depth++;
            else if (token.Kind == GdTokenKind.Punctuation && token.Text == ")") depth--;
            else if (token.Kind == GdTokenKind.Punctuation && token.Text == ":" && depth <= 0)
            {
                // The colon that opens the block must be the last token of the
                // line. The tokenizer emits the line break before the indent, so
                // a single newline between the colon and the indent is expected.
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

    /// <summary>
    /// Reads a parenthesised parameter list starting at <paramref name="index"/>.
    /// Returns the raw parameter text and the declared parameters.
    /// </summary>
    private static (string? Parameters, IReadOnlyList<GdParameter> ParameterSymbols) ReadParameterList(IReadOnlyList<GdToken> tokens, int index)
    {
        var open = NextMeaningful(tokens, index);
        if (open is null || !open.Value.IsPunctuation("(")) return (null, []);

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

        for (var i = index; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == GdTokenKind.Punctuation && token.Text == "(")
            {
                depth++;
                if (depth == 1) continue;
            }
            else if (token.Kind == GdTokenKind.Punctuation && token.Text == ")")
            {
                depth--;
                if (depth == 0)
                {
                    FlushParameter();
                    if (current.Count > 0) parts.Add(string.Join(' ', current));
                    return ((parts.Count == 0 ? string.Empty : string.Join(", ", parts)), declared);
                }
            }

            if (token.Kind == GdTokenKind.Punctuation && token.Text == "," && depth == 1)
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

            if (token.Kind == GdTokenKind.Punctuation && token.Text == ":" && depth == 1 && pendingName is not null)
            {
                var typeToken = NextMeaningful(tokens, i + 1);
                if (typeToken is { Kind: GdTokenKind.Identifier or GdTokenKind.Keyword })
                {
                    pendingType = typeToken.Value.Text;
                    current.Add(":");
                    current.Add(typeToken.Value.Text);
                }
                continue;
            }

            if (token.Kind is GdTokenKind.Identifier or GdTokenKind.Keyword or GdTokenKind.Number
                or GdTokenKind.StringLiteral)
            {
                current.Add(token.Text);
            }
            else if (token.Kind == GdTokenKind.Punctuation && token.Text is "=" or "." or "->")
            {
                current.Add(token.Text);
            }
        }

        FlushParameter();
        return ((parts.Count == 0 ? string.Empty : string.Join(", ", parts)), declared);
    }

    /// <summary>
    /// Reads an optional <c>: Type</c> annotation that follows a declaration.
    /// </summary>
    private static string? ReadTypeAnnotation(IReadOnlyList<GdToken> tokens, int index)
    {
        var colonIndex = -1;
        for (var i = index; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return null;
            if (token.Kind == GdTokenKind.Punctuation && token.Text == ":") { colonIndex = i; break; }
            if (token.Kind is GdTokenKind.Identifier or GdTokenKind.Keyword or GdTokenKind.Number) continue;
            return null;
        }

        if (colonIndex < 0) return null;

        var typeToken = NextMeaningful(tokens, colonIndex + 1);
        if (typeToken is null) return null;
        if (typeToken.Value.Kind is not (GdTokenKind.Identifier or GdTokenKind.Keyword)) return null;

        var builder = new StringBuilder(typeToken.Value.Text);
        var cursor = IndexOfToken(tokens, typeToken.Value) + 1;
        while (cursor + 1 < tokens.Count &&
               tokens[cursor].Kind == GdTokenKind.Punctuation && tokens[cursor].Text == "." &&
               tokens[cursor + 1].Kind == GdTokenKind.Identifier)
        {
            builder.Append('.').Append(tokens[cursor + 1].Text);
            cursor += 2;
        }

        return builder.ToString();
    }

    /// <summary>
    /// Infers the type of a declaration from its initializer expression.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only two initializer shapes establish a reliable type:
    /// <c>SomeClass.new()</c> and <c>SomeClass()</c>. Both state that the value
    /// is an instance of the named class. Every other initializer shape is
    /// ambiguous and yields no type at all, because guessing would turn an
    /// unknown receiver into a confidently wrong target.
    /// </para>
    /// </remarks>
    private static string? ReadInferredType(IReadOnlyList<GdToken> tokens, int index)
    {
        // Find the assignment operator that separates the name from the value.
        var equalsIndex = -1;
        var depth = 0;
        for (var i = index; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return null;
            if (token.Kind != GdTokenKind.Punctuation) continue;

            switch (token.Text)
            {
                case "(":
                case "[":
                case "{":
                    depth++;
                    continue;
                case ")":
                case "]":
                case "}":
                    depth--;
                    continue;
            }

            if (depth != 0) continue;
            if (token.Text == "=") { equalsIndex = i; break; }
            // `:=` is also an assignment, but it appears before the value.
            if (token.Text == ":=") { equalsIndex = i; break; }
            return null;
        }

        if (equalsIndex < 0) return null;

        var value = NextMeaningful(tokens, equalsIndex + 1);
        if (value is not { Kind: GdTokenKind.Identifier } valueToken) return null;

        var after = NextMeaningful(tokens, IndexOfToken(tokens, valueToken) + 1);
        if (after is null) return null;

        // `SomeClass.new()`
        if (after.Value.Kind == GdTokenKind.Punctuation && after.Value.Text == ".")
        {
            var member = NextMeaningful(tokens, IndexOfToken(tokens, after.Value) + 1);
            if (member is { Kind: GdTokenKind.Identifier } memberToken && memberToken.Text == "new")
                return valueToken.Text;
            return null;
        }

        // `SomeClass(...)`
        if (after.Value.Kind == GdTokenKind.Punctuation && after.Value.Text == "(")
            return valueToken.Text;

        return null;
    }

    private static int IndexOfToken(IReadOnlyList<GdToken> tokens, GdToken token)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Line == token.Line && tokens[i].Column == token.Column && tokens[i].Text == token.Text)
                return i;
        }
        return -1;
    }
}
