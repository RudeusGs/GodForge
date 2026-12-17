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
/// Columns count UTF-16 code units matching JavaScript <c>String.prototype.slice</c>.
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

    public bool IsKeyword(string text) =>
        Kind == GdTokenKind.Keyword && string.Equals(Text, text, StringComparison.Ordinal);

    /// <summary>True when the token is the given punctuation or operator.</summary>
    public bool IsPunctuation(string text) =>
        Kind == GdTokenKind.Punctuation && string.Equals(Text, text, StringComparison.Ordinal);

    public bool IsLayoutOrTrivia =>
        Kind is GdTokenKind.Newline or GdTokenKind.Indent or GdTokenKind.Dedent or GdTokenKind.Comment;
}

/// <summary>
/// Deterministic, indentation-aware, single-pass GDScript tokenizer with bounded
/// token budgets, cancellation support, and fast operator dispatch.
/// </summary>
public sealed class GdscriptTokenizer
{
    public const string CurrentTokenizerVersion = "2.0.0";
    public const int DefaultMaxTokens = 250_000;

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "elif", "else", "for", "while", "match", "break", "continue", "pass",
        "return", "class", "class_name", "extends", "is", "in", "as", "self", "super",
        "signal", "func", "static", "const", "enum", "var", "breakpoint", "await",
        "yield", "assert", "void", "true", "false", "null", "and", "or", "not", "when", "trait"
    };

    private readonly List<GdToken> _tokens = [];
    private readonly List<string> _errors = [];

    /// <summary>Errors collected during tokenization. Never fatal.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>True when tokenization stopped early because <c>maxTokens</c> was reached.</summary>
    public bool WasTruncated { get; private set; }

    /// <summary>
    /// Tokenizes GDScript source text into an immutable snapshot list.
    /// </summary>
    public IReadOnlyList<GdToken> Tokenize(
        string source,
        CancellationToken cancellationToken = default,
        int maxTokens = DefaultMaxTokens)
    {
        ArgumentNullException.ThrowIfNull(source);
        _tokens.Clear();
        _errors.Clear();
        WasTruncated = false;

        var estimatedTokens = Math.Min(Math.Max(16, source.Length / 4), Math.Max(16, maxTokens));
        if (_tokens.Capacity < estimatedTokens) _tokens.Capacity = estimatedTokens;

        var index = 0;
        var line = 1;
        var column = 1;
        var parenDepth = 0;
        var atLineStart = true;
        var lineContinued = false;
        var indentStack = new Stack<int>();
        indentStack.Push(0);

        while (index < source.Length)
        {
            if ((_tokens.Count & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (_tokens.Count >= maxTokens)
            {
                WasTruncated = true;
                _errors.Add($"Token budget exceeded ({maxTokens} tokens); remaining source truncated.");
                break;
            }

            if (atLineStart)
            {
                atLineStart = false;

                var indent = 0;
                while (index < source.Length && (source[index] == ' ' || source[index] == '\t'))
                {
                    index++;
                    indent++;
                }

                if (index >= source.Length) break;

                var ch = source[index];

                // Blank line
                if (ch == '\n' || ch == '\r')
                {
                    if (!ConsumeLineBreak(source, ref index, ref line, ref column)) break;
                    atLineStart = true;
                    continue;
                }

                // Comment-only line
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

                // Free-form layout inside open brackets or backslash line continuations.
                if (parenDepth == 0 && !lineContinued)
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
                lineContinued = false;

                while (index < source.Length)
                {
                    if (_tokens.Count >= maxTokens)
                    {
                        WasTruncated = true;
                        _errors.Add($"Token budget exceeded ({maxTokens} tokens); remaining source truncated.");
                        return Finish(line, indentStack);
                    }

                    var current = source[index];

                    if (current == '\n' || current == '\r')
                    {
                        if (parenDepth == 0)
                            _tokens.Add(new GdToken(GdTokenKind.Newline, string.Empty, line, column, line, column));
                        if (!ConsumeLineBreak(source, ref index, ref line, ref column)) return Finish(line, indentStack);
                        atLineStart = true;
                        break;
                    }

                    // Explicit backslash line continuation
                    if (current == '\\')
                    {
                        var look = index + 1;
                        while (look < source.Length && (source[look] == ' ' || source[look] == '\t')) look++;
                        if (look < source.Length && (source[look] == '\r' || source[look] == '\n'))
                        {
                            index = look;
                            lineContinued = true;
                            if (!ConsumeLineBreak(source, ref index, ref line, ref column)) return Finish(line, indentStack);
                            atLineStart = true;
                            break;
                        }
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

                    // Raw string prefix `r"..."` or StringName `&"..."` or NodePath `^"..."`
                    if ((current is 'r' or '&' or '^') &&
                        index + 1 < source.Length &&
                        source[index + 1] is '"' or '\'')
                    {
                        var prefixStart = index;
                        var prefixLine = line;
                        var prefixCol = column;
                        var isRaw = current == 'r';
                        index++;
                        column++;
                        var quote = source[index];
                        ScanStringLiteral(source, ref index, ref line, ref column, prefixStart, prefixLine, prefixCol, quote, isRaw);
                        continue;
                    }

                    if (current is '"' or '\'')
                    {
                        ScanStringLiteral(source, ref index, ref line, ref column, index, line, column, current, isRaw: false);
                        continue;
                    }

                    if (char.IsDigit(current) ||
                        (current == '.' && index + 1 < source.Length && char.IsDigit(source[index + 1])))
                    {
                        var start = index;
                        var startCol = column;
                        while (index < source.Length &&
                               (char.IsLetterOrDigit(source[index]) || source[index] == '_' || source[index] == '.'))
                        {
                            index++;
                            column++;
                        }
                        _tokens.Add(new GdToken(GdTokenKind.Number, source[start..index], line, startCol, line, column));
                        continue;
                    }

                    if (char.IsLetter(current) || current == '_')
                    {
                        var start = index;
                        var startCol = column;
                        while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] == '_'))
                        {
                            index++;
                            column++;
                        }
                        var text = source[start..index];
                        var kind = Keywords.Contains(text) ? GdTokenKind.Keyword : GdTokenKind.Identifier;
                        _tokens.Add(new GdToken(kind, text, line, startCol, line, column));
                        continue;
                    }

                    var matched = MatchOperatorFast(source, index);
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

            if (!ConsumeLineBreak(source, ref index, ref line, ref column)) break;
            atLineStart = true;
        }

        return Finish(line, indentStack);
    }

    private void ScanStringLiteral(
        string source,
        ref int index,
        ref int line,
        ref int column,
        int tokenStart,
        int startLine,
        int startColumn,
        char quote,
        bool isRaw)
    {
        var isTriple = index + 2 < source.Length &&
                       source[index + 1] == quote &&
                       source[index + 2] == quote;

        if (isTriple)
        {
            index += 3;
            column += 3;
            var terminated = false;
            while (index < source.Length)
            {
                var c = source[index];
                if (!isRaw && c == '\\' && index + 1 < source.Length)
                {
                    if (source[index + 1] == '\n')
                    {
                        index += 2;
                        line++;
                        column = 1;
                    }
                    else
                    {
                        index += 2;
                        column += 2;
                    }
                    continue;
                }
                if (c == quote && index + 2 < source.Length && source[index + 1] == quote && source[index + 2] == quote)
                {
                    index += 3;
                    column += 3;
                    terminated = true;
                    break;
                }
                if (c == '\r')
                {
                    index++;
                    if (index < source.Length && source[index] == '\n') index++;
                    line++;
                    column = 1;
                    continue;
                }
                if (c == '\n')
                {
                    index++;
                    line++;
                    column = 1;
                    continue;
                }
                index++;
                column++;
            }

            if (!terminated)
                _errors.Add($"Unterminated triple-quoted string starting at line {startLine}.");
            _tokens.Add(new GdToken(GdTokenKind.StringLiteral, source[tokenStart..index], startLine, startColumn, line, column));
            return;
        }

        index++;
        column++;
        var closed = false;
        while (index < source.Length)
        {
            var c = source[index];
            if (!isRaw && c == '\\' && index + 1 < source.Length)
            {
                index += 2;
                column += 2;
                continue;
            }
            if (c == quote)
            {
                index++;
                column++;
                closed = true;
                break;
            }
            if (c is '\n' or '\r') break;
            index++;
            column++;
        }

        if (!closed) _errors.Add($"Unterminated string literal at line {startLine}.");
        _tokens.Add(new GdToken(GdTokenKind.StringLiteral, source[tokenStart..index], startLine, startColumn, line, column));
    }

    private IReadOnlyList<GdToken> Finish(int lastLine, Stack<int> indentStack)
    {
        while (indentStack.Count > 1)
        {
            indentStack.Pop();
            _tokens.Add(new GdToken(GdTokenKind.Dedent, string.Empty, lastLine, 1, lastLine, 1));
        }

        _tokens.Add(new GdToken(GdTokenKind.EndOfFile, string.Empty, lastLine, 1, lastLine, 1));
        return _tokens.ToArray();
    }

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
    /// Fast O(1) first-character switch operator matcher (avoids scanning 48 operators per punctuation char).
    /// </summary>
    private static string? MatchOperatorFast(string content, int cursor)
    {
        var c = content[cursor];
        var hasNext = cursor + 1 < content.Length;
        var next = hasNext ? content[cursor + 1] : '\0';
        var hasNext2 = cursor + 2 < content.Length;
        var next2 = hasNext2 ? content[cursor + 2] : '\0';

        return c switch
        {
            '<' => next == '<' ? (next2 == '=' ? "<<=" : "<<") : (next == '=' ? "<=" : "<"),
            '>' => next == '>' ? (next2 == '=' ? ">>=" : ">>") : (next == '=' ? ">=" : ">"),
            '*' => next == '*' ? (next2 == '=' ? "**=" : "**") : (next == '=' ? "*=" : "*"),
            '.' => next == '.' ? (next2 == '.' ? "..." : "..") : ".",
            '=' => next == '=' ? "==" : "=",
            '!' => next == '=' ? "!=" : "!",
            '+' => next == '=' ? "+=" : "+",
            '-' => next == '>' ? "->" : (next == '=' ? "-=" : "-"),
            '/' => next == '=' ? "/=" : "/",
            '%' => next == '=' ? "%=" : "%",
            '&' => next == '&' ? "&&" : (next == '=' ? "&=" : "&"),
            '|' => next == '|' ? "||" : (next == '=' ? "|=" : "|"),
            '^' => next == '=' ? "^=" : "^",
            ':' => next == '=' ? ":=" : ":",
            '~' => "~",
            '?' => "?",
            '(' => "(",
            ')' => ")",
            '[' => "[",
            ']' => "]",
            '{' => "{",
            '}' => "}",
            ',' => ",",
            ';' => ";",
            '@' => "@",
            '$' => "$",
            _ => null
        };
    }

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
