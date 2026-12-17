import type { RouteLocationRaw } from 'vue-router';
import type { NotificationItem, NotificationPayload, NotificationTarget } from '@/api/collaboration.api';

/**
 * Parses structured NotificationPayload JSON safely without throwing on legacy rows.
 */
export function parseNotificationPayload(item: Pick<NotificationItem, 'payloadJson'>): NotificationPayload | null {
    if (!item.payloadJson || item.payloadJson === '{}') return null;
    try {
        const parsed = JSON.parse(item.payloadJson) as NotificationPayload;
        if (parsed && typeof parsed === 'object') return parsed;
    } catch {
        // Fallback to legacy fields when payloadJson is malformed or empty.
    }
    return null;
}

/**
 * Translates a notification's title and message using its structured localization payload,
 * with clean fallback to canonical event keys or legacy persisted text.
 */
export function formatNotificationText(
    item: NotificationItem,
    t: (key: string, params?: Record<string, unknown>) => string,
    te?: (key: string) => boolean,
): { title: string; message: string } {
    const payload = parseNotificationPayload(item);
    const params = (payload?.params ?? {}) as Record<string, unknown>;
    const hasKey = (k?: string): k is string => Boolean(k && (te ? te(k) : t(k, params) !== k));

    if (hasKey(payload?.titleKey)) {
        const title = t(payload.titleKey, params);
        const message = hasKey(payload?.messageKey) ? t(payload.messageKey, params) : item.message;
        return { title, message };
    }

    const canonicalTitle = `notifications.events.${item.type}.title`;
    const canonicalMsg = `notifications.events.${item.type}.message`;
    if (hasKey(canonicalTitle)) {
        return {
            title: t(canonicalTitle, params),
            message: hasKey(canonicalMsg) ? t(canonicalMsg, params) : item.message,
        };
    }

    return { title: item.title, message: item.message };
}

/**
 * Allowlisted typed target -> Vue Router location resolver.
 * Never navigates to an arbitrary server-supplied URL or external origin.
 */
export function resolveTargetRoute(
    target: NotificationTarget | null | undefined,
    fallbackOrgId?: string | null,
    fallbackProjectId?: string | null,
): RouteLocationRaw | null {
    const orgId = target?.organizationId || fallbackOrgId;
    const projectId = target?.projectId || fallbackProjectId;
    if (!orgId || !projectId) return null;

    const params = { organizationId: orgId, projectId };
    const query: Record<string, string> = {};
    const addQ = (k: string, v?: string | number | null) => {
        if (v !== undefined && v !== null && String(v).trim() !== '') {
            query[k] = String(v).trim();
        }
    };

    switch (target?.targetType) {
        case 'work_item':
            addQ('item', target.resourceKey || target.resourceId);
            if (target.tab === 'reassignment') {
                addQ('needsReassignment', 'true');
            } else {
                addQ('tab', target.tab);
            }
            addQ('thread', target.threadId);
            return { name: 'projectWorkItems', params, query };

        case 'pull_request':
            addQ('pr', target.resourceId);
            addQ('thread', target.threadId);
            addQ('file', target.filePath);
            addQ('line', target.startLine);
            return { name: 'projectPullRequests', params, query };

        case 'milestone':
            addQ('milestone', target.resourceId);
            addQ('tab', target.tab || 'roadmap');
            return { name: 'projectPlanning', params, query };

        case 'sprint':
            addQ('sprint', target.resourceId);
            addQ('tab', target.tab || 'roadmap');
            return { name: 'projectPlanning', params, query };

        case 'finding':
            addQ('finding', target.resourceKey || target.resourceId);
            addQ('branch', target.branchName);
            addQ('thread', target.threadId);
            return { name: 'projectFindings', params, query };

        case 'branch':
            addQ('branch', target.branchName || target.resourceKey || target.resourceId);
            addQ('thread', target.threadId);
            return { name: 'projectRepository', params, query };

        case 'commit':
            addQ('commit', target.commitSha || target.resourceId);
            addQ('branch', target.branchName);
            addQ('thread', target.threadId);
            return { name: 'projectRepository', params, query };

        case 'file':
        case 'source_range':
            addQ('commit', target.commitSha);
            addQ('branch', target.branchName);
            addQ('path', target.filePath || target.resourceId);
            addQ('line', target.startLine);
            addQ('endLine', target.endLine);
            addQ('thread', target.threadId);
            return { name: 'projectRepository', params, query };

        case 'discussion':
            addQ('branch', target.branchName);
            addQ('commit', target.commitSha);
            addQ('path', target.filePath);
            addQ('thread', target.threadId || target.resourceId);
            return { name: 'projectRepository', params, query };

        case 'job':
        case 'analysis_run':
            addQ('job', target.resourceId);
            return { name: 'projectJobs', params, query };

        case 'project':
            if (target.tab === 'workload') {
                return { name: 'projectWorkload', params };
            }
            return { name: 'projectDetail', params };

        default:
            return { name: 'projectDetail', params };
    }
}

/**
 * Resolves a NotificationItem into an allowlisted RouteLocationRaw using:
 * 1) Structured payloadJson.target (preferred)
 * 2) Safe query/path parsing of legacy internal links (strictly allowlisted route names!)
 */
export function resolveNotificationRoute(
    item: NotificationItem,
    organizationId: string,
    projectId: string,
): RouteLocationRaw {
    const payload = parseNotificationPayload(item);
    if (payload?.target) {
        const resolved = resolveTargetRoute(payload.target, organizationId, projectId);
        if (resolved) return resolved;
    }

    const params = { organizationId, projectId };
    const link = item.link ?? '';
    let parsedPath = '';
    let searchParams = new URLSearchParams();
    try {
        // Parse strictly against a dummy same-origin base; ignore any external origin.
        if (link.startsWith('/')) {
            const url = new URL(link, 'https://godforge.local');
            parsedPath = url.pathname;
            searchParams = url.searchParams;
        }
    } catch {
        // Ignore malformed legacy link.
    }

    const type = item.type ?? '';
    const queryFrom = (...allowedKeys: string[]) => {
        const q: Record<string, string> = {};
        for (const k of allowedKeys) {
            const val = searchParams.get(k);
            if (val) q[k] = val;
        }
        return q;
    };

    if (parsedPath.includes('/findings') || type === 'finding_assigned' || type === 'finding_commented' || type === 'critical_finding_detected') {
        const q = queryFrom('finding', 'branch', 'thread');
        const m = parsedPath.match(/\/findings\/([^/?#]+)/);
        if (!q.finding && m?.[1]) q.finding = decodeURIComponent(m[1]);
        return { name: 'projectFindings', params, query: q };
    }

    if (parsedPath.includes('/work') || type.startsWith('work_item_') || type.startsWith('acceptance_') || type === 'dependency_resolved' || type === 'deadline_upcoming' || type === 'member_reassignment_required' || type === 'member_access_revoked') {
        const q = queryFrom('item', 'tab', 'thread', 'needsReassignment', 'blocked');
        if (!q.item && searchParams.get('workItem')) q.item = searchParams.get('workItem')!;
        const m = parsedPath.match(/\/work-items\/([^/?#]+)/);
        if (!q.item && m?.[1]) q.item = decodeURIComponent(m[1]);
        if (!q.item && (type === 'member_reassignment_required' || type === 'member_access_revoked')) q.needsReassignment = 'true';
        return { name: 'projectWorkItems', params, query: q };
    }

    if (parsedPath.includes('/pull-requests') || type.startsWith('pr_') || type.startsWith('review_') || type === 'changes_requested') {
        const q = queryFrom('pr', 'thread', 'file', 'line');
        const m = parsedPath.match(/\/pull-requests\/([^/?#]+)/);
        if (!q.pr && m?.[1]) q.pr = decodeURIComponent(m[1]);
        return { name: 'projectPullRequests', params, query: q };
    }

    if (parsedPath.includes('/planning') || type.startsWith('milestone_')) {
        return { name: 'projectPlanning', params, query: queryFrom('milestone', 'sprint', 'tab') };
    }

    if (parsedPath.includes('/jobs') || type === 'analysis_completed' || type === 'analysis_failed') {
        return { name: 'projectJobs', params, query: queryFrom('job') };
    }

    if (parsedPath.includes('/repository') || type.startsWith('discussion_') || type === 'mention') {
        return { name: 'projectRepository', params, query: queryFrom('branch', 'commit', 'path', 'line', 'endLine', 'thread') };
    }

    return { name: 'projectDetail', params };
}
