using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using GodForge.Application.Features.Media;
using SkiaSharp;

namespace GodForge.Infrastructure.Media;

public sealed record VerifiedMediaSignature(
    string MediaKind, // image | svg | audio | unsupported
    string VerifiedMimeType,
    bool IsRasterImage,
    bool IsSvg,
    bool IsAudio);

public sealed record SafeImageIdentity(
    int Width,
    int Height,
    bool HasAlpha,
    string VerifiedMimeType);

public sealed record GeneratedThumbnailResult(
    byte[] Bytes,
    string ContentType,
    string Extension,
    int SourceWidth,
    int SourceHeight,
    int OutputWidth,
    int OutputHeight,
    bool UsedNearestNeighbor);

/// <summary>
/// Hardened media inspection, safe thumbnail generation, SVG sanitization,
/// and pixel-level comparison engine with strict decompression-bomb guards
/// and bounded decoding concurrency.
/// </summary>
public sealed class MediaPreviewProcessor
{
    private static readonly SemaphoreSlim DecodeGate = new(Math.Clamp(Environment.ProcessorCount, 2, 4));
    private static readonly TimeSpan DecodeTimeout = TimeSpan.FromSeconds(10);

    private static readonly HashSet<string> BlockedSvgElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "foreignobject", "iframe", "object", "embed", "audio", "video",
        "applet", "base", "form", "input", "link", "meta", "animate", "animatemotion",
        "animatetransform", "set", "handler", "listener"
    };

    private static readonly Regex UnsafeCssUrlRegex = new(
        @"url\s*\(\s*['""]?\s*(?!#)[^)]+\)|expression\s*\(|@import|javascript:",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Verifies actual binary magic bytes — never classifies an arbitrary file as media
    /// based solely on its filename extension.
    /// </summary>
    public static VerifiedMediaSignature DetectSignature(ReadOnlySpan<byte> bytes, string? fileNameHint = null)
    {
        if (bytes.Length < 4)
            return new VerifiedMediaSignature("unsupported", "application/octet-stream", false, false, false);

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return new VerifiedMediaSignature("image", "image/png", true, false, false);

        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return new VerifiedMediaSignature("image", "image/jpeg", true, false, false);

        // GIF: GIF87a or GIF89a
        if (bytes.Length >= 6 &&
            bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8' &&
            (bytes[4] == '7' || bytes[4] == '9') && bytes[5] == 'a')
            return new VerifiedMediaSignature("image", "image/gif", true, false, false);

        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 &&
            bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return new VerifiedMediaSignature("image", "image/webp", true, false, false);

        // BMP: BM + plausible file size header
        if (bytes.Length >= 26 && bytes[0] == 'B' && bytes[1] == 'M')
            return new VerifiedMediaSignature("image", "image/bmp", true, false, false);

        // Audio: WAV (RIFF....WAVE)
        if (bytes.Length >= 12 &&
            bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'A' && bytes[10] == 'V' && bytes[11] == 'E')
            return new VerifiedMediaSignature("audio", "audio/wav", false, false, true);

        // Audio: OGG (OggS)
        if (bytes[0] == 'O' && bytes[1] == 'g' && bytes[2] == 'g' && bytes[3] == 'S')
            return new VerifiedMediaSignature("audio", "audio/ogg", false, false, true);

        // Audio: FLAC (fLaC)
        if (bytes[0] == 'f' && bytes[1] == 'L' && bytes[2] == 'a' && bytes[3] == 'C')
            return new VerifiedMediaSignature("audio", "audio/flac", false, false, true);

        // Audio: MP3 (ID3 tag or MPEG frame sync)
        if ((bytes[0] == 'I' && bytes[1] == 'D' && bytes[2] == '3') ||
            (bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0 && (fileNameHint ?? "").EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)))
            return new VerifiedMediaSignature("audio", "audio/mpeg", false, false, true);

        // SVG: text starting with optional UTF-8 BOM/whitespace + <svg or <?xml ... <svg
        if (LooksLikeSvg(bytes))
            return new VerifiedMediaSignature("svg", "image/svg+xml", false, true, false);

        return new VerifiedMediaSignature("unsupported", "application/octet-stream", false, false, false);
    }

    /// <summary>
    /// Header-only identification via SKCodec BEFORE allocating any pixel buffer.
    /// Rejects decompression bombs exceeding dimension or total pixel budgets.
    /// </summary>
    public static SafeImageIdentity? IdentifyRasterSafely(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MediaPreviewLimits.MaxInputBytes)
            return null;

        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null)
                return null;

            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0)
                return null;
            if (info.Width > MediaPreviewLimits.MaxImageDimension || info.Height > MediaPreviewLimits.MaxImageDimension)
                throw new InvalidOperationException("IMAGE_DIMENSIONS_EXCEEDED");
            if ((long)info.Width * info.Height > MediaPreviewLimits.MaxPixelCount)
                throw new InvalidOperationException("IMAGE_PIXEL_BUDGET_EXCEEDED");

            var hasAlpha = info.AlphaType != SKAlphaType.Opaque;
            var sig = DetectSignature(bytes);
            return new SafeImageIdentity(info.Width, info.Height, hasAlpha, sig.VerifiedMimeType);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes and resizes a verified raster image under bounded concurrency, memory caps,
    /// and processing timeout using SkiaSharp. Preserves aspect ratio, transparency, and pixel-art crispness.
    /// </summary>
    public async Task<GeneratedThumbnailResult> GenerateThumbnailAsync(
        byte[] sourceBytes,
        int targetSize,
        bool preferPixelArt,
        CancellationToken ct)
    {
        if (sourceBytes.Length == 0 || sourceBytes.Length > MediaPreviewLimits.MaxInputBytes)
            throw new InvalidOperationException("MEDIA_INPUT_TOO_LARGE");

        // Header-only pre-check before acquiring decode semaphore!
        var identity = IdentifyRasterSafely(sourceBytes)
            ?? throw new InvalidOperationException("MEDIA_DECODE_FAILED");

        var clampedSize = MediaPreviewLimits.NormalizeSize(targetSize);
        var useNearest = preferPixelArt || (identity.Width <= 256 && identity.Height <= 256);

        await DecodeGate.WaitAsync(ct);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DecodeTimeout);

            return await Task.Run(() =>
            {
                timeoutCts.Token.ThrowIfCancellationRequested();

                using var srcData = SKData.CreateCopy(sourceBytes);
                using var codec = SKCodec.Create(srcData)
                    ?? throw new InvalidOperationException("MEDIA_DECODE_FAILED");

                var srcW = codec.Info.Width;
                var srcH = codec.Info.Height;
                if (srcW <= 0 || srcH <= 0 ||
                    srcW > MediaPreviewLimits.MaxImageDimension || srcH > MediaPreviewLimits.MaxImageDimension ||
                    (long)srcW * srcH > MediaPreviewLimits.MaxPixelCount)
                {
                    throw new InvalidOperationException("IMAGE_PIXEL_BUDGET_EXCEEDED");
                }

                var decodeInfo = new SKImageInfo(srcW, srcH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using var decoded = new SKBitmap(decodeInfo);
                var codecResult = codec.GetPixels(decodeInfo, decoded.GetPixels());
                if (codecResult is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                    throw new InvalidOperationException("MEDIA_DECODE_FAILED");

                int outW = srcW;
                int outH = srcH;
                if (srcW > clampedSize || srcH > clampedSize)
                {
                    var scale = Math.Min((double)clampedSize / srcW, (double)clampedSize / srcH);
                    outW = Math.Max(1, (int)Math.Round(srcW * scale));
                    outH = Math.Max(1, (int)Math.Round(srcH * scale));
                }

                SKBitmap targetBitmap = decoded;
                SKBitmap? resized = null;
                try
                {
                    if (outW != srcW || outH != srcH)
                    {
                        var targetInfo = new SKImageInfo(outW, outH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                        var sampling = useNearest
                            ? new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None)
                            : new SKSamplingOptions(SKCubicResampler.Mitchell);
                        resized = decoded.Resize(targetInfo, sampling)
                            ?? throw new InvalidOperationException("MEDIA_RESIZE_FAILED");
                        targetBitmap = resized;
                    }

                    timeoutCts.Token.ThrowIfCancellationRequested();

                    using var skImage = SKImage.FromBitmap(targetBitmap);
                    using var encoded = skImage.Encode(SKEncodedImageFormat.Png, 90)
                        ?? throw new InvalidOperationException("MEDIA_ENCODE_FAILED");

                    return new GeneratedThumbnailResult(
                        encoded.ToArray(),
                        "image/png",
                        "png",
                        srcW,
                        srcH,
                        targetBitmap.Width,
                        targetBitmap.Height,
                        useNearest);
                }
                finally
                {
                    resized?.Dispose();
                }
            }, timeoutCts.Token);
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    /// <summary>
    /// Strictly sanitizes an SVG document: prohibits DTD/XXE, removes scripts, event handlers,
    /// foreignObject, animation elements, and all external references/network URLs.
    /// </summary>
    public static (byte[] SanitizedBytes, int? Width, int? Height) SanitizeSvg(byte[] rawBytes)
    {
        if (rawBytes.Length == 0 || rawBytes.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("SVG_TOO_LARGE");

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = 2 * 1024 * 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };

        XDocument doc;
        using (var ms = new MemoryStream(rawBytes))
        using (var reader = XmlReader.Create(ms, settings))
        {
            doc = XDocument.Load(reader, LoadOptions.None);
        }

        if (doc.Root is null || !string.Equals(doc.Root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("SVG_INVALID_ROOT");

        SanitizeSvgElement(doc.Root);

        int? width = TryParseSvgDimension(doc.Root.Attribute("width")?.Value);
        int? height = TryParseSvgDimension(doc.Root.Attribute("height")?.Value);
        if ((!width.HasValue || !height.HasValue) && doc.Root.Attribute("viewBox")?.Value is { } vb)
        {
            var parts = vb.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 &&
                double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var vw) &&
                double.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var vh) &&
                vw > 0 && vh > 0)
            {
                width ??= (int)Math.Round(vw);
                height ??= (int)Math.Round(vh);
            }
        }

        using var outMs = new MemoryStream();
        using (var writer = XmlWriter.Create(outMs, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = false
        }))
        {
            doc.Save(writer);
        }

        return (outMs.ToArray(), width, height);
    }

    /// <summary>
    /// Compares decoded RGBA pixels of two raster images to determine true visual equivalence
    /// independent of container/compression differences.
    /// </summary>
    public async Task<bool?> ArePixelsIdenticalAsync(byte[] baseBytes, byte[] headBytes, CancellationToken ct)
    {
        var baseId = IdentifyRasterSafely(baseBytes);
        var headId = IdentifyRasterSafely(headBytes);
        if (baseId is null || headId is null) return null;
        if (baseId.Width != headId.Width || baseId.Height != headId.Height) return false;

        await DecodeGate.WaitAsync(ct);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DecodeTimeout);

            return await Task.Run<bool?>(() =>
            {
                using var dataA = SKData.CreateCopy(baseBytes);
                using var dataB = SKData.CreateCopy(headBytes);
                using var codecA = SKCodec.Create(dataA);
                using var codecB = SKCodec.Create(dataB);
                if (codecA is null || codecB is null) return null;
                if (codecA.Info.Width != codecB.Info.Width || codecA.Info.Height != codecB.Info.Height) return false;

                var info = new SKImageInfo(codecA.Info.Width, codecA.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using var bmpA = new SKBitmap(info);
                using var bmpB = new SKBitmap(info);
                if (codecA.GetPixels(info, bmpA.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
                if (codecB.GetPixels(info, bmpB.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;

                timeoutCts.Token.ThrowIfCancellationRequested();
                return bmpA.GetPixelSpan().SequenceEqual(bmpB.GetPixelSpan());
            }, timeoutCts.Token);
        }
        catch
        {
            return null;
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    private static void SanitizeSvgElement(XElement element)
    {
        foreach (var child in element.Elements().ToList())
        {
            if (BlockedSvgElements.Contains(child.Name.LocalName))
            {
                child.Remove();
                continue;
            }
            SanitizeSvgElement(child);
        }

        foreach (var attr in element.Attributes().ToList())
        {
            var localName = attr.Name.LocalName;
            var val = attr.Value.Trim();

            // Strip all event handlers (onload, onclick, onmouseover, etc.)
            if (localName.StartsWith("on", StringComparison.OrdinalIgnoreCase))
            {
                attr.Remove();
                continue;
            }

            // Strip any external href / src / xlink:href (allow only local fragment #id)
            if (localName.Equals("href", StringComparison.OrdinalIgnoreCase) ||
                localName.Equals("src", StringComparison.OrdinalIgnoreCase))
            {
                if (!val.StartsWith('#'))
                {
                    attr.Remove();
                    continue;
                }
            }

            // Strip unsafe style urls / javascript:
            if (localName.Equals("style", StringComparison.OrdinalIgnoreCase) && UnsafeCssUrlRegex.IsMatch(val))
            {
                attr.Remove();
                continue;
            }

            if (val.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
                val.Contains("data:text/html", StringComparison.OrdinalIgnoreCase))
            {
                attr.Remove();
            }
        }
    }

    private static bool LooksLikeSvg(ReadOnlySpan<byte> bytes)
    {
        var sampleLen = Math.Min(bytes.Length, 1024);
        var slice = bytes[..sampleLen];
        // Reject NUL bytes (binary)
        for (var i = 0; i < slice.Length; i++)
            if (slice[i] == 0) return false;

        var head = Encoding.UTF8.GetString(slice).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
               (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                head.Contains("<svg", StringComparison.OrdinalIgnoreCase));
    }

    private static int? TryParseSvgDimension(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim().Replace("px", "", StringComparison.OrdinalIgnoreCase).Trim();
        return double.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0
            ? (int)Math.Round(d)
            : null;
    }
}
