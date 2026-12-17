using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace GodForge.Infrastructure.Reports;

/// <summary>
/// Pure-C#, zero-dependency TrueType (.ttf) parser and PDF 1.4 Type0/CIDFontType2
/// encoder for full Unicode rendering (including all Vietnamese diacritics) with
/// embedded compressed FontFile2 stream, accurate glyph advance widths (/W), and
/// /ToUnicode CMap for searchable, copyable Unicode text.
/// </summary>
internal sealed class TrueTypePdfFont
{
    private const string EmbeddedResourceName = "GodForge.Infrastructure.Reports.Fonts.BeVietnamPro-Regular.ttf";

    private static readonly Lazy<TrueTypePdfFont> LazyDefault = new(LoadEmbeddedFont);

    public static TrueTypePdfFont Default => LazyDefault.Value;

    public byte[] RawFontBytes { get; }
    public byte[] CompressedFontBytes { get; }
    public string PostScriptName { get; }
    public int UnitsPerEm { get; }
    public short Ascent { get; }
    public short Descent { get; }
    public short XMin { get; }
    public short YMin { get; }
    public short XMax { get; }
    public short YMax { get; }

    private readonly Dictionary<int, ushort> _codePointToGid;
    private readonly ushort[] _advanceWidths;
    private readonly ushort _lastAdvanceWidth;

    private TrueTypePdfFont(
        byte[] rawFontBytes,
        string postScriptName,
        int unitsPerEm,
        short ascent,
        short descent,
        short xMin,
        short yMin,
        short xMax,
        short yMax,
        Dictionary<int, ushort> codePointToGid,
        ushort[] advanceWidths)
    {
        RawFontBytes = rawFontBytes;
        CompressedFontBytes = CompressZlib(rawFontBytes);
        PostScriptName = postScriptName;
        UnitsPerEm = unitsPerEm;
        Ascent = ascent;
        Descent = descent;
        XMin = xMin;
        YMin = yMin;
        XMax = xMax;
        YMax = yMax;
        _codePointToGid = codePointToGid;
        _advanceWidths = advanceWidths;
        _lastAdvanceWidth = advanceWidths.Length > 0 ? advanceWidths[^1] : (ushort)(unitsPerEm / 2);
    }

    public ushort GetGlyphId(int codePoint)
        => _codePointToGid.TryGetValue(codePoint, out var gid) ? gid : (ushort)0;

    public int GetWidth1000(ushort gid)
    {
        var raw = gid < _advanceWidths.Length ? _advanceWidths[gid] : _lastAdvanceWidth;
        return (int)Math.Round(raw * 1000.0 / UnitsPerEm);
    }

    /// <summary>
    /// Normalizes text to NFC and replaces common symbols absent from BeVietnamPro-Regular
    /// (such as arrows and checkmarks) with clean ASCII equivalents so PDF output never
    /// renders .notdef tofu boxes or detached combining marks.
    /// </summary>
    public static string PrepareText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var normalized = text.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case 0x2192: sb.Append("->"); break;   // →
                case 0x2190: sb.Append("<-"); break;   // ←
                case 0x2194: sb.Append("<->"); break;  // ↔
                case 0x2191: sb.Append('^'); break;    // ↑
                case 0x2193: sb.Append('v'); break;    // ↓
                case 0x2197: sb.Append("->"); break;   // ↗
                case 0x2199: sb.Append("<-"); break;   // ↙
                case 0x21B3: sb.Append("->"); break;   // ↳
                case 0x2713: sb.Append("[x]"); break;  // ✓
                case 0x2715: sb.Append("[ ]"); break;  // ✕
                case 0x2605: sb.Append('*'); break;    // ★
                case 0x00A0: sb.Append(' '); break;    // NBSP
                default:
                    if (rune.Value < 0x20 || rune.Value > 0xFFFF)
                        sb.Append(' ');
                    else
                        sb.Append(rune);
                    break;
            }
        }
        return sb.ToString();
    }

    public double MeasureWidthPt(string text, double fontSizePt)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var prepared = PrepareText(text);
        var fallbackGid = GetGlyphId('?');
        double total1000 = 0;
        foreach (var rune in prepared.EnumerateRunes())
        {
            var gid = GetGlyphId(rune.Value);
            if (gid == 0) gid = fallbackGid;
            total1000 += GetWidth1000(gid);
        }
        return total1000 * fontSizePt / 1000.0;
    }

    public string TruncateToWidth(string text, double fontSizePt, double maxWidthPt)
    {
        var prepared = PrepareText(text);
        if (MeasureWidthPt(prepared, fontSizePt) <= maxWidthPt)
            return prepared;

        var ellipsisWidth = MeasureWidthPt("...", fontSizePt);
        var budget = Math.Max(0, maxWidthPt - ellipsisWidth);
        var fallbackGid = GetGlyphId('?');
        var sb = new StringBuilder(prepared.Length);
        double usedPt = 0;
        foreach (var rune in prepared.EnumerateRunes())
        {
            var gid = GetGlyphId(rune.Value);
            if (gid == 0) gid = fallbackGid;
            var w = GetWidth1000(gid) * fontSizePt / 1000.0;
            if (usedPt + w > budget) break;
            sb.Append(rune);
            usedPt += w;
        }
        return sb.ToString().TrimEnd() + "...";
    }

    /// <summary>
    /// Encodes a Unicode string into a PDF Identity-H hex glyph string (<c>&lt;GGGG...&gt;</c>)
    /// while recording every used GID -&gt; Unicode code point mapping for /W and /ToUnicode.
    /// </summary>
    public string EncodeHexText(string text, SortedDictionary<ushort, int> usedGlyphs)
    {
        var prepared = PrepareText(text);
        var fallbackGid = GetGlyphId('?');
        var sb = new StringBuilder(prepared.Length * 4 + 2);
        sb.Append('<');
        foreach (var rune in prepared.EnumerateRunes())
        {
            var cp = rune.Value;
            if (cp < 0x20 || cp > 0xFFFF)
                cp = 0x20;
            var gid = GetGlyphId(cp);
            if (gid == 0)
            {
                gid = fallbackGid;
                cp = '?';
            }
            if (gid != 0 && !usedGlyphs.ContainsKey(gid))
                usedGlyphs[gid] = cp;
            sb.Append(gid.ToString("X4"));
        }
        sb.Append('>');
        return sb.ToString();
    }

    public string BuildWidthsArray(SortedDictionary<ushort, int> usedGlyphs)
    {
        if (usedGlyphs.Count == 0)
            return "[]";

        var sb = new StringBuilder();
        sb.Append('[');
        foreach (var gid in usedGlyphs.Keys)
        {
            sb.Append(gid);
            sb.Append(" [");
            sb.Append(GetWidth1000(gid));
            sb.Append("] ");
        }
        sb.Append(']');
        return sb.ToString();
    }

    public string BuildToUnicodeCMap(SortedDictionary<ushort, int> usedGlyphs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("/CIDInit /ProcSet findresource begin");
        sb.AppendLine("12 dict begin");
        sb.AppendLine("begincmap");
        sb.AppendLine("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def");
        sb.AppendLine("/CMapName /Adobe-Identity-UCS def");
        sb.AppendLine("/CMapType 2 def");
        sb.AppendLine("1 begincodespacerange");
        sb.AppendLine("<0000> <FFFF>");
        sb.AppendLine("endcodespacerange");

        var entries = usedGlyphs.ToList();
        for (var i = 0; i < entries.Count; i += 100)
        {
            var batchCount = Math.Min(100, entries.Count - i);
            sb.AppendLine($"{batchCount} beginbfchar");
            for (var j = 0; j < batchCount; j++)
            {
                var (gid, cp) = entries[i + j];
                sb.Append('<').Append(gid.ToString("X4")).Append("> <").Append(cp.ToString("X4")).AppendLine(">");
            }
            sb.AppendLine("endbfchar");
        }

        sb.AppendLine("endcmap");
        sb.AppendLine("CMapName currentdict /CMap defineresource pop");
        sb.AppendLine("end");
        sb.AppendLine("end");
        return sb.ToString();
    }

    public int ScaleTo1000(int value) => (int)Math.Round(value * 1000.0 / UnitsPerEm);

    private static TrueTypePdfFont LoadEmbeddedFont()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded TrueType font '{EmbeddedResourceName}' was not found.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Parse(ms.ToArray(), "BeVietnamPro-Regular");
    }

    private static TrueTypePdfFont Parse(byte[] data, string postScriptName)
    {
        var span = data.AsSpan();
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2));
        var tables = new Dictionary<string, (int Offset, int Length)>(numTables, StringComparer.Ordinal);
        for (var i = 0; i < numTables; i++)
        {
            var entry = 12 + i * 16;
            var tag = Encoding.ASCII.GetString(span.Slice(entry, 4));
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(span.Slice(entry + 8, 4));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(span.Slice(entry + 12, 4));
            tables[tag] = (offset, length);
        }

        // head table
        var headOff = tables["head"].Offset;
        var unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(headOff + 18, 2));
        var xMin = BinaryPrimitives.ReadInt16BigEndian(span.Slice(headOff + 36, 2));
        var yMin = BinaryPrimitives.ReadInt16BigEndian(span.Slice(headOff + 38, 2));
        var xMax = BinaryPrimitives.ReadInt16BigEndian(span.Slice(headOff + 40, 2));
        var yMax = BinaryPrimitives.ReadInt16BigEndian(span.Slice(headOff + 42, 2));

        // hhea table
        var hheaOff = tables["hhea"].Offset;
        var ascent = BinaryPrimitives.ReadInt16BigEndian(span.Slice(hheaOff + 4, 2));
        var descent = BinaryPrimitives.ReadInt16BigEndian(span.Slice(hheaOff + 6, 2));
        var numberOfHMetrics = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(hheaOff + 34, 2));

        // hmtx table
        var hmtxOff = tables["hmtx"].Offset;
        var advanceWidths = new ushort[numberOfHMetrics];
        for (var i = 0; i < numberOfHMetrics; i++)
        {
            advanceWidths[i] = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(hmtxOff + i * 4, 2));
        }

        // cmap table (prefer Windows Unicode BMP format 4 or full Unicode format 12)
        var codePointToGid = ParseCmap(span, tables["cmap"].Offset);

        return new TrueTypePdfFont(
            data,
            postScriptName,
            unitsPerEm,
            ascent,
            descent,
            xMin,
            yMin,
            xMax,
            yMax,
            codePointToGid,
            advanceWidths);
    }

    private static Dictionary<int, ushort> ParseCmap(ReadOnlySpan<byte> span, int cmapOff)
    {
        var numSubtables = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(cmapOff + 2, 2));
        var map = new Dictionary<int, ushort>(1024);

        int? format4Offset = null;
        int? format12Offset = null;

        for (var i = 0; i < numSubtables; i++)
        {
            var rec = cmapOff + 4 + i * 8;
            var platformId = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(rec, 2));
            var encodingId = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(rec + 2, 2));
            var subtableOff = cmapOff + (int)BinaryPrimitives.ReadUInt32BigEndian(span.Slice(rec + 4, 4));
            var format = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(subtableOff, 2));

            if (format == 12 && (platformId == 3 || platformId == 0))
                format12Offset ??= subtableOff;
            else if (format == 4 && ((platformId == 3 && encodingId == 1) || platformId == 0))
                format4Offset ??= subtableOff;
        }

        if (format12Offset.HasValue)
        {
            var off = format12Offset.Value;
            var numGroups = (int)BinaryPrimitives.ReadUInt32BigEndian(span.Slice(off + 12, 4));
            for (var g = 0; g < numGroups; g++)
            {
                var gOff = off + 16 + g * 12;
                var startChar = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(gOff, 4));
                var endChar = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(gOff + 4, 4));
                var startGlyph = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(gOff + 8, 4));
                for (var c = startChar; c <= endChar && c <= 0xFFFF; c++)
                {
                    var gid = startGlyph + (c - startChar);
                    if (gid <= ushort.MaxValue)
                        map[(int)c] = (ushort)gid;
                }
            }
            return map;
        }

        if (format4Offset.HasValue)
        {
            var off = format4Offset.Value;
            var segCount = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(off + 6, 2)) / 2;
            var endCodesOff = off + 14;
            var startCodesOff = endCodesOff + segCount * 2 + 2;
            var idDeltasOff = startCodesOff + segCount * 2;
            var idRangeOffsetsOff = idDeltasOff + segCount * 2;

            for (var s = 0; s < segCount; s++)
            {
                var endCode = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(endCodesOff + s * 2, 2));
                var startCode = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(startCodesOff + s * 2, 2));
                var idDelta = BinaryPrimitives.ReadInt16BigEndian(span.Slice(idDeltasOff + s * 2, 2));
                var idRangeOffsetPos = idRangeOffsetsOff + s * 2;
                var idRangeOffset = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(idRangeOffsetPos, 2));

                if (startCode == 0xFFFF && endCode == 0xFFFF)
                    break;

                for (var c = startCode; c <= endCode; c++)
                {
                    ushort gid;
                    if (idRangeOffset == 0)
                    {
                        gid = (ushort)((c + idDelta) & 0xFFFF);
                    }
                    else
                    {
                        var glyphIndexPos = idRangeOffsetPos + idRangeOffset + (c - startCode) * 2;
                        var rawGid = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(glyphIndexPos, 2));
                        gid = rawGid == 0 ? (ushort)0 : (ushort)((rawGid + idDelta) & 0xFFFF);
                    }

                    if (gid != 0)
                        map[c] = gid;
                }
            }
        }

        return map;
    }

    private static byte[] CompressZlib(byte[] input)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(input, 0, input.Length);
        }
        return output.ToArray();
    }
}
