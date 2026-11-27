using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GodForge.Application.Features.Analysis.DTOs;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Common;
using GodForge.Infrastructure.Reports;
using Xunit;

namespace GodForge.UnitTests.Infrastructure.Reports;

public sealed class BilingualReportsAndFindingsTests
{
    private readonly DateTimeOffset _now = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DeterministicFindingLocalizer_TranslatesKnownRulesToVietnameseWhilePreservingEvidence()
    {
        var orphan = DeterministicFindingLocalizer.Localize(
            "GODOT_ORPHAN_ASSET",
            "assets/textures/unused.png",
            "Asset 'assets/textures/unused.png' is not referenced by any parsed scene, resource, or script.",
            "Remove unused assets.",
            OutputLocales.Vietnamese);

        Assert.Equal("Tài nguyên chưa được tham chiếu", orphan.RuleName);
        Assert.Contains("assets/textures/unused.png", orphan.Message);
        Assert.Contains("không được tham chiếu", orphan.Message);
        Assert.Contains("Asset Vault", orphan.Recommendation);

        var dup = DeterministicFindingLocalizer.Localize(
            "GODOT_DUPLICATE_ASSET",
            "assets/a.png",
            "Duplicate asset bytes detected across 2 paths (SHA-256 86309aab20b8): assets/a.png, assets/b.png.",
            null,
            OutputLocales.Vietnamese);

        Assert.Contains("86309aab20b8", dup.Message);
        Assert.Contains("assets/a.png, assets/b.png", dup.Message);
        Assert.Contains("trùng lặp", dup.Message);

        // Unknown rule code preserves raw technical message without corruption
        var unknown = DeterministicFindingLocalizer.Localize(
            "GODOT_CUSTOM_RULE",
            "scripts/boss.gd",
            "Raw custom diagnostic payload res://scripts/boss.gd:42",
            "Inspect manually.",
            OutputLocales.Vietnamese);
        Assert.Equal("Raw custom diagnostic payload res://scripts/boss.gd:42", unknown.Message);
    }

    [Fact]
    public void SimplePdfReportBuilder_VietnamesePdf_EmbedsUnicodeTrueTypeFontAndDecodesDiacriticsViaToUnicode()
    {
        var builder = new SimplePdfReportBuilder();
        var health = CreateSampleHealth();
        var viAdvisory = new AiAdvisoryResponseDto(
            new AiAdvisoryDto(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), health.CommitSha,
                "gemini", "gemini-3.8-flash", "completed",
                "Tổng quan kiến trúc Godot 4.3 ổn định; nên hợp nhất tài nguyên trùng lặp tại assets/icon.png.",
                _now, _now, "health-overview-v2", 400, 180, null, OutputLocales.Vietnamese, false),
            [
                new AiFindingDto(
                    Guid.NewGuid(), "asset", "warning",
                    "Hợp nhất tài nguyên trùng lặp",
                    "Hai tệp hình ảnh có cùng mã băm SHA-256 gây tăng dung lượng bản dựng.",
                    "Giữ lại một tệp chuẩn và cập nhật tham chiếu trong scene.",
                    0.9m, "[\"assets/icon.png\"]", "open", _now)
            ],
            RequestedLocale: OutputLocales.Vietnamese,
            MatchedRequestedLocale: true);

        var (bytes, contentType, ext, provenanceJson) = builder.BuildReport(
            "pdf",
            "GodForge Demo Studio",
            "Emberfall RPG",
            "http://localhost:13000/demo/emberfall.git",
            health,
            null,
            _now,
            viAdvisory,
            OutputLocales.Vietnamese);

        Assert.Equal("application/pdf", contentType);
        Assert.Equal("pdf", ext);

        var rawLatin1 = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-1.4", rawLatin1);
        Assert.Contains("%%EOF", rawLatin1);
        Assert.Contains("/Subtype /Type0", rawLatin1);
        Assert.Contains("/Subtype /CIDFontType2", rawLatin1);
        Assert.Contains("/Encoding /Identity-H", rawLatin1);
        Assert.Contains("/BaseFont /BeVietnamPro-Regular", rawLatin1);
        Assert.Contains("/FontFile2 ", rawLatin1);
        Assert.Contains("/ToUnicode ", rawLatin1);

        // Decode ToUnicode CMap + hex glyph streams to verify actual Vietnamese Unicode characters
        var decodedText = DecodePdfUnicodeText(rawLatin1);
        Assert.Contains("BÁO CÁO PHÂN TÍCH KỸ THUẬT GODFORGE", decodedText);
        Assert.Contains("Ngôn ngữ báo cáo", decodedText);
        Assert.Contains("Tiếng Việt (vi-VN)", decodedText);
        Assert.Contains("ĐIỂM CHẤT LƯỢNG TỔNG THỂ", decodedText);
        Assert.Contains("Tài nguyên chưa được tham chiếu", decodedText);
        Assert.Contains("Hợp nhất tài nguyên trùng lặp", decodedText);
        Assert.Contains("Trang 1 / 1", decodedText);

        using var prov = JsonDocument.Parse(provenanceJson);
        Assert.Equal("vi-VN", prov.RootElement.GetProperty("outputLocale").GetString());
        Assert.False(prov.RootElement.GetProperty("aiAdvisoryMissingForLocale").GetBoolean());
    }

    [Fact]
    public void SimplePdfReportBuilder_JsonAndCsv_KeepMachineReadableSchemaStableAcrossLocales()
    {
        var builder = new SimplePdfReportBuilder();
        var health = CreateSampleHealth();

        var (jsonBytes, _, _, _) = builder.BuildReport("json", "Demo", "Emberfall", null, health, null, _now, null, OutputLocales.Vietnamese, aiAdvisoryMissingForLocale: true);
        using var jsonDoc = JsonDocument.Parse(jsonBytes);
        Assert.Equal("vi-VN", jsonDoc.RootElement.GetProperty("provenance").GetProperty("outputLocale").GetString());
        Assert.True(jsonDoc.RootElement.GetProperty("provenance").GetProperty("aiAdvisoryMissingForLocale").GetBoolean());
        var firstLocFinding = jsonDoc.RootElement.GetProperty("localizedFindings")[0];
        Assert.Equal("GODOT_ORPHAN_ASSET", firstLocFinding.GetProperty("ruleCode").GetString());
        Assert.Equal("info", firstLocFinding.GetProperty("severity").GetString());
        Assert.Equal("Thông tin", firstLocFinding.GetProperty("severityLabel").GetString());

        var (csvBytes, _, _, _) = builder.BuildReport("csv", "Demo", "Emberfall", null, health, null, _now, null, OutputLocales.Vietnamese);
        var csv = Encoding.UTF8.GetString(csvBytes);
        Assert.Contains("Locale: vi-VN", csv);
        Assert.Contains("StableKey,RuleCode,Category,Severity,Status,Priority,FilePath,NodePath,Message,Recommendation", csv);
        Assert.Contains("\"GODOT_ORPHAN_ASSET\",\"asset\",\"info\"", csv);
        Assert.Contains("không được tham chiếu", csv);
    }

    private RevisionHealthDto CreateSampleHealth() => new(
        Guid.NewGuid(),
        new string('a', 40),
        98, 100, 100, 88, 100, 100,
        1, 0, 0, 1,
        "1.0.0", "1.0.0", "current-default-v1", "incremental",
        _now,
        [
            new HealthFindingItemDto(
                Guid.NewGuid(),
                "orphan-key-1",
                "GODOT_ORPHAN_ASSET",
                "asset",
                "info",
                "assets/textures/unused.png",
                null,
                "Asset 'assets/textures/unused.png' is not referenced by any parsed scene, resource, or script.",
                "Remove unused assets or connect them through a scene/resource or Asset Vault manifest.",
                false,
                "open",
                "medium",
                null,
                null,
                _now)
        ],
        3, 12, 85.4, null);

    private static string DecodePdfUnicodeText(string rawPdf)
    {
        var gidToChar = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(rawPdf, @"<([0-9A-Fa-f]{4})>\s+<([0-9A-Fa-f]{4})>"))
        {
            var cp = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            gidToChar[m.Groups[1].Value.ToUpperInvariant()] = (char)cp;
        }

        var sb = new StringBuilder();
        foreach (Match m in Regex.Matches(rawPdf, @"<([0-9A-Fa-f]{4,})>\s+Tj"))
        {
            var hex = m.Groups[1].Value;
            for (var i = 0; i + 4 <= hex.Length; i += 4)
            {
                var gid = hex.Substring(i, 4).ToUpperInvariant();
                if (gidToChar.TryGetValue(gid, out var ch))
                    sb.Append(ch);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
