type TranslateFn = (key: string, params?: Record<string, unknown>) => string;
type TeFn = (key: string) => boolean;

const KNOWN_GATE_KEYS = new Set([
    'draft_status',
    'provider_write',
    'merge_conflicts',
    'required_approvals',
    'change_requests',
    'resolved_discussions',
    'static_analysis',
    'target_branch_protection',
    'blocking_dependencies',
    'checklist',
    'acceptance_criteria',
    'pull_request_merged',
    'review_approval',
    'deterministic_analysis',
    'testing_evidence',
    'deliverables',
    'findings_addressed',
]);

export function localizeGateName(gate: string, t: TranslateFn, te?: TeFn): string {
    const normalized = (gate ?? '').trim().toLowerCase().replace(/[\s-]+/g, '_');
    const key = `delivery.pr.gates.${normalized}`;
    if (KNOWN_GATE_KEYS.has(normalized) && (!te || te(key))) {
        return t(key);
    }
    return gate;
}

export function localizeGateReason(
    gate: string,
    rawReason: string | null | undefined,
    passed: boolean,
    locale: string,
    t: TranslateFn,
): string {
    const trimmed = (rawReason ?? '').trim();
    if (!trimmed) {
        return passed ? t('delivery.pr.gates.reasonPassed') : t('delivery.pr.gates.reasonBlocked');
    }
    if (!locale.toLowerCase().startsWith('vi')) {
        return trimmed;
    }

    // Translate canonical server gate explanations into clear Vietnamese while preserving exact counts/identifiers.
    const approvalMatch = trimmed.match(/^(\d+)\s+of\s+(\d+)\s+valid approval\(s\)\s+on current head\s+([a-f0-9]+)\.?$/i);
    if (approvalMatch) {
        return `${approvalMatch[1]}/${approvalMatch[2]} phê duyệt hợp lệ trên commit hiện tại ${approvalMatch[3]}.`;
    }
    const changeReqMatch = trimmed.match(/^(\d+)\s+reviewer\(s\)\s+requested changes\.?$/i);
    if (changeReqMatch) {
        return `${changeReqMatch[1]} người đánh giá đang yêu cầu chỉnh sửa.`;
    }
    const threadMatch = trimmed.match(/^(\d+)\s+unresolved discussion thread\(s\)\.?$/i);
    if (threadMatch) {
        return `Còn ${threadMatch[1]} luồng thảo luận chưa được giải quyết.`;
    }
    const checklistMatch = trimmed.match(/^(\d+)\/(\d+)\s+checklist item\(s\)\s+completed\.?$/i);
    if (checklistMatch) {
        return `Đã hoàn thành ${checklistMatch[1]}/${checklistMatch[2]} mục kiểm tra.`;
    }
    const criteriaMatch = trimmed.match(/^(\d+)\s+acceptance criterion\/criteria documented\.?$/i);
    if (criteriaMatch) {
        return `Đã định nghĩa ${criteriaMatch[1]} tiêu chí nghiệm thu.`;
    }
    const branchProtOk = trimmed.match(/^Target branch '([^']+)' is protected\.?$/i);
    if (branchProtOk) {
        return `Nhánh đích '${branchProtOk[1]}' đang được bảo vệ.`;
    }
    const branchProtMissing = trimmed.match(/^Target branch '([^']+)' lacks branch protection\.?$/i);
    if (branchProtMissing) {
        return `Nhánh đích '${branchProtMissing[1]}' chưa có quy tắc bảo vệ nhánh.`;
    }

    const staticMap: Record<string, string> = {
        'Pull request is still marked as Draft.': 'Pull Request vẫn đang ở trạng thái Nháp (Draft).',
        'Pull request is ready for review.': 'Pull Request đã sẵn sàng để đánh giá.',
        'Linked repository is read-only in GodForge.': 'Kho liên kết chỉ hỗ trợ chế độ đọc trên GodForge.',
        'Hosted Forgejo repository supports real merges.': 'Kho nội bộ Forgejo hỗ trợ hợp nhất trực tiếp.',
        'Pull request has merge conflicts in Forgejo.': 'Pull Request đang có xung đột hợp nhất trên Forgejo.',
        'Forgejo confirmed pull request is mergeable without conflicts.': 'Forgejo đã xác nhận Pull Request có thể hợp nhất không xung đột.',
        'No open change requests.': 'Không có yêu cầu chỉnh sửa nào đang mở.',
        'All review discussions resolved.': 'Tất cả thảo luận đánh giá đã được giải quyết.',
        'No checklist entries.': 'Chưa có mục kiểm tra nào.',
        'No explicit acceptance criteria defined.': 'Chưa định nghĩa tiêu chí nghiệm thu cụ thể.',
    };
    if (staticMap[trimmed]) return staticMap[trimmed]!;

    // Fall back to localized pass/block status with original gate context when custom text is returned
    return `${localizeGateName(gate, t)}: ${passed ? t('delivery.pr.gates.reasonPassed') : t('delivery.pr.gates.reasonBlocked')} (${trimmed})`;
}
