import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { intelligenceApi, type BoundedDependencyGraph } from '@/api/intelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { setAppLocale } from '@/i18n';
import ProjectDependencyGraphView from './ProjectDependencyGraphView.vue';

vi.mock('@/api/intelligence.api');
vi.mock('@/api/repository/repository.api');
vi.mock('@/api/workspace/projects.api');
vi.mock('@/api/workspace/organizations.api');

const COMMIT_A = '1111111111111111111111111111111111111111';
const COMMIT_B = '2222222222222222222222222222222222222222';

const SAMPLE_GRAPH: BoundedDependencyGraph = {
    graphSnapshotId: 'gs-1',
    commitSha: COMMIT_A,
    graphHash: 'hash-1',
    totalNodes: 4,
    totalEdges: 3,
    cycleCount: 0,
    isTruncated: false,
    focusNodeKey: null,
    impactMode: false,
    nodes: [
        { nodeKey: 'res://scenes/overworld.tscn', nodeType: 'scene', filePath: 'res://scenes/overworld.tscn', label: 'overworld.tscn', inDegree: 0, outDegree: 3, isMissing: false, inCycle: false },
        { nodeKey: 'res://scripts/player.gd', nodeType: 'script', filePath: 'res://scripts/player.gd', label: 'player.gd', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false },
        { nodeKey: 'res://assets/hero.png', nodeType: 'asset', filePath: 'res://assets/hero.png', label: 'hero.png', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false },
        { nodeKey: 'res://missing/broken.tscn', nodeType: 'scene', filePath: 'res://missing/broken.tscn', label: 'broken.tscn', inDegree: 1, outDegree: 0, isMissing: true, inCycle: false },
    ],
    edges: [
        { sourceNodeKey: 'res://scenes/overworld.tscn', targetNodeKey: 'res://scripts/player.gd', relation: 'attaches', weight: 1 },
        { sourceNodeKey: 'res://scenes/overworld.tscn', targetNodeKey: 'res://assets/hero.png', relation: 'references', weight: 1 },
        { sourceNodeKey: 'res://scenes/overworld.tscn', targetNodeKey: 'res://missing/broken.tscn', relation: 'instances', weight: 1 },
    ],
    impactedNodeKeys: [],
};

async function mountCanvas() {
    const pinia = createPinia();
    setActivePinia(pinia);
    const router = createRouter({
        history: createMemoryHistory(),
        routes: [
            { path: '/organizations/:organizationId/projects/:projectId/graph', name: 'projectDependencyGraph', component: ProjectDependencyGraphView },
            { path: '/organizations/:organizationId/projects/:projectId/repository', name: 'projectRepository', component: ProjectDependencyGraphView },
            { path: '/organizations/:organizationId/projects/:projectId/scenes', name: 'projectScenes', component: ProjectDependencyGraphView },
            { path: '/organizations/:organizationId/projects/:projectId/assets', name: 'projectAssets', component: ProjectDependencyGraphView },
        ],
    });
    await router.push('/organizations/org-1/projects/proj-1/graph');
    const wrapper = mount(ProjectDependencyGraphView, {
        global: {
            plugins: [pinia, router],
            stubs: {
                VueFlow: { props: ['nodes', 'edges'], template: '<div class="vue-flow-stub"><slot /></div>' },
                Background: true,
                MiniMap: true,
            },
        },
    });
    await flushPromises();
    return { wrapper, router };
}

describe('ProjectDependencyGraphView interactive canvas & direct source inspection', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        window.localStorage.clear();
        setAppLocale('en-US');

        vi.mocked(organizationsApi.get).mockResolvedValue({
            data: { id: 'org-1', name: 'Pixel Studio', slug: 'pixel-studio', currentUserRole: 'organizationOwner', status: 'active', version: 1, createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z' },
        });
        vi.mocked(projectsApi.get).mockResolvedValue({
            data: { id: 'proj-1', organizationId: 'org-1', name: 'Starlight', slug: 'starlight', description: null, visibility: 'private', currentUserRole: 'projectOwner', status: 'active', version: 1, createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z' },
        });
        vi.mocked(intelligenceApi.listRevisions).mockResolvedValue({
            data: [
                { snapshotId: 's1', commitSha: COMMIT_A, shortSha: '11111111', branch: 'main', status: 'Completed', validationStatus: 'valid', godotVersion: '4.3', overallHealthScore: 92, sceneCount: 1, scriptCount: 1, assetCount: 1, findingCount: 0, createdAt: '2026-01-01T00:00:00Z' },
                { snapshotId: 's2', commitSha: COMMIT_B, shortSha: '22222222', branch: 'main', status: 'Completed', validationStatus: 'valid', godotVersion: '4.3', overallHealthScore: 88, sceneCount: 1, scriptCount: 1, assetCount: 1, findingCount: 1, createdAt: '2026-01-02T00:00:00Z' },
            ],
        });
        vi.mocked(intelligenceApi.getGraph).mockResolvedValue({ data: { ...SAMPLE_GRAPH } });
        vi.mocked(intelligenceApi.listScripts).mockResolvedValue({ data: [] });
        vi.mocked(intelligenceApi.listScenes).mockResolvedValue({ data: [] });
    });

    it('loads real revision-bound source code immediately when clicking a script node and escapes HTML safely', async () => {
        vi.mocked(repositoryApi.blob).mockResolvedValue({
            data: { commitSha: COMMIT_A, path: 'scripts/player.gd', content: 'extends CharacterBody2D\n# <script>bad()</script>\nvar hp := 100', size: 60 },
        });

        const { wrapper } = await mountCanvas();
        const playerBtn = wrapper.findAll('button').find(b => b.text().includes('player.gd'));
        expect(playerBtn).toBeDefined();
        await playerBtn!.trigger('click');
        await flushPromises();

        expect(repositoryApi.blob).toHaveBeenCalledWith('proj-1', COMMIT_A, 'scripts/player.gd');
        expect(wrapper.find('pre script').exists()).toBe(false);
        expect(wrapper.get('pre').text()).toContain('extends CharacterBody2D');
        expect(wrapper.get('pre').text()).toContain('var hp := 100');

        // Switching language to Vietnamese preserves selected node & loaded source code without refetching
        setAppLocale('vi-VN');
        await wrapper.vm.$nextTick();
        expect(wrapper.text()).toContain('Chỉ đọc');
        expect(wrapper.get('pre').text()).toContain('extends CharacterBody2D');
        expect(repositoryApi.blob).toHaveBeenCalledTimes(1);
        wrapper.unmount();
    });

    it('never calls repository blob endpoint for binary texture or missing resource nodes', async () => {
        const { wrapper } = await mountCanvas();

        const heroBtn = wrapper.findAll('button').find(b => b.text().includes('hero.png'));
        await heroBtn!.trigger('click');
        await flushPromises();
        expect(repositoryApi.blob).not.toHaveBeenCalled();
        expect(wrapper.text()).toContain('Binary asset file');

        const missingBtn = wrapper.findAll('button').find(b => b.text().includes('broken.tscn'));
        await missingBtn!.trigger('click');
        await flushPromises();
        expect(repositoryApi.blob).not.toHaveBeenCalled();
        expect(wrapper.text()).toContain('does not exist in commit');
        wrapper.unmount();
    });

    it('discards stale slow blob responses on rapid node selection (race-condition safety)', async () => {
        let resolveSlow!: (v: Awaited<ReturnType<typeof repositoryApi.blob>>) => void;
        vi.mocked(repositoryApi.blob)
            .mockReturnValueOnce(new Promise(res => { resolveSlow = res; }))
            .mockResolvedValueOnce({ data: { commitSha: COMMIT_A, path: 'scenes/overworld.tscn', content: '[gd_scene format=3]', size: 19 } });

        const { wrapper } = await mountCanvas();
        await wrapper.findAll('button').find(b => b.text().includes('player.gd'))!.trigger('click');
        await wrapper.findAll('button').find(b => b.text().includes('overworld.tscn'))!.trigger('click');
        await flushPromises();

        expect(wrapper.get('pre').text()).toContain('[gd_scene format=3]');

        // Now resolve the stale first request and verify it does NOT overwrite the newer file!
        resolveSlow({ data: { commitSha: COMMIT_A, path: 'scripts/player.gd', content: 'STALE_PLAYER_CONTENT', size: 20 } });
        await flushPromises();
        expect(wrapper.get('pre').text()).not.toContain('STALE_PLAYER_CONTENT');
        expect(wrapper.get('pre').text()).toContain('[gd_scene format=3]');
        wrapper.unmount();
    });

    it('provides an accessible tabular relationship view alternative', async () => {
        const { wrapper } = await mountCanvas();
        const tableBtn = wrapper.findAll('button').find(b => b.text().trim() === 'Table');
        await tableBtn!.trigger('click');
        await flushPromises();

        const table = wrapper.get('table');
        expect(table.text()).toContain('res://scenes/overworld.tscn');
        expect(table.text()).toContain('res://scripts/player.gd');
        expect(table.text()).toContain('Attaches');
        wrapper.unmount();
    });
});

describe('ProjectDependencyGraphView visual explorer modes', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        window.localStorage.clear();
        setAppLocale('en-US');

        vi.mocked(organizationsApi.get).mockResolvedValue({
            data: { id: 'org-1', name: 'Pixel Studio', slug: 'pixel-studio', currentUserRole: 'organizationOwner', status: 'active', version: 1, createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z' },
        });
        vi.mocked(projectsApi.get).mockResolvedValue({
            data: { id: 'proj-1', organizationId: 'org-1', name: 'Starlight', slug: 'starlight', description: null, visibility: 'private', currentUserRole: 'projectOwner', status: 'active', version: 1, createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z' },
        });
        vi.mocked(intelligenceApi.listRevisions).mockResolvedValue({
            data: [
                { snapshotId: 's1', commitSha: COMMIT_A, shortSha: '11111111', branch: 'main', status: 'Completed', validationStatus: 'valid', godotVersion: '4.3', overallHealthScore: 92, sceneCount: 1, scriptCount: 1, assetCount: 1, findingCount: 0, createdAt: '2026-01-01T00:00:00Z' },
            ],
        });
        vi.mocked(intelligenceApi.getGraph).mockResolvedValue({ data: { ...SAMPLE_GRAPH } });
        vi.mocked(intelligenceApi.listScripts).mockResolvedValue({ data: [] });
        vi.mocked(intelligenceApi.listScenes).mockResolvedValue({ data: [] });
        vi.mocked(intelligenceApi.listAssets).mockResolvedValue({ data: [] });
        vi.mocked(intelligenceApi.getHealth).mockResolvedValue({
            data: {
                reportId: 'hr-1',
                commitSha: COMMIT_A,
                overallScore: 88,
                structureScore: 90,
                dependencyScore: 85,
                assetScore: 92,
                securityScore: 95,
                maintainabilityScore: 80,
                totalIssues: 1,
                criticalCount: 1,
                warningCount: 0,
                infoCount: 0,
                parserVersion: '1.0.0',
                ruleSetVersion: '1.0.0',
                analysisProfileKey: 'default',
                executionMode: 'full',
                createdAt: '2026-01-01T00:00:00Z',
                findings: [
                    {
                        id: 'f-1',
                        stableFindingKey: 'f-1',
                        ruleCode: 'DEP-001',
                        category: 'Dependency',
                        severity: 'critical',
                        filePath: 'scripts/player.gd',
                        nodePath: null,
                        message: 'Missing preload target',
                        isSuppressed: false,
                        collaborationStatus: 'open',
                        priority: 'normal',
                        createdAt: '2026-01-01T00:00:00Z',
                    },
                ],
            },
        });
    });

    it('renders the four visualization modes in the mode selector', async () => {
        const { wrapper } = await mountCanvas();
        const modes = wrapper.findAll('[data-graph-mode]');
        expect(modes.map(m => m.attributes('data-graph-mode'))).toEqual(['hierarchy', 'module', 'focus', 'health']);
        expect(wrapper.find('[data-graph-mode="hierarchy"]').attributes('aria-pressed')).toBe('true');
        wrapper.unmount();
    });

    it('switches to Module Mode without refetching the graph payload', async () => {
        const { wrapper } = await mountCanvas();
        const initialCalls = vi.mocked(intelligenceApi.getGraph).mock.calls.length;

        await wrapper.find('[data-graph-mode="module"]').trigger('click');
        await flushPromises();

        expect(vi.mocked(intelligenceApi.getGraph).mock.calls.length).toBe(initialCalls);
        expect(wrapper.find('[data-graph-mode="module"]').attributes('aria-pressed')).toBe('true');
        // Module tree is exposed in the navigator.
        expect(wrapper.findAll('[data-module-key]').length).toBeGreaterThan(0);
        wrapper.unmount();
    });

    it('switches to Health Mode and loads the deterministic health report', async () => {
        const { wrapper } = await mountCanvas();

        await wrapper.find('[data-graph-mode="health"]').trigger('click');
        await flushPromises();

        expect(intelligenceApi.getHealth).toHaveBeenCalledWith('proj-1', COMMIT_A);
        expect(wrapper.find('[data-health-chip="true"]').exists()).toBe(true);
        wrapper.unmount();
    });

    it('switches to Focus Mode and refetches the graph rooted at the selected node', async () => {
        const { wrapper } = await mountCanvas();

        // Select a node first so a focus root exists.
        await wrapper.findAll('button').find(b => b.text().includes('player.gd'))!.trigger('click');
        await flushPromises();

        const callsBefore = vi.mocked(intelligenceApi.getGraph).mock.calls.length;
        await wrapper.find('[data-graph-mode="focus"]').trigger('click');
        await flushPromises();

        expect(vi.mocked(intelligenceApi.getGraph).mock.calls.length).toBeGreaterThan(callsBefore);
        const lastCall = vi.mocked(intelligenceApi.getGraph).mock.calls.at(-1)![2] as Record<string, unknown>;
        expect(lastCall.rootNodeKey).toBe('res://scripts/player.gd');
        wrapper.unmount();
    });

    it('collapses and expands a module in Module Mode', async () => {
        const { wrapper } = await mountCanvas();
        await wrapper.find('[data-graph-mode="module"]').trigger('click');
        await flushPromises();

        const moduleButton = wrapper.findAll('[data-module-key]')[0];
        expect(moduleButton).toBeDefined();
        const moduleKey = moduleButton!.attributes('data-module-key');
        expect(moduleButton!.attributes('aria-expanded')).toBe('true');

        await moduleButton!.trigger('click');
        await flushPromises();

        const collapsed = wrapper.findAll(`[data-module-key="${moduleKey}"]`)[0];
        expect(collapsed!.attributes('aria-expanded')).toBe('false');
        wrapper.unmount();
    });

    it('renders localized relation names in the table view', async () => {
        const { wrapper } = await mountCanvas();
        const tableBtn = wrapper.findAll('button').find(b => b.text().trim() === 'Table');
        await tableBtn!.trigger('click');
        await flushPromises();

        const table = wrapper.get('table');
        // Canonical parser relations render with their localized names.
        expect(table.text()).toContain('Attaches');
        expect(table.text()).toContain('References');
        expect(table.text()).toContain('Instances');
        expect(table.text()).not.toContain('>attaches<');
        wrapper.unmount();
    });

    it('adds a severity column in Health Mode', async () => {
        const { wrapper } = await mountCanvas();
        await wrapper.find('[data-graph-mode="health"]').trigger('click');
        await flushPromises();

        const tableBtn = wrapper.findAll('button').find(b => b.text().trim() === 'Table');
        await tableBtn!.trigger('click');
        await flushPromises();

        const headers = wrapper.findAll('th').map(h => h.text());
        expect(headers).toContain('Severity');
        wrapper.unmount();
    });

    it('keeps the node detail cache across a locale switch without refetching', async () => {
        vi.mocked(intelligenceApi.listScripts).mockResolvedValue({
            data: [
                {
                    id: 'sc-1',
                    filePath: 'scripts/player.gd',
                    className: 'Player',
                    extendsType: 'CharacterBody2D',
                    lineCount: 42,
                    publicMethodCount: 7,
                    signalCount: 3,
                    exportedPropertyCount: 2,
                    symbols: [],
                },
            ],
        });

        const { wrapper } = await mountCanvas();
        await wrapper.findAll('button').find(b => b.text().includes('player.gd'))!.trigger('click');
        await flushPromises();

        const listCalls = vi.mocked(intelligenceApi.listScripts).mock.calls.length;
        expect(listCalls).toBeGreaterThan(0);

        setAppLocale('vi-VN');
        await wrapper.vm.$nextTick();
        await flushPromises();

        // Locale switch must not trigger a metadata refetch.
        expect(vi.mocked(intelligenceApi.listScripts).mock.calls.length).toBe(listCalls);
        wrapper.unmount();
    });

    it('never requests a repository blob for missing nodes even after a mode switch', async () => {
        const { wrapper } = await mountCanvas();
        await wrapper.find('[data-graph-mode="module"]').trigger('click');
        await flushPromises();

        const missingBtn = wrapper.findAll('button').find(b => b.text().includes('broken.tscn'));
        await missingBtn!.trigger('click');
        await flushPromises();

        expect(repositoryApi.blob).not.toHaveBeenCalled();
        wrapper.unmount();
    });

    it('renders a single unified canvas toolbar instead of overlapping floating toolbars', async () => {
        const { wrapper } = await mountCanvas();
        // Exactly ONE toolbar element exists, and the mode selector lives inside it.
        expect(wrapper.findAll('.graph-toolbar')).toHaveLength(1);
        expect(wrapper.findAll('[role="toolbar"]')).toHaveLength(1);
        expect(wrapper.find('.graph-toolbar [data-graph-mode]').exists()).toBe(true);
        // The legacy independent floating bars must not come back.
        expect(wrapper.find('.graph-toolbar-layer .graph-toolbar-layer').exists()).toBe(false);
        wrapper.unmount();
    });

    it('places the zoom cluster in the canvas and keeps it separate from the toolbar', async () => {
        const { wrapper } = await mountCanvas();
        const zoom = wrapper.get('.graph-zoom-cluster');
        // Zoom controls are a distinct cluster, not a second toolbar competing for space.
        expect(zoom.find('.graph-toolbar').exists()).toBe(false);
        expect(zoom.findAll('button').length).toBeGreaterThanOrEqual(2);
        // Zoom lives in the graph view, not inside the toolbar layer.
        expect(wrapper.find('.graph-toolbar .graph-zoom-cluster').exists()).toBe(false);
        wrapper.unmount();
    });

    it('exposes every display action through the toolbar More menu on narrow canvases', async () => {
        const { wrapper } = await mountCanvas();
        // wrapper.get() throws when the element is missing, so reaching this line proves it exists.
        const more = wrapper.get('.graph-tool-more');
        await more.find('button').trigger('click');
        await wrapper.vm.$nextTick();
        const items = wrapper.findAll('.graph-more-item');
        // Grid, snap and legend remain reachable even when the inline group is hidden.
        const labels = items.map(i => i.text());
        expect(labels.some(l => l.includes('Toggle grid'))).toBe(true);
        expect(labels.some(l => l.includes('Snap to grid'))).toBe(true);
        expect(labels.some(l => l.includes('Legend'))).toBe(true);
        wrapper.unmount();
    });
});

