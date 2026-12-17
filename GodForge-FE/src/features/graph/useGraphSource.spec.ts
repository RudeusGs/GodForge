import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { defineComponent, h, ref } from 'vue';
import { intelligenceApi, type GraphNodeItem } from '@/api/intelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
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

describe('useGraphSource — shared first-click metadata and blob race guards', () => {
    beforeEach(() => {
        vi.restoreAllMocks();
    });

    it('shares one lookup and populates both nodeDetail and sceneDetail/scriptMeta on first click', async () => {
        const listScenes = vi.spyOn(intelligenceApi, 'listScenes').mockResolvedValue({
            data: [{ filePath: 'res://scenes/level.tscn', id: 'scene-42' }],
        } as never);
        const getSceneDetail = vi.spyOn(intelligenceApi, 'getSceneDetail').mockResolvedValue({
            data: { scene: { id: 'scene-42', nodeCount: 12, connectionCount: 5 }, nodes: [], connections: [] },
        } as never);

        const sceneNode = makeNode({
            nodeKey: 'res://scenes/level.tscn',
            nodeType: 'scene',
            label: 'level.tscn',
            filePath: 'res://scenes/level.tscn',
        });
        const { source } = setup(sceneNode);

        // Even when both loaders are invoked together, they share ONE lookup and never invalidate each other.
        await Promise.all([
            source.loadSupplementalNodeMetadata(sceneNode),
            source.loadNodeDetail(sceneNode),
        ]);

        expect(listScenes).toHaveBeenCalledTimes(1);
        expect(getSceneDetail).toHaveBeenCalledTimes(1);
        expect(source.nodeDetail.value?.sceneNodeCount).toBe(12);
        expect(source.sceneDetail.value?.scene?.id).toBe('scene-42');
    });

    it('invalidates slow blob B when returning to cached A, whether B resolves or fails', async () => {
        let resolveB!: (val: never) => void;
        let rejectB!: (err: unknown) => void;
        const blobSpy = vi.spyOn(repositoryApi, 'blob')
            .mockResolvedValueOnce({ data: { path: 'scripts/a.gd', commitSha, content: 'content A', size: 9 } } as never)
            .mockImplementationOnce(() => new Promise(res => { resolveB = res as (val: never) => void; }))
            .mockImplementationOnce(() => new Promise((_res, rej) => { rejectB = rej; }));

        const { source } = setup();

        // Load & cache A
        await source.openSourceFile('scripts/a.gd');
        expect(source.currentSource.value?.content).toBe('content A');

        // Start slow B, then switch back to cached A -> B resolves late -> MUST be ignored!
        const slowBResolve = source.openSourceFile('scripts/b.gd');
        expect(source.sourceLoading.value).toBe(true);
        await source.openSourceFile('scripts/a.gd');
        expect(source.currentSource.value?.content).toBe('content A');
        expect(source.sourceLoading.value).toBe(false);

        resolveB({ data: { path: 'scripts/b.gd', commitSha, content: 'stale B', size: 7 } } as never);
        await slowBResolve;
        expect(source.currentSource.value?.content).toBe('content A');
        expect(source.sourceError.value).toBeNull();
        expect(source.sourceLoading.value).toBe(false);

        // Start slow C, switch back to cached A -> C fails late -> error MUST be ignored!
        const slowCFail = source.openSourceFile('scripts/c.gd');
        await source.openSourceFile('scripts/a.gd');
        rejectB(new Error('500 network fail'));
        await slowCFail;
        expect(source.currentSource.value?.content).toBe('content A');
        expect(source.sourceError.value).toBeNull();
        expect(source.sourceLoading.value).toBe(false);
        expect(blobSpy).toHaveBeenCalledTimes(3);
    });

    it('invalidates pending blob load on non-text selection, tab close, and unmount teardown', async () => {
        let resolveSlow!: (val: never) => void;
        vi.spyOn(repositoryApi, 'blob').mockImplementation(() => new Promise(res => { resolveSlow = res as (val: never) => void; }));

        const { source, wrapper } = setup();
        const pending = source.openSourceFile('scripts/slow.gd');
        expect(source.sourceLoading.value).toBe(true);

        // Select non-text binary asset -> invalidates pending text load
        await source.openSourceFile('assets/hero.png');
        expect(source.currentSource.value).toBeNull();
        expect(source.sourceLoading.value).toBe(false);

        resolveSlow({ data: { path: 'scripts/slow.gd', commitSha, content: 'stale', size: 5 } } as never);
        await pending;
        expect(source.currentSource.value).toBeNull();

        // Teardown invalidates pending load
        let resolveUnmount!: (val: never) => void;
        vi.spyOn(repositoryApi, 'blob').mockImplementationOnce(() => new Promise(res => { resolveUnmount = res as (val: never) => void; }));
        const pending2 = source.openSourceFile('scripts/unmount.gd');
        wrapper.unmount();
        resolveUnmount({ data: { path: 'scripts/unmount.gd', commitSha, content: 'after unmount', size: 13 } } as never);
        await pending2;
        expect(source.currentSource.value).toBeNull();
    });
});
