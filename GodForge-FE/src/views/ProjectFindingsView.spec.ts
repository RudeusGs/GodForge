import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { intelligenceApi } from '@/api/intelligence.api';
import { collaborationApi } from '@/api/collaboration.api';
import ProjectFindingsView from './ProjectFindingsView.vue';

vi.mock('@/api/workspace/organizations.api', () => ({ organizationsApi: { get: vi.fn() } }));
vi.mock('@/api/workspace/projects.api', () => ({
    projectsApi: {
        get: vi.fn(),
        listMembers: vi.fn(),
    },
}));
vi.mock('@/api/intelligence.api', () => ({
    intelligenceApi: {
        listRevisions: vi.fn(),
    },
}));
vi.mock('@/api/collaboration.api', () => ({
    collaborationApi: {
        listFindings: vi.fn(),
        getFinding: vi.fn(),
        assignFinding: vi.fn(),
        updateFindingStatus: vi.fn(),
        addFindingComment: vi.fn(),
    },
}));

const org = { id: 'o1', name: 'Demo Studio', slug: 'demo', currentUserRole: 'organizationOwner', status: 'active', createdAt: '2026-06-01', updatedAt: '2026-06-01', version: 1 };
const project = { id: 'p1', organizationId: 'o1', name: 'Emberfall RPG', slug: 'emberfall', description: 'RPG', visibility: 'private', currentUserRole: 'projectOwner', status: 'active', createdAt: '2026-06-01', updatedAt: '2026-06-01', version: 1 };

function finding(key: string, overrides: Record<string, unknown> = {}) {
    return {
        id: `id-${key}`,
        stableFindingKey: key,
        ruleCode: 'GODOT_RESOURCE_MISSING',
        severity: 'critical',
        category: 'Dependency',
        filePath: 'scenes/overworld.tscn',
        nodePath: null,
        message: `Missing res://${key}.tres`,
        recommendation: 'Restore file',
        status: 'open',
        priority: 'high',
        assigneeUserId: null,
        assigneeDisplayName: null,
        dueDate: null,
        version: 1,
        commentCount: 0,
        updatedAt: '2026-06-01T00:00:00Z',
        ...overrides,
    };
}

async function mountView() {
    const router = createRouter({
        history: createMemoryHistory(),
        routes: [
            { path: '/organizations/:organizationId/projects/:projectId', name: 'projectDetail', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/findings', name: 'projectFindings', component: ProjectFindingsView },
        ],
    });
    await router.push('/organizations/o1/projects/p1/findings');
    const wrapper = mount(ProjectFindingsView, { global: { plugins: [router] } });
    await flushPromises();
    return wrapper;
}

describe('ProjectFindingsView regression guards', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        vi.mocked(organizationsApi.get).mockResolvedValue({ data: org });
        vi.mocked(projectsApi.get).mockResolvedValue({ data: project });
        vi.mocked(intelligenceApi.listRevisions).mockResolvedValue({ data: [] });
        vi.mocked(projectsApi.listMembers).mockResolvedValue({
            data: [{
                userId: 'u1',
                email: 'ada@demo.test',
                displayName: 'Ada Lovelace',
                role: 'maintainer',
                status: 'active',
                joinedAt: '2026-06-01T00:00:00Z',
                version: 1,
            }],
            meta: { page: 1, pageSize: 50, totalCount: 1 },
        });
        vi.mocked(collaborationApi.listFindings).mockResolvedValue({
            data: [finding('k1')],
            meta: { page: 1, pageSize: 20, totalCount: 1 },
        });
        vi.mocked(collaborationApi.getFinding).mockResolvedValue({
            data: { finding: finding('k1'), comments: [], history: [] },
        });
    });

    it('requests a bounded page and reports the server total instead of a single window', async () => {
        vi.mocked(collaborationApi.listFindings).mockResolvedValue({
            data: [finding('k1')],
            meta: { page: 1, pageSize: 20, totalCount: 137 },
        });
        const wrapper = await mountView();

        expect(collaborationApi.listFindings).toHaveBeenCalledWith('p1', expect.objectContaining({ page: 1, pageSize: 20 }));
        expect(wrapper.text()).toContain('137');
        wrapper.unmount();
    });

    it('shows pagination controls and loads the next page on demand', async () => {
        vi.mocked(collaborationApi.listFindings).mockResolvedValue({
            data: [finding('k1')],
            meta: { page: 1, pageSize: 20, totalCount: 40 },
        });
        const wrapper = await mountView();

        const nextButton = wrapper.findAll('button').find(b => b.text().trim() === 'Next');
        expect(nextButton).toBeDefined();
        await nextButton!.trigger('click');
        await flushPromises();

        expect(collaborationApi.listFindings).toHaveBeenCalledWith('p1', expect.objectContaining({ page: 2 }));
        wrapper.unmount();
    });

    it('isolates the comment draft per finding so switching findings never leaks a draft', async () => {
        vi.mocked(collaborationApi.listFindings).mockResolvedValue({
            data: [finding('k1'), finding('k2')],
            meta: { page: 1, pageSize: 20, totalCount: 2 },
        });
        vi.mocked(collaborationApi.getFinding).mockImplementation(async (_p: string, key: string) => ({
            data: { finding: finding(key), comments: [], history: [] },
        }));

        const wrapper = await mountView();
        const commentInputs = () => wrapper.findAll('input').filter(i => i.attributes('placeholder')?.includes('remediation note'));
        expect(commentInputs().length).toBe(1);

        await commentInputs()[0]!.setValue('draft for k1');

        // Switch to the second finding.
        const secondFinding = wrapper.findAll('button').find(b => b.text().includes('k2'));
        await secondFinding!.trigger('click');
        await flushPromises();

        const afterSwitch = commentInputs();
        expect(afterSwitch.length).toBe(1);
        expect((afterSwitch[0]!.element as HTMLInputElement).value).toBe('');
        wrapper.unmount();
    });

    it('surfaces a failed mutation as an error instead of a success notice', async () => {
        vi.mocked(collaborationApi.updateFindingStatus).mockRejectedValue(new Error('network down'));
        const wrapper = await mountView();

        const updateButton = wrapper.findAll('button').find(b => b.text().includes('Update status'));
        await updateButton!.trigger('click');
        await flushPromises();

        expect(wrapper.find('[role="alert"]').exists()).toBe(true);
        expect(wrapper.find('[role="status"]').exists()).toBe(false);
        wrapper.unmount();
    });

    it('reports a successful mutation through the success channel', async () => {
        vi.mocked(collaborationApi.updateFindingStatus).mockResolvedValue({ data: finding('k1') });
        const wrapper = await mountView();

        const updateButton = wrapper.findAll('button').find(b => b.text().includes('Update status'));
        await updateButton!.trigger('click');
        await flushPromises();

        expect(wrapper.find('[role="alert"]').exists()).toBe(false);
        expect(wrapper.find('[role="status"]').exists()).toBe(true);
        wrapper.unmount();
    });
});
