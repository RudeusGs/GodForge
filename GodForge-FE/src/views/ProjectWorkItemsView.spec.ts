import { beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createPinia } from 'pinia';
import ProjectWorkItemsView from './ProjectWorkItemsView.vue';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { deliveryApi, type WorkItemDetail, type WorkItemSummary } from '@/api/delivery.api';

vi.mock('@/api/workspace/organizations.api', () => ({ organizationsApi: { get: vi.fn() } }));
vi.mock('@/api/workspace/projects.api', () => ({
    projectsApi: {
        get: vi.fn(),
        listMembers: vi.fn(),
    },
}));
vi.mock('@/api/repository/repository.api', () => ({
    repositoryApi: {
        branches: vi.fn(),
    },
}));
vi.mock('@/api/delivery.api', async (importOriginal) => {
    const actual = await importOriginal<typeof import('@/api/delivery.api')>();
    return {
        ...actual,
        deliveryApi: {
            ...actual.deliveryApi,
            listWorkItems: vi.fn(),
            getWorkItem: vi.fn(),
            getDevelopmentPanel: vi.fn(),
            createWorkItem: vi.fn(),
            transitionWorkItem: vi.fn(),
            acceptWorkItem: vi.fn(),
            rejectWorkItem: vi.fn(),
            reopenWorkItem: vi.fn(),
            listMilestones: vi.fn(),
            listSprints: vi.fn(),
            listSavedFilters: vi.fn(),
            getProjectMyWork: vi.fn(),
            listEnrichedBranches: vi.fn(),
            listDiscussions: vi.fn(),
        },
    };
});

const org = { id: 'o1', name: 'Demo Studio', slug: 'demo', currentUserRole: 'organizationOwner', status: 'active', createdAt: '2026-12-01', updatedAt: '2026-12-01', version: 1 };
const project = { id: 'p1', organizationId: 'o1', name: 'Emberfall', slug: 'emberfall', description: 'Godot RPG', visibility: 'private', currentUserRole: 'projectOwner', status: 'active', createdAt: '2026-12-01', updatedAt: '2026-12-01', version: 1 };

function sampleItem(overrides: Partial<WorkItemSummary> = {}): WorkItemSummary {
    return {
        id: 'wi-1',
        projectId: 'p1',
        key: 'GF-001',
        title: 'Implement combat state machine',
        type: 'feature',
        status: 'ready',
        priority: 'high',
        workflowMode: 'code_review',
        reporterUserId: 'u1',
        reporterDisplayName: 'Ada',
        primaryAssigneeUserId: 'u1',
        primaryAssigneeDisplayName: 'Ada',
        reviewerUserId: null,
        reviewerDisplayName: null,
        acceptanceOwnerUserId: null,
        needsReassignment: false,
        reassignmentReason: null,
        startDate: '2026-12-01',
        dueDate: '2026-12-10',
        estimatedEffort: 5,
        estimationUnit: 'points',
        milestoneId: null,
        milestoneTitle: null,
        sprintId: null,
        parentWorkItemId: null,
        parentWorkItemKey: null,
        labels: [],
        isBlocked: false,
        blockedReason: null,
        excludeFromProgress: false,
        checklistCompleted: 0,
        checklistTotal: 0,
        linkedPrCount: 0,
        linkedFindingCount: 0,
        discussionCount: 0,
        boardColumnOrder: 0,
        version: 1,
        updatedAt: '2026-12-04T00:00:00Z',
        ...overrides,
    };
}

function sampleDetail(item: WorkItemSummary): WorkItemDetail {
    return {
        workItem: item,
        description: 'Combat details',
        acceptanceCriteria: ['All transitions deterministic'],
        subtasks: [],
        checklist: [],
        dependencies: [],
        effortLogs: [],
        statusHistory: [],
        gitLinks: [],
        findingLinks: [],
        attachments: [],
        acceptances: [],
        discussions: [],
        acceptanceGates: [],
        totalActualEffort: 0,
    };
}

async function mountView() {
    const router = createRouter({
        history: createMemoryHistory(),
        routes: [
            { path: '/organizations/:organizationId/projects/:projectId/work-items', name: 'projectWorkItems', component: ProjectWorkItemsView },
            { path: '/organizations/:organizationId/projects/:projectId/pull-requests', name: 'projectPullRequests', component: { template: '<div />' } },
        ],
    });
    await router.push('/organizations/o1/projects/p1/work-items');
    const wrapper = mount(ProjectWorkItemsView, { global: { plugins: [router, createPinia()] } });
    await flushPromises();
    return wrapper;
}

describe('ProjectWorkItemsView', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        vi.mocked(organizationsApi.get).mockResolvedValue({ data: org });
        vi.mocked(projectsApi.get).mockResolvedValue({ data: project });
        vi.mocked(projectsApi.listMembers).mockResolvedValue({
            data: [{ userId: 'u1', email: 'ada@demo.test', displayName: 'Ada', role: 'projectOwner', status: 'active', joinedAt: '2026-12-01T00:00:00Z', version: 1 }],
            meta: { page: 1, pageSize: 50, totalCount: 1 },
        });
        vi.mocked(deliveryApi.listMilestones).mockResolvedValue({ data: [] });
        vi.mocked(deliveryApi.listSprints).mockResolvedValue({ data: [] });
        vi.mocked(deliveryApi.listSavedFilters).mockResolvedValue({ data: [] });
        vi.mocked(repositoryApi.branches).mockResolvedValue({ data: [] });
        vi.mocked(deliveryApi.listEnrichedBranches).mockResolvedValue({ data: [] });
        vi.mocked(deliveryApi.listDiscussions).mockResolvedValue({ data: [], meta: { page: 1, pageSize: 50, totalCount: 0 } });
        vi.mocked(deliveryApi.listWorkItems).mockResolvedValue({
            data: [sampleItem()],
            meta: { page: 1, pageSize: 100, totalCount: 1 },
        });
        vi.mocked(deliveryApi.getWorkItem).mockResolvedValue({ data: sampleDetail(sampleItem()) });
    });

    it('renders work item cards on the Kanban board and rolls back status when server rejects a transition', async () => {
        vi.mocked(deliveryApi.transitionWorkItem).mockRejectedValue(new Error('Invalid transition'));

        const wrapper = await mountView();
        expect(wrapper.text()).toContain('GF-001');
        expect(wrapper.text()).toContain('Implement combat state machine');

        // Use keyboard-accessible status dropdown on the card to attempt a genuinely rejected move
        const moveSelect = wrapper.get('select[aria-label="Move status GF-001"]');
        await moveSelect.setValue('in_review');
        await flushPromises();

        expect(deliveryApi.transitionWorkItem).toHaveBeenCalledWith('p1', 'GF-001', {
            toStatus: 'in_review',
            expectedVersion: 1,
        });
        // Optimistic update rolled back and error banner shown
        const rolledBackSelect = wrapper.get('select[aria-label="Move status GF-001"]');
        expect((rolledBackSelect.element as HTMLSelectElement).value).toBe('ready');
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);
        wrapper.unmount();
    });

    it('uses canonical acceptance for Done without optimistic Done state, and collects reasons for cancel and reopen', async () => {
        let resolveAccept!: (val: { data: WorkItemDetail }) => void;
        const awaitingItem = sampleItem({ id: 'wi-1', key: 'GF-001', status: 'awaiting_acceptance', version: 2 });
        const doneItem = sampleItem({ id: 'wi-1', key: 'GF-001', status: 'done', version: 3 });
        const reopenedItem = sampleItem({ id: 'wi-1', key: 'GF-001', status: 'in_progress', version: 4 });
        const cancelledItem = sampleItem({ id: 'wi-1', key: 'GF-001', status: 'cancelled', version: 5 });

        vi.mocked(deliveryApi.listWorkItems).mockResolvedValue({
            data: [awaitingItem],
            meta: { page: 1, pageSize: 100, totalCount: 1 },
        });
        vi.mocked(deliveryApi.acceptWorkItem).mockImplementationOnce(() => new Promise(r => { resolveAccept = r; }));
        vi.mocked(deliveryApi.reopenWorkItem).mockResolvedValueOnce({ data: sampleDetail(reopenedItem) });
        vi.mocked(deliveryApi.transitionWorkItem).mockResolvedValueOnce({ data: sampleDetail(cancelledItem) });
        const promptSpy = vi.spyOn(window, 'prompt')
            .mockReturnValueOnce('Regression found in combat')
            .mockReturnValueOnce('Duplicate task');

        const wrapper = await mountView();
        const moveSelect = wrapper.get('select[aria-label="Move status GF-001"]');
        await moveSelect.setValue('done');

        // Must NEVER show Done before server accepts!
        expect(deliveryApi.acceptWorkItem).toHaveBeenCalledTimes(1);
        expect(deliveryApi.transitionWorkItem).not.toHaveBeenCalled();
        expect((wrapper.get('select[aria-label="Move status GF-001"]').element as HTMLSelectElement).value).toBe('awaiting_acceptance');

        // Resolve canonical acceptance -> now item transitions to Done
        resolveAccept({ data: sampleDetail(doneItem) });
        await flushPromises();
        expect((wrapper.get('select[aria-label="Move status GF-001"]').element as HTMLSelectElement).value).toBe('done');

        // Moving out of Done collects reason and calls canonical reopenWorkItem
        await wrapper.get('select[aria-label="Move status GF-001"]').setValue('in_progress');
        await flushPromises();
        expect(deliveryApi.reopenWorkItem).toHaveBeenCalledWith('p1', 'GF-001', expect.objectContaining({
            notes: 'Regression found in combat',
            expectedVersion: 3,
        }));

        // Moving to Cancelled collects reason and calls transitionWorkItem with reason
        await wrapper.get('select[aria-label="Move status GF-001"]').setValue('cancelled');
        await flushPromises();
        expect(deliveryApi.transitionWorkItem).toHaveBeenCalledWith('p1', 'GF-001', {
            toStatus: 'cancelled',
            reason: 'Duplicate task',
            expectedVersion: 4,
        });

        promptSpy.mockRestore();
        wrapper.unmount();
    });

    it('supports bounded pagination (100/page), distinguishes list load errors, and localizes acceptance gates', async () => {
        const itemWithGates = sampleItem({ id: 'wi-g', key: 'GF-010', status: 'awaiting_acceptance', version: 1 });
        const detailWithGates: WorkItemDetail = {
            ...sampleDetail(itemWithGates),
            acceptanceGates: [
                { gate: 'checklist', required: true, satisfied: false, detail: '1/2 checklist item(s) completed.' },
            ],
        };
        vi.mocked(deliveryApi.listWorkItems)
            .mockResolvedValueOnce({ data: [itemWithGates], meta: { page: 1, pageSize: 100, totalCount: 150 } })
            .mockResolvedValueOnce({ data: [sampleItem({ id: 'wi-p2', key: 'GF-101', title: 'Page 2 item' })], meta: { page: 2, pageSize: 100, totalCount: 150 } })
            .mockRejectedValueOnce(new Error('Database timeout'));
        vi.mocked(deliveryApi.getWorkItem).mockResolvedValue({ data: detailWithGates });
        vi.mocked(deliveryApi.getDevelopmentPanel).mockResolvedValue({ data: null as never });

        const wrapper = await mountView();
        expect(wrapper.text()).toContain('150');

        // Open detail & check localized gate label (no raw *required or raw snake_case key)
        await wrapper.get('article').trigger('click');
        await flushPromises();
        const accTabBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('accept') || b.text().toLowerCase().includes('nghiệm thu'))!;
        await accTabBtn.trigger('click');
        await flushPromises();
        expect(wrapper.text()).toContain('Checklist Completion');
        expect(wrapper.text()).not.toContain('*required');

        // Navigate to page 2
        const nextBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('next') || b.text().toLowerCase().includes('sau'))!;
        await nextBtn.trigger('click');
        await flushPromises();
        expect(deliveryApi.listWorkItems).toHaveBeenCalledWith('p1', expect.objectContaining({ page: 2, pageSize: 100 }));
        expect(wrapper.text()).toContain('GF-101');

        // Navigate back -> error shown distinctly with retry button
        const prevBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('prev') || b.text().toLowerCase().includes('trước'))!;
        await prevBtn.trigger('click');
        await flushPromises();
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);
        wrapper.unmount();
    });

    it('isolates acceptance drafts across work items, clears stale detail on switch/failure, and never submits A data to B', async () => {
        const itemA = sampleItem({ id: 'wi-a', key: 'GF-001', title: 'Item A', status: 'awaiting_acceptance', version: 2 });
        const itemB = sampleItem({ id: 'wi-b', key: 'GF-002', title: 'Item B', status: 'awaiting_acceptance', version: 5 });
        vi.mocked(deliveryApi.listWorkItems).mockResolvedValue({
            data: [itemA, itemB],
            meta: { page: 1, pageSize: 100, totalCount: 2 },
        });
        vi.mocked(deliveryApi.getDevelopmentPanel).mockResolvedValue({
            data: { canCreateHostedBranch: false, suggestedBranchName: 'feat/task', branches: [], pullRequests: [], commits: [] } as never,
        });
        vi.mocked(deliveryApi.getWorkItem).mockImplementation(async (_pid, key) => ({
            data: sampleDetail(key === 'GF-001' ? itemA : itemB),
        }));
        vi.mocked(deliveryApi.acceptWorkItem)
            .mockRejectedValueOnce(new Error('Gate blocked'))
            .mockResolvedValueOnce({ data: sampleDetail({ ...itemA, status: 'done', version: 3 }) });

        const wrapper = await mountView();

        // Open Item A and switch to Acceptance tab
        const cardA = wrapper.findAll('article').find(a => a.text().includes('GF-001'))!;
        await cardA.trigger('click');
        await flushPromises();
        const accTabBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('accept') || b.text().toLowerCase().includes('nghiệm thu'))!;
        await accTabBtn.trigger('click');
        await flushPromises();

        // Fill testing evidence, deliverables and notes for Item A
        const detailSection = wrapper.findAll('section').find(s => s.find('textarea').exists())!;
        const accInputs = detailSection.findAll('input[type="text"]');
        await accInputs[0]!.setValue('Evidence strictly for A');
        await accInputs[1]!.setValue('Deliverable A');
        const accTextareas = detailSection.findAll('textarea');
        await accTextareas[0]!.setValue('Notes strictly for A');

        // Submit fails -> A's draft MUST be preserved
        const acceptBtn = detailSection.get('button.gf-btn-primary');
        await acceptBtn.trigger('click');
        await flushPromises();
        expect(deliveryApi.acceptWorkItem).toHaveBeenCalledWith('p1', 'GF-001', expect.objectContaining({
            testingEvidence: 'Evidence strictly for A',
            deliverablesSummary: 'Deliverable A',
            notes: 'Notes strictly for A',
            expectedVersion: 2,
        }));
        expect((detailSection.findAll('input[type="text"]')[0]!.element as HTMLInputElement).value).toBe('Evidence strictly for A');

        // Switch to Item B -> A's drafts MUST NOT appear in Item B!
        const cardB = wrapper.findAll('article').find(a => a.text().includes('GF-002'))!;
        await cardB.trigger('click');
        await flushPromises();
        const detailSectionB = wrapper.findAll('section').find(s => s.find('textarea').exists())!;
        expect((detailSectionB.findAll('input[type="text"]')[0]!.element as HTMLInputElement).value).toBe('');
        expect((detailSectionB.findAll('textarea')[0]!.element as HTMLTextAreaElement).value).toBe('');

        // Switch back to Item A -> preserved draft is restored, second submit succeeds -> draft is CLEARED!
        await cardA.trigger('click');
        await flushPromises();
        const detailSectionA2 = wrapper.findAll('section').find(s => s.find('textarea').exists())!;
        expect((detailSectionA2.findAll('input[type="text"]')[0]!.element as HTMLInputElement).value).toBe('Evidence strictly for A');
        await detailSectionA2.get('button.gf-btn-primary').trigger('click');
        await flushPromises();
        expect((detailSectionA2.findAll('input[type="text"]')[0]!.element as HTMLInputElement).value).toBe('');

        // Failing read on B clears stale detail A!
        vi.mocked(deliveryApi.getWorkItem).mockRejectedValueOnce(new Error('Not found'));
        await cardB.trigger('click');
        await flushPromises();
        expect(wrapper.find('section textarea').exists()).toBe(false);
        wrapper.unmount();
    });
});
