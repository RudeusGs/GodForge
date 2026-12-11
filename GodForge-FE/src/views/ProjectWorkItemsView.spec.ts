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
            createWorkItem: vi.fn(),
            transitionWorkItem: vi.fn(),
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

        // Use keyboard-accessible status dropdown on the card to attempt an invalid transition
        const moveSelect = wrapper.get('select[aria-label="Move status GF-001"]');
        await moveSelect.setValue('done');
        await flushPromises();

        expect(deliveryApi.transitionWorkItem).toHaveBeenCalledWith('p1', 'GF-001', {
            toStatus: 'done',
            expectedVersion: 1,
        });
        // Optimistic update rolled back and error banner shown
        const rolledBackSelect = wrapper.get('select[aria-label="Move status GF-001"]');
        expect((rolledBackSelect.element as HTMLSelectElement).value).toBe('ready');
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);
        wrapper.unmount();
    });
});
