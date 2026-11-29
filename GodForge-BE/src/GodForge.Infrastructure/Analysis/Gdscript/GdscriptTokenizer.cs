namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>Token kinds produced by the GDScript tokenizer.</summary>
public enum GdTokenKind
{
    Identifier,
    Keyword,
    StringLiteral,
    Number,
    Punctuation,
    Comment,
    Newline,
    Indent,
    Dedent,
    EndOfFile
}

/// <summary>
/// A single GDScript token with exact 1-based line/column positions.
///
/// <para>
/// Columns count UTF-16 code units, matching the JavaScript string model used
/// by the frontend so a persisted range can be applied directly to the source
/// text without re-encoding.
/// </para>
/// </summary>
public readonly record struct GdToken(
    GdTokenKind Kind,
    string Text,
    int Line,
    int Column,
    int EndLine,
    int EndColumn)
{
    public bool Is(GdTokenKind kind) => Kind == kind;

    public bool IsIdentifier(string text) =>
        Kind == GdTokenKind.Identifier && string.Equals(Text, text, StringComparison.Ordinal);

    /// <summary>True when the token is the given punctuation or operator.</summary>
    public bool IsPunctuation(string text) =>
        Kind == GdTokenKind.Punctuation && string.Equals(Text, text, StringComparison.Ordinal);
}

/// <summary>
/// A deterministic, indentation-aware GDScript tokenizer.
///
/// <para>
/// The tokenizer is deliberately a <em>lexer</em>, not a compiler. It provides
/// the lexical facts the symbol resolver needs — identifiers, literals,
/// operators and a reliable scope structure through <see cref="GdTokenKind.Indent"/>
/// and <see cref="GdTokenKind.Dedent"/> — without pretending to implement the
/// full GDScript grammar.
/// </para>
///
/// <para>
/// Unsupported or malformed constructs never abort the tokenization of the
/// remaining file. A file that cannot be tokenized yields an error entry and
/// is skipped; unrelated files keep their analysis.
/// </para>
/// </summary>
public sealed class GdscriptTokenizer
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "elif", "else", "for", "while", "match", "break", "continue", "pass",
        "return", "class", "class_name", "extends", "is", "in", "as", "self", "super",
        "signal", "func", "static", "const", "enum", "var", "breakpoint", "await",
        "yield", "assert", "void", "true", "false", "null", "and", "or", "not", "when", "trait"
    };

    /// <summary>Multi-character operators, longest first so the scanner is greedy.</summary>
    private static readonly string[] MultiCharOperators =
    {
        "<<=", ">>=", "**=", "...",
        "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=",
        "->", ":=", "&&", "||", "<<", ">>", "**", "..",
        "+", "-", "*", "/", "%", "=", "<", ">", "!", "&", "|", "^", "~", "?", ":",
        "(", ")", "[", "]", "{", "}", ",", ".", ";", "@", "$"
    };

    private readonly List<GdToken> _tokens = [];
    private readonly List<string> _errors = [];

    /// <summary>Errors collected during tokenization. Never fatal.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>
    /// Tokenizes GDScript source text.
    /// </summary>
    /// <param name="source">The raw file content.</param>
    /// <returns>The token stream, always terminated by an <see cref="GdTokenKind.EndOfFile"/> token.</returns>
    public IReadOnlyList<GdToken> Tokenize(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _tokens.Clear();
        _errors.Clear();

        var index = 0;
        var line = 1;
        var column = 1;
        var parenDepth = 0;
        var atLineStart = true;
        var indentStack = new Stack<int>();
        indentStack.Push(0);

        while (index < source.Length)
        {
            if (atLineStart)
            {
                atLineStart = false;

                // Measure the indentation of the physical line.
                var indent = 0;
                while (index < source.Length && (source[index] == ' ' || source[index] == '\t'))
                {
                    index++;
                    indent++;
                }

                if (index >= source.Length) break;

                var ch = source[index];

                // Blank line: no structural meaning at all.
                if (ch == '\n' || ch == '\r')
                {
                    if (!ConsumeLineBreak(source, ref index, ref line, ref column)) break;
                    atLineStart = true;
                    continue;
                }

                // Comment-only line: it carries no structural meaning either.
                if (ch == '#')
                {
                    var commentStart = index;
                    var commentColumn = indent + 1;
                    while (index < source.Length && source[index] != '\n' && source[index] != '\r')
                        index++;
                    _tokens.Add(new GdToken(
                        GdTokenKind.Comment,
                        source[commentStart..index],
                        line,
                        commentColumn,
                        line,
                        commentColumn + (index - commentStart)));
                    if (!ConsumeLineBreak(source, ref index, ref line, ref column)) break;
                    atLineStart = true;
                    continue;
                }

                column = indent + 1;

                // Inside an open bracket the layout is free-form.
                if (parenDepth == 0)
                {
                    var current = indentStack.Peek();
                    if (indent > current)
                    {
                        indentStack.Push(indent);
                        _tokens.Add(new GdToken(GdTokenKind.Indent, string.Empty, line, 1, line, 1));
                    }
                    else if (indent < current)
                    {
                        while (indentStack.Count > 1 && indentStack.Peek() > indent)
                        {
                            indentStack.Pop();
                            _tokens.Add(new GdToken(GdTokenKind.Dedent, string.Empty, line, 1, line, 1));
                        }
                    }
                }

                // Scan the tokens of this line.
                while (index < source.Length)
                {
                    var current = source[index];

                    if (current == '\n' || current == '\r')
                    {
                        if (parenDepth == 0)
                            _tokens.Add(new GdToken(GdTokenKind.Newline, string.Empty, line, column, line, column));
                        if (!ConsumeLineBreak(source, ref index, ref line, ref column)) return Finish(line, indentStack);
                        atLineStart = true;
                        break;
                    }

                    if (current is ' ' or '\t')
                    {
                        index++;
                        column++;
                        continue;
                    }

                    if (current == '#')
                    {
                        var commentStart = index;
                        while (index < source.Length && source[index] != '\n' && source[index] != '\r')
                            index++;
                        _tokens.Add(new GdToken(
                            GdTokenKind.Comment,
                            source[commentStart..index],
                            line,
                            column,
                            line,
                            column + (index - commentStart)));
                        continue;
                    }

                    if (current is '"' or '\'')
                    {
                        var start = index;
                        var startLine = line;
                        var startColumn = column;
                        var isTriple = index + 2 < source.Length &&
                                       source[index + 1] == current &&
                                       source[index + 2] == current;

                        if (isTriple)
                        {
                            var terminator = new string(current, 3);
                            var closing = source.IndexOf(terminator, index + 3, StringComparison.Ordinal);
                            if (closing < 0)
                            {
                                _errors.Add($"Unterminated triple-quoted string starting at line {startLine}.");
                                index = source.Length;
                                column = startColumn + (source.Length - start);
                                _tokens.Add(new GdToken(GdTokenKind.StringLiteral, source[start..], startLine, startColumn, startLine, column));
                                break;
                            }

                            var end = closing + 3;
                            var raw = source[start..end];
                            Advance(source, start, end, ref line, ref column);
                            _tokens.Add(new GdToken(GdTokenKind.StringLiteral, raw, startLine, startColumn, line, column));
                            index = end;
                            continue;
                        }

                        index++;
                        column++;
                        var terminated = false;
                        while (index < source.Length)
                        {
                            var c = source[index];
                            if (c == '\\' && index + 1 < source.Length)
                            {
                                index += 2;
                                column += 2;
                                continue;
                            }
                            if (c == current)
                            {
                                index++;
                                column++;
                                terminated = true;
                                break;
                            }
                            if (c is '\n' or '\r') break;
                            index++;
                            column++;
                        }

                        var literal = source[start..index];
                        if (!terminated) _errors.Add($"Unterminated string literal at line {startLine}.");
                        _tokens.Add(new GdToken(GdTokenKind.StringLiteral, literal, startLine, startColumn, line, column));
                        continue;
                    }

                    if (char.IsDigit(current) ||
                        (current == '.' && index + 1 < source.Length && char.IsDigit(source[index + 1])))
                    {
                        var start = index;
                        while (index < source.Length &&
                               (char.IsLetterOrDigit(source[index]) || source[index] == '_' || source[index] == '.'))
                        {
                            index++;
                            column++;
                        }
                        _tokens.Add(new GdToken(GdTokenKind.Number, source[start..index], line, column - (index - start), line, column));
                        continue;
                    }

                    if (char.IsLetter(current) || current == '_')
                    {
                        var start = index;
                        while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] == '_'))
                        {
                            index++;
                            column++;
                        }
                        var text = source[start..index];
                        var kind = Keywords.Contains(text) ? GdTokenKind.Keyword : GdTokenKind.Identifier;
                        _tokens.Add(new GdToken(kind, text, line, column - (index - start), line, column));
                        continue;
                    }

                    var matched = MatchOperator(source, index);
                    if (matched is not null)
                    {
                        _tokens.Add(new GdToken(GdTokenKind.Punctuation, matched, line, column, line, column + matched.Length));
                        index += matched.Length;
                        column += matched.Length;
                        if (matched is "(" or "[" or "{") parenDepth++;
                        else if (matched is ")" or "]" or "}") parenDepth = Math.Max(0, parenDepth - 1);
                        continue;
                    }

                    _tokens.Add(new GdToken(GdTokenKind.Punctuation, current.ToString(), line, column, line, column + 1));
                    index++;
                    column++;
                }

                continue;
            }

            // Defensive: the inner loop always transitions at a line break.
            if (!ConsumeLineBreak(source, ref index, ref line, ref column)) break;
            atLineStart = true;
        }

        return Finish(line, indentStack);
    }

    private IReadOnlyList<GdToken> Finish(int lastLine, Stack<int> indentStack)
    {
        while (indentStack.Count > 1)
        {
            indentStack.Pop();
            _tokens.Add(new GdToken(GdTokenKind.Dedent, string.Empty, lastLine, 1, lastLine, 1));
        }

        _tokens.Add(new GdToken(GdTokenKind.EndOfFile, string.Empty, lastLine, 1, lastLine, 1));
        return _tokens;
    }

    /// <summary>
    /// Consumes a line terminator. Returns false when the end of the source was
    /// reached instead.
    /// </summary>
    private static bool ConsumeLineBreak(string source, ref int index, ref int line, ref int column)
    {
        if (index >= source.Length) return false;

        if (source[index] == '\r')
        {
            index++;
            if (index < source.Length && source[index] == '\n') index++;
        }
        else if (source[index] == '\n')
        {
            index++;
        }
        else
        {
            return false;
        }

        line++;
        column = 1;
        return true;
    }

    /// <summary>
    /// Advances the line/column counters over the given source span.
    /// </summary>
    private static void Advance(string source, int start, int end, ref int line, ref int column)
    {
        for (var i = start; i < end && i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                column = 1;
                continue;
            }
            column++;
        }
    }

    private static string? MatchOperator(string content, int cursor)
    {
        foreach (var op in MultiCharOperators)
        {
            if (cursor + op.Length > content.Length) continue;
            var matches = true;
            for (var i = 0; i < op.Length; i++)
            {
                if (content[cursor + i] != op[i]) { matches = false; break; }
            }
            if (matches) return op;
        }
        return null;
    }

    /// <summary>
    /// Splits the source into physical lines. Both CRLF and LF are supported and
    /// the terminator is removed, so a line never contains its own terminator
    /// and column numbers are identical on every platform.
    /// </summary>
    internal static List<string> SplitLines(string source)
    {
        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                var end = i;
                if (end > start && source[end - 1] == '\r') end--;
                lines.Add(source[start..end]);
                start = i + 1;
            }
        }
        if (start <= source.Length - 1 || lines.Count == 0)
            lines.Add(source[start..]);
        return lines;
    }

    /// <summary>
    /// Measures the indentation width of a line. A tab and a space each count as
    /// one column, matching the raw source so the measured width always maps
    /// back onto the text the developer sees.
    /// </summary>
    internal static int MeasureIndent(string line)
    {
        var width = 0;
        foreach (var ch in line)
        {
            if (ch == ' ' || ch == '\t') { width++; continue; }
            break;
        }
        return width;
    }
}
