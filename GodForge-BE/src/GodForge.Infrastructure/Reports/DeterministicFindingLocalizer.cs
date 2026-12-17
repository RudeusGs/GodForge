using System.Text.RegularExpressions;
using GodForge.Domain.Common;

namespace GodForge.Infrastructure.Reports;

public sealed record LocalizedFindingText(string RuleName, string Message, string Recommendation);

/// <summary>
/// Deterministic, zero-AI localizer for application-owned Godot parser diagnostics and
/// health engine rules. Preserves stable rule identifiers, severities, file paths,
/// commit SHAs, and technical evidence verbatim while translating human-readable labels,
/// standard explanations, and remediation guidance into Vietnamese or English.
/// </summary>
public static partial class DeterministicFindingLocalizer
{
    [GeneratedRegex(@"^Asset '([^']+)' (?:is not referenced by|has no static references found in) (?:any )?parsed scenes?, resources?, or scripts?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex OrphanAssetRegex();

    [GeneratedRegex(@"^Referenced resource does not exist:\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex MissingResourceRegex();

    [GeneratedRegex(@"^Asset '([^']+)' is ([0-9.]+) MiB \(> 10 MiB threshold\)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex OversizedAssetRegex();

    [GeneratedRegex(@"^Duplicate asset bytes detected across (\d+) paths \(SHA-256 ([0-9a-fA-F]+)\): (.+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex DuplicateAssetRegex();

    [GeneratedRegex(@"^Circular dependency cycle detected: (.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CircularDepRegex();

    [GeneratedRegex(@"^Executable or native binary file detected \(([^)]+)\)\.", RegexOptions.CultureInvariant)]
    private static partial Regex DangerousFileRegex();

    [GeneratedRegex(@"^Repository exceeds configured file limit \((\d+)\)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex FileLimitRegex();

    public static string LocalizeSeverity(string? severity, string locale)
    {
        var vi = string.Equals(locale, OutputLocales.Vietnamese, StringComparison.Ordinal);
        return (severity ?? "info").Trim().ToLowerInvariant() switch
        {
            "critical" => vi ? "Nghiêm trọng" : "Critical",
            "warning" => vi ? "Cảnh báo" : "Warning",
            _ => vi ? "Thông tin" : "Info"
        };
    }

    public static string LocalizeCategory(string? category, string locale)
    {
        var vi = string.Equals(locale, OutputLocales.Vietnamese, StringComparison.Ordinal);
        return (category ?? "general").Trim().ToLowerInvariant() switch
        {
            "structure" => vi ? "Cấu trúc" : "Structure",
            "dependency" => vi ? "Phụ thuộc" : "Dependency",
            "asset" => vi ? "Tài nguyên" : "Asset",
            "security" => vi ? "Bảo mật" : "Security",
            "maintainability" => vi ? "Khả năng bảo trì" : "Maintainability",
            "architecture" => vi ? "Kiến trúc" : "Architecture",
            _ => vi ? "Chung" : "General"
        };
    }

    public static LocalizedFindingText Localize(
        string ruleCode,
        string? filePath,
        string originalMessage,
        string? originalRecommendation,
        string locale)
    {
        var vi = string.Equals(locale, OutputLocales.Vietnamese, StringComparison.Ordinal);
        var ruleName = GetRuleName(ruleCode, vi);
        var recommendation = GetRecommendation(ruleCode, originalRecommendation, vi);
        if (!vi)
        {
            return new LocalizedFindingText(ruleName, originalMessage, recommendation);
        }

        var message = LocalizeVietnameseMessage(ruleCode, filePath, originalMessage);
        return new LocalizedFindingText(ruleName, message, recommendation);
    }

    public static string GetRuleName(string ruleCode, bool vi) => ruleCode switch
    {
        "GODOT_PROJECT_FILE_MISSING" => vi ? "Thiếu tệp cấu hình project.godot" : "Missing project.godot Manifest",
        "GODOT_PROJECT_FILE_INVALID" => vi ? "Tệp project.godot không hợp lệ" : "Invalid project.godot Manifest",
        "GODOT_SCENE_NOT_FOUND" => vi ? "Không tìm thấy scene Godot" : "No Godot Scenes Found",
        "GODOT_RESOURCE_MISSING" => vi ? "Tham chiếu tài nguyên bị thiếu" : "Missing Resource Reference",
        "GODOT_RESOURCE_PATH_INVALID" => vi ? "Đường dẫn tài nguyên không hợp lệ" : "Invalid Resource Path",
        "GODOT_SYMLINK_ESCAPE" => vi ? "Phát hiện symlink vượt phạm vi workspace" : "Workspace Symlink Escape",
        "GODOT_SECRET_DETECTED" => vi ? "Phát hiện thông tin bí mật trong mã nguồn" : "Exposed Secret Detected",
        "GODOT_DANGEROUS_FILE" => vi ? "Tệp thực thi hoặc nhị phân nguy hiểm" : "Executable or Native Binary Committed",
        "GODOT_SCENE_OVERSIZED" => vi ? "Tệp scene quá lớn" : "Oversized Scene File",
        "GODOT_TEXT_FILE_TOO_LARGE" => vi ? "Tệp văn bản vượt giới hạn phân tích" : "Text File Exceeds Parser Limit",
        "GODOT_GENERATED_CACHE_COMMITTED" => vi ? "Thư mục bộ nhớ đệm Godot được commit vào Git" : "Generated Godot Cache Committed",
        "GODOT_CIRCULAR_DEPENDENCY" => vi ? "Phụ thuộc vòng giữa các tài nguyên" : "Circular Dependency Detected",
        "GODOT_ORPHAN_ASSET" or "GODOT_ASSET_ORPHAN" => vi ? "Tài nguyên chưa được tham chiếu" : "Unused / Orphan Asset",
        "GODOT_ASSET_OVERSIZED" => vi ? "Tài nguyên vượt ngưỡng dung lượng" : "Oversized Asset",
        "GODOT_DUPLICATE_ASSET" => vi ? "Trùng lặp nội dung tài nguyên" : "Duplicate Asset Content",
        "GODOT_ASSET_MANIFEST_INVALID" => vi ? "Tệp kê khai tài nguyên bảo vệ không hợp lệ" : "Invalid Protected Asset Manifest",
        "GODOT_ASSET_MANIFEST_UNREADABLE" => vi ? "Không thể đọc tệp kê khai tài nguyên bảo vệ" : "Unreadable Protected Asset Manifest",
        "GODOT_BINARY_FORMAT_UNSUPPORTED" => vi ? "Định dạng nhị phân Godot chưa được hỗ trợ phân tích" : "Unsupported Binary Godot Format",
        "GODOT_PROJECT_ROOT_AMBIGUOUS" => vi ? "Phát hiện nhiều tệp project.godot trong kho mã" : "Ambiguous Godot Project Root",
        "GODOT_SCRIPT_PARSE_WARNING" => vi ? "Cảnh báo phân tích cú pháp script" : "Script Parse Warning",
        "PARSER_FILE_READ_FAILED" => vi ? "Không thể đọc tệp văn bản khi phân tích" : "Parser File Read Failed",
        "PARSER_MALFORMED_HEADER" => vi ? "Phần đầu tệp Godot sai định dạng" : "Malformed Godot File Header",
        "PARSER_MALFORMED_NODE" => vi ? "Khai báo nút scene sai định dạng" : "Malformed Scene Node Declaration",
        "PARSER_MALFORMED_SCENE" => vi ? "Tệp scene bị lỗi cấu trúc" : "Malformed Scene File",
        "REPOSITORY_FILE_LIMIT_EXCEEDED" => vi ? "Vượt giới hạn số tệp trong kho mã" : "Repository File Limit Exceeded",
        "REPOSITORY_SIZE_LIMIT_EXCEEDED" => vi ? "Vượt giới hạn dung lượng kho mã" : "Repository Size Limit Exceeded",
        _ => ruleCode
    };

    private static string LocalizeVietnameseMessage(string ruleCode, string? filePath, string originalMessage)
    {
        if (OrphanAssetRegex().Match(originalMessage) is { Success: true } orphan)
        {
            return $"Tài nguyên '{orphan.Groups[1].Value}' không được tham chiếu bởi bất kỳ scene, resource hoặc script nào đã phân tích.";
        }

        if (OversizedAssetRegex().Match(originalMessage) is { Success: true } oversized)
        {
            return $"Tài nguyên '{oversized.Groups[1].Value}' có dung lượng {oversized.Groups[2].Value} MiB (vượt ngưỡng 10 MiB).";
        }

        if (DuplicateAssetRegex().Match(originalMessage) is { Success: true } dup)
        {
            return $"Phát hiện nội dung tài nguyên trùng lặp ở {dup.Groups[1].Value} đường dẫn (SHA-256 {dup.Groups[2].Value}): {dup.Groups[3].Value}.";
        }

        if (CircularDepRegex().Match(originalMessage) is { Success: true } cycle)
        {
            return $"Phát hiện chu trình phụ thuộc vòng: {cycle.Groups[1].Value}.";
        }

        if (DangerousFileRegex().Match(originalMessage) is { Success: true } danger)
        {
            return $"Phát hiện tệp thực thi hoặc thư viện nhị phân ({danger.Groups[1].Value}). Các tệp nhị phân không tin cậy không bao giờ được thực thi.";
        }

        if (FileLimitRegex().Match(originalMessage) is { Success: true } limit)
        {
            return $"Kho mã nguồn vượt quá giới hạn số tệp cấu hình ({limit.Groups[1].Value}).";
        }

        return ruleCode switch
        {
            "GODOT_PROJECT_FILE_MISSING" => "Không tìm thấy tệp project.godot ở thư mục gốc của kho mã nguồn.",
            "GODOT_PROJECT_FILE_INVALID" => $"Tệp project.godot không hợp lệ hoặc không thể phân tích cú pháp ({originalMessage}).",
            "GODOT_SCENE_NOT_FOUND" => "Không tìm thấy tệp scene .tscn nào trong kho mã nguồn.",
            "GODOT_SYMLINK_ESCAPE" => $"Đã từ chối liên kết tượng trưng (symlink) tại '{filePath ?? "workspace"}' để đảm bảo an toàn phân tích.",
            "GODOT_SECRET_DETECTED" => $"Phát hiện dấu hiệu khóa bí mật hoặc thông tin xác thực nhạy cảm trong '{filePath ?? "tệp mã nguồn"}'.",
            "GODOT_GENERATED_CACHE_COMMITTED" => "Thư mục bộ nhớ đệm tự sinh của Godot (.godot hoặc .import) đang được commit trong kho Git.",
            "GODOT_SCENE_OVERSIZED" => $"Tệp scene '{filePath ?? ""}' vượt ngưỡng 1 MiB, có thể gây khó khăn cho việc rà soát và tải runtime.",
            "GODOT_TEXT_FILE_TOO_LARGE" => $"Tệp văn bản '{filePath ?? ""}' vượt giới hạn kích thước phân tích an toàn.",
            "GODOT_RESOURCE_MISSING" => MissingResourceRegex().Match(originalMessage) is { Success: true } missing
                ? $"Trong '{filePath ?? "dự án"}', không tìm thấy tài nguyên '{missing.Groups[1].Value}'."
                : $"Thiếu tài nguyên được tham chiếu trong '{filePath ?? "dự án"}': {originalMessage}",
            "GODOT_RESOURCE_PATH_INVALID" => $"Đường dẫn tài nguyên không hợp lệ trong '{filePath ?? "dự án"}': {originalMessage}",
            "GODOT_ORPHAN_ASSET" or "GODOT_ASSET_ORPHAN" => $"Tài nguyên '{filePath ?? "dự án"}' chưa có tham chiếu tĩnh trong scene, resource hoặc script nào đã phân tích.",
            "GODOT_ASSET_MANIFEST_INVALID" => "Không thể phân tích cú pháp tệp kê khai tài nguyên bảo vệ (.godforge/assets.json); các tham chiếu tới tài nguyên bảo vệ có thể bị báo thiếu.",
            "GODOT_ASSET_MANIFEST_UNREADABLE" => "Không thể đọc tệp kê khai tài nguyên bảo vệ (.godforge/assets.json).",
            "GODOT_BINARY_FORMAT_UNSUPPORTED" => $"Tệp nhị phân '{filePath ?? ""}' không nằm trong phạm vi phân tích văn bản tĩnh.",
            "GODOT_PROJECT_ROOT_AMBIGUOUS" => "Phát hiện nhiều tệp project.godot trong kho mã; vui lòng xác định rõ thư mục gốc dự án.",
            "GODOT_SCRIPT_PARSE_WARNING" => $"Cảnh báo khi phân tích script '{filePath ?? ""}': {originalMessage}",
            "PARSER_FILE_READ_FAILED" => $"Không thể đọc tệp '{filePath ?? ""}' dưới dạng văn bản UTF-8 hợp lệ.",
            "PARSER_MALFORMED_HEADER" => $"Phần đầu tệp '{filePath ?? ""}' không đúng định dạng Godot chuẩn.",
            "PARSER_MALFORMED_NODE" => $"Khai báo nút trong '{filePath ?? ""}' bị lỗi cú pháp.",
            "PARSER_MALFORMED_SCENE" => $"Không thể phân tích hoàn chỉnh cấu trúc scene '{filePath ?? ""}'.",
            "REPOSITORY_SIZE_LIMIT_EXCEEDED" => "Kho mã nguồn vượt quá giới hạn dung lượng xử lý an toàn đã cấu hình.",
            // Preserve original technical evidence when it cannot be safely matched to a structured template.
            _ => originalMessage
        };
    }

    private static string GetRecommendation(string ruleCode, string? originalRecommendation, bool vi)
    {
        if (!vi)
        {
            return originalRecommendation ?? string.Empty;
        }

        return ruleCode switch
        {
            "GODOT_PROJECT_FILE_MISSING" => "Bổ sung tệp cấu hình project.godot hợp lệ tại thư mục gốc kho mã nguồn.",
            "GODOT_PROJECT_FILE_INVALID" => "Sửa các mục cấu hình sai định dạng trong tệp project.godot.",
            "GODOT_SCENE_NOT_FOUND" => "Tạo ít nhất một scene .tscn và cấu hình run/main_scene trong project.godot.",
            "GODOT_RESOURCE_MISSING" => "Khôi phục tài nguyên bị thiếu hoặc cập nhật lại đường dẫn res:// bị hỏng.",
            "GODOT_RESOURCE_PATH_INVALID" => "Thay thế tham chiếu vượt thư mục bằng đường dẫn res:// hợp lệ trong kho mã.",
            "GODOT_SYMLINK_ESCAPE" => "Xóa symbolic link khỏi kho mã nguồn; sử dụng đường dẫn res:// hoặc Asset Vault.",
            "GODOT_SECRET_DETECTED" => "Thu hồi ngay thông tin xác thực bị lộ và chuyển cấu hình bí mật sang biến môi trường.",
            "GODOT_DANGEROUS_FILE" => "Xóa tệp thực thi/nhị phân khỏi lịch sử Git hoặc quản lý riêng qua quy trình phát hành an toàn.",
            "GODOT_SCENE_OVERSIZED" => "Tách scene lớn thành các sub-scene mô-đun để dễ rà soát và khởi tạo runtime.",
            "GODOT_TEXT_FILE_TOO_LARGE" => "Chia nhỏ tệp cấu hình/mã nguồn hoặc giảm dung lượng dữ liệu nhúng trực tiếp trong tệp.",
            "GODOT_GENERATED_CACHE_COMMITTED" => "Thêm .godot/ và .import/ vào .gitignore và gỡ các tệp cache khỏi chỉ mục Git.",
            "GODOT_CIRCULAR_DEPENDENCY" => "Phá vỡ phụ thuộc vòng bằng Godot signal, event bus autoload hoặc tách giao diện.",
            "GODOT_ORPHAN_ASSET" or "GODOT_ASSET_ORPHAN" => "Xóa tài nguyên không dùng đến hoặc liên kết chúng thông qua scene/resource hay Asset Vault manifest.",
            "GODOT_ASSET_OVERSIZED" => "Nén tài nguyên dung lượng lớn hoặc chuyển tệp nhị phân vào GodForge Asset Vault.",
            "GODOT_DUPLICATE_ASSET" => "Hợp nhất các tệp có nội dung giống hệt nhau và tham chiếu về một đường dẫn chuẩn duy nhất.",
            "GODOT_ASSET_MANIFEST_INVALID" => "Kiểm tra lại cú pháp JSON của .godforge/assets.json (cần trường schemaVersion và mảng assets).",
            "GODOT_ASSET_MANIFEST_UNREADABLE" => "Đảm bảo tệp .godforge/assets.json được lưu theo mã hóa UTF-8 hợp lệ và dung lượng dưới 1 MiB.",
            "GODOT_BINARY_FORMAT_UNSUPPORTED" => "Chuyển đổi sang định dạng văn bản (.tscn/.tres) nếu cần kiểm tra cấu trúc tĩnh.",
            "GODOT_PROJECT_ROOT_AMBIGUOUS" => "Giữ một tệp project.godot chính tại thư mục gốc hoặc cấu hình rõ dự án con.",
            "GODOT_SCRIPT_PARSE_WARNING" => "Kiểm tra lại cú pháp GDScript tại vị trí được đánh dấu.",
            "PARSER_FILE_READ_FAILED" => "Đảm bảo tệp được lưu bằng UTF-8 hợp lệ và không bị hỏng.",
            "PARSER_MALFORMED_HEADER" => "Mở và lưu lại tệp trong Godot Editor để khôi phục phần đầu tệp chuẩn.",
            "PARSER_MALFORMED_NODE" => "Kiểm tra lại các khai báo [node ...] bị lỗi cú pháp trong tệp .tscn.",
            "PARSER_MALFORMED_SCENE" => "Kiểm tra các mục bị thiếu hoặc lỗi cú pháp trong tệp scene .tscn.",
            "REPOSITORY_FILE_LIMIT_EXCEEDED" => "Loại trừ các thư mục tự sinh không cần thiết hoặc tách tài nguyên nhị phân sang Asset Vault.",
            "REPOSITORY_SIZE_LIMIT_EXCEEDED" => "Giảm dung lượng kho Git bằng cách chuyển tài nguyên nhị phân lớn sang Asset Vault.",
            _ => originalRecommendation ?? "Kiểm tra chẩn đoán từ bộ phân tích và khắc phục tệp không hợp lệ."
        };
    }
}
