import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { intelligenceApi, type BoundedDependencyGraph } from '@/api/intelligence.api';
import { codeIntelligenceApi } from '@/api/codeIntelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { setAppLocale } from '@/i18n';
import ProjectDependencyGraphView from './ProjectDependencyGraphView.vue';

vi.mock('@/api/intelligence.api');
vi.mock('@/api/codeIntelligence.api');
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
                MiniMap: { template: '<div class="minimap-stub" />' },
                Teleport: true,
            },
        },
    });
    await flushPromises();
    return { wrapper, router };
}

function mockBaselineApis() {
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
    vi.mocked(intelligenceApi.listAssets).mockResolvedValue({ data: [] });
    vi.mocked(codeIntelligenceApi.searchSymbols).mockResolvedValue({ data: [] });
}

describe('ProjectDependencyGraphView interactive canvas & direct source inspection', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        window.localStorage.clear();
        setAppLocale('en-US');
        mockBaselineApis();
    });

    it('loads real revision-bound source code immediately when clicking a script node and escapes HTML safely', async () => {
        vi.mocked(repositoryApi.blob).mockResolvedValue({
            data: { commitSha: COMMIT_A, path: 'scripts/player.gd', content: 'extends CharacterBody2D\n# <script>bad()</script>\nvar hp := 100', size: 60 },
        });

        const { wrapper } = await mountCanvas();
        const playerBtn = wrapper.find('[data-nav-node="res://scripts/player.gd"]');
        expect(playerBtn.exists()).toBe(true);
        await playerBtn.trigger('click');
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

        await wrapper.find('[data-nav-node="res://assets/hero.png"]').trigger('click');
        await flushPromises();
        expect(repositoryApi.blob).not.toHaveBeenCalled();
        expect(wrapper.text()).toContain('Image');

        await wrapper.find('[data-nav-node="res://missing/broken.tscn"]').trigger('click');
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
        await wrapper.find('[data-nav-node="res://scripts/player.gd"]').trigger('click');
        await wrapper.find('[data-nav-node="res://scenes/overworld.tscn"]').trigger('click');
        await flushPromises();

        expect(wrapper.get('pre').text()).toContain('[gd_scene format=3]');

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

describe('ProjectDependencyGraphView Studio UX reengineering & exploration modes', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        window.localStorage.clear();
        setAppLocale('en-US');
        mockBaselineApis();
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

    it('renders the five exploration modes with Architecture as default and hides inspector & minimap initially', async () => {
        const { wrapper } = await mountCanvas();
        const modes = wrapper.findAll('[data-graph-mode]');
        expect(modes.map(m => m.attributes('data-graph-mode'))).toEqual(['architecture', 'module', 'focus', 'scene', 'health']);
        expect(wrapper.find('[data-graph-mode="architecture"]').attributes('aria-pressed')).toBe('true');

        // Inspector is closed by default until a node or edge is selected
        expect(wrapper.find('[role="tablist"]').exists()).toBe(false);
        // Minimap is hidden by default
        expect(wrapper.find('.minimap-stub').exists()).toBe(false);
        // Single unobtrusive status bar exists
        expect(wrapper.find('[data-testid="graph-status-bar"]').exists()).toBe(true);
        wrapper.unmount();
    });

    it('consolidates presets into a searchable dropdown instead of a multi-row preset pill wall', async () => {
        const { wrapper } = await mountCanvas();
        // Preset buttons are not dumped inline by default
        expect(wrapper.findAll('[data-preset-id]')).toHaveLength(0);

        await wrapper.get('[data-testid="preset-dropdown-trigger"]').trigger('click');
        await flushPromises();
        expect(wrapper.findAll('[data-preset-id]')).toHaveLength(11);

        // Search inside preset dropdown narrows list cleanly
        await wrapper.get('[data-testid="preset-search-input"]').setValue('Signal');
        await flushPromises();
        expect(wrapper.findAll('[data-preset-id]').map(el => el.attributes('data-preset-id'))).toEqual(['signal_flow']);
        wrapper.unmount();
    });

    it('removes duplicate node-type and depth filters from the GraphNavigator', async () => {
        const { wrapper } = await mountCanvas();
        const nav = wrapper.get('[data-testid="graph-navigator"]');
        expect(nav.findAll('select')).toHaveLength(0);
        expect(nav.findAll('input[type="checkbox"]')).toHaveLength(0);
        expect(nav.find('[data-testid="navigator-search-input"]').exists()).toBe(true);
        wrapper.unmount();
    });

    it('focuses a module when clicking a module row in the navigator without refetching', async () => {
        const { wrapper } = await mountCanvas();
        const initialCalls = vi.mocked(intelligenceApi.getGraph).mock.calls.length;

        const scenesModuleBtn = wrapper.get('[data-module-key="scenes"]');
        await scenesModuleBtn.trigger('click');
        await flushPromises();

        expect(vi.mocked(intelligenceApi.getGraph).mock.calls.length).toBe(initialCalls);
        expect(wrapper.find('[data-graph-mode="module"]').attributes('aria-pressed')).toBe('true');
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

        await wrapper.find('[data-nav-node="res://scripts/player.gd"]').trigger('click');
        await flushPromises();

        const callsBefore = vi.mocked(intelligenceApi.getGraph).mock.calls.length;
        await wrapper.find('[data-graph-mode="focus"]').trigger('click');
        await flushPromises();

        expect(vi.mocked(intelligenceApi.getGraph).mock.calls.length).toBeGreaterThan(callsBefore);
        const lastCall = vi.mocked(intelligenceApi.getGraph).mock.calls.at(-1)![2] as Record<string, unknown>;
        expect(lastCall.rootNodeKey).toBe('res://scripts/player.gd');
        wrapper.unmount();
    });

    it('opens the organized Advanced Filter Drawer with Apply, Reset and Clear actions', async () => {
        const { wrapper } = await mountCanvas();
        expect(wrapper.find('[data-testid="advanced-filter-body"]').exists()).toBe(false);

        await wrapper.get('[data-testid="toggle-advanced-filter-panel"]').trigger('click');
        await flushPromises();

        expect(wrapper.find('[data-testid="advanced-filter-body"]').exists()).toBe(true);
        expect(wrapper.find('[data-testid="filter-drawer-apply"]').exists()).toBe(true);
        expect(wrapper.find('[data-testid="filter-drawer-reset"]').exists()).toBe(true);
        expect(wrapper.find('[data-testid="filter-drawer-clear"]').exists()).toBe(true);
        wrapper.unmount();
    });

    it('keeps a single compact canvas toolbar, separate zoom cluster, and overflow menu with minimap toggle', async () => {
        const { wrapper } = await mountCanvas();
        expect(wrapper.findAll('.graph-toolbar')).toHaveLength(1);
        expect(wrapper.findAll('[role="toolbar"]')).toHaveLength(1);
        expect(wrapper.find('.graph-toolbar [data-testid="toggle-node-labels-btn"]').exists()).toBe(true);
        expect(wrapper.find('.graph-toolbar [data-testid="toggle-edge-labels-btn"]').exists()).toBe(true);

        const zoom = wrapper.get('.graph-zoom-cluster');
        expect(zoom.findAll('button').length).toBeGreaterThanOrEqual(3);

        // Minimap can be enabled from the overflow menu
        await wrapper.get('[data-testid="canvas-overflow-menu-btn"]').trigger('click');
        await flushPromises();
        const minimapBtn = wrapper.findAll('[role="menuitem"]').find(m => m.text().includes('Minimap'));
        expect(minimapBtn).toBeDefined();
        await minimapBtn!.trigger('click');
        await flushPromises();
        expect(wrapper.find('.minimap-stub').exists()).toBe(true);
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
        await wrapper.find('[data-nav-node="res://scripts/player.gd"]').trigger('click');
        await flushPromises();

        const listCalls = vi.mocked(intelligenceApi.listScripts).mock.calls.length;
        expect(listCalls).toBeGreaterThan(0);

        setAppLocale('vi-VN');
        await wrapper.vm.$nextTick();
        await flushPromises();

        expect(vi.mocked(intelligenceApi.listScripts).mock.calls.length).toBe(listCalls);
        wrapper.unmount();
    });
});
