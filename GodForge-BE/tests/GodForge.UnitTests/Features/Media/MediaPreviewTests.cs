using System.Text;
using GodForge.Infrastructure.Media;
using SkiaSharp;

namespace GodForge.UnitTests.Features.Media;

public sealed class MediaPreviewTests
{
    private static byte[] CreateRasterImage(int width, int height, SKColor fill, SKEncodedImageFormat format, int quality = 100)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(fill);
            using var paint = new SKPaint { Color = new SKColor(255, 255, 255, 180) };
            canvas.DrawRect(new SKRect(0, 0, Math.Max(1, width / 2f), Math.Max(1, height / 2f)), paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    [Fact]
    public void DetectSignature_IdentifiesRealMagicBytes_AndRejectsSpoofedExtensions()
    {
        var png = CreateRasterImage(16, 16, SKColors.CornflowerBlue, SKEncodedImageFormat.Png);
        var jpeg = CreateRasterImage(16, 16, SKColors.DarkOrange, SKEncodedImageFormat.Jpeg, 85);
        var webp = CreateRasterImage(16, 16, SKColors.MediumSeaGreen, SKEncodedImageFormat.Webp, 85);
        var spoofedText = Encoding.UTF8.GetBytes("this is plain text pretending to be png");
        var spoofedExe = new byte[] { (byte)'M', (byte)'Z', 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 };

        Assert.Equal("image/png", MediaPreviewProcessor.DetectSignature(png, "sprite.png").VerifiedMimeType);
        Assert.Equal("image/jpeg", MediaPreviewProcessor.DetectSignature(jpeg, "bg.jpg").VerifiedMimeType);
        Assert.Equal("image/webp", MediaPreviewProcessor.DetectSignature(webp, "tile.webp").VerifiedMimeType);

        Assert.Equal("unsupported", MediaPreviewProcessor.DetectSignature(spoofedText, "fake.png").MediaKind);
        Assert.Equal("unsupported", MediaPreviewProcessor.DetectSignature(spoofedExe, "malware.png").MediaKind);
    }

    [Fact]
    public void IdentifyRasterSafely_RejectsOversizedDecompressionBombBeforeAllocation()
    {
        // Construct a minimal PNG header (IHDR) claiming 20000 x 20000 pixels (~400MP > 32MP cap)
        var pngHeaderBomb = new byte[]
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, // PNG signature
            0x00, 0x00, 0x00, 0x0D,                         // IHDR length = 13
            0x49, 0x48, 0x44, 0x52,                         // "IHDR"
            0x00, 0x00, 0x4E, 0x20,                         // Width = 20000
            0x00, 0x00, 0x4E, 0x20,                         // Height = 20000
            0x08, 0x06, 0x00, 0x00, 0x00,                   // 8-bit RGBA
            0x00, 0x00, 0x00, 0x00                          // CRC placeholder
        };

        try
        {
            var identity = MediaPreviewProcessor.IdentifyRasterSafely(pngHeaderBomb);
            Assert.Null(identity);
        }
        catch (InvalidOperationException ex)
        {
            Assert.Equal("IMAGE_PIXEL_BUDGET_EXCEEDED", ex.Message);
        }
    }

    [Fact]
    public async Task GenerateThumbnailAsync_PreservesAspectRatioAndNearestNeighborForPixelArt()
    {
        var processor = new MediaPreviewProcessor();
        var wideSprite = CreateRasterImage(640, 320, new SKColor(20, 120, 220, 200), SKEncodedImageFormat.Png);

        var smoothThumb = await processor.GenerateThumbnailAsync(wideSprite, 256, preferPixelArt: false, CancellationToken.None);
        Assert.NotNull(smoothThumb);
        Assert.Equal("image/png", smoothThumb.ContentType);
        Assert.Equal(256, smoothThumb.OutputWidth);
        Assert.Equal(128, smoothThumb.OutputHeight);
        Assert.False(smoothThumb.UsedNearestNeighbor);

        var tinyPixelArt = CreateRasterImage(16, 16, SKColors.LimeGreen, SKEncodedImageFormat.Png);
        var crispThumb = await processor.GenerateThumbnailAsync(tinyPixelArt, 128, preferPixelArt: true, CancellationToken.None);
        Assert.NotNull(crispThumb);
        Assert.Equal(16, crispThumb.OutputWidth); // Does not artificially bloat tiny sprite server-side
        Assert.True(crispThumb.UsedNearestNeighbor);
    }

    [Fact]
    public void SanitizeSvg_StripsScriptsEventHandlersForeignObjectExternalUrlsAndBlocksDtd()
    {
        const string hostileSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" onload="alert(1)">
              <script>alert('xss')</script>
              <foreignObject width="64" height="64"><body xmlns="http://www.w3.org/1999/xhtml"><img src="https://evil.test/track"/></body></foreignObject>
              <a href="javascript:alert(2)"><rect width="32" height="32" fill="red" onclick="steal()" style="background:url(https://evil.test/a.png)" /></a>
              <image href="https://evil.test/exfil.png" width="10" height="10" />
            </svg>
            """;

        var (sanitizedBytes, width, height) = MediaPreviewProcessor.SanitizeSvg(Encoding.UTF8.GetBytes(hostileSvg));
        Assert.Equal(64, width);
        Assert.Equal(64, height);
        var sanitized = Encoding.UTF8.GetString(sanitizedBytes);

        Assert.DoesNotContain("<script", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("foreignObject", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://evil.test", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<rect", sanitized, StringComparison.OrdinalIgnoreCase);

        const string xxeSvg = """
            <?xml version="1.0"?>
            <!DOCTYPE svg [ <!ENTITY xxe SYSTEM "file:///etc/passwd"> ]>
            <svg xmlns="http://www.w3.org/2000/svg"><text>&xxe;</text></svg>
            """;
        Assert.ThrowsAny<Exception>(() => MediaPreviewProcessor.SanitizeSvg(Encoding.UTF8.GetBytes(xxeSvg)));
    }

    [Fact]
    public async Task ArePixelsIdenticalAsync_DetectsReencodedSamePixelsAndSinglePixelDiff()
    {
        var processor = new MediaPreviewProcessor();
        // Same RGBA content encoded as PNG vs lossless WebP -> different file bytes & SHA-256, identical RGBA pixels!
        var png = CreateRasterImage(32, 32, new SKColor(40, 80, 120, 255), SKEncodedImageFormat.Png);
        var webpLossless = CreateRasterImage(32, 32, new SKColor(40, 80, 120, 255), SKEncodedImageFormat.Webp, 100);
        var modifiedPng = CreateRasterImage(32, 32, new SKColor(41, 80, 120, 255), SKEncodedImageFormat.Png);

        Assert.NotEqual(png, webpLossless);
        Assert.True(await processor.ArePixelsIdenticalAsync(png, webpLossless, CancellationToken.None));
        Assert.False(await processor.ArePixelsIdenticalAsync(png, modifiedPng, CancellationToken.None));
    }

    [Fact]
    public void GodotMediaMetadataParser_ParsesImportSpriteFramesTileSetAndSprite2DStatically()
    {
        const string importText = """
            [remap]
            importer="texture"
            type="CompressedTexture2D"
            uid="uid://abc123hero"

            [params]
            compress/mode=0
            mipmaps/generate=false
            detect_3d/compress_to=0
            """;

        var importInfo = GodotMediaMetadataParser.ParseImportFile(importText);
        Assert.NotNull(importInfo);
        Assert.Equal("texture", importInfo!.Importer);
        Assert.Equal("uid://abc123hero", importInfo.Uid);
        Assert.Equal("false", importInfo.Params["mipmaps/generate"]);

        const string spriteFramesTres = """
            [gd_resource type="SpriteFrames" load_steps=4 format=3]

            [ext_resource type="Texture2D" path="res://assets/sprites/hero_sheet.png" id="1_hero"]

            [sub_resource type="AtlasTexture" id="AtlasTexture_1"]
            atlas = ExtResource("1_hero")
            region = Rect2(0, 0, 32, 32)

            [sub_resource type="AtlasTexture" id="AtlasTexture_2"]
            atlas = ExtResource("1_hero")
            region = Rect2(32, 0, 32, 32)

            [resource]
            animations = [{
            "frames": [{
            "duration": 1.0,
            "texture": SubResource("AtlasTexture_1")
            }, {
            "duration": 1.5,
            "texture": SubResource("AtlasTexture_2")
            }],
            "loop": true,
            "name": &"run",
            "speed": 10.0
            }]
            """;

        var (anims, _) = GodotMediaMetadataParser.ParseResourceReferences(
            "assets/sprites/hero.tres",
            spriteFramesTres,
            "assets/sprites/hero_sheet.png");

        var run = Assert.Single(anims);
        Assert.Equal("run", run.Name);
        Assert.Equal(10.0, run.Fps);
        Assert.True(run.Loop);
        Assert.Equal(2, run.Frames.Count);
        Assert.Equal(0, run.Frames[0].X);
        Assert.Equal(32, run.Frames[1].X);
        Assert.Equal(1.5, run.Frames[1].Duration);

        const string tileSetTres = """
            [gd_resource type="TileSet" load_steps=3 format=3]

            [ext_resource type="Texture2D" path="res://assets/tiles/terrain.png" id="1_terr"]

            [sub_resource type="TileSetAtlasSource" id="TileSetAtlasSource_1"]
            texture = ExtResource("1_terr")
            margins = Vector2i(2, 2)
            separation = Vector2i(1, 1)
            texture_region_size = Vector2i(16, 16)
            0:0/0 = 0
            1:0/0 = 0
            2:1/0 = 0
            """;

        var (_, atlases) = GodotMediaMetadataParser.ParseResourceReferences(
            "assets/tiles/terrain.tres",
            tileSetTres,
            "assets/tiles/terrain.png");

        var atlas = Assert.Single(atlases);
        Assert.Equal(16, atlas.TileWidth);
        Assert.Equal(16, atlas.TileHeight);
        Assert.Equal(2, atlas.MarginX);
        Assert.Equal(1, atlas.SeparationX);
        Assert.Contains("0:0", atlas.TileCoords);
        Assert.Contains("2:1", atlas.TileCoords);

        const string spritePropsJson = """{"hframes": 8, "vframes": 2, "region_rect": "Rect2(0, 0, 256, 64)"}""";
        var hint = GodotMediaMetadataParser.TryParseSpriteNodeProperties("scenes/hero.tscn", spritePropsJson);
        Assert.NotNull(hint);
        Assert.Equal(8, hint!.HFrames);
        Assert.Equal(2, hint.VFrames);
        Assert.Equal(256, hint.RegionWidth);
        Assert.Equal(64, hint.RegionHeight);
    }
}
