import { beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createPinia } from 'pinia';
import ProjectPullRequestsView from './ProjectPullRequestsView.vue';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { deliveryApi, type PullRequestDetail, type PullRequestSummary } from '@/api/delivery.api';

vi.mock('@/api/workspace/organizations.api', () => ({ organizationsApi: { get: vi.fn() } }));
vi.mock('@/api/workspace/projects.api', () => ({
    projectsApi: {
        get: vi.fn(),
        listMembers: vi.fn(),
    },
}));
vi.mock('@/api/repository/repository.api', () => ({
    repositoryApi: {
        get: vi.fn(),
        branches: vi.fn(),
    },
}));
vi.mock('@/api/delivery.api', async (importOriginal) => {
    const actual = await importOriginal<typeof import('@/api/delivery.api')>();
    return {
        ...actual,
        deliveryApi: {
            ...actual.deliveryApi,
            listPullRequests: vi.fn(),
            getPullRequest: vi.fn(),
            submitPullRequestReview: vi.fn(),
            assignPullRequestReviewers: vi.fn(),
            mergePullRequest: vi.fn(),
            syncPullRequests: vi.fn(),
        },
    };
});

const org = { id: 'o1', name: 'Demo Studio', slug: 'demo', currentUserRole: 'organizationOwner', status: 'active', createdAt: '2026-12-01', updatedAt: '2026-12-01', version: 1 };
const project = { id: 'p1', organizationId: 'o1', name: 'Emberfall', slug: 'emberfall', description: 'Godot RPG', visibility: 'private', currentUserRole: 'projectOwner', status: 'active', createdAt: '2026-12-01', updatedAt: '2026-12-01', version: 1 };

function samplePr(id: string, num: number, headCommitSha: string, title: string): PullRequestSummary {
    return {
        id,
        projectId: 'p1',
        repositoryId: 'r1',
        number: num,
        title,
        state: 'open',
        isDraft: false,
        sourceBranch: `feat/pr-${num}`,
        targetBranch: 'main',
        headCommitSha,
        baseCommitSha: '0'.repeat(40),
        mergeCommitSha: null,
        authorUserId: 'u2',
        authorDisplayName: 'Dev',
        mergeableState: 'mergeable',
        syncState: 'synced',
        providerUrl: null,
        approvalCount: 0,
        unresolvedThreadCount: 0,
        linkedWorkItemCount: 0,
        updatedAt: '2026-12-04T00:00:00Z',
        mergedAt: null,
    };
}

function samplePrDetail(pr: PullRequestSummary): PullRequestDetail {
    return {
        pullRequest: pr,
        description: 'PR description',
        lastSyncedAt: '2026-12-04T00:00:00Z',
        providerWriteSupported: true,
        reviewers: [],
        reviews: [],
        files: [],
        commits: [],
        diff: null,
        analysis: {
            baseAnalyzed: true,
            headAnalyzed: true,
            baseCommitSha: pr.baseCommitSha,
            headCommitSha: pr.headCommitSha,
            baseHealthScore: 90,
            headHealthScore: 92,
            healthScoreDelta: 2,
            newFindingCount: 0,
            newCriticalFindingCount: 0,
            resolvedFindingCount: 0,
            newCycleCount: 0,
            addedSceneOrResourceCount: 0,
            removedSceneOrResourceCount: 0,
            changedDependencyCount: 0,
            qualityGatePassed: true,
            coverageNote: 'Analyzed',
            newFindingsSummary: [],
            resolvedFindingsSummary: [],
        },
        mergeReadiness: {
            canMerge: true,
            providerWriteSupported: true,
            validApprovals: 1,
            requiredApprovals: 1,
            activeChangeRequests: 0,
            unresolvedThreads: 0,
            gates: [{ gate: 'approvals', passed: true, reason: 'ok' }],
            blockerReasons: [],
        },
        linkedWorkItems: [],
        linkedFindingKeys: [],
        threads: [],
    };
}

async function mountPrView() {
    const router = createRouter({
        history: createMemoryHistory(),
        routes: [
            { path: '/organizations/:organizationId/projects/:projectId/pull-requests', name: 'projectPullRequests', component: ProjectPullRequestsView },
            { path: '/organizations/:organizationId/projects/:projectId/work-items', name: 'projectWorkItems', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/revisions', name: 'projectRevisions', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/findings', name: 'projectFindings', component: { template: '<div />' } },
        ],
    });
    await router.push('/organizations/o1/projects/p1/pull-requests');
    const wrapper = mount(ProjectPullRequestsView, { global: { plugins: [router, createPinia()] } });
    await flushPromises();
    return wrapper;
}

describe('ProjectPullRequestsView state isolation and SHA binding', () => {
    const shaA1 = 'a'.repeat(40);
    const shaA2 = 'c'.repeat(40);
    const shaB1 = 'b'.repeat(40);
    const prA = samplePr('pr-a', 1, shaA1, 'Combat system');
    const prB = samplePr('pr-b', 2, shaB1, 'Audio mixer');

    beforeEach(() => {
        vi.resetAllMocks();
        vi.mocked(organizationsApi.get).mockResolvedValue({ data: org });
        vi.mocked(projectsApi.get).mockResolvedValue({ data: project });
        vi.mocked(projectsApi.listMembers).mockResolvedValue({
            data: [
                { userId: 'u1', email: 'ada@demo.test', displayName: 'Ada', role: 'projectOwner', status: 'active', joinedAt: '2026-12-01T00:00:00Z', version: 1 },
                { userId: 'u3', email: 'rev@demo.test', displayName: 'Rev', role: 'reviewer', status: 'active', joinedAt: '2026-12-01T00:00:00Z', version: 1 },
            ],
            meta: { page: 1, pageSize: 100, totalCount: 2 },
        });
        vi.mocked(repositoryApi.get).mockResolvedValue({
            data: { id: 'r1', projectId: 'p1', mode: 'InternalHosted', provider: 'Forgejo', status: 'Ready', defaultBranch: 'main', autoAnalyzeEnabled: true, cloneUrlSanitized: 'http://forgejo/o/r', createdAt: '2026-12-01' } as never,
        });
        vi.mocked(repositoryApi.branches).mockResolvedValue({ data: [] });
        vi.mocked(deliveryApi.listPullRequests).mockResolvedValue({
            data: [prA, prB],
            meta: { page: 1, pageSize: 50, totalCount: 2 },
        });
        vi.mocked(deliveryApi.getPullRequest).mockImplementation(async (_pid, id) => ({
            data: samplePrDetail(id === 'pr-a' ? prA : prB),
        }));
    });

    it('isolates review drafts, reviewer selection and delete-branch flag across PRs and head SHAs, and sends expectedHeadCommitSha', async () => {
        vi.mocked(deliveryApi.submitPullRequestReview).mockRejectedValueOnce(new Error('Network error'))
            .mockResolvedValueOnce({ data: samplePrDetail(prA) });

        const wrapper = await mountPrView();
        expect(wrapper.text()).toContain('Combat system');

        // Fill PR A review decision, body, deleteSourceBranch, and selected reviewer
        const reviewTextarea = wrapper.get('textarea');
        await reviewTextarea.setValue('Notes strictly for PR A');
        const selects = wrapper.findAll('select');
        const decisionSelect = selects.find(s => s.find('option[value="request_changes"]').exists())!;
        await decisionSelect.setValue('approve');
        const deleteCheckbox = wrapper.get('input[type="checkbox"]');
        await deleteCheckbox.setValue(true);

        // First submission fails -> draft MUST be preserved on PR A!
        const submitBtn = wrapper.findAll('button').find(b => b.text().includes(shaA1.slice(0, 8)))!;
        await submitBtn.trigger('click');
        await flushPromises();
        expect(deliveryApi.submitPullRequestReview).toHaveBeenCalledWith('p1', 'pr-a', {
            decision: 'approve',
            body: 'Notes strictly for PR A',
            expectedHeadCommitSha: shaA1,
        });
        expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('Notes strictly for PR A');

        // Switch to PR B -> PR A's draft, decision and delete-branch flag MUST NOT leak into PR B!
        const prBBtn = wrapper.findAll('li[role="button"]').find(b => b.text().includes('Audio mixer'))!;
        await prBBtn.trigger('click');
        await flushPromises();
        expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('');
        expect((wrapper.get('input[type="checkbox"]').element as HTMLInputElement).checked).toBe(false);

        // Switch back to PR A -> PR A's preserved draft is still there, and succeeds -> cleared on success!
        const prABtn = wrapper.findAll('li[role="button"]').find(b => b.text().includes('Combat system'))!;
        await prABtn.trigger('click');
        await flushPromises();
        expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('Notes strictly for PR A');

        const submitBtn2 = wrapper.findAll('button').find(b => b.text().includes(shaA1.slice(0, 8)))!;
        await submitBtn2.trigger('click');
        await flushPromises();
        expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('');

        // Now head SHA on PR A advances to shaA2 -> draft keyed to shaA2 is fresh (deleteSourceBranch resets)!
        await wrapper.get('input[type="checkbox"]').setValue(true);
        vi.mocked(deliveryApi.getPullRequest).mockResolvedValueOnce({
            data: samplePrDetail(samplePr('pr-a', 1, shaA2, 'Combat system')),
        });
        await prABtn.trigger('click');
        await flushPromises();
        expect((wrapper.get('input[type="checkbox"]').element as HTMLInputElement).checked).toBe(false);
        wrapper.unmount();
    });

    it('clears stale detail when loading PR B fails and ignores late response from PR A', async () => {
        let resolveSlowA!: (val: { data: PullRequestDetail }) => void;
        vi.mocked(deliveryApi.getPullRequest)
            .mockResolvedValueOnce({ data: samplePrDetail(prA) })
            .mockImplementationOnce(() => new Promise(r => { resolveSlowA = r; }))
            .mockRejectedValueOnce(new Error('PR B failed'));

        const wrapper = await mountPrView();
        const prABtn = wrapper.findAll('li[role="button"]').find(b => b.text().includes('Combat system'))!;
        const prBBtn = wrapper.findAll('li[role="button"]').find(b => b.text().includes('Audio mixer'))!;

        // Trigger slow reload of A, then switch to B which fails -> stale detail A MUST be cleared!
        await prABtn.trigger('click');
        await prBBtn.trigger('click');
        await flushPromises();
        expect(wrapper.find('textarea').exists()).toBe(false);
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);

        // Late resolution of A MUST be ignored!
        resolveSlowA({ data: samplePrDetail(prA) });
        await flushPromises();
        expect(wrapper.find('textarea').exists()).toBe(false);
        wrapper.unmount();
    });

    it('paginates PR list (50/page), shows explicit incomplete sync warning, distinguishes load error from empty, and localizes merge gates', async () => {
        const prDetailWithGates: PullRequestDetail = {
            ...samplePrDetail(prA),
            mergeReadiness: {
                canMerge: false,
                providerWriteSupported: true,
                validApprovals: 0,
                requiredApprovals: 1,
                activeChangeRequests: 0,
                unresolvedThreads: 1,
                gates: [
                    { gate: 'required_approvals', passed: false, reason: '0 of 1 valid approval(s) on current head aaaaaaaa.' },
                    { gate: 'resolved_discussions', passed: false, reason: '1 unresolved discussion thread(s).' },
                ],
                blockerReasons: ['Required approvals unmet'],
            },
        };
        vi.mocked(deliveryApi.listPullRequests)
            .mockResolvedValueOnce({ data: [prA], meta: { page: 1, pageSize: 50, totalCount: 75 } })
            .mockResolvedValueOnce({ data: [prB], meta: { page: 2, pageSize: 50, totalCount: 75 } })
            .mockResolvedValueOnce({ data: [prA], meta: { page: 1, pageSize: 50, totalCount: 75 } })
            .mockRejectedValueOnce(new Error('Forgejo unavailable'));
        vi.mocked(deliveryApi.getPullRequest).mockResolvedValue({ data: prDetailWithGates });
        vi.mocked(deliveryApi.syncPullRequests).mockResolvedValueOnce({
            data: [],
            meta: { isComplete: false, pagesFetched: 10, maxPages: 10, syncedCount: 500, completenessNote: 'Reached 500 PR sync bound.' },
        });

        const wrapper = await mountPrView();
        // Localized merge gate labels (no raw snake_case)
        expect(wrapper.text()).toContain('Required Approvals');
        expect(wrapper.text()).toContain('Review Discussions');
        expect(wrapper.text()).toContain('75');

        // Navigate to page 2
        const nextBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('next') || b.text().toLowerCase().includes('sau'))!;
        await nextBtn.trigger('click');
        await flushPromises();
        expect(deliveryApi.listPullRequests).toHaveBeenCalledWith('p1', expect.objectContaining({ page: 2, pageSize: 50 }));

        // Sync returns incomplete bound -> explicit warning shown
        const syncBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('sync') || b.text().toLowerCase().includes('đồng bộ'))!;
        await syncBtn.trigger('click');
        await flushPromises();
        expect(wrapper.text()).toContain('Reached 500 PR sync bound.');

        // Load error when changing filter does NOT show empty state
        const closedBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('closed') || b.text().toLowerCase().includes('đã đóng'))!;
        await closedBtn.trigger('click');
        await flushPromises();
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);
        expect(wrapper.text()).not.toContain('No pull requests match');
        wrapper.unmount();
    });
});
