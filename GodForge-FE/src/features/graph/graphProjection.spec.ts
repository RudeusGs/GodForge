import { describe, expect, it } from 'vitest';
import type { GraphEdgeItem, GraphNodeItem } from '@/api/intelligence.api';
import {
    aggregateDirectionalEdges,
    buildArchitectureProjection,
    buildFileFocusProjection,
    buildModuleExplorationProjection,
    buildSceneExplorationProjection,
    moduleNodeId,
} from './graphProjection';
import {
    computeArchitectureModuleLayout,
    computeFileFocusLayout,
    computeModuleExplorationLayout,
    computeSceneExplorationLayout,
} from './graphLayout';

const NODES: GraphNodeItem[] = [
    { nodeKey: 'res://scenes/main.tscn', nodeType: 'scene', filePath: 'res://scenes/main.tscn', label: 'main.tscn', inDegree: 0, outDegree: 3, isMissing: false, inCycle: false },
    { nodeKey: 'res://scenes/hud.tscn', nodeType: 'scene', filePath: 'res://scenes/hud.tscn', label: 'hud.tscn', inDegree: 1, outDegree: 1, isMissing: false, inCycle: false },
    { nodeKey: 'res://scripts/player.gd', nodeType: 'script', filePath: 'res://scripts/player.gd', label: 'player.gd', inDegree: 2, outDegree: 2, isMissing: false, inCycle: true },
    { nodeKey: 'res://scripts/inventory.gd', nodeType: 'script', filePath: 'res://scripts/inventory.gd', label: 'inventory.gd', inDegree: 1, outDegree: 1, isMissing: false, inCycle: true },
    { nodeKey: 'res://assets/hero.png', nodeType: 'asset', filePath: 'res://assets/hero.png', label: 'hero.png', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false },
];

const EDGES: GraphEdgeItem[] = [
    { sourceNodeKey: 'res://scenes/main.tscn', targetNodeKey: 'res://scenes/hud.tscn', relation: 'instances', weight: 1 },
    { sourceNodeKey: 'res://scenes/main.tscn', targetNodeKey: 'res://scripts/player.gd', relation: 'attaches', weight: 1 },
    { sourceNodeKey: 'res://scenes/main.tscn', targetNodeKey: 'res://scripts/player.gd', relation: 'references', weight: 2 },
    { sourceNodeKey: 'res://scenes/main.tscn', targetNodeKey: 'res://assets/hero.png', relation: 'uses', weight: 1 },
    { sourceNodeKey: 'res://scripts/player.gd', targetNodeKey: 'res://scripts/inventory.gd', relation: 'preload', weight: 1 },
    { sourceNodeKey: 'res://scripts/inventory.gd', targetNodeKey: 'res://scripts/player.gd', relation: 'references', weight: 1 },
    { sourceNodeKey: 'res://scenes/hud.tscn', targetNodeKey: 'res://scripts/player.gd', relation: 'references', weight: 1 },
];

describe('graphProjection — directional edge aggregation and exploration modes', () => {
    it('aggregates same-direction edges while strictly preserving opposite directions', () => {
        const lookup = new Map(NODES.map(n => [n.nodeKey, n]));
        const agg = aggregateDirectionalEdges(EDGES, lookup);

        // main.tscn -> player.gd had 2 edges (attaches:1, references:2) -> 1 aggregated edge with totalCount=3
        const mainToPlayer = agg.find(e => e.source === 'res://scenes/main.tscn' && e.target === 'res://scripts/player.gd');
        expect(mainToPlayer).toBeDefined();
        expect(mainToPlayer!.totalCount).toBe(3);
        expect(mainToPlayer!.relations).toHaveLength(2);
        expect(mainToPlayer!.isBidirectional).toBe(false);
        expect(mainToPlayer!.curveOffset).toBe(0);

        // player.gd <-> inventory.gd must remain TWO distinct directed edges with bidirectional curve offset
        const pToI = agg.find(e => e.source === 'res://scripts/player.gd' && e.target === 'res://scripts/inventory.gd');
        const iToP = agg.find(e => e.source === 'res://scripts/inventory.gd' && e.target === 'res://scripts/player.gd');
        expect(pToI).toBeDefined();
        expect(iToP).toBeDefined();
        expect(pToI!.isBidirectional).toBe(true);
        expect(iToP!.isBidirectional).toBe(true);
        expect(pToI!.curveOffset).toBeGreaterThan(0);
    });

    it('projects collapsed modules with exact inter-module relationship counts in Architecture mode', () => {
        const arch = buildArchitectureProjection(NODES, EDGES);
        expect(arch.modules.map(m => m.moduleKey)).toEqual(['assets', 'scenes', 'scripts']);

        const scenesToScripts = arch.edges.find(
            e => e.source === moduleNodeId('scenes') && e.target === moduleNodeId('scripts'),
        );
        expect(scenesToScripts).toBeDefined();
        // main->player (1+2) + hud->player (1) = 4
        expect(scenesToScripts!.totalCount).toBe(4);
        expect(scenesToScripts!.isModuleEdge).toBe(true);

        const positions = computeArchitectureModuleLayout(arch.modules, arch.edges, 'LR');
        expect(positions.size).toBe(3);
    });

    it('projects Module Exploration with collapsed external modules and expands them on demand', () => {
        const collapsed = buildModuleExplorationProjection(NODES, EDGES, 'scripts');
        expect(collapsed.internalNodes.map(n => n.label)).toEqual(['inventory.gd', 'player.gd']);
        expect(collapsed.collapsedExternalModules.map(m => m.moduleKey)).toEqual(['scenes']);
        expect(collapsed.externalNodes).toHaveLength(0);

        const expanded = buildModuleExplorationProjection(NODES, EDGES, 'scripts', new Set(['scenes']));
        expect(expanded.collapsedExternalModules).toHaveLength(0);
        expect(expanded.externalNodes.map(n => n.label)).toEqual(['hud.tscn', 'main.tscn']);

        const pos = computeModuleExplorationLayout(collapsed, 'LR');
        expect(pos.size).toBe(3); // 2 internal files + 1 collapsed external module
    });

    it('places center file in middle, incoming left, and outgoing right in File Focus mode', () => {
        const proj = buildFileFocusProjection(NODES, EDGES, 'res://scripts/player.gd');
        expect(proj.centerNode?.nodeKey).toBe('res://scripts/player.gd');
        expect(proj.incomingNodes.map(n => n.label)).toEqual(['hud.tscn', 'main.tscn']);
        expect(proj.bidirectionalNodes.map(n => n.label)).toEqual(['inventory.gd']);

        const pos = computeFileFocusLayout(proj);
        const centerX = pos.get('res://scripts/player.gd')!.x;
        const incomingX = pos.get('res://scenes/main.tscn')!.x;
        expect(incomingX).toBeLessThan(centerX);
    });

    it('groups scenes, attached scripts, and assets cleanly in Scene Exploration mode', () => {
        const proj = buildSceneExplorationProjection(NODES, EDGES);
        expect(proj.sceneNodes.map(n => n.label)).toEqual(['hud.tscn', 'main.tscn']);
        expect(proj.scriptNodes.map(n => n.label)).toEqual(['player.gd']);
        expect(proj.assetNodes.map(n => n.label)).toEqual(['hero.png']);

        const pos = computeSceneExplorationLayout(proj);
        expect(pos.size).toBe(4);
        // Attached script sits to the right of its owning scene
        expect(pos.get('res://scripts/player.gd')!.x).toBeGreaterThan(pos.get('res://scenes/main.tscn')!.x);
        // Asset band sits below the scene hierarchy
        expect(pos.get('res://assets/hero.png')!.y).toBeGreaterThan(pos.get('res://scenes/main.tscn')!.y);
    });
});
