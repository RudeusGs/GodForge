import { getAppLocale, type AppLocale } from './index';

export interface LocalizedFindingPresentation {
    ruleName: string;
    categoryLabel: string;
    message: string;
    recommendation: string;
}

const ORPHAN_ASSET_RE = /^Asset '([^']+)' (?:is not referenced by|has no static references found in) (?:any )?parsed scenes?, resources?, or scripts?\.$/;
const OVERSIZED_ASSET_RE = /^Asset '([^']+)' is ([0-9.]+) MiB \(> 10 MiB threshold\)\.$/;
const DUPLICATE_ASSET_RE = /^Duplicate asset bytes detected across (\d+) paths \(SHA-256 ([0-9a-fA-F]+)\): (.+)\.$/;
const CIRCULAR_DEP_RE = /^Circular dependency cycle detected: (.+)$/;
const DANGEROUS_FILE_RE = /^Executable or native binary file detected \(([^)]+)\)\./;
const FILE_LIMIT_RE = /^Repository exceeds configured file limit \((\d+)\)\.$/;

const RULE_NAMES_VI: Record<string, string> = {
    GODOT_PROJECT_FILE_MISSING: 'Thiếu tệp cấu hình project.godot',
    GODOT_PROJECT_FILE_INVALID: 'Tệp project.godot không hợp lệ',
    GODOT_SCENE_NOT_FOUND: 'Không tìm thấy scene Godot',
    GODOT_RESOURCE_MISSING: 'Tham chiếu tài nguyên bị thiếu',
    GODOT_RESOURCE_PATH_INVALID: 'Đường dẫn tài nguyên không hợp lệ',
    GODOT_SYMLINK_ESCAPE: 'Phát hiện symlink vượt phạm vi workspace',
    GODOT_SECRET_DETECTED: 'Phát hiện thông tin bí mật trong mã nguồn',
    GODOT_DANGEROUS_FILE: 'Tệp thực thi hoặc nhị phân nguy hiểm',
    GODOT_SCENE_OVERSIZED: 'Tệp scene quá lớn',
    GODOT_TEXT_FILE_TOO_LARGE: 'Tệp văn bản vượt giới hạn phân tích',
    GODOT_GENERATED_CACHE_COMMITTED: 'Thư mục bộ nhớ đệm Godot được commit vào Git',
    GODOT_CIRCULAR_DEPENDENCY: 'Phụ thuộc vòng giữa các tài nguyên',
    GODOT_ORPHAN_ASSET: 'Tài nguyên chưa được tham chiếu',
    GODOT_ASSET_ORPHAN: 'Tài nguyên chưa được tham chiếu',
    GODOT_ASSET_OVERSIZED: 'Tài nguyên vượt ngưỡng dung lượng',
    GODOT_DUPLICATE_ASSET: 'Trùng lặp nội dung tài nguyên',
    GODOT_ASSET_MANIFEST_INVALID: 'Tệp kê khai tài nguyên bảo vệ không hợp lệ',
    GODOT_ASSET_MANIFEST_UNREADABLE: 'Không thể đọc tệp kê khai tài nguyên bảo vệ',
    GODOT_BINARY_FORMAT_UNSUPPORTED: 'Định dạng nhị phân Godot chưa được hỗ trợ phân tích',
    GODOT_PROJECT_ROOT_AMBIGUOUS: 'Phát hiện nhiều tệp project.godot trong kho mã',
    GODOT_SCRIPT_PARSE_WARNING: 'Cảnh báo phân tích cú pháp script',
    PARSER_FILE_READ_FAILED: 'Không thể đọc tệp văn bản khi phân tích',
    PARSER_MALFORMED_HEADER: 'Phần đầu tệp Godot sai định dạng',
    PARSER_MALFORMED_NODE: 'Khai báo nút scene sai định dạng',
    PARSER_MALFORMED_SCENE: 'Tệp scene bị lỗi cấu trúc',
    REPOSITORY_FILE_LIMIT_EXCEEDED: 'Vượt giới hạn số tệp trong kho mã',
    REPOSITORY_SIZE_LIMIT_EXCEEDED: 'Vượt giới hạn dung lượng kho mã',
};

const RULE_NAMES_EN: Record<string, string> = {
    GODOT_PROJECT_FILE_MISSING: 'Missing project.godot Manifest',
    GODOT_PROJECT_FILE_INVALID: 'Invalid project.godot Manifest',
    GODOT_SCENE_NOT_FOUND: 'No Godot Scenes Found',
    GODOT_RESOURCE_MISSING: 'Missing Resource Reference',
    GODOT_RESOURCE_PATH_INVALID: 'Invalid Resource Path',
    GODOT_SYMLINK_ESCAPE: 'Workspace Symlink Escape',
    GODOT_SECRET_DETECTED: 'Exposed Secret Detected',
    GODOT_DANGEROUS_FILE: 'Executable or Native Binary Committed',
    GODOT_SCENE_OVERSIZED: 'Oversized Scene File',
    GODOT_TEXT_FILE_TOO_LARGE: 'Text File Exceeds Parser Limit',
    GODOT_GENERATED_CACHE_COMMITTED: 'Generated Godot Cache Committed',
    GODOT_CIRCULAR_DEPENDENCY: 'Circular Dependency Detected',
    GODOT_ORPHAN_ASSET: 'Unused / Orphan Asset',
    GODOT_ASSET_ORPHAN: 'Unused / Orphan Asset',
    GODOT_ASSET_OVERSIZED: 'Oversized Asset',
    GODOT_DUPLICATE_ASSET: 'Duplicate Asset Content',
    GODOT_ASSET_MANIFEST_INVALID: 'Invalid Protected Asset Manifest',
    GODOT_ASSET_MANIFEST_UNREADABLE: 'Unreadable Protected Asset Manifest',
    GODOT_BINARY_FORMAT_UNSUPPORTED: 'Unsupported Binary Godot Format',
    GODOT_PROJECT_ROOT_AMBIGUOUS: 'Ambiguous Godot Project Root',
    GODOT_SCRIPT_PARSE_WARNING: 'Script Parse Warning',
    PARSER_FILE_READ_FAILED: 'Parser File Read Failed',
    PARSER_MALFORMED_HEADER: 'Malformed Godot File Header',
    PARSER_MALFORMED_NODE: 'Malformed Scene Node Declaration',
    PARSER_MALFORMED_SCENE: 'Malformed Scene File',
    REPOSITORY_FILE_LIMIT_EXCEEDED: 'Repository File Limit Exceeded',
    REPOSITORY_SIZE_LIMIT_EXCEEDED: 'Repository Size Limit Exceeded',
};

const RECOMMENDATIONS_VI: Record<string, string> = {
    GODOT_PROJECT_FILE_MISSING: 'Bổ sung tệp cấu hình project.godot hợp lệ tại thư mục gốc kho mã nguồn.',
    GODOT_PROJECT_FILE_INVALID: 'Sửa các mục cấu hình sai định dạng trong tệp project.godot.',
    GODOT_SCENE_NOT_FOUND: 'Tạo ít nhất một scene .tscn và cấu hình run/main_scene trong project.godot.',
    GODOT_RESOURCE_MISSING: 'Khôi phục tài nguyên bị thiếu hoặc cập nhật lại đường dẫn res:// bị hỏng.',
    GODOT_RESOURCE_PATH_INVALID: 'Thay thế tham chiếu vượt thư mục bằng đường dẫn res:// hợp lệ trong kho mã.',
    GODOT_SYMLINK_ESCAPE: 'Xóa symbolic link khỏi kho mã nguồn; sử dụng đường dẫn res:// hoặc Asset Vault.',
    GODOT_SECRET_DETECTED: 'Thu hồi ngay thông tin xác thực bị lộ và chuyển cấu hình bí mật sang biến môi trường.',
    GODOT_DANGEROUS_FILE: 'Xóa tệp thực thi/nhị phân khỏi lịch sử Git hoặc quản lý riêng qua quy trình phát hành an toàn.',
    GODOT_SCENE_OVERSIZED: 'Tách scene lớn thành các sub-scene mô-đun để dễ rà soát và khởi tạo runtime.',
    GODOT_TEXT_FILE_TOO_LARGE: 'Chia nhỏ tệp cấu hình/mã nguồn hoặc giảm dung lượng dữ liệu nhúng trực tiếp.',
    GODOT_GENERATED_CACHE_COMMITTED: 'Thêm .godot/ và .import/ vào .gitignore và gỡ các tệp cache khỏi chỉ mục Git.',
    GODOT_CIRCULAR_DEPENDENCY: 'Phá vỡ phụ thuộc vòng bằng Godot signal, event bus autoload hoặc tách giao diện.',
    GODOT_ORPHAN_ASSET: 'Kiểm tra tham chiếu động, scene/resource và Asset Vault manifest; chỉ xóa sau khi xác nhận tài nguyên không được dùng.',
    GODOT_ASSET_ORPHAN: 'Kiểm tra tham chiếu động, scene/resource và Asset Vault manifest; chỉ xóa sau khi xác nhận tài nguyên không được dùng.',
    GODOT_ASSET_OVERSIZED: 'Nén tài nguyên dung lượng lớn hoặc chuyển tệp nhị phân vào GodForge Asset Vault.',
    GODOT_DUPLICATE_ASSET: 'Hợp nhất các tệp có nội dung giống hệt nhau và tham chiếu về một đường dẫn chuẩn duy nhất.',
    GODOT_ASSET_MANIFEST_INVALID: 'Kiểm tra lại cú pháp JSON của .godforge/assets.json (cần trường schemaVersion và mảng assets).',
    GODOT_ASSET_MANIFEST_UNREADABLE: 'Đảm bảo tệp .godforge/assets.json được lưu theo mã hóa UTF-8 hợp lệ và dung lượng dưới 1 MiB.',
    GODOT_BINARY_FORMAT_UNSUPPORTED: 'Chuyển đổi sang định dạng văn bản (.tscn/.tres) nếu cần kiểm tra cấu trúc tĩnh.',
    GODOT_PROJECT_ROOT_AMBIGUOUS: 'Giữ một tệp project.godot chính tại thư mục gốc hoặc cấu hình rõ dự án con.',
    GODOT_SCRIPT_PARSE_WARNING: 'Kiểm tra lại cú pháp GDScript tại vị trí được đánh dấu.',
    PARSER_FILE_READ_FAILED: 'Đảm bảo tệp được lưu bằng UTF-8 hợp lệ và không bị hỏng.',
    PARSER_MALFORMED_HEADER: 'Mở và lưu lại tệp trong Godot Editor để khôi phục phần đầu tệp chuẩn.',
    PARSER_MALFORMED_NODE: 'Kiểm tra lại các khai báo [node ...] bị lỗi cú pháp trong tệp .tscn.',
    PARSER_MALFORMED_SCENE: 'Kiểm tra các mục bị thiếu hoặc lỗi cú pháp trong tệp scene .tscn.',
    REPOSITORY_FILE_LIMIT_EXCEEDED: 'Loại trừ các thư mục tự sinh không cần thiết hoặc tách tài nguyên nhị phân sang Asset Vault.',
    REPOSITORY_SIZE_LIMIT_EXCEEDED: 'Giảm dung lượng kho Git bằng cách chuyển tài nguyên nhị phân lớn sang Asset Vault.',
};

export function localizeCategoryLabel(category?: string | null, locale?: AppLocale): string {
    const loc = locale ?? getAppLocale();
    const vi = loc === 'vi-VN';
    switch ((category ?? 'general').trim().toLowerCase()) {
        case 'structure': return vi ? 'Cấu trúc' : 'Structure';
        case 'dependency': return vi ? 'Phụ thuộc' : 'Dependency';
        case 'asset': return vi ? 'Tài nguyên' : 'Asset';
        case 'security': return vi ? 'Bảo mật' : 'Security';
        case 'maintainability': return vi ? 'Khả năng bảo trì' : 'Maintainability';
        case 'architecture': return vi ? 'Kiến trúc' : 'Architecture';
        default: return vi ? 'Chung' : 'General';
    }
}

export function localizeOutputLocaleLabel(outputLocale?: string | null, locale?: AppLocale): string {
    const loc = locale ?? getAppLocale();
    const vi = loc === 'vi-VN';
    if (outputLocale === 'vi-VN') return vi ? 'Tiếng Việt (vi-VN)' : 'Vietnamese (vi-VN)';
    if (outputLocale === 'en-US') return vi ? 'Tiếng Anh (en-US)' : 'English (en-US)';
    return vi ? 'Bản cũ (chưa gán ngôn ngữ)' : 'Legacy (unspecified locale)';
}

function localizeVietnameseMessage(ruleCode: string, filePath: string | null | undefined, originalMessage: string): string {
    const orphan = ORPHAN_ASSET_RE.exec(originalMessage);
    if (orphan) {
        return `Tài nguyên '${orphan[1]}' không được tham chiếu bởi bất kỳ scene, resource hoặc script nào đã phân tích.`;
    }
    const oversized = OVERSIZED_ASSET_RE.exec(originalMessage);
    if (oversized) {
        return `Tài nguyên '${oversized[1]}' có dung lượng ${oversized[2]} MiB (vượt ngưỡng 10 MiB).`;
    }
    const dup = DUPLICATE_ASSET_RE.exec(originalMessage);
    if (dup) {
        return `Phát hiện nội dung tài nguyên trùng lặp ở ${dup[1]} đường dẫn (SHA-256 ${dup[2]}): ${dup[3]}.`;
    }
    const cycle = CIRCULAR_DEP_RE.exec(originalMessage);
    if (cycle) {
        return `Phát hiện chu trình phụ thuộc vòng: ${cycle[1]}.`;
    }
    const danger = DANGEROUS_FILE_RE.exec(originalMessage);
    if (danger) {
        return `Phát hiện tệp thực thi hoặc thư viện nhị phân (${danger[1]}). Các tệp nhị phân không tin cậy không bao giờ được thực thi.`;
    }
    const limit = FILE_LIMIT_RE.exec(originalMessage);
    if (limit) {
        return `Kho mã nguồn vượt quá giới hạn số tệp cấu hình (${limit[1]}).`;
    }

    switch (ruleCode) {
        case 'GODOT_PROJECT_FILE_MISSING':
            return 'Không tìm thấy tệp project.godot ở thư mục gốc của kho mã nguồn.';
        case 'GODOT_PROJECT_FILE_INVALID':
            return `Tệp project.godot không hợp lệ hoặc không thể phân tích cú pháp (${originalMessage}).`;
        case 'GODOT_SCENE_NOT_FOUND':
            return 'Không tìm thấy tệp scene .tscn nào trong kho mã nguồn.';
        case 'GODOT_SYMLINK_ESCAPE':
            return `Đã từ chối liên kết tượng trưng (symlink) tại '${filePath || 'workspace'}' để đảm bảo an toàn phân tích.`;
        case 'GODOT_SECRET_DETECTED':
            return `Phát hiện dấu hiệu khóa bí mật hoặc thông tin xác thực nhạy cảm trong '${filePath || 'tệp mã nguồn'}'.`;
        case 'GODOT_GENERATED_CACHE_COMMITTED':
            return 'Thư mục bộ nhớ đệm tự sinh của Godot (.godot hoặc .import) đang được commit trong kho Git.';
        case 'GODOT_SCENE_OVERSIZED':
            return `Tệp scene '${filePath || ''}' vượt ngưỡng 1 MiB, có thể gây khó khăn cho việc rà soát và tải runtime.`;
        case 'GODOT_TEXT_FILE_TOO_LARGE':
            return `Tệp văn bản '${filePath || ''}' vượt giới hạn kích thước phân tích an toàn.`;
        case 'GODOT_RESOURCE_MISSING': {
            const missing = /^Referenced resource does not exist:\s*(.+)$/.exec(originalMessage);
            if (missing) return `Trong '${filePath || 'dự án'}', không tìm thấy tài nguyên '${missing[1]}'.`;
            return `Thiếu tài nguyên được tham chiếu trong '${filePath || 'dự án'}': ${originalMessage}`;
        }
        case 'GODOT_RESOURCE_PATH_INVALID':
            return `Đường dẫn tài nguyên không hợp lệ trong '${filePath || 'dự án'}': ${originalMessage}`;
        case 'GODOT_ORPHAN_ASSET':
        case 'GODOT_ASSET_ORPHAN':
            return `Tài nguyên '${filePath || 'dự án'}' chưa có tham chiếu tĩnh trong scene, resource hoặc script nào đã phân tích.`;
        case 'GODOT_ASSET_MANIFEST_INVALID':
            return 'Không thể phân tích cú pháp tệp kê khai tài nguyên bảo vệ (.godforge/assets.json); các tham chiếu tới tài nguyên bảo vệ có thể bị báo thiếu.';
        case 'GODOT_ASSET_MANIFEST_UNREADABLE':
            return 'Không thể đọc tệp kê khai tài nguyên bảo vệ (.godforge/assets.json).';
        case 'GODOT_BINARY_FORMAT_UNSUPPORTED':
            return `Tệp nhị phân '${filePath || ''}' không nằm trong phạm vi phân tích văn bản tĩnh.`;
        case 'GODOT_PROJECT_ROOT_AMBIGUOUS':
            return 'Phát hiện nhiều tệp project.godot trong kho mã; vui lòng xác định rõ thư mục gốc dự án.';
        case 'GODOT_SCRIPT_PARSE_WARNING':
            return `Cảnh báo khi phân tích script '${filePath || ''}': ${originalMessage}`;
        case 'PARSER_FILE_READ_FAILED':
            return `Không thể đọc tệp '${filePath || ''}' dưới dạng văn bản UTF-8 hợp lệ.`;
        case 'PARSER_MALFORMED_HEADER':
            return `Phần đầu tệp '${filePath || ''}' không đúng định dạng Godot chuẩn.`;
        case 'PARSER_MALFORMED_NODE':
            return `Khai báo nút trong '${filePath || ''}' bị lỗi cú pháp.`;
        case 'PARSER_MALFORMED_SCENE':
            return `Không thể phân tích hoàn chỉnh cấu trúc scene '${filePath || ''}'.`;
        case 'REPOSITORY_SIZE_LIMIT_EXCEEDED':
            return 'Kho mã nguồn vượt quá giới hạn dung lượng xử lý an toàn đã cấu hình.';
        default:
            // Preserve original technical evidence whenever it cannot be safely matched.
            return originalMessage;
    }
}

export function localizeDeterministicFinding(
    input: { ruleCode: string; category?: string | null; filePath?: string | null; message: string; recommendation?: string | null },
    locale?: AppLocale,
): LocalizedFindingPresentation {
    const loc = locale ?? getAppLocale();
    const vi = loc === 'vi-VN';
    const ruleName = (vi ? RULE_NAMES_VI[input.ruleCode] : RULE_NAMES_EN[input.ruleCode]) ?? input.ruleCode;
    const categoryLabel = localizeCategoryLabel(input.category, loc);

    if (!vi) {
        return {
            ruleName,
            categoryLabel,
            message: input.message,
            recommendation: input.recommendation ?? '',
        };
    }

    return {
        ruleName,
        categoryLabel,
        message: localizeVietnameseMessage(input.ruleCode, input.filePath, input.message),
        recommendation: RECOMMENDATIONS_VI[input.ruleCode] ?? input.recommendation ?? '',
    };
}
