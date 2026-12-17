import { describe, expect, it } from 'vitest';
import { moduleForPath, projectFeature } from './featureScope';
import type { BoundedDependencyGraph } from '@/api/intelligence.api';

describe('feature scope', () => {
    it('resolves nested project roots and matches backend directory rules', () => {
        expect(moduleForPath('game/src/Player/assets/run.png', 'game')).toBe('src/Player');
        expect(moduleForPath('game/project.godot', 'game')).toBe('root');
    });
    it('retains direct external edges but excludes unrelated edges', () => {
        const node = (key: string, path: string) => ({ nodeKey: key, filePath: path, nodeType: 'script', label: key, inDegree: 0, outDegree: 0, isMissing: false, inCycle: false });
        const graph: BoundedDependencyGraph = { graphSnapshotId: 'g', commitSha: 'c', graphHash: 'h', totalNodes: 3, totalEdges: 2, cycleCount: 0, isTruncated: false, impactMode: false, impactedNodeKeys: [], nodes: [node('a','game/src/player/a.gd'), node('b','game/src/combat/b.gd'), node('c','game/src/combat/c.gd')], edges: [{ sourceNodeKey: 'a', targetNodeKey: 'b', relation: 'load', weight: 1 }, { sourceNodeKey: 'b', targetNodeKey: 'c', relation: 'load', weight: 1 }] };
        const result = projectFeature(graph, 'src/player', 'game');
        expect(result.files.map(n => n.nodeKey)).toEqual(['a']);
        expect(result.relationships.map(r => r.target.nodeKey)).toEqual(['b']);
    });
});
