import { beforeEach, describe, expect, it } from 'vitest';
import type { GraphEdgeItem, GraphNodeItem } from '@/api/intelligence.api';
import {
    classifyGraphNode,
    clearGraphPrefs,
    computeGraphLayout,
    computeViewportBounds,
    cullNodesToViewport,
    isNodeWithinBounds,
    loadGraphPrefs,
    saveGraphPrefs,
    type NodePosition,
} from './graphLayout';
import { deriveModuleAssignments } from './modulePaths';

function buildSyntheticGraph(nodeCount: number): { nodes: GraphNodeItem[]; edges: GraphEdgeItem[] } {
    const types = ['scene', 'script', 'resource', 'shader', 'texture', 'audio'];
    const exts = ['.tscn', '.gd', '.tres', '.gdshader', '.png', '.ogg'];
    const nodes: GraphNodeItem[] = [];
    const edges: GraphEdgeItem[] = [];
    for (let i = 0; i < nodeCount; i++) {
        const idx = i % types.length;
        const path = `res://src/item_${i}${exts[idx]}`;
        nodes.push({
            nodeKey: path,
            nodeType: types[idx]!,
            filePath: path,
            label: `item_${i}${exts[idx]}`,
            inDegree: i > 0 ? 1 : 0,
            outDegree: i < nodeCount - 1 ? 2 : 0,
            isMissing: i === nodeCount - 1,
            inCycle: i === 2 || i === 3,
        });
        if (i > 0) {
            edges.push({ sourceNodeKey: nodes[Math.floor((i - 1) / 2)]!.nodeKey, targetNodeKey: path, relation: 'preload', weight: 1 });
        }
        if (i > 3 && i % 2 === 0) {
            edges.push({ sourceNodeKey: nodes[i - 2]!.nodeKey, targetNodeKey: path, relation: 'script', weight: 1 });
        }
    }
    return { nodes, edges };
}

/** Builds a graph where every node lives in one of three folders. */
function buildModuleGraph(): { nodes: GraphNodeItem[]; edges: GraphEdgeItem[] } {
    const folders = ['scripts', 'scenes', 'assets'];
    const nodes: GraphNodeItem[] = [];
    const edges: GraphEdgeItem[] = [];
    for (let i = 0; i < 24; i++) {
        const folder = folders[i % folders.length]!;
        const path = `res://${folder}/node_${i}.gd`;
        nodes.push({
            nodeKey: path,
            nodeType: 'script',
            filePath: path,
            label: `node_${i}.gd`,
            inDegree: 1,
            outDegree: 1,
            isMissing: false,
            inCycle: false,
        });
        if (i > 0) {
            edges.push({
                sourceNodeKey: nodes[Math.floor((i - 1) / 3)]!.nodeKey,
                targetNodeKey: path,
                relation: 'preload',
                weight: 1,
            });
        }
    }
    return { nodes, edges };
}

describe('graphLayout engine and scoped visual persistence', () => {
    beforeEach(() => {
        window.localStorage.clear();
    });

    it('classifies semantic Godot node types accurately including missing resources', () => {
        expect(classifyGraphNode({ nodeKey: 'res://scenes/main.tscn', nodeType: 'scene', filePath: 'res://scenes/main.tscn', label: 'main.tscn', inDegree: 0, outDegree: 2, isMissing: false, inCycle: false })).toBe('scene');
        expect(classifyGraphNode({ nodeKey: 'res://scripts/player.gd', nodeType: 'script', filePath: 'res://scripts/player.gd', label: 'player.gd', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false })).toBe('script');
        expect(classifyGraphNode({ nodeKey: 'res://shaders/water.gdshader', nodeType: 'asset', filePath: 'res://shaders/water.gdshader', label: 'water.gdshader', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false })).toBe('shader');
        expect(classifyGraphNode({ nodeKey: 'res://assets/hero.png', nodeType: 'asset', filePath: 'res://assets/hero.png', label: 'hero.png', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false })).toBe('texture');
        expect(classifyGraphNode({ nodeKey: 'res://audio/jump.ogg', nodeType: 'asset', filePath: 'res://audio/jump.ogg', label: 'jump.ogg', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false })).toBe('audio');
        expect(classifyGraphNode({ nodeKey: 'res://missing.tscn', nodeType: 'scene', filePath: 'res://missing.tscn', label: 'missing.tscn', inDegree: 1, outDegree: 0, isMissing: true, inCycle: false })).toBe('missing');
    });

    it('classifies .gdshader before .tres and treats .res as a resource', () => {
        expect(classifyGraphNode({ nodeKey: 'res://a.gdshader', nodeType: 'asset', filePath: 'res://a.gdshader', label: 'a', inDegree: 0, outDegree: 0, isMissing: false, inCycle: false })).toBe('shader');
        expect(classifyGraphNode({ nodeKey: 'res://a.tres', nodeType: 'asset', filePath: 'res://a.tres', label: 'a', inDegree: 0, outDegree: 0, isMissing: false, inCycle: false })).toBe('resource');
        expect(classifyGraphNode({ nodeKey: 'res://a.res', nodeType: 'asset', filePath: 'res://a.res', label: 'a', inDegree: 0, outDegree: 0, isMissing: false, inCycle: false })).toBe('resource');
    });

    it('computes deterministic LR, TB, and Radial layouts and respects dragged overrides', () => {
        const { nodes, edges } = buildSyntheticGraph(12);
        const lr = computeGraphLayout(nodes, edges, 'LR');
        const tb = computeGraphLayout(nodes, edges, 'TB');
        const radial = computeGraphLayout(nodes, edges, 'radial');

        expect(lr.size).toBe(12);
        expect(tb.size).toBe(12);
        expect(radial.size).toBe(12);

        const override = { [nodes[0]!.nodeKey]: { x: 777, y: 888 } };
        const withOverride = computeGraphLayout(nodes, edges, 'LR', override);
        expect(withOverride.get(nodes[0]!.nodeKey)).toEqual({ x: 777, y: 888 });
    });

    it('persists only visual layout preferences scoped by user, project, and commit SHA', () => {
        const keyParams = { userId: 'u-1', projectId: 'p-1', commitSha: 'abcdef1234567890' };
        saveGraphPrefs(keyParams.userId, keyParams.projectId, keyParams.commitSha, {
            layoutMode: 'TB',
            showGrid: false,
            snapToGrid: true,
            navigatorOpen: true,
            positions: { 'res://scripts/player.gd': { x: 120, y: 240 } },
        });

        const loaded = loadGraphPrefs(keyParams.userId, keyParams.projectId, keyParams.commitSha);
        expect(loaded?.layoutMode).toBe('TB');
        expect(loaded?.snapToGrid).toBe(true);
        expect(loaded?.positions?.['res://scripts/player.gd']).toEqual({ x: 120, y: 240 });

        // Isolated across different commit SHA or project
        expect(loadGraphPrefs(keyParams.userId, keyParams.projectId, '9999999999999999')).toBeNull();
        expect(loadGraphPrefs(keyParams.userId, 'p-other', keyParams.commitSha)).toBeNull();

        clearGraphPrefs(keyParams.userId, keyParams.projectId, keyParams.commitSha);
        expect(loadGraphPrefs(keyParams.userId, keyParams.projectId, keyParams.commitSha)).toBeNull();
    });

    it('computes 100-node and 250-node graph layouts rapidly within performance budget', () => {
        const g100 = buildSyntheticGraph(100);
        const t0 = performance.now();
        const res100 = computeGraphLayout(g100.nodes, g100.edges, 'LR');
        const ms100 = performance.now() - t0;

        const g250 = buildSyntheticGraph(250);
        const t1 = performance.now();
        const res250 = computeGraphLayout(g250.nodes, g250.edges, 'LR');
        const ms250 = performance.now() - t1;

        expect(res100.size).toBe(100);
        expect(res250.size).toBe(250);
        expect(ms100).toBeLessThan(1000);
        expect(ms250).toBeLessThan(2000);
    });
});

describe('graphLayout — module-aware layout', () => {
    it('lays out module mode deterministically and produces the same result for the same input', () => {
        const { nodes, edges } = buildModuleGraph();
        const assignments = deriveModuleAssignments(nodes);

        const first = computeGraphLayout(nodes, edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: assignments,
        });
        const second = computeGraphLayout(nodes, edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: assignments,
        });

        expect(first.size).toBe(nodes.length);
        for (const [key, pos] of first.entries()) {
            expect(second.get(key)).toEqual(pos);
        }
    });

    it('orders modules lexicographically, not by node insertion order', () => {
        const { nodes, edges } = buildModuleGraph();
        const reversed = [...nodes].reverse();
        const assignments = deriveModuleAssignments(reversed);

        const forwardPositions = computeGraphLayout(nodes, edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: deriveModuleAssignments(nodes),
        });
        const reversePositions = computeGraphLayout(reversed, edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: assignments,
        });

        // Each module's nodes must share a stable relative position.
        const moduleOf = (nodeKey: string) => nodeKey.replace('res://', '').split('/')[0]!;
        for (const [key, pos] of forwardPositions.entries()) {
            expect(reversePositions.get(key)).toEqual(pos);
        }
        // Modules are stacked in lexicographic order: assets before scenes before scripts.
        const minYOf = (folder: string) => Math.min(
            ...[...forwardPositions.entries()]
                .filter(([key]) => moduleOf(key) === folder)
                .map(([, pos]) => pos.y),
        );
        expect(minYOf('assets')).toBeLessThan(minYOf('scenes'));
        expect(minYOf('scenes')).toBeLessThan(minYOf('scripts'));
    });

    it('excludes collapsed modules from the module layout', () => {
        const { nodes, edges } = buildModuleGraph();
        const assignments = deriveModuleAssignments(nodes);

        const collapsed = computeGraphLayout(nodes, edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: assignments,
            collapsedModules: new Set(['assets']),
        });

        const collapsedCount = [...collapsed.keys()].filter(k => k.includes('/assets/')).length;
        expect(collapsedCount).toBe(0);
        expect(collapsed.size).toBeLessThan(nodes.length);
    });

    it('is cycle-safe: a cyclic dependency graph still lays out every node exactly once', () => {
        const nodes: GraphNodeItem[] = [];
        const edges: GraphEdgeItem[] = [];
        for (let i = 0; i < 6; i++) {
            const path = `res://mod_${i % 2}/node_${i}.gd`;
            nodes.push({
                nodeKey: path,
                nodeType: 'script',
                filePath: path,
                label: `node_${i}.gd`,
                inDegree: 2,
                outDegree: 2,
                isMissing: false,
                inCycle: true,
            });
        }
        // Full cycle between every node.
        for (let i = 0; i < nodes.length; i++) {
            edges.push({
                sourceNodeKey: nodes[i]!.nodeKey,
                targetNodeKey: nodes[(i + 1) % nodes.length]!.nodeKey,
                relation: 'preload',
                weight: 1,
            });
        }

        const positions = computeGraphLayout(nodes, edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: deriveModuleAssignments(nodes),
        });
        expect(positions.size).toBe(nodes.length);
    });

    it('keeps the module layout within the performance budget for 100+ nodes', () => {
        const g = buildSyntheticGraph(120);
        const assignments = deriveModuleAssignments(g.nodes);
        const t0 = performance.now();
        const positions = computeGraphLayout(g.nodes, g.edges, 'LR', undefined, {
            graphMode: 'module',
            moduleAssignments: assignments,
        });
        const elapsed = performance.now() - t0;

        expect(positions.size).toBe(120);
        expect(elapsed).toBeLessThan(1000);
    });
});

describe('graphLayout — viewport culling', () => {
    it('computes viewport bounds from the pan/zoom transform', () => {
        const bounds = computeViewportBounds({ x: 0, y: 0, zoom: 1 }, 1000, 800);
        expect(bounds.x).toBe(0);
        expect(bounds.y).toBe(0);
        expect(bounds.width).toBe(1000);
        expect(bounds.height).toBe(800);
    });

    it('accounts for pan offset and zoom level', () => {
        const bounds = computeViewportBounds({ x: -200, y: -100, zoom: 2 }, 1000, 800);
        expect(bounds.x).toBe(100);
        expect(bounds.y).toBe(50);
        expect(bounds.width).toBe(500);
        expect(bounds.height).toBe(400);
    });

    it('falls back to a safe transform for invalid viewport input', () => {
        const bounds = computeViewportBounds(null, 1000, 800);
        expect(bounds.width).toBe(1000);
        expect(bounds.height).toBe(800);
    });

    it('detects whether a node intersects the viewport', () => {
        const bounds = { x: 0, y: 0, width: 500, height: 500 };
        expect(isNodeWithinBounds({ x: 10, y: 10 }, bounds)).toBe(true);
        expect(isNodeWithinBounds({ x: 900, y: 900 }, bounds)).toBe(false);
        expect(isNodeWithinBounds({ x: -300, y: 10 }, bounds)).toBe(false);
        expect(isNodeWithinBounds(undefined, bounds)).toBe(false);
        expect(isNodeWithinBounds({ x: 900, y: 900 }, null)).toBe(true);
    });

    it('culls only the nodes outside the viewport', () => {
        const nodes: GraphNodeItem[] = [];
        const positions = new Map<string, NodePosition>();
        for (let i = 0; i < 5; i++) {
            const path = `res://n_${i}.gd`;
            nodes.push({
                nodeKey: path,
                nodeType: 'script',
                filePath: path,
                label: `n_${i}`,
                inDegree: 0,
                outDegree: 0,
                isMissing: false,
                inCycle: false,
            });
            positions.set(path, { x: i * 100, y: 0 });
        }

        const bounds = { x: 0, y: 0, width: 250, height: 500 };
        const visible = cullNodesToViewport(nodes, positions, bounds);
        expect(visible.length).toBeLessThan(nodes.length);
        expect(visible.map(n => n.nodeKey)).toContain('res://n_0.gd');
    });

    it('returns all nodes when culling is disabled', () => {
        const { nodes } = buildSyntheticGraph(6);
        expect(cullNodesToViewport(nodes, new Map(), null)).toHaveLength(6);
    });
});
