using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Features.Analysis.DTOs;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Common;

namespace GodForge.Infrastructure.Reports;

/// <summary>
/// Generates deterministic multi-page technical reports in PDF 1.4, JSON, and CSV formats
/// with full version provenance, score breakdowns, revision diffs, optional matching-locale
/// AI provenance, pagination, and embedded Unicode TrueType font rendering for Vietnamese.
/// </summary>
public sealed class SimplePdfReportBuilder : IReportDocumentBuilder
{
    public (byte[] Bytes, string ContentType, string Extension, string ProvenanceJson) BuildReport(
        string format,
        string organizationName,
        string projectName,
        string? repositoryCloneUrl,
        RevisionHealthDto? health,
        RevisionComparisonDto? comparison,
        DateTimeOffset generatedAt,
        AiAdvisoryResponseDto? aiAdvisory = null,
        string outputLocale = OutputLocales.Default,
        bool aiAdvisoryMissingForLocale = false)
    {
        var locale = OutputLocales.NormalizeOrDefault(outputLocale);
        var isVi = string.Equals(locale, OutputLocales.Vietnamese, StringComparison.Ordinal);

        var aiProvenance = aiAdvisory?.Advisory is not null
            ? new
            {
                provider = aiAdvisory.Advisory.Provider,
                model = aiAdvisory.Advisory.Model,
                promptVersion = aiAdvisory.Advisory.PromptVersion,
                outputLocale = aiAdvisory.Advisory.OutputLocale,
                commitSha = aiAdvisory.Advisory.CommitSha,
                findingCount = aiAdvisory.Findings.Count
            }
            : null;

        var provenanceObj = new Dictionary<string, object?>
        {
            ["organizationName"] = organizationName,
            ["projectName"] = projectName,
            ["repository"] = repositoryCloneUrl,
            ["commitSha"] = health?.CommitSha ?? comparison?.HeadCommitSha,
            ["baseCommitSha"] = comparison?.BaseCommitSha,
            ["parserVersion"] = health?.ParserVersion ?? "1.0.0",
            ["ruleSetVersion"] = health?.RuleSetVersion ?? "1.0.0",
            ["analysisProfileKey"] = health?.AnalysisProfileKey ?? "current-default-v1",
            ["executionMode"] = health?.ExecutionMode ?? "full",
            ["outputLocale"] = locale,
            ["reparsedFileCount"] = health?.ReparsedFileCount,
            ["reusedFileCount"] = health?.ReusedFileCount,
            ["parseDurationMs"] = health?.ParseDurationMs,
            ["aiAdvisory"] = aiProvenance,
            ["aiAdvisoryMissingForLocale"] = aiAdvisoryMissingForLocale,
            ["generatedAt"] = generatedAt.ToString("O")
        };

        byte[] bytes;
        string contentType;
        string ext;

        if (format == "json")
        {
            var localizedFindings = (health?.Findings ?? []).Select(f =>
            {
                var loc = DeterministicFindingLocalizer.Localize(f.RuleCode, f.FilePath, f.Message, f.Recommendation, locale);
                return new
                {
                    stableFindingKey = f.StableFindingKey,
                    ruleCode = f.RuleCode,
                    ruleName = loc.RuleName,
                    severity = f.Severity,
                    severityLabel = DeterministicFindingLocalizer.LocalizeSeverity(f.Severity, locale),
                    category = f.Category,
                    categoryLabel = DeterministicFindingLocalizer.LocalizeCategory(f.Category, locale),
                    message = loc.Message,
                    recommendation = loc.Recommendation
                };
            }).ToList();

            var payload = JsonSerializer.Serialize(new
            {
                provenance = provenanceObj,
                health,
                localizedFindings,
                comparison,
                aiAdvisory = aiAdvisory?.Advisory is not null ? new { aiAdvisory.Advisory, aiAdvisory.Findings } : null
            }, new JsonSerializerOptions { WriteIndented = true });
            bytes = Encoding.UTF8.GetBytes(payload);
            contentType = "application/json";
            ext = "json";
        }
        else if (format == "csv")
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# GodForge Technical Report | Locale: {SanitizeCsvHeaderComment(locale)} | Org: {SanitizeCsvHeaderComment(organizationName)} | Project: {SanitizeCsvHeaderComment(projectName)} | Commit: {SanitizeCsvHeaderComment(provenanceObj["commitSha"]?.ToString() ?? "N/A")} | Mode: {SanitizeCsvHeaderComment(provenanceObj["executionMode"]?.ToString() ?? "full")} | Parser: {SanitizeCsvHeaderComment(provenanceObj["parserVersion"]?.ToString() ?? "1.0.0")} | Rules: {SanitizeCsvHeaderComment(provenanceObj["ruleSetVersion"]?.ToString() ?? "1.0.0")} | Generated: {SanitizeCsvHeaderComment(provenanceObj["generatedAt"]?.ToString() ?? "")}");
            sb.AppendLine("StableKey,RuleCode,Category,Severity,Status,Priority,FilePath,NodePath,Message,Recommendation");
            foreach (var f in health?.Findings ?? [])
            {
                var loc = DeterministicFindingLocalizer.Localize(f.RuleCode, f.FilePath, f.Message, f.Recommendation, locale);
                sb.AppendLine(string.Join(",",
                    Csv(f.StableFindingKey), Csv(f.RuleCode), Csv(f.Category), Csv(f.Severity),
                    Csv(f.CollaborationStatus), Csv(f.Priority), Csv(f.FilePath ?? ""), Csv(f.NodePath ?? ""),
                    Csv(loc.Message), Csv(loc.Recommendation)));
            }
            var utf8Bytes = Encoding.UTF8.GetBytes(sb.ToString());
            if (isVi)
            {
                // Prepend UTF-8 BOM for Vietnamese CSV exports so Microsoft Excel on Windows detects UTF-8 diacritics cleanly.
                bytes = new byte[utf8Bytes.Length + 3];
                bytes[0] = 0xEF;
                bytes[1] = 0xBB;
                bytes[2] = 0xBF;
                Buffer.BlockCopy(utf8Bytes, 0, bytes, 3, utf8Bytes.Length);
            }
            else
            {
                bytes = utf8Bytes;
            }
            contentType = "text/csv";
            ext = "csv";
        }
        else
        {
            var lines = BuildPdfLines(
                organizationName,
                projectName,
                repositoryCloneUrl,
                health,
                comparison,
                aiAdvisory,
                generatedAt,
                locale,
                aiAdvisoryMissingForLocale);

            var requiresUnicode = isVi || lines.Any(ContainsNonAscii) || ContainsNonAscii(projectName);
            var targetSha = health?.CommitSha ?? comparison?.HeadCommitSha ?? "N/A";
            bytes = requiresUnicode
                ? BuildUnicodeMultiPagePdf(lines, projectName, targetSha, generatedAt, isVi)
                : BuildAsciiMultiPagePdf(lines, projectName, targetSha, generatedAt);
            contentType = "application/pdf";
            ext = "pdf";
        }

        provenanceObj["sha256Checksum"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var provenanceJson = JsonSerializer.Serialize(provenanceObj);
        return (bytes, contentType, ext, provenanceJson);
    }

    private static List<string> BuildPdfLines(
        string organizationName,
        string projectName,
        string? repositoryCloneUrl,
        RevisionHealthDto? health,
        RevisionComparisonDto? comparison,
        AiAdvisoryResponseDto? aiAdvisory,
        DateTimeOffset generatedAt,
        string locale,
        bool aiAdvisoryMissingForLocale)
    {
        var vi = string.Equals(locale, OutputLocales.Vietnamese, StringComparison.Ordinal);
        var executionModeLabel = (health?.ExecutionMode ?? "full") switch
        {
            "incremental" => vi ? "tăng dần (incremental)" : "incremental",
            _ => vi ? "toàn bộ (full)" : "full"
        };

        var lines = new List<string>
        {
            vi ? "BÁO CÁO PHÂN TÍCH KỸ THUẬT GODFORGE" : "GODFORGE TECHNICAL INTELLIGENCE REPORT",
            "==========================================================================",
            $"{(vi ? "Tổ chức" : "Organization")}     : {organizationName}",
            $"{(vi ? "Dự án" : "Project")}          : {projectName}",
            $"{(vi ? "Kho mã nguồn" : "Repository")}       : {repositoryCloneUrl ?? (vi ? "Chưa kết nối" : "Not connected")}",
            $"{(vi ? "Phiên bản đích" : "Target Revision")}  : {health?.CommitSha ?? comparison?.HeadCommitSha ?? "N/A"}",
            $"{(vi ? "Phiên bản gốc" : "Base Revision")}    : {comparison?.BaseCommitSha ?? (vi ? "Báo cáo một phiên bản" : "Single revision report")}",
            $"{(vi ? "Ngôn ngữ báo cáo" : "Report Locale")}    : {(vi ? "Tiếng Việt (vi-VN)" : "English (en-US)")}",
            $"{(vi ? "Nguồn gốc bộ phân tích" : "Engine Provenance")}: Parser v{health?.ParserVersion ?? "1.0.0"} | Rules v{health?.RuleSetVersion ?? "1.0.0"} | Profile {health?.AnalysisProfileKey ?? "current-default-v1"}",
            $"{(vi ? "Chế độ thực thi" : "Execution Mode")}   : {executionModeLabel}" + (health?.ReparsedFileCount is int rp
                ? (vi
                    ? $" ({rp} tệp phân tích lại, {health.ReusedFileCount ?? 0} tái sử dụng, {health.ParseDurationMs ?? 0:F1} ms)"
                    : $" ({rp} reparsed, {health.ReusedFileCount ?? 0} reused, {health.ParseDurationMs ?? 0:F1} ms)")
                : ""),
            $"{(vi ? "Thời điểm xuất" : "Generated At")}     : {generatedAt:yyyy-MM-dd HH:mm:ss} UTC",
            ""
        };

        if (health is not null)
        {
            lines.Add(vi ? "1. TỔNG QUAN ĐIỂM CHẤT LƯỢNG XÁC ĐỊNH" : "1. EXECUTIVE HEALTH SUMMARY");
            lines.Add("--------------------------------------------------------------------------");
            lines.Add(vi
                ? $"  ĐIỂM CHẤT LƯỢNG TỔNG THỂ : {health.OverallScore,3} / 100   [{ScoreBar(health.OverallScore)}]"
                : $"  OVERALL DETERMINISTIC HEALTH SCORE : {health.OverallScore,3} / 100   [{ScoreBar(health.OverallScore)}]");
            lines.Add(vi
                ? $"  Cấu trúc                 : {health.StructureScore,3} / 100   [{ScoreBar(health.StructureScore)}]"
                : $"  Structure                          : {health.StructureScore,3} / 100   [{ScoreBar(health.StructureScore)}]");
            lines.Add(vi
                ? $"  Toàn vẹn phụ thuộc       : {health.DependencyScore,3} / 100   [{ScoreBar(health.DependencyScore)}]"
                : $"  Dependency Integrity               : {health.DependencyScore,3} / 100   [{ScoreBar(health.DependencyScore)}]");
            lines.Add(vi
                ? $"  Vệ sinh tài nguyên       : {health.AssetScore,3} / 100   [{ScoreBar(health.AssetScore)}]"
                : $"  Asset Hygiene                      : {health.AssetScore,3} / 100   [{ScoreBar(health.AssetScore)}]");
            lines.Add(vi
                ? $"  Bảo mật                  : {health.SecurityScore,3} / 100   [{ScoreBar(health.SecurityScore)}]"
                : $"  Security Posture                   : {health.SecurityScore,3} / 100   [{ScoreBar(health.SecurityScore)}]");
            lines.Add(vi
                ? $"  Khả năng bảo trì         : {health.MaintainabilityScore,3} / 100   [{ScoreBar(health.MaintainabilityScore)}]"
                : $"  Maintainability                    : {health.MaintainabilityScore,3} / 100   [{ScoreBar(health.MaintainabilityScore)}]");
            lines.Add("");
            lines.Add(vi
                ? $"  Phân bổ phát hiện: {health.TotalIssues} tổng ({health.CriticalCount} nghiêm trọng, {health.WarningCount} cảnh báo, {health.InfoCount} thông tin)"
                : $"  Findings Breakdown: {health.TotalIssues} total ({health.CriticalCount} critical, {health.WarningCount} warning, {health.InfoCount} info)");
            lines.Add("");

            lines.Add(vi ? "2. PHÁT HIỆN XÁC ĐỊNH & BẰNG CHỨNG KHẮC PHỤC" : "2. DETERMINISTIC FINDINGS & REMEDIATION EVIDENCE");
            lines.Add("--------------------------------------------------------------------------");
            if (health.Findings.Count == 0)
            {
                lines.Add(vi
                    ? "  Không có phát hiện xác định nào đang mở cho phiên bản này."
                    : "  No active deterministic findings detected for this revision.");
            }
            else
            {
                foreach (var f in health.Findings.Take(120))
                {
                    var loc = DeterministicFindingLocalizer.Localize(f.RuleCode, f.FilePath, f.Message, f.Recommendation, locale);
                    var sevLabel = DeterministicFindingLocalizer.LocalizeSeverity(f.Severity, locale).ToUpperInvariant();
                    var catLabel = DeterministicFindingLocalizer.LocalizeCategory(f.Category, locale);
                    lines.Add($"  [{sevLabel}] {f.RuleCode} - {loc.RuleName} ({catLabel}) - {f.FilePath ?? (vi ? "dự án" : "project")}");
                    var msgChunks = Wrap(loc.Message, 78).ToList();
                    for (var idx = 0; idx < msgChunks.Count; idx++)
                    {
                        var prefix = idx == 0 ? $"      {(vi ? "Bằng chứng" : "Evidence")}: " : "                  ";
                        lines.Add($"{prefix}{msgChunks[idx]}");
                    }
                    if (!string.IsNullOrWhiteSpace(loc.Recommendation))
                    {
                        var fixChunks = Wrap(loc.Recommendation, 78).ToList();
                        for (var idx = 0; idx < fixChunks.Count; idx++)
                        {
                            var prefix = idx == 0 ? $"      {(vi ? "Khắc phục" : "Fix")}     : " : "                  ";
                            lines.Add($"{prefix}{fixChunks[idx]}");
                        }
                    }
                }
            }
            lines.Add("");
        }

        if (comparison is not null)
        {
            lines.Add(vi ? "3. SO SÁNH THAY ĐỔI GIỮA CÁC PHIÊN BẢN" : "3. REVISION COMPARISON DIFF");
            lines.Add("--------------------------------------------------------------------------");
            lines.Add(vi
                ? $"  Commit gốc        : {comparison.BaseCommitSha} (Điểm: {comparison.BaseHealthScore?.ToString() ?? "N/A"})"
                : $"  Base Commit   : {comparison.BaseCommitSha} (Score: {comparison.BaseHealthScore?.ToString() ?? "N/A"})");
            lines.Add(vi
                ? $"  Commit đích       : {comparison.HeadCommitSha} (Điểm: {comparison.HeadHealthScore?.ToString() ?? "N/A"})"
                : $"  Head Commit   : {comparison.HeadCommitSha} (Score: {comparison.HeadHealthScore?.ToString() ?? "N/A"})");
            lines.Add(vi
                ? $"  Biến động điểm    : {(comparison.HealthScoreDelta >= 0 ? "+" : "")}{comparison.HealthScoreDelta} điểm"
                : $"  Health Delta  : {(comparison.HealthScoreDelta >= 0 ? "+" : "")}{comparison.HealthScoreDelta} points");
            lines.Add(vi
                ? $"  Biến động vấn đề  : +{comparison.NewFindings.Count} mới / -{comparison.ResolvedFindings.Count} đã xử lý"
                : $"  Findings Delta: +{comparison.NewFindings.Count} new / -{comparison.ResolvedFindings.Count} resolved");
            lines.Add(vi
                ? $"  Thay đổi Scene    : {comparison.SceneChanges.Count} scene thay đổi"
                : $"  Scene Diffs   : {comparison.SceneChanges.Count} scene(s) modified");
            foreach (var sc in comparison.SceneChanges.Take(25))
            {
                var localizedChangeType = vi ? LocalizeSceneChangeTypeVi(sc.ChangeType) : sc.ChangeType;
                lines.Add(vi
                    ? $"    * {sc.ScenePath} ({localizedChangeType}): +{sc.AddedNodes.Count} nút, -{sc.RemovedNodes.Count} nút, ~{sc.ModifiedNodes.Count} sửa"
                    : $"    * {sc.ScenePath} ({sc.ChangeType}): +{sc.AddedNodes.Count} nodes, -{sc.RemovedNodes.Count} nodes, ~{sc.ModifiedNodes.Count} modified");
            }
            foreach (var rf in comparison.ResolvedFindings.Take(20))
            {
                var loc = DeterministicFindingLocalizer.Localize(rf.RuleCode, rf.FilePath, rf.Message, rf.Recommendation, locale);
                lines.Add(vi
                    ? $"    [ĐÃ XỬ LÝ] {rf.RuleCode} tại {rf.FilePath ?? "dự án"}: {Truncate(loc.Message, 65)}"
                    : $"    [RESOLVED] {rf.RuleCode} in {rf.FilePath ?? "project"}: {Truncate(loc.Message, 65)}");
            }
            lines.Add("");
        }

        if (aiAdvisory?.Advisory is not null)
        {
            lines.Add(vi
                ? "4. ĐÁNH GIÁ TƯ VẤN AI TÙY CHỌN (CHỈ MANG TÍNH THAM KHẢO)"
                : "4. OPTIONAL AI ADVISORY REVIEW (NON-AUTHORITATIVE)");
            lines.Add("--------------------------------------------------------------------------");
            lines.Add(vi
                ? $"  Nhà cung cấp / Mô hình: {aiAdvisory.Advisory.Provider} / {aiAdvisory.Advisory.Model} (Prompt {aiAdvisory.Advisory.PromptVersion ?? "v2"}, {aiAdvisory.Advisory.OutputLocale ?? locale})"
                : $"  Provider / Model: {aiAdvisory.Advisory.Provider} / {aiAdvisory.Advisory.Model} (Prompt {aiAdvisory.Advisory.PromptVersion ?? "v2"}, {aiAdvisory.Advisory.OutputLocale ?? locale})");
            lines.Add(vi
                ? "  Lưu ý ranh giới       : Nhận xét AI không làm thay đổi điểm sức khỏe xác định."
                : "  Advisory Notice : AI commentary does not alter deterministic health scores.");
            if (!string.IsNullOrWhiteSpace(aiAdvisory.Advisory.Summary))
            {
                foreach (var chunk in Wrap(aiAdvisory.Advisory.Summary, 84))
                    lines.Add($"  {chunk}");
            }
            foreach (var af in aiAdvisory.Findings.Take(15))
            {
                var sevLabel = DeterministicFindingLocalizer.LocalizeSeverity(af.Severity, locale).ToUpperInvariant();
                lines.Add(vi
                    ? $"  [AI-{sevLabel}] {Truncate(af.Title, 72)} (Độ tin cậy: {(af.Confidence ?? 0m):P0})"
                    : $"  [AI-{sevLabel}] {Truncate(af.Title, 72)} (Confidence: {(af.Confidence ?? 0m):P0})");
                if (!string.IsNullOrWhiteSpace(af.Description))
                {
                    foreach (var chunk in Wrap(af.Description, 80))
                        lines.Add($"      {chunk}");
                }
                if (!string.IsNullOrWhiteSpace(af.Recommendation))
                {
                    foreach (var chunk in Wrap(af.Recommendation, 76))
                        lines.Add($"      {(vi ? "Đề xuất" : "Advice")}: {chunk}");
                }
            }
            lines.Add("");
        }
        else if (aiAdvisoryMissingForLocale)
        {
            lines.Add(vi
                ? "4. ĐÁNH GIÁ TƯ VẤN AI TÙY CHỌN (CHƯA CÓ BẢN PHÙ HỢP NGÔN NGỮ)"
                : "4. OPTIONAL AI ADVISORY REVIEW (NOT AVAILABLE FOR SELECTED LOCALE)");
            lines.Add("--------------------------------------------------------------------------");
            lines.Add(vi
                ? "  Chưa có kết quả Tư vấn AI bằng tiếng Việt cho phiên bản này. Báo cáo không trộn lẫn kết quả ngôn ngữ khác."
                : "  No matching English AI advisory is available for this revision. Alternate-language advisories are never silently mixed.");
            lines.Add("");
        }

        return lines;
    }

    private static byte[] BuildUnicodeMultiPagePdf(List<string> lines, string projectName, string commitSha, DateTimeOffset generatedAt, bool isVi)
    {
        const int linesPerPage = 48;
        var font = TrueTypePdfFont.Default;
        var pages = new List<List<string>>();
        for (var i = 0; i < lines.Count; i += linesPerPage)
            pages.Add(lines.GetRange(i, Math.Min(linesPerPage, lines.Count - i)));
        if (pages.Count == 0)
            pages.Add([isVi ? "Báo cáo kỹ thuật GodForge" : "GodForge Technical Report"]);

        var totalPages = pages.Count;
        var usedGlyphs = new SortedDictionary<ushort, int>();
        var pageStreams = new List<string>(totalPages);
        var shortSha = commitSha[..Math.Min(8, commitSha.Length)];

        for (var p = 0; p < totalPages; p++)
        {
            var sb = new StringBuilder();
            // Header bar
            sb.AppendLine("0.09 0.13 0.22 rg 36 742 540 28 re f");
            sb.AppendLine("0.20 0.35 0.90 rg 36 740 540 2 re f");
            var headerText = $"GODFORGE  |  {Truncate(projectName, 44)}  |  {shortSha}";
            sb.Append("1 1 1 rg BT /F0 10.5 Tf 46 752 Td ")
              .Append(font.EncodeHexText(headerText, usedGlyphs))
              .AppendLine(" Tj ET");

            // Body lines using embedded BeVietnamPro Unicode font (bounded to 532pt printable width)
            sb.AppendLine("0.10 0.12 0.16 rg BT /F0 8.5 Tf 40 720 Td 13.5 TL");
            foreach (var raw in pages[p])
            {
                sb.Append(font.EncodeHexText(font.TruncateToWidth(raw, 8.5, 532.0), usedGlyphs)).AppendLine(" Tj T*");
            }
            sb.AppendLine("ET");

            // Footer with page number
            sb.AppendLine("0.75 0.78 0.84 RG 0.5 w 36 44 m 576 44 l S");
            var footerText = isVi
                ? $"Bộ phân tích xác định GodForge  |  Xuất lúc {generatedAt:yyyy-MM-dd HH:mm} UTC  |  Trang {p + 1} / {totalPages}"
                : $"GodForge Deterministic Engine  |  Generated {generatedAt:yyyy-MM-dd HH:mm} UTC  |  Page {p + 1} of {totalPages}";
            sb.Append("0.42 0.46 0.52 rg BT /F0 7.5 Tf 40 30 Td ")
              .Append(font.EncodeHexText(footerText, usedGlyphs))
              .AppendLine(" Tj ET");

            pageStreams.Add(sb.ToString());
        }

        // PDF Object Layout:
        // 1: Catalog
        // 2: Pages
        // 3: Type0 Font (/F0)
        // 4: CIDFontType2 DescendantFont
        // 5: FontDescriptor
        // 6: FontFile2 (embedded FlateDecode TTF stream)
        // 7: ToUnicode CMap stream
        // For each page p (0..N-1): Page obj = 8 + 2*p, Content stream obj = 9 + 2*p
        var pageRefs = string.Join(" ", Enumerable.Range(0, totalPages).Select(p => $"{8 + 2 * p} 0 R"));
        var widthsArray = font.BuildWidthsArray(usedGlyphs);
        var toUnicode = font.BuildToUnicodeCMap(usedGlyphs);
        var toUnicodeBytes = Encoding.ASCII.GetBytes(toUnicode);

        using var ms = new MemoryStream();
        void WriteAscii(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

        WriteAscii("%PDF-1.4\n");
        ms.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);
        var offsets = new List<long> { 0 };

        void WriteObject(int id, string body)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{id} 0 obj\n{body}\nendobj\n");
        }

        void WriteStreamObject(int id, string dictEntries, byte[] streamBytes)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{id} 0 obj\n<< {dictEntries} /Length {streamBytes.Length} >>\nstream\n");
            ms.Write(streamBytes, 0, streamBytes.Length);
            WriteAscii("\nendstream\nendobj\n");
        }

        WriteObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        WriteObject(2, $"<< /Type /Pages /Kids [{pageRefs}] /Count {totalPages} >>");
        WriteObject(3, $"<< /Type /Font /Subtype /Type0 /BaseFont /{font.PostScriptName} /Encoding /Identity-H /DescendantFonts [4 0 R] /ToUnicode 7 0 R >>");
        WriteObject(4, $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{font.PostScriptName} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 5 0 R /CIDToGIDMap /Identity /DW 550 /W {widthsArray} >>");
        WriteObject(5, $"<< /Type /FontDescriptor /FontName /{font.PostScriptName} /Flags 32 /FontBBox [{font.ScaleTo1000(font.XMin)} {font.ScaleTo1000(font.YMin)} {font.ScaleTo1000(font.XMax)} {font.ScaleTo1000(font.YMax)}] /ItalicAngle 0 /Ascent {font.ScaleTo1000(font.Ascent)} /Descent {font.ScaleTo1000(font.Descent)} /CapHeight {font.ScaleTo1000(font.Ascent)} /StemV 80 /FontFile2 6 0 R >>");
        WriteStreamObject(6, $"/Length1 {font.RawFontBytes.Length} /Filter /FlateDecode", font.CompressedFontBytes);
        WriteStreamObject(7, "", toUnicodeBytes);

        for (var p = 0; p < totalPages; p++)
        {
            var pageObjId = 8 + 2 * p;
            var contentObjId = 9 + 2 * p;
            WriteObject(pageObjId, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F0 3 0 R >> >> /Contents {contentObjId} 0 R >>");
            WriteStreamObject(contentObjId, "", Encoding.ASCII.GetBytes(pageStreams[p]));
        }

        var xrefPos = ms.Position;
        var totalObjects = offsets.Count;
        WriteAscii($"xref\n0 {totalObjects}\n0000000000 65535 f \n");
        for (var i = 1; i < totalObjects; i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {totalObjects} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }

    private static byte[] BuildAsciiMultiPagePdf(List<string> lines, string projectName, string commitSha, DateTimeOffset generatedAt)
    {
        const int linesPerPage = 48;
        var pages = new List<List<string>>();
        for (var i = 0; i < lines.Count; i += linesPerPage)
            pages.Add(lines.GetRange(i, Math.Min(linesPerPage, lines.Count - i)));
        if (pages.Count == 0) pages.Add(["GodForge Technical Report"]);

        var totalPages = pages.Count;
        var objects = new List<string>();
        var pageRefs = string.Join(" ", Enumerable.Range(0, totalPages).Select(p => $"{5 + (2 * p)} 0 R"));

        objects.Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        objects.Add($"2 0 obj\n<< /Type /Pages /Kids [{pageRefs}] /Count {totalPages} >>\nendobj\n");
        objects.Add("3 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\nendobj\n");
        objects.Add("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>\nendobj\n");

        for (var p = 0; p < totalPages; p++)
        {
            var pageObjId = 5 + (2 * p);
            var contentObjId = 6 + (2 * p);
            var sb = new StringBuilder();

            sb.AppendLine("0.07 0.08 0.11 rg 36 742 540 28 re f");
            sb.AppendLine("0.28 0.55 0.75 rg 36 740 540 2 re f");
            sb.AppendLine("1 1 1 rg BT /F1 11 Tf 46 752 Td (" + EscapePdf($"GODFORGE  |  {Truncate(projectName, 44)}  |  {commitSha[..Math.Min(8, commitSha.Length)]}") + ") Tj ET");

            sb.AppendLine("0.10 0.12 0.16 rg BT /F2 8.5 Tf 40 720 Td 13.5 TL");
            foreach (var raw in pages[p])
            {
                sb.AppendLine("(" + EscapePdf(Truncate(raw, 94)) + ") Tj T*");
            }
            sb.AppendLine("ET");

            sb.AppendLine("0.75 0.78 0.84 RG 0.5 w 36 44 m 576 44 l S");
            sb.AppendLine("0.42 0.46 0.52 rg BT /F2 7.5 Tf 40 30 Td (" +
                EscapePdf($"GodForge Deterministic Engine  |  Generated {generatedAt:yyyy-MM-dd HH:mm} UTC  |  Page {p + 1} of {totalPages}") +
                ") Tj ET");

            var streamContent = sb.ToString();
            var streamLen = Encoding.ASCII.GetByteCount(streamContent);

            objects.Add($"{pageObjId} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObjId} 0 R >>\nendobj\n");
            objects.Add($"{contentObjId} 0 obj\n<< /Length {streamLen} >>\nstream\n{streamContent}endstream\nendobj\n");
        }

        var pdf = new StringBuilder();
        pdf.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(obj);
        }

        var xrefPos = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
            pdf.Append($"{offsets[i]:D10} 00000 n \n");

        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private static bool ContainsNonAscii(string value)
    {
        foreach (var ch in value)
        {
            if (ch > 126) return true;
        }
        return false;
    }

    private static string ScoreBar(int score)
    {
        var filled = Math.Clamp((int)Math.Round(score / 5.0), 0, 20);
        return new string('#', filled) + new string('-', 20 - filled);
    }

    private static string LocalizeSceneChangeTypeVi(string? changeType) => (changeType ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "added" => "thêm mới",
        "removed" or "deleted" => "đã xóa",
        "modified" or "changed" => "chỉnh sửa",
        "renamed" => "đổi tên",
        _ => changeType ?? "thay đổi"
    };

    private static IEnumerable<string> Wrap(string text, int maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        var normalized = text.Normalize(NormalizationForm.FormC).Replace("\r\n", "\n").Replace('\n', ' ').Trim();
        var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();
        var currentRunes = 0;

        foreach (var word in words)
        {
            var wordRunes = word.EnumerateRunes().Count();
            if (currentRunes == 0)
            {
                if (wordRunes <= maxWidth)
                {
                    current.Append(word);
                    currentRunes = wordRunes;
                }
                else
                {
                    foreach (var chunk in SplitLongTokenByRunes(word, maxWidth))
                        yield return chunk;
                }
                continue;
            }

            if (currentRunes + 1 + wordRunes <= maxWidth)
            {
                current.Append(' ').Append(word);
                currentRunes += 1 + wordRunes;
            }
            else
            {
                yield return current.ToString();
                current.Clear();
                currentRunes = 0;
                if (wordRunes <= maxWidth)
                {
                    current.Append(word);
                    currentRunes = wordRunes;
                }
                else
                {
                    foreach (var chunk in SplitLongTokenByRunes(word, maxWidth))
                        yield return chunk;
                }
            }
        }

        if (current.Length > 0)
            yield return current.ToString();
    }

    private static IEnumerable<string> SplitLongTokenByRunes(string token, int maxRunes)
    {
        var sb = new StringBuilder(maxRunes);
        var count = 0;
        foreach (var rune in token.EnumerateRunes())
        {
            sb.Append(rune);
            count++;
            if (count >= maxRunes)
            {
                yield return sb.ToString();
                sb.Clear();
                count = 0;
            }
        }
        if (sb.Length > 0)
            yield return sb.ToString();
    }

    private static string EscapePdf(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch == '\\') sb.Append(@"\\");
            else if (ch == '(') sb.Append(@"\(");
            else if (ch == ')') sb.Append(@"\)");
            else if (ch >= 32 && ch <= 126) sb.Append(ch);
            else sb.Append(' ');
        }
        return sb.ToString();
    }

    private static string Truncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var runes = s.Normalize(NormalizationForm.FormC).EnumerateRunes().ToList();
        if (runes.Count <= max) return s.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder();
        var take = Math.Max(0, max - 3);
        for (var i = 0; i < take; i++)
            sb.Append(runes[i]);
        sb.Append("...");
        return sb.ToString();
    }

    private static string SanitizeCsvHeaderComment(string value)
        => string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Replace('\r', ' ').Replace('\n', ' ');

    internal static string Csv(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";

        var normalized = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var trimmedStart = normalized.TrimStart(' ', '\t', '\n');
        var needsFormulaNeutralization =
            normalized[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ||
            (trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '-' or '@');

        var safe = needsFormulaNeutralization ? "'" + normalized : normalized;
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }
}
