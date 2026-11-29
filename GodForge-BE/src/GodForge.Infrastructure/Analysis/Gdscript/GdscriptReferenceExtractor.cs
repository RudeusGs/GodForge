using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// Extracts GDScript symbol usages with their exact source ranges.
///
/// <para>
/// The extractor is deliberately conservative: it only reports usages it can
/// identify from the token stream alone. It never guesses that two identifiers
/// refer to the same symbol — resolution is a separate, explicit step.
/// </para>
///
/// <para>
/// Declaration keywords are recognised so a declaration is never reported as
/// a usage of itself. Comments and string literals are tokenized as such and
/// never produce references.
/// </para>
/// </summary>
public sealed class GdscriptReferenceExtractor
{
    /// <summary>
    /// Keywords after which an identifier is a declaration rather than a usage.
    /// </summary>
    private static readonly HashSet<string> DeclarationKeywords = new(StringComparer.Ordinal)
    {
        "var", "const", "signal", "func", "class_name", "class", "enum", "for", "extends", "static"
    };

    private readonly List<ParsedCodeReference> _references = [];

    /// <summary>
    /// Resolves the lexical scope chain of a physical line.
    /// </summary>
    /// <remarks>
    /// The resolver is supplied by the caller because the scope structure is
    /// discovered while the symbol extractor walks the very same token stream.
    /// Reusing it keeps the two views of the file consistent.
    /// </remarks>
    private Func<int, string>? _scopePathResolver;

    /// <summary>References discovered in the analyzed file.</summary>
    public IReadOnlyList<ParsedCodeReference> References => _references;

    /// <summary>
    /// Extracts the usages of a GDScript file.
    /// </summary>
    /// <param name="filePath">Repository-relative path of the analyzed file.</param>
    /// <param name="source">Raw file content.</param>
    /// <param name="scopeResolver">
    /// Maps a source line onto the enclosing symbol, so every reference is
    /// attributed to the declaration that contains it.
    /// </param>
    /// <param name="resourceTargets">
    /// Maps a <c>res://</c> resource path onto the repository-relative path of
    /// the referenced file, so resource loads can be resolved exactly.
    /// </param>
    /// <param name="scopePaths">
    /// Resolves the lexical scope chain of a physical line. The extractor uses
    /// it to attribute every reference to the exact scope that contains it.
    /// </param>
    public IReadOnlyList<ParsedCodeReference> Extract(
        string filePath,
        string source,
        Func<int, string?> scopeResolver,
        IReadOnlyDictionary<string, string> resourceTargets,
        Func<int, string>? scopePathResolver = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scopeResolver);

        _references.Clear();
        _scopePathResolver = scopePathResolver;

        var tokenizer = new GdscriptTokenizer();
        var tokens = tokenizer.Tokenize(source);

        // Tracks the parameter list of a function or signal declaration so the
        // parameter names are not reported as usages.
        var pendingDeclarationParens = false;
        var declarationParenDepth = 0;
        var inDeclarationList = false;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            if (token.Kind == GdTokenKind.Keyword && token.Text is "func" or "signal")
            {
                pendingDeclarationParens = true;
                declarationParenDepth = 0;
                inDeclarationList = false;
                continue;
            }

            if (token.Kind == GdTokenKind.Keyword && token.Text == "enum")
            {
                inDeclarationList = true;
                continue;
            }

            if (inDeclarationList)
            {
                if (token.Kind == GdTokenKind.Punctuation && token.Text == "}")
                    inDeclarationList = false;
                continue;
            }

            if (pendingDeclarationParens)
            {
                if (token.Kind == GdTokenKind.Punctuation && token.Text == "(")
                {
                    declarationParenDepth++;
                    continue;
                }
                if (token.Kind == GdTokenKind.Punctuation && token.Text == ")")
                {
                    declarationParenDepth--;
                    if (declarationParenDepth <= 0)
                    {
                        pendingDeclarationParens = false;
                        declarationParenDepth = 0;
                    }
                    continue;
                }
                if (declarationParenDepth == 1 && token.Kind == GdTokenKind.Identifier)
                {
                    // A parameter name, unless it is the left side of a
                    // default value expression.
                    var followingToken = NextToken(tokens, i + 1);
                    if (followingToken is { } afterParameter &&
                        afterParameter.Kind == GdTokenKind.Punctuation &&
                        afterParameter.Text is ":" or "," or "=" or ")")
                    {
                        continue;
                    }
                }
                continue;
            }

            if (token.Kind == GdTokenKind.Keyword && token.Text == "extends")
            {
                var target = NextIdentifier(tokens, i + 1);
                if (target is { } baseType)
                {
                    var range = new CodeSourceRange(baseType.Line, baseType.Column, baseType.EndLine, baseType.EndColumn);
                    Add(filePath, scopeResolver(baseType.Line), range, range,
                        CodeReferenceKinds.Inheritance, CodeResolutionStatuses.Unresolved, null, baseType.Text, null, null);
                }
                continue;
            }

            if (token.Kind == GdTokenKind.Identifier && token.Text is "preload" or "load")
            {
                var open = NextToken(tokens, i + 1);
                if (open is { } openToken && openToken.IsPunctuation("("))
                {
                    var argument = NextToken(tokens, i + 2);
                    if (argument is { } arg && arg.Kind == GdTokenKind.StringLiteral)
                    {
                        var path = ExtractStringValue(arg.Text);
                        if (path is not null && path.StartsWith("res://", StringComparison.Ordinal))
                        {
                            resourceTargets.TryGetValue(path, out var resolvedPath);
                            var range = new CodeSourceRange(arg.Line, arg.Column, arg.EndLine, arg.EndColumn);
                            Add(filePath, scopeResolver(arg.Line), range, range,
                                CodeReferenceKinds.ResourceLoad,
                                resolvedPath is not null ? CodeResolutionStatuses.Resolved : CodeResolutionStatuses.Unresolved,
                                resolvedPath, path, null, null);
                        }
                    }
                }
                continue;
            }

            if (token.Kind != GdTokenKind.Identifier) continue;

            var previous = PreviousToken(tokens, i);
            var next = NextToken(tokens, i + 1);

            // A declaration keyword immediately before the identifier means the
            // identifier is being declared, not used.
            if (previous is { } prev && prev.Kind == GdTokenKind.Keyword && DeclarationKeywords.Contains(prev.Text))
                continue;

            // An identifier directly after a type annotation colon is a declared
            // type, not a value usage. The type itself is captured by the
            // declaration, so it is not reported as a standalone reference.
            if (previous is { } colonPrevious && colonPrevious.IsPunctuation(":") && IsTypeAnnotation(tokens, i))
                continue;

            // An identifier followed by a dot is the receiver of a member access.
            // The member access itself carries the relationship, so the receiver
            // is not reported as a standalone usage.
            if (next is { } following && following.IsPunctuation("."))
                continue;
            // `receiver.member` / `receiver.member(...)`
            if (previous is { } memberPrevious && memberPrevious.IsPunctuation("."))
            {
                var memberName = token.Text;
                var receiverName = IdentifierBefore(tokens, i);

                if (memberName == "emit" && next is { } emitArg && emitArg.IsPunctuation("("))
                {
                    // `some_signal.emit(value)` emits the signal named by the
                    // receiver. The receiver is the signal name.
                    if (!string.IsNullOrWhiteSpace(receiverName))
                    {
                        var emitRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
                        Add(filePath, scopeResolver(token.Line), emitRange,
                            new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn),
                            CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Unresolved, null, receiverName, null, null);
                    }
                    continue;
                }

                if (memberName is "connect" or "disconnect" && next is { } connectArg && connectArg.IsPunctuation("("))
                {
                    // `some_signal.connect(callback)` connects the signal named
                    // by the receiver. The callback is reported separately.
                    if (!string.IsNullOrWhiteSpace(receiverName))
                    {
                        var connectRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
                        Add(filePath, scopeResolver(token.Line), connectRange,
                            new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn),
                            CodeReferenceKinds.SignalConnect, CodeResolutionStatuses.Unresolved, null, receiverName, null, null);
                    }

                    // The connected callback is a reference to a method.
                    var callbackArgument = NextToken(tokens, i + 2);
                    if (callbackArgument is { } callback && callback.Kind == GdTokenKind.Identifier)
                    {
                        var callbackRange = new CodeSourceRange(callback.Line, callback.Column, callback.EndLine, callback.EndColumn);
                        Add(filePath, scopeResolver(callback.Line), callbackRange, callbackRange,
                            CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Unresolved, null, callback.Text, receiverName, null);
                    }
                    continue;
                }

                var isCall = next is { } callToken && callToken.IsPunctuation("(");
                var accessKind = ClassifyAssignment(tokens, i);

                var (range, idRange) = BuildAccessRanges(token, after: next);
                if (i >= 2 && tokens[i - 1].IsPunctuation(".") && tokens[i - 2].Line == token.Line &&
                    tokens[i - 2].Text == receiverName)
                {
                    range = new CodeSourceRange(tokens[i - 2].Line, tokens[i - 2].Column, range.EndLine, range.EndColumn);
                }

                // `SomeClass.new()` instantiates the class named by the receiver.
                if (memberName == "new" && isCall && !string.IsNullOrWhiteSpace(receiverName))
                {
                    Add(filePath, scopeResolver(token.Line), range, idRange,
                        CodeReferenceKinds.Instantiation, CodeResolutionStatuses.Unresolved, null, receiverName, null, null);
                    continue;
                }

                var kind = accessKind == AccessKind.Write
                    ? CodeReferenceKinds.PropertyWrite
                    : accessKind == AccessKind.ReadWrite
                        ? CodeReferenceKinds.PropertyReadWrite
                        : isCall
                            ? CodeReferenceKinds.MethodCall
                            : CodeReferenceKinds.PropertyRead;

                Add(filePath, scopeResolver(token.Line), range, idRange,
                    kind, CodeResolutionStatuses.Unresolved, null, memberName, receiverName, null);
                continue;
            }

            // Bare call: `do_something(...)`
            if (next is { } nextToken && nextToken.IsPunctuation("("))
            {
                // `emit_signal("x")` is a signal emission, not a method call.
                if (token.Text == "emit_signal")
                {
                    var argument = NextToken(tokens, i + 2);
                    if (argument is { } arg && arg.Kind == GdTokenKind.StringLiteral)
                    {
                        var signalName = ExtractStringValue(arg.Text);
                        if (signalName is not null)
                        {
                            var signalRange = new CodeSourceRange(arg.Line, arg.Column, arg.EndLine, arg.EndColumn);
                            Add(filePath, scopeResolver(arg.Line), signalRange, signalRange,
                                CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Unresolved, null, signalName, null, null);
                        }
                    }
                    continue;
                }

                var callRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
                Add(filePath, scopeResolver(token.Line), callRange, callRange,
                    CodeReferenceKinds.FunctionCall, CodeResolutionStatuses.Unresolved, null, token.Text, null, null);
                continue;
            }

            // A bare identifier that is neither a declaration nor a call is a
            // variable or constant usage. Whether it is a read or a write is
            // decided by the assignment context, not by the identifier text.
            var identifierRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
            var bareAccessKind = ClassifyAssignment(tokens, i);
            var bareKind = bareAccessKind switch
            {
                AccessKind.Write => CodeReferenceKinds.PropertyWrite,
                AccessKind.ReadWrite => CodeReferenceKinds.PropertyReadWrite,
                _ => CodeReferenceKinds.PropertyRead
            };

            Add(filePath, scopeResolver(token.Line), identifierRange, identifierRange,
                bareKind, CodeResolutionStatuses.Unresolved, null, token.Text, null, null);
        }

        return _references;
    }

    private enum AccessKind
    {
        Read,
        Write,
        ReadWrite
    }

    /// <summary>
    /// Classifies an expression as a read, a write or a compound read/write.
    ///
    /// <para>
    /// The decision is made by inspecting the statement the expression belongs
    /// to. An expression that is the left-hand side of an assignment is a
    /// write, an expression that is the left-hand side of a compound
    /// assignment (<c>+=</c>, <c>-=</c>, …) is both a read and a write, and
    /// everything else is a read.
    /// </para>
    ///
    /// <para>
    /// The classification is derived from the token stream, never from the
    /// identifier text.
    /// </para>
    /// </summary>
    private static AccessKind ClassifyAssignment(IReadOnlyList<GdToken> tokens, int index)
    {
        // Walk forwards from the expression. The first significant token decides
        // the classification: an assignment operator directly after the
        // expression makes it the left-hand side, and therefore a write.
        var depth = 0;

        for (var i = index + 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) break;
            if (token.Kind == GdTokenKind.Comment) continue;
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

            // Only an operator at the outermost level of the statement can be
            // the assignment of this expression.
            if (depth != 0) continue;

            if (token.Text == "=") return AccessKind.Write;
            if (token.Text is "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" or "<<=" or ">>=")
                return AccessKind.ReadWrite;

            // Any other punctuation ends the expression before an assignment
            // could apply to it.
            return AccessKind.Read;
        }

        return AccessKind.Read;
    }

    /// <summary>
    /// Returns the identifier immediately before a member access, which is the
    /// receiver of the access.
    /// </summary>
    private static string? IdentifierBefore(IReadOnlyList<GdToken> tokens, int memberIndex)
    {
        for (var i = memberIndex - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.Indent or GdTokenKind.Dedent or GdTokenKind.Comment)
                continue;
            if (token.Kind == GdTokenKind.Punctuation && token.Text == ".")
                continue;
            if (token.Kind == GdTokenKind.Identifier) return token.Text;
            if (token.Kind == GdTokenKind.Keyword && token.Text == "self") return "self";
            return null;
        }
        return null;
    }

    /// <summary>
    /// Builds the expression range and identifier range for a member access.
    /// </summary>
    private static (CodeSourceRange Range, CodeSourceRange Identifier) BuildAccessRanges(GdToken member, GdToken? after)
    {
        var identifier = new CodeSourceRange(member.Line, member.Column, member.EndLine, member.EndColumn);
        if (after is { } callToken && callToken.IsPunctuation("("))
        {
            // The expression covers the call parentheses, the identifier covers
            // the member name alone.
            return (
                new CodeSourceRange(member.Line, member.Column, callToken.EndLine, callToken.EndColumn),
                identifier);
        }

        return (identifier, identifier);
    }

    private void Add(
        string filePath,
        string? sourceSymbolId,
        CodeSourceRange range,
        CodeSourceRange identifier,
        string referenceKind,
        string resolutionStatus,
        string? targetFilePath,
        string? targetName,
        string? receiver,
        string? targetSymbolId)
    {
        var referenceId = $"{filePath}|{range}|{referenceKind}|{targetName ?? string.Empty}|{identifier}";
        _references.Add(new ParsedCodeReference(
            referenceId,
            filePath,
            sourceSymbolId,
            range,
            identifier,
            referenceKind,
            resolutionStatus,
            targetSymbolId,
            targetFilePath,
            targetName,
            receiver is null ? null : JsonSerializer.Serialize(new { receiver }),
            CandidateCount: 0,
            ScopePath: ScopePathOf(range.StartLine)));
    }

    /// <summary>
    /// The lexical scope chain of a physical line.
    /// </summary>
    private string ScopePathOf(int line)
        => _scopePathResolver?.Invoke(line) ?? GdScopePath.FileScope;

    private static string? ExtractStringValue(string literal)
    {
        if (literal.Length < 2) return null;
        var quote = literal[0];
        if ((quote != '"' && quote != '\'') || literal[^1] != quote) return null;
        var inner = literal[1..^1];
        return inner.Replace("\\\"", "\"").Replace("\\'", "'").Replace("\\\\", "\\");
    }

    private static GdToken? NextToken(IReadOnlyList<GdToken> tokens, int index)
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

    private static GdToken? PreviousToken(IReadOnlyList<GdToken> tokens, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.Indent or GdTokenKind.Dedent or GdTokenKind.Comment)
                continue;
            return token;
        }
        return null;
    }

    private static GdToken? NextIdentifier(IReadOnlyList<GdToken> tokens, int index)
    {
        var token = NextToken(tokens, index);
        return token is { Kind: GdTokenKind.Identifier } ? token : null;
    }

    /// <summary>
    /// True when the identifier at <paramref name="index"/> is the type of a
    /// declaration rather than a value.
    ///
    /// <para>
    /// A declaration reads <c>name : Type = value</c>. The identifier that
    /// follows the colon is the declared type. A ternary or a dictionary
    /// literal also uses a colon, so the check only accepts a colon that
    /// directly follows a declared name.
    /// </para>
    /// </summary>
    private static bool IsTypeAnnotation(IReadOnlyList<GdToken> tokens, int index)
    {
        // Walk back over the declared name to the declaration keyword.
        for (var i = index - 2; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.Kind == GdTokenKind.Identifier && !DeclarationKeywords.Contains(token.Text))
            {
                // The previous significant token must be a declaration keyword.
                var before = PreviousToken(tokens, i);
                return before is { } keyword &&
                       keyword.Kind == GdTokenKind.Keyword &&
                       DeclarationKeywords.Contains(keyword.Text);
            }

            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return false;
        }

        return false;
    }
}
