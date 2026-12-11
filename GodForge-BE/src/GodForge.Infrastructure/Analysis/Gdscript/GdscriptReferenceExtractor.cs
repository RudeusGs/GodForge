using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// Expression-aware, single-pass GDScript reference extractor.
/// Operates directly on pre-tokenized streams with strict statement boundaries,
/// full receiver-chain tracking, accurate signal/callback semantics, and
/// index/compound assignment classification.
/// </summary>
public sealed class GdscriptReferenceExtractor
{
    private static readonly HashSet<string> DeclarationKeywords = new(StringComparer.Ordinal)
    {
        "var", "const", "signal", "func", "class_name", "class", "enum", "for", "extends", "static"
    };

    private static readonly HashSet<string> CompoundAssignOps = new(StringComparer.Ordinal)
    {
        "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", "**="
    };

    private readonly List<ParsedCodeReference> _references = [];
    private Func<int, string>? _scopePathResolver;

    public IReadOnlyList<ParsedCodeReference> References => _references;

    public IReadOnlyList<ParsedCodeReference> Extract(
        string filePath,
        string source,
        Func<int, string?> scopeResolver,
        IReadOnlyDictionary<string, string> resourceTargets,
        Func<int, string>? scopePathResolver = null,
        IReadOnlyDictionary<string, string>? uidTargets = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scopeResolver);

        var tokenizer = new GdscriptTokenizer();
        var tokens = tokenizer.Tokenize(source);
        return ExtractFromTokens(filePath, tokens, scopeResolver, resourceTargets, scopePathResolver, uidTargets);
    }

    public IReadOnlyList<ParsedCodeReference> ExtractFromTokens(
        string filePath,
        IReadOnlyList<GdToken> tokens,
        Func<int, string?> scopeResolver,
        IReadOnlyDictionary<string, string> resourceTargets,
        Func<int, string>? scopePathResolver = null,
        IReadOnlyDictionary<string, string>? uidTargets = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(scopeResolver);

        _references.Clear();
        _scopePathResolver = scopePathResolver;

        // Precompute significant-token index links in O(N) so lookahead/lookbehind is O(1).
        var count = tokens.Count;
        var nextSig = new int[count];
        var prevSig = new int[count];
        var lastSig = -1;
        for (var idx = 0; idx < count; idx++)
        {
            prevSig[idx] = lastSig;
            if (!tokens[idx].IsLayoutOrTrivia) lastSig = idx;
        }
        var upcomingSig = -1;
        for (var idx = count - 1; idx >= 0; idx--)
        {
            nextSig[idx] = upcomingSig;
            if (!tokens[idx].IsLayoutOrTrivia) upcomingSig = idx;
        }

        // Track declaration-header state strictly bounded by statement boundaries.
        var inParamHeader = false;
        var paramParenDepth = 0;
        var paramExpectName = false;
        var inParamDefaultValue = false;
        var inParamTypeAnnotation = false;
        var inEnumBody = false;
        var enumExpectMemberName = false;
        var enumBraceDepth = 0;
        var skipReturnType = false;

        for (var i = 0; i < count; i++)
        {
            if ((i & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var token = tokens[i];

            // Statement boundary resets any header state that did not open `(`.
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile)
            {
                if (inParamHeader && paramParenDepth == 0)
                {
                    inParamHeader = false;
                    paramExpectName = false;
                    inParamDefaultValue = false;
                    inParamTypeAnnotation = false;
                }
                skipReturnType = false;
                continue;
            }

            if (token.IsLayoutOrTrivia) continue;

            // Skip @annotation names (e.g. @export, @export_range, @onready)
            if (token.IsPunctuation("@"))
            {
                var annIdx = nextSig[i];
                if (annIdx >= 0 && tokens[annIdx].Kind == GdTokenKind.Identifier)
                    i = annIdx;
                continue;
            }

            // Skip return type tokens after `->` until `:` or newline
            if (skipReturnType)
            {
                if (token.IsPunctuation(":"))
                {
                    skipReturnType = false;
                }
                continue;
            }

            // Handle `func` / `signal` declaration headers without swallowing parameterless signals or default value exprs!
            if (token.IsKeyword("signal"))
            {
                // Skip the signal name, and ONLY enter parameter list if `(` follows on the same line!
                var nameIdx = nextSig[i];
                if (nameIdx >= 0 && tokens[nameIdx].Kind == GdTokenKind.Identifier)
                {
                    i = nameIdx;
                    var afterNameIdx = FindNextOnSameLine(tokens, nameIdx + 1);
                    if (afterNameIdx >= 0 && tokens[afterNameIdx].IsPunctuation("("))
                    {
                        inParamHeader = true;
                        paramParenDepth = 0;
                        paramExpectName = false;
                        inParamDefaultValue = false;
                        inParamTypeAnnotation = false;
                    }
                }
                continue;
            }

            if (token.IsKeyword("func"))
            {
                var afterFunc = nextSig[i];
                if (afterFunc >= 0 && tokens[afterFunc].Kind == GdTokenKind.Identifier)
                {
                    i = afterFunc;
                }
                inParamHeader = true;
                paramParenDepth = 0;
                paramExpectName = false;
                inParamDefaultValue = false;
                inParamTypeAnnotation = false;
                continue;
            }

            if (inParamHeader)
            {
                if (token.IsPunctuation("("))
                {
                    paramParenDepth++;
                    if (paramParenDepth == 1)
                    {
                        paramExpectName = true;
                        inParamDefaultValue = false;
                        inParamTypeAnnotation = false;
                    }
                    continue;
                }
                if (token.IsPunctuation(")"))
                {
                    paramParenDepth--;
                    if (paramParenDepth <= 0)
                    {
                        inParamHeader = false;
                        paramParenDepth = 0;
                        paramExpectName = false;
                        inParamDefaultValue = false;
                        inParamTypeAnnotation = false;

                        var afterClose = nextSig[i];
                        if (afterClose >= 0 && tokens[afterClose].IsPunctuation("->"))
                        {
                            skipReturnType = true;
                            i = afterClose;
                        }
                    }
                    continue;
                }

                if (paramParenDepth == 1)
                {
                    if (token.IsPunctuation(","))
                    {
                        paramExpectName = true;
                        inParamDefaultValue = false;
                        inParamTypeAnnotation = false;
                        continue;
                    }
                    if (paramExpectName && token.Kind == GdTokenKind.Identifier)
                    {
                        paramExpectName = false;
                        continue;
                    }
                    if (token.IsPunctuation(":") && !inParamDefaultValue)
                    {
                        inParamTypeAnnotation = true;
                        continue;
                    }
                    if (token.IsPunctuation("=") || token.IsPunctuation(":="))
                    {
                        inParamTypeAnnotation = false;
                        inParamDefaultValue = true;
                        continue;
                    }
                    if (inParamTypeAnnotation)
                    {
                        continue;
                    }
                    // When inside default value expression (`= expr`), fall through so references are extracted!
                    if (!inParamDefaultValue) continue;
                }
                else if (paramParenDepth == 0)
                {
                    // Header ended without opening paren (e.g. malformed or statement ended)
                    inParamHeader = false;
                }
                else if (!inParamDefaultValue)
                {
                    // Inside nested type parens/brackets not part of a default value
                    continue;
                }
            }

            // Handle `enum Name { A, B = EXPR }` without swallowing default value expressions
            if (token.IsKeyword("enum"))
            {
                var nextIdx = nextSig[i];
                if (nextIdx >= 0 && tokens[nextIdx].Kind == GdTokenKind.Identifier)
                {
                    i = nextIdx;
                    nextIdx = nextSig[i];
                }
                if (nextIdx >= 0 && tokens[nextIdx].IsPunctuation("{"))
                {
                    inEnumBody = true;
                    enumBraceDepth = 1;
                    enumExpectMemberName = true;
                    i = nextIdx;
                }
                continue;
            }

            if (inEnumBody)
            {
                if (token.IsPunctuation("{")) { enumBraceDepth++; continue; }
                if (token.IsPunctuation("}"))
                {
                    enumBraceDepth--;
                    if (enumBraceDepth <= 0)
                    {
                        inEnumBody = false;
                        enumExpectMemberName = false;
                    }
                    continue;
                }
                if (enumBraceDepth == 1)
                {
                    if (token.IsPunctuation(",")) { enumExpectMemberName = true; continue; }
                    if (enumExpectMemberName && token.Kind == GdTokenKind.Identifier)
                    {
                        enumExpectMemberName = false;
                        continue;
                    }
                    if (token.IsPunctuation("=")) continue;
                }
                // Enum value expressions fall through!
            }

            // `extends BaseClass` or `extends "res://path/to/base.gd"`
            if (token.IsKeyword("extends"))
            {
                var targetIdx = nextSig[i];
                if (targetIdx >= 0)
                {
                    var target = tokens[targetIdx];
                    if (target.Kind == GdTokenKind.Identifier)
                    {
                        var dottedName = ReadDottedIdentifier(tokens, targetIdx, out var lastIdx);
                        var endTok = tokens[lastIdx];
                        var range = new CodeSourceRange(target.Line, target.Column, endTok.EndLine, endTok.EndColumn);
                        Add(filePath, scopeResolver(target.Line), range, range,
                            CodeReferenceKinds.Inheritance, CodeResolutionStatuses.Unresolved, null, dottedName, null, null);
                        i = lastIdx;
                    }
                    else if (target.Kind == GdTokenKind.StringLiteral)
                    {
                        var lit = GdscriptSymbolExtractor.UnquoteStringLiteral(target.Text);
                        if (!string.IsNullOrEmpty(lit))
                        {
                            var (status, resolvedPath, evJson) = ResolveResourceLiteral(lit, resourceTargets, uidTargets);
                            var range = new CodeSourceRange(target.Line, target.Column, target.EndLine, target.EndColumn);
                            AddWithEvidence(filePath, scopeResolver(target.Line), range, range,
                                CodeReferenceKinds.Inheritance, status, resolvedPath, lit, evJson, null,
                                candidateCount: resolvedPath is not null ? 1 : 0);
                            i = targetIdx;
                        }
                    }
                }
                continue;
            }

            // `preload(...)` / `load(...)`
            if (token.Kind == GdTokenKind.Identifier && token.Text is "preload" or "load")
            {
                var openIdx = nextSig[i];
                if (openIdx >= 0 && tokens[openIdx].IsPunctuation("("))
                {
                    var argIdx = nextSig[openIdx];
                    if (argIdx >= 0 && tokens[argIdx].Kind == GdTokenKind.StringLiteral)
                    {
                        var arg = tokens[argIdx];
                        var path = GdscriptSymbolExtractor.UnquoteStringLiteral(arg.Text);
                        if (!string.IsNullOrEmpty(path))
                        {
                            var (status, resolvedPath, evJson) = ResolveResourceLiteral(path, resourceTargets, uidTargets);
                            var range = new CodeSourceRange(arg.Line, arg.Column, arg.EndLine, arg.EndColumn);
                            AddWithEvidence(filePath, scopeResolver(arg.Line), range, range,
                                CodeReferenceKinds.ResourceLoad, status, resolvedPath, path, evJson, null,
                                candidateCount: resolvedPath is not null ? 1 : 0);
                            i = argIdx;
                        }
                    }
                    else if (argIdx >= 0 && !tokens[argIdx].IsPunctuation(")"))
                    {
                        // Dynamic runtime path e.g. `load(dynamic_path)`
                        var callRange = new CodeSourceRange(token.Line, token.Column, tokens[openIdx].EndLine, tokens[openIdx].EndColumn);
                        AddWithEvidence(filePath, scopeResolver(token.Line), callRange,
                            new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn),
                            CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Dynamic, null, token.Text,
                            JsonSerializer.Serialize(new { kind = "dynamic_resource_path", operation = token.Text }), null, 0);
                    }
                    continue;
                }
            }

            // Skip `$NodePath` segments (e.g. `$HUD` or `$UI/HealthBar`)
            if (token.IsPunctuation("$"))
            {
                var cursor = i + 1;
                while (cursor < count &&
                       (tokens[cursor].Kind == GdTokenKind.Identifier || tokens[cursor].IsPunctuation("/")))
                {
                    i = cursor;
                    cursor++;
                }
                continue;
            }

            if (token.Kind != GdTokenKind.Identifier) continue;

            var prevIdx = prevSig[i];
            var nextIdx2 = nextSig[i];
            var previous = prevIdx >= 0 ? (GdToken?)tokens[prevIdx] : null;
            var next = nextIdx2 >= 0 ? (GdToken?)tokens[nextIdx2] : null;

            // Skip identifier directly after a declaration keyword (`var x`, `const X`, `class C`, `for x`, etc.)
            if (previous is { } prev && prev.Kind == GdTokenKind.Keyword && DeclarationKeywords.Contains(prev.Text))
                continue;

            // Skip type annotations (`var x: Type`, `x as Type`, `x is Type`, `Array[Type]`)
            if (previous is { } prevTok &&
                ((prevTok.IsPunctuation(":") && IsTypeAnnotation(tokens, prevSig, i)) ||
                 prevTok.IsKeyword("as") ||
                 prevTok.IsKeyword("is")))
            {
                continue;
            }

            // Skip dictionary literal keys? Wait: in GDScript `{ "key": val }` uses strings, `{ a = val }` uses identifiers — skip `{ key = ... }` only if directly preceded by `{` or `,` inside `{}`.
            if (next is { } eqCheck && eqCheck.IsPunctuation("=") && IsInsideDictionaryBraceKey(tokens, prevSig, i))
                continue;

            // Member access: `... .member`
            if (previous is { } dotPrev && dotPrev.IsPunctuation("."))
            {
                var memberName = token.Text;
                var chain = ExtractReceiverChain(tokens, prevSig, prevIdx);
                var immediateReceiver = chain.Count > 0 ? chain[^1] : null;

                // Signal operations: `<owner>.<signal>.emit(...)` / `<signal>.emit(...)`
                if (memberName == "emit" && next is { } emitOpen && emitOpen.IsPunctuation("("))
                {
                    if (chain.Count > 0)
                    {
                        var signalName = StripChainTag(chain[^1]);
                        var ownerChain = chain.Count > 1 ? chain.GetRange(0, chain.Count - 1) : null;
                        var emitRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
                        AddWithEvidence(
                            filePath,
                            scopeResolver(token.Line),
                            emitRange,
                            emitRange,
                            CodeReferenceKinds.SignalEmit,
                            CodeResolutionStatuses.Unresolved,
                            null,
                            signalName,
                            SerializeReceiverEvidence(ownerChain),
                            null);
                    }
                    continue;
                }

                // Signal connect / disconnect: `<owner>.<signal>.connect(cb)` or `<owner>.<signal>.disconnect(target.cb)`
                if (memberName is "connect" or "disconnect" && next is { } connOpen && connOpen.IsPunctuation("("))
                {
                    var signalRefKind = memberName == "disconnect"
                        ? CodeReferenceKinds.SignalDisconnect
                        : CodeReferenceKinds.SignalConnect;

                    if (chain.Count > 0)
                    {
                        var signalName = StripChainTag(chain[^1]);
                        var ownerChain = chain.Count > 1 ? chain.GetRange(0, chain.Count - 1) : null;
                        var connRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
                        AddWithEvidence(
                            filePath,
                            scopeResolver(token.Line),
                            connRange,
                            connRange,
                            signalRefKind,
                            CodeResolutionStatuses.Unresolved,
                            null,
                            signalName,
                            SerializeReceiverEvidence(ownerChain),
                            null);
                    }

                    // Parse first argument callback (`_on_started` or `hud.update_health` or `self._on_started`)
                    var cbStartIdx = nextSig[nextIdx2];
                    if (cbStartIdx >= 0 && TryExtractCallbackArgument(tokens, nextSig, cbStartIdx, out var cbTargetTok, out var cbOwnerChain, out var cbEndIdx))
                    {
                        var cbRange = new CodeSourceRange(cbTargetTok.Line, cbTargetTok.Column, cbTargetTok.EndLine, cbTargetTok.EndColumn);
                        AddWithEvidence(
                            filePath,
                            scopeResolver(cbTargetTok.Line),
                            cbRange,
                            cbRange,
                            CodeReferenceKinds.CallbackReference,
                            CodeResolutionStatuses.Unresolved,
                            null,
                            cbTargetTok.Text,
                            SerializeReceiverEvidence(cbOwnerChain),
                            null);
                        i = cbEndIdx;
                    }
                    continue;
                }

                var isCall = next is { } callOpen && callOpen.IsPunctuation("(");

                // If this member is followed by `.` (e.g. `self.inventory.add_item` -> `inventory` is followed by `.`):
                //   - If it's a method call `a.get_inv().add_item()`, DO emit the call `a.get_inv()` AND keep walking!
                //   - If it's a property segment `self.inventory.add_item`, skip emitting an intermediate duplicate ref;
                //     the terminal segment carries the complete chain `["self", "inventory"]`!
                if (!isCall && next is { } chainDot && chainDot.IsPunctuation("."))
                    continue;

                var (accessKind, isElementMutation) = ClassifyAssignment(tokens, i);
                var (range, idRange) = BuildAccessRanges(token, after: next);
                if (i >= 2 && tokens[i - 1].IsPunctuation(".") && tokens[i - 2].Line == token.Line &&
                    (tokens[i - 2].Kind == GdTokenKind.Identifier || tokens[i - 2].IsKeyword("self") || tokens[i - 2].IsKeyword("super")))
                {
                    range = new CodeSourceRange(tokens[i - 2].Line, tokens[i - 2].Column, range.EndLine, range.EndColumn);
                }

                // `SomeClass.new()` or `PreloadAlias.new()`
                if (memberName == "new" && isCall && chain.Count == 1 && !chain[0].StartsWith("call:", StringComparison.Ordinal) && !chain[0].StartsWith("index:", StringComparison.Ordinal))
                {
                    Add(filePath, scopeResolver(token.Line), range, idRange,
                        CodeReferenceKinds.Instantiation, CodeResolutionStatuses.Unresolved, null, chain[0], null, null);
                    continue;
                }

                var kind = accessKind == AccessKind.Write
                    ? CodeReferenceKinds.PropertyWrite
                    : accessKind == AccessKind.ReadWrite
                        ? CodeReferenceKinds.PropertyReadWrite
                        : isCall
                            ? CodeReferenceKinds.MethodCall
                            : CodeReferenceKinds.PropertyRead;

                AddWithEvidence(
                    filePath,
                    scopeResolver(token.Line),
                    range,
                    idRange,
                    kind,
                    CodeResolutionStatuses.Unresolved,
                    null,
                    memberName,
                    SerializeReceiverEvidence(chain, isElementMutation),
                    null);
                continue;
            }

            // An identifier directly followed by `.` is the leading receiver of a member chain (e.g. `inventory.add_item`).
            // Skip it as a standalone ref; the member access carries the full chain.
            if (next is { } followingDot && followingDot.IsPunctuation("."))
                continue;

            // Bare call: `do_something(...)` (including `get_inventory().add_item(...)` — emit `get_inventory` as FunctionCall!)
            if (next is { } bareCallOpen && bareCallOpen.IsPunctuation("("))
            {
                if (token.Text == "emit_signal")
                {
                    var argIdx = nextSig[nextIdx2];
                    if (argIdx >= 0 && tokens[argIdx].Kind == GdTokenKind.StringLiteral)
                    {
                        var arg = tokens[argIdx];
                        var signalName = GdscriptSymbolExtractor.UnquoteStringLiteral(arg.Text);
                        if (!string.IsNullOrEmpty(signalName))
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

            // Bare identifier (variable, property, constant, enum, or indexed container `items[index] = value`)
            // If this is `players[index].take_damage(10)`, `players` is followed by `[...] .` -> skip emitting duplicate write/read on container only if followed by `.` after `]`!
            if (next is { } openBracket && openBracket.IsPunctuation("["))
            {
                var closeBracketIdx = FindMatchingClose(tokens, nextIdx2, "[", "]");
                if (closeBracketIdx >= 0)
                {
                    var afterCloseIdx = nextSig[closeBracketIdx];
                    if (afterCloseIdx >= 0 && tokens[afterCloseIdx].IsPunctuation("."))
                    {
                        // `players[index].take_damage(10)` — container is carried in chain `["index:players"]`
                        continue;
                    }
                }
            }

            var identifierRange = new CodeSourceRange(token.Line, token.Column, token.EndLine, token.EndColumn);
            var (bareAccessKind, bareElementMutation) = ClassifyAssignment(tokens, i);
            var bareKind = bareAccessKind switch
            {
                AccessKind.Write => CodeReferenceKinds.PropertyWrite,
                AccessKind.ReadWrite => CodeReferenceKinds.PropertyReadWrite,
                _ => CodeReferenceKinds.PropertyRead
            };

            AddWithEvidence(
                filePath,
                scopeResolver(token.Line),
                identifierRange,
                identifierRange,
                bareKind,
                CodeResolutionStatuses.Unresolved,
                null,
                token.Text,
                bareElementMutation ? JsonSerializer.Serialize(new { elementMutation = true }) : null,
                null);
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
    /// Walks backward from a `.` token to reconstruct the receiver expression chain:
    ///   - `inventory.add_item` -> `["inventory"]`
    ///   - `self.inventory.add_item` -> `["self", "inventory"]`
    ///   - `player.stats.health` -> `["player", "stats"]`
    ///   - `get_inventory().add_item` -> `["call:get_inventory"]`
    ///   - `players[index].take_damage` -> `["index:players"]`
    ///   - `super.take_damage` -> `["super"]`
    /// </summary>
    private static List<string> ExtractReceiverChain(IReadOnlyList<GdToken> tokens, int[] prevSig, int dotIndex)
    {
        var reversed = new List<string>(4);
        var cursor = prevSig[dotIndex];
        var guard = 0;

        while (cursor >= 0 && guard++ < 12)
        {
            var tok = tokens[cursor];

            // Call segment: `foo(...)`
            if (tok.IsPunctuation(")"))
            {
                var openIdx = FindMatchingOpen(tokens, cursor, "(", ")");
                if (openIdx < 0) { reversed.Add("expr:dynamic"); break; }
                var calleeIdx = prevSig[openIdx];
                if (calleeIdx >= 0 && tokens[calleeIdx].Kind == GdTokenKind.Identifier)
                {
                    reversed.Add("call:" + tokens[calleeIdx].Text);
                    var beforeCallee = prevSig[calleeIdx];
                    if (beforeCallee >= 0 && tokens[beforeCallee].IsPunctuation("."))
                    {
                        cursor = prevSig[beforeCallee];
                        continue;
                    }
                }
                else
                {
                    reversed.Add("expr:dynamic");
                }
                break;
            }

            // Index segment: `arr[idx]`
            if (tok.IsPunctuation("]"))
            {
                var openIdx = FindMatchingOpen(tokens, cursor, "[", "]");
                if (openIdx < 0) { reversed.Add("expr:dynamic"); break; }
                var arrIdx = prevSig[openIdx];
                if (arrIdx >= 0 && tokens[arrIdx].Kind == GdTokenKind.Identifier)
                {
                    reversed.Add("index:" + tokens[arrIdx].Text);
                    var beforeArr = prevSig[arrIdx];
                    if (beforeArr >= 0 && tokens[beforeArr].IsPunctuation("."))
                    {
                        cursor = prevSig[beforeArr];
                        continue;
                    }
                }
                else
                {
                    reversed.Add("expr:dynamic");
                }
                break;
            }

            if (tok.Kind == GdTokenKind.Identifier || tok.IsKeyword("self") || tok.IsKeyword("super"))
            {
                reversed.Add(tok.Text);
                var before = prevSig[cursor];
                if (before >= 0 && tokens[before].IsPunctuation("."))
                {
                    cursor = prevSig[before];
                    continue;
                }
                break;
            }

            // Unrecognized expression head (e.g. literal or parenthesized complex expr)
            reversed.Add("expr:dynamic");
            break;
        }

        reversed.Reverse();
        return reversed;
    }

    private static bool TryExtractCallbackArgument(
        IReadOnlyList<GdToken> tokens,
        int[] nextSig,
        int argStartIdx,
        out GdToken callbackToken,
        out List<string>? ownerChain,
        out int endIdx)
    {
        callbackToken = default;
        ownerChain = null;
        endIdx = argStartIdx;

        var first = tokens[argStartIdx];
        if (first.Kind != GdTokenKind.Identifier && !first.IsKeyword("self"))
            return false;

        // Collect dotted chain e.g. `hud.update_health` or `self._on_ready` or `_on_started`
        var parts = new List<GdToken> { first };
        var cursor = argStartIdx;
        while (true)
        {
            var after = nextSig[cursor];
            if (after >= 0 && tokens[after].IsPunctuation("."))
            {
                var memberIdx = nextSig[after];
                if (memberIdx >= 0 && tokens[memberIdx].Kind == GdTokenKind.Identifier)
                {
                    parts.Add(tokens[memberIdx]);
                    cursor = memberIdx;
                    continue;
                }
            }
            break;
        }

        // Verify the callback argument ends at `,` or `)` (not a call like `Callable(...)` or `get_cb()`)
        var terminatorIdx = nextSig[cursor];
        if (terminatorIdx < 0 || (!tokens[terminatorIdx].IsPunctuation(")") && !tokens[terminatorIdx].IsPunctuation(",")))
        {
            return false;
        }

        callbackToken = parts[^1];
        if (callbackToken.Kind != GdTokenKind.Identifier) return false;

        if (parts.Count > 1)
        {
            ownerChain = new List<string>(parts.Count - 1);
            for (var p = 0; p < parts.Count - 1; p++)
                ownerChain.Add(parts[p].Text);
        }

        endIdx = cursor;
        return true;
    }

    private static (AccessKind Kind, bool IsElementMutation) ClassifyAssignment(IReadOnlyList<GdToken> tokens, int index)
    {
        var depth = 0;
        var sawIndexSubscript = false;

        for (var i = index + 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) break;
            if (token.Kind == GdTokenKind.Comment) continue;

            if (depth == 0 && token.Kind != GdTokenKind.Punctuation)
                return (AccessKind.Read, false);

            if (token.Kind != GdTokenKind.Punctuation) continue;

            if (token.Text == "[" && depth == 0)
            {
                sawIndexSubscript = true;
                depth++;
                continue;
            }
            if (token.Text is "(" or "[" or "{")
            {
                // A `(` directly after an identifier is a call, not an LHS of assignment
                if (depth == 0 && token.Text == "(") return (AccessKind.Read, false);
                depth++;
                continue;
            }
            if (token.Text is ")" or "]" or "}")
            {
                depth--;
                if (depth < 0) return (AccessKind.Read, false);
                continue;
            }

            if (depth != 0) continue;

            if (token.Text == "=") return (AccessKind.Write, sawIndexSubscript);
            if (CompoundAssignOps.Contains(token.Text)) return (AccessKind.ReadWrite, sawIndexSubscript);

            return (AccessKind.Read, false);
        }

        return (AccessKind.Read, false);
    }

    private static (string Status, string? TargetFilePath, string EvidenceJson) ResolveResourceLiteral(
        string literal,
        IReadOnlyDictionary<string, string> resourceTargets,
        IReadOnlyDictionary<string, string>? uidTargets)
    {
        if (literal.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
        {
            var rawRel = literal[GodotPathIdentity.ResScheme.Length..];
            if (GodotPathIdentity.HasUnsafePathSegment(rawRel))
            {
                return (CodeResolutionStatuses.Unresolved, null,
                    JsonSerializer.Serialize(new { kind = "invalid_resource_path", path = literal }));
            }

            if (resourceTargets.TryGetValue(literal, out var resolved))
            {
                return (CodeResolutionStatuses.Resolved, resolved,
                    JsonSerializer.Serialize(new { kind = "canonical_resource_path", path = literal, targetFile = resolved }));
            }

            return (CodeResolutionStatuses.Unresolved, null,
                JsonSerializer.Serialize(new { kind = "missing_resource", path = literal }));
        }

        if (literal.StartsWith(GodotPathIdentity.UidScheme, StringComparison.Ordinal))
        {
            if (uidTargets is not null && uidTargets.TryGetValue(literal, out var resolvedUidPath))
            {
                return (CodeResolutionStatuses.Resolved, resolvedUidPath,
                    JsonSerializer.Serialize(new { kind = "resolved_uid", uid = literal, targetFile = resolvedUidPath }));
            }

            return (CodeResolutionStatuses.Unresolved, null,
                JsonSerializer.Serialize(new { kind = "unresolved_uid", uid = literal }));
        }

        return (CodeResolutionStatuses.Unresolved, null,
            JsonSerializer.Serialize(new { kind = "non_project_resource_path", path = literal }));
    }

    private static string? SerializeReceiverEvidence(List<string>? chain, bool isElementMutation = false)
    {
        if ((chain is null || chain.Count == 0) && !isElementMutation) return null;
        if (chain is { Count: 1 } && !isElementMutation &&
            !chain[0].StartsWith("call:", StringComparison.Ordinal) &&
            !chain[0].StartsWith("index:", StringComparison.Ordinal) &&
            !chain[0].StartsWith("expr:", StringComparison.Ordinal))
        {
            return JsonSerializer.Serialize(new { receiver = chain[0] });
        }

        return JsonSerializer.Serialize(new
        {
            receiver = chain is { Count: > 0 } ? StripChainTag(chain[^1]) : null,
            chain,
            elementMutation = isElementMutation ? (bool?)true : null
        });
    }

    private static string StripChainTag(string segment)
    {
        if (segment.StartsWith("call:", StringComparison.Ordinal)) return segment[5..];
        if (segment.StartsWith("index:", StringComparison.Ordinal)) return segment[6..];
        return segment;
    }

    private static int FindNextOnSameLine(IReadOnlyList<GdToken> tokens, int startIndex)
    {
        for (var i = startIndex; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind is GdTokenKind.Newline or GdTokenKind.EndOfFile) return -1;
            if (t.Kind == GdTokenKind.Comment) continue;
            return i;
        }
        return -1;
    }

    private static int FindMatchingOpen(IReadOnlyList<GdToken> tokens, int closeIdx, string openText, string closeText)
    {
        var depth = 0;
        for (var i = closeIdx; i >= 0; i--)
        {
            if (tokens[i].IsPunctuation(closeText)) depth++;
            else if (tokens[i].IsPunctuation(openText))
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static int FindMatchingClose(IReadOnlyList<GdToken> tokens, int openIdx, string openText, string closeText)
    {
        var depth = 0;
        for (var i = openIdx; i < tokens.Count; i++)
        {
            if (tokens[i].IsPunctuation(openText)) depth++;
            else if (tokens[i].IsPunctuation(closeText))
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static string ReadDottedIdentifier(IReadOnlyList<GdToken> tokens, int startIdx, out int lastIdx)
    {
        var sb = new System.Text.StringBuilder(tokens[startIdx].Text);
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

    private static (CodeSourceRange Range, CodeSourceRange Identifier) BuildAccessRanges(GdToken member, GdToken? after)
    {
        var identifier = new CodeSourceRange(member.Line, member.Column, member.EndLine, member.EndColumn);
        if (after is { } callToken && callToken.IsPunctuation("("))
        {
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
        AddWithEvidence(
            filePath,
            sourceSymbolId,
            range,
            identifier,
            referenceKind,
            resolutionStatus,
            targetFilePath,
            targetName,
            receiver is null ? null : JsonSerializer.Serialize(new { receiver }),
            targetSymbolId);
    }

    private void AddWithEvidence(
        string filePath,
        string? sourceSymbolId,
        CodeSourceRange range,
        CodeSourceRange identifier,
        string referenceKind,
        string resolutionStatus,
        string? targetFilePath,
        string? targetName,
        string? evidenceJson,
        string? targetSymbolId,
        int candidateCount = 0)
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
            evidenceJson,
            CandidateCount: candidateCount,
            ScopePath: ScopePathOf(range.StartLine)));
    }

    private string ScopePathOf(int line)
        => _scopePathResolver?.Invoke(line) ?? GdScopePath.FileScope;

    private static bool IsTypeAnnotation(IReadOnlyList<GdToken> tokens, int[] prevSig, int index)
    {
        var colonIdx = prevSig[index];
        if (colonIdx < 0 || !tokens[colonIdx].IsPunctuation(":")) return false;
        var declNameIdx = prevSig[colonIdx];
        if (declNameIdx < 0 || tokens[declNameIdx].Kind != GdTokenKind.Identifier) return false;
        var keywordIdx = prevSig[declNameIdx];
        return keywordIdx >= 0 &&
               tokens[keywordIdx].Kind == GdTokenKind.Keyword &&
               DeclarationKeywords.Contains(tokens[keywordIdx].Text);
    }

    private static bool IsInsideDictionaryBraceKey(IReadOnlyList<GdToken> tokens, int[] prevSig, int index)
    {
        var prevIdx = prevSig[index];
        if (prevIdx < 0) return false;
        if (!tokens[prevIdx].IsPunctuation("{") && !tokens[prevIdx].IsPunctuation(",")) return false;

        // Walk back to verify innermost open bracket is `{`
        var depth = 0;
        for (var i = prevIdx; i >= 0; i--)
        {
            var t = tokens[i];
            if (t.IsPunctuation("}") || t.IsPunctuation(")") || t.IsPunctuation("]")) depth++;
            else if (t.IsPunctuation("{"))
            {
                if (depth == 0) return true;
                depth--;
            }
            else if (t.IsPunctuation("(") || t.IsPunctuation("["))
            {
                if (depth == 0) return false;
                depth--;
            }
        }
        return false;
    }
}
