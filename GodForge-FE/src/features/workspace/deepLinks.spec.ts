import { describe, expect, it } from 'vitest';
import { formatNotificationText, resolveNotificationRoute, resolveTargetRoute } from './deepLinks';
import type { NotificationItem } from '@/api/collaboration.api';

describe('deepLinks allowlisted target resolver', () => {
    const orgId = '11111111-1111-1111-1111-111111111111';
    const projectId = '22222222-2222-2222-2222-222222222222';

    it('resolves work_item structured payload to projectWorkItems with ?item= (not ?workItem=)', () => {
        const item: NotificationItem = {
            id: 'n1',
            projectId,
            organizationId: orgId,
            type: 'work_item_assigned',
            title: 'Fallback',
            message: 'Fallback msg',
            isRead: false,
            createdAt: '2026-12-11T10:00:00Z',
            payloadJson: JSON.stringify({
                titleKey: 'notifications.events.work_item_assigned.title',
                messageKey: 'notifications.events.work_item_assigned.message',
                params: { key: 'GF-024', title: 'Boss AI' },
                target: {
                    targetType: 'work_item',
                    organizationId: orgId,
                    projectId,
                    resourceKey: 'GF-024',
                    tab: 'acceptance',
                },
            }),
        };

        const route = resolveNotificationRoute(item, orgId, projectId) as { name: string; params: Record<string, string>; query: Record<string, string> };
        expect(route.name).toBe('projectWorkItems');
        expect(route.params).toEqual({ organizationId: orgId, projectId });
        expect(route.query).toEqual({ item: 'GF-024', tab: 'acceptance' });
    });

    it('resolves legacy pull-request query link (?pr=...) cleanly without trailing slash mismatch', () => {
        const item: NotificationItem = {
            id: 'n2',
            projectId,
            type: 'pr_review_requested',
            title: 'PR #7',
            message: 'Review requested',
            link: `/projects/${projectId}/pull-requests?pr=pr-guid-7`,
            isRead: false,
            createdAt: '2026-12-11T10:00:00Z',
        };
        const route = resolveNotificationRoute(item, orgId, projectId) as { name: string; query: Record<string, string> };
        expect(route.name).toBe('projectPullRequests');
        expect(route.query.pr).toBe('pr-guid-7');
    });

    it('never navigates to external URLs injected into legacy link field', () => {
        const item: NotificationItem = {
            id: 'n3',
            projectId,
            type: 'generic',
            title: 'Suspicious',
            message: 'Suspicious',
            link: 'https://evil.example.com/phishing?item=GF-001',
            isRead: false,
            createdAt: '2026-12-11T10:00:00Z',
        };
        const route = resolveNotificationRoute(item, orgId, projectId) as { name: string; params: Record<string, string> };
        expect(route.name).toBe('projectDetail');
        expect(route.params).toEqual({ organizationId: orgId, projectId });
    });

    it('resolves source_range, milestone, finding, and job targets accurately', () => {
        const src = resolveTargetRoute({
            targetType: 'source_range',
            organizationId: orgId,
            projectId,
            commitSha: 'abcdef1234567890',
            filePath: 'scripts/player.gd',
            startLine: 12,
            endLine: 18,
            threadId: 'th-1',
        }) as { name: string; query: Record<string, string> };
        expect(src.name).toBe('projectRepository');
        expect(src.query).toEqual({ commit: 'abcdef1234567890', path: 'scripts/player.gd', line: '12', endLine: '18', thread: 'th-1' });

        const ms = resolveTargetRoute({ targetType: 'milestone', organizationId: orgId, projectId, resourceId: 'ms-1' }) as { name: string; query: Record<string, string> };
        expect(ms.name).toBe('projectPlanning');
        expect(ms.query.milestone).toBe('ms-1');

        const job = resolveTargetRoute({ targetType: 'job', organizationId: orgId, projectId, resourceId: 'job-9' }) as { name: string; query: Record<string, string> };
        expect(job.name).toBe('projectJobs');
        expect(job.query.job).toBe('job-9');
    });

    it('translates structured payloadJson using i18n keys', () => {
        const item: NotificationItem = {
            id: 'n4',
            projectId,
            type: 'work_item_overdue',
            title: 'Raw English',
            message: 'Raw English msg',
            isRead: false,
            createdAt: '2026-12-11T10:00:00Z',
            payloadJson: JSON.stringify({
                titleKey: 'notifications.events.work_item_overdue.title',
                messageKey: 'notifications.events.work_item_overdue.message',
                params: { key: 'GF-007', title: 'Shader', dueDate: '2026-12-01' },
            }),
        };
        const out = formatNotificationText(
            item,
            (k, p) => `${k}:${p?.key ?? ''}`,
            () => true,
        );
        expect(out.title).toBe('notifications.events.work_item_overdue.title:GF-007');
        expect(out.message).toBe('notifications.events.work_item_overdue.message:GF-007');
    });
});
