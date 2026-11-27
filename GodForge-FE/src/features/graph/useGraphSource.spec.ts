import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { defineComponent, h, ref } from 'vue';
import { intelligenceApi, type GraphNodeItem } from '@/api/intelligence.api';
import { i18n } from '@/i18n';
import { useGraphSource } from './useGraphSource';

const projectId = 'project-1';
const commitSha = 'a'.repeat(40);

function makeNode(overrides: Partial<GraphNodeItem> = {}): GraphNodeItem {
    return {
        nodeKey: 'res://scripts/player.gd',
        nodeType: 'script',
        label: 'player.gd',
        filePath: 'res://scripts/player.gd',
        isMissing: false,
        ...overrides,
    } as GraphNodeItem;
}

/**
 * `useGraphSource` calls `useI18n()`, which requires an active component
 * instance. Mounting a trivial host component provides that context without
 * pulling the whole dependency graph view into the test.
 */
function setup(node: GraphNodeItem | null = makeNode()) {
    let source!: ReturnType<typeof useGraphSource>;
    const project = ref<{ id: string }>({ id: projectId });
    const commit = ref(commitSha);
    const selected = ref<GraphNodeItem | null>(node);

    const Host = defineComponent({
        setup() {
            source = useGraphSource(project as never, commit, selected as never);
            return () => h('div');
        },
    });

    const wrapper = mount(Host, { global: { plugins: [i18n] } });
    return { source, wrapper, project, commit, selected };
}

describe('useGraphSource — node detail loading', () => {
    beforeEach(() => {
        vi.restoreAllMocks();
    });

    it('loads and caches script metadata on the first request', async () => {
        const listScripts = vi.spyOn(intelligenceApi, 'listScripts').mockResolvedValue({
            data: [
                {
                    filePath: 'res://scripts/player.gd',
                    publicMethodCount: 4,
                    signalCount: 2,
                    exportedPropertyCount: 1,
                    extendsType: 'CharacterBody2D',
                    lineCount: 120,
                },
            ],
        } as never);

        const { source } = setup();
        const detail = await source.loadNodeDetail(makeNode());

        expect(detail?.publicMethodCount).toBe(4);
        expect(detail?.signalCount).toBe(2);
        expect(detail?.exportedPropertyCount).toBe(1);
        expect(detail?.extendsType).toBe('CharacterBody2D');
        expect(detail?.lineCount).toBe(120);
        expect(detail?.loaded).toBe(true);
        expect(listScripts).toHaveBeenCalledTimes(1);
        expect(source.nodeDetailCache.has('res://scripts/player.gd')).toBe(true);
    });

    it('serves repeated detail loads from the cache without a second request', async () => {
        const listScripts = vi.spyOn(intelligenceApi, 'listScripts').mockResolvedValue({
            data: [{ filePath: 'res://scripts/player.gd', publicMethodCount: 4 }],
        } as never);

        const { source } = setup();
        await source.loadNodeDetail(makeNode());
        const second = await source.loadNodeDetail(makeNode());

        expect(second?.publicMethodCount).toBe(4);
        expect(listScripts).toHaveBeenCalledTimes(1);
    });

    it('leaves unavailable counts undefined instead of fabricating zero', async () => {
        vi.spyOn(intelligenceApi, 'listScripts').mockResolvedValue({
            data: [{ filePath: 'res://scripts/player.gd' }],
        } as never);

        const { source } = setup();
        const detail = await source.loadNodeDetail(makeNode());

        expect(detail?.publicMethodCount).toBeUndefined();
        expect(detail?.signalCount).toBeUndefined();
        expect(detail?.loaded).toBe(true);
    });

    it('requests scene metadata with the corrected page size', async () => {
        const listScenes = vi.spyOn(intelligenceApi, 'listScenes').mockResolvedValue({
            data: [{ filePath: 'res://scenes/overworld.tscn', id: 'scene-1' }],
        } as never);
        vi.spyOn(intelligenceApi, 'getSceneDetail').mockResolvedValue({
            data: { scene: { nodeCount: 42, connectionCount: 87 } },
        } as never);

        const { source } = setup();
        const sceneNode = makeNode({
            nodeKey: 'res://scenes/overworld.tscn',
            nodeType: 'scene',
            label: 'overworld.tscn',
            filePath: 'res://scenes/overworld.tscn',
        });

        const detail = await source.loadNodeDetail(sceneNode);

        expect(listScenes).toHaveBeenCalledWith(
            projectId,
            commitSha,
            expect.objectContaining({ page: 1, pageSize: 50 }),
        );
        expect(detail?.sceneNodeCount).toBe(42);
        expect(detail?.sceneConnectionCount).toBe(87);
    });

    it('loads asset metadata for non-scene non-script nodes', async () => {
        const listAssets = vi.spyOn(intelligenceApi, 'listAssets').mockResolvedValue({
            data: [{ filePath: 'res://assets/hero.png', fileSizeBytes: 2048, assetType: 'Texture2D' }],
        } as never);

        const { source } = setup();
        const assetNode = makeNode({
            nodeKey: 'res://assets/hero.png',
            nodeType: 'asset',
            label: 'hero.png',
            filePath: 'res://assets/hero.png',
        });

        const detail = await source.loadNodeDetail(assetNode);

        expect(detail?.assetSizeBytes).toBe(2048);
        expect(detail?.assetType).toBe('Texture2D');
        expect(detail?.loaded).toBe(true);
        expect(listAssets).toHaveBeenCalledWith(
            projectId,
            commitSha,
            expect.objectContaining({ page: 1, pageSize: 50 }),
        );
    });

    it('never issues a request for a missing node', async () => {
        const listScripts = vi.spyOn(intelligenceApi, 'listScripts').mockResolvedValue({ data: [] } as never);
        const listAssets = vi.spyOn(intelligenceApi, 'listAssets').mockResolvedValue({ data: [] } as never);
        const listScenes = vi.spyOn(intelligenceApi, 'listScenes').mockResolvedValue({ data: [] } as never);

        const { source } = setup();
        const detail = await source.loadNodeDetail(makeNode({ isMissing: true }));

        expect(detail).toBeNull();
        expect(source.nodeDetail.value).toBeNull();
        expect(listScripts).not.toHaveBeenCalled();
        expect(listAssets).not.toHaveBeenCalled();
        expect(listScenes).not.toHaveBeenCalled();
    });
    it('invalidates a cached entry on demand', async () => {
        const listScripts = vi.spyOn(intelligenceApi, 'listScripts').mockResolvedValue({
            data: [{ filePath: 'res://scripts/player.gd', publicMethodCount: 4 }],
        } as never);

        const { source } = setup();
        await source.loadNodeDetail(makeNode());
        expect(source.nodeDetailCache.size).toBe(1);

        source.invalidateNodeDetail('res://scripts/player.gd');
        expect(source.nodeDetailCache.size).toBe(0);

        await source.loadNodeDetail(makeNode());
        expect(listScripts).toHaveBeenCalledTimes(2);
    });

    it('clears the node detail cache when the workspace is reset', async () => {
        vi.spyOn(intelligenceApi, 'listScripts').mockResolvedValue({
            data: [{ filePath: 'res://scripts/player.gd', publicMethodCount: 4 }],
        } as never);

        const { source } = setup();
        await source.loadNodeDetail(makeNode());
        expect(source.nodeDetailCache.size).toBe(1);

        source.clearSourceWorkspace();
        expect(source.nodeDetailCache.size).toBe(0);
    });
});

describe('useGraphSource — health findings', () => {
    beforeEach(() => {
        vi.restoreAllMocks();
    });

    it('loads health findings for the current revision', async () => {
        const getHealth = vi.spyOn(intelligenceApi, 'getHealth').mockResolvedValue({
            data: { findings: [{ nodeKey: 'res://scripts/player.gd', severity: 'high' }] },
        } as never);

        const { source } = setup(null);
        const findings = await source.loadHealthFindings();

        expect(getHealth).toHaveBeenCalledWith(projectId, commitSha);
        expect(findings).toHaveLength(1);
        expect(source.healthFindings.value).toHaveLength(1);
    });

    it('resolves to an empty list when the health report cannot be loaded', async () => {
        vi.spyOn(intelligenceApi, 'getHealth').mockRejectedValue(new Error('boom'));

        const { source } = setup(null);
        const findings = await source.loadHealthFindings();

        expect(findings).toEqual([]);
        expect(source.healthFindings.value).toEqual([]);
        expect(source.healthLoading.value).toBe(false);
    });

    it('returns an empty list without a request when no revision is selected', async () => {
        const getHealth = vi.spyOn(intelligenceApi, 'getHealth').mockResolvedValue({ data: {} } as never);

        const { source, commit } = setup(null);
        commit.value = '';
        const findings = await source.loadHealthFindings();

        expect(findings).toEqual([]);
        expect(getHealth).not.toHaveBeenCalled();
    });
});
