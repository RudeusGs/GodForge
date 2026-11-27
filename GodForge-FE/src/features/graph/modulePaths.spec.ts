import { describe, expect, it } from 'vitest';
import type { GraphNodeItem } from '@/api/intelligence.api';
import {
    applyModuleCollapse,
    deriveModuleAssignment,
    deriveModuleAssignments,
    groupNodesByModule,
    MAX_MODULE_DEPTH,
    ROOT_MODULE_KEY,
    sortedModuleKeys,
    toPathSegments,
} from './modulePaths';

function node(nodeKey: string, filePath = nodeKey): GraphNodeItem {
    return {
        nodeKey,
        nodeType: 'asset',
        filePath,
        label: nodeKey.split('/').pop() ?? nodeKey,
        inDegree: 0,
        outDegree: 0,
        isMissing: false,
        inCycle: false,
    };
}

describe('modulePaths — path segmentation', () => {
    it('strips the res:// prefix and normalizes separators', () => {
        expect(toPathSegments('res://scripts/player.gd')).toEqual(['scripts', 'player.gd']);
        expect(toPathSegments('scripts\\player.gd')).toEqual(['scripts', 'player.gd']);
        expect(toPathSegments('/scripts//player.gd')).toEqual(['scripts', 'player.gd']);
    });

    it('returns an empty array for unusable input', () => {
        expect(toPathSegments('')).toEqual([]);
        expect(toPathSegments(null)).toEqual([]);
        expect(toPathSegments(undefined)).toEqual([]);
    });
});

describe('modulePaths — module derivation', () => {
    it('derives the directory module for a file path', () => {
        const assignment = deriveModuleAssignment('res://scripts/player.gd');
        expect(assignment.moduleKey).toBe('scripts');
        expect(assignment.moduleLabel).toBe('scripts');
        expect(assignment.segments).toEqual(['scripts']);
    });

    it('derives nested modules', () => {
        const assignment = deriveModuleAssignment('res://src/systems/movement/player.gd');
        expect(assignment.moduleKey).toBe('systems/movement');
        expect(assignment.moduleLabel).toBe('movement');
    });

    it('truncates deeply nested modules to the tail', () => {
        const assignment = deriveModuleAssignment('res://a/b/c/d/e/file.gd');
        expect(assignment.segments).toHaveLength(MAX_MODULE_DEPTH);
        expect(assignment.moduleKey).toBe('d/e');
    });

    it('falls back to the root module for path-less nodes', () => {
        expect(deriveModuleAssignment('').moduleKey).toBe(ROOT_MODULE_KEY);
        expect(deriveModuleAssignment(undefined).moduleKey).toBe(ROOT_MODULE_KEY);
    });

    it('uses the file itself as module when there is no directory', () => {
        expect(deriveModuleAssignment('project.godot').moduleKey).toBe('project.godot');
    });

    it('is deterministic for the same input', () => {
        const a = deriveModuleAssignment('res://src/scripts/player.gd');
        const b = deriveModuleAssignment('res://src/scripts/player.gd');
        expect(a).toEqual(b);
    });
});

describe('modulePaths — batch derivation and ordering', () => {
    const nodes = [
        node('res://scripts/player.gd'),
        node('res://scenes/main.tscn'),
        node('res://scripts/enemy.gd'),
        node('res://audio/sfx/jump.ogg'),
    ];

    it('derives assignments for every node', () => {
        const assignments = deriveModuleAssignments(nodes);
        expect(assignments.size).toBe(4);
        expect(assignments.get('res://scripts/player.gd')?.moduleKey).toBe('scripts');
        expect(assignments.get('res://audio/sfx/jump.ogg')?.moduleKey).toBe('audio/sfx');
    });

    it('orders module keys lexicographically, not by insertion', () => {
        const keys = sortedModuleKeys(nodes);
        expect(keys).toEqual(['audio/sfx', 'scenes', 'scripts']);
        expect([...keys].sort((a, b) => a.localeCompare(b))).toEqual(keys);
    });

    it('groups nodes by module in lexicographic module order', () => {
        const groups = groupNodesByModule(nodes);
        expect([...groups.keys()]).toEqual(['audio/sfx', 'scenes', 'scripts']);
        expect(groups.get('scripts')).toEqual(['res://scripts/enemy.gd', 'res://scripts/player.gd']);
    });

    it('produces the same module ordering regardless of node input order', () => {
        const reversed = [...nodes].reverse();
        expect(sortedModuleKeys(reversed)).toEqual(sortedModuleKeys(nodes));
    });
});

describe('modulePaths — collapse projection', () => {
    const nodes = [
        node('res://scripts/player.gd'),
        node('res://scenes/main.tscn'),
        node('res://scripts/enemy.gd'),
    ];

    it('returns all nodes when nothing is collapsed', () => {
        expect(applyModuleCollapse(nodes, new Set<string>())).toHaveLength(3);
    });

    it('removes nodes of a collapsed module only', () => {
        const collapsed = applyModuleCollapse(nodes, new Set(['scripts']));
        expect(collapsed.map(n => n.nodeKey)).toEqual(['res://scenes/main.tscn']);
    });

    it('supports multiple collapsed modules', () => {
        const collapsed = applyModuleCollapse(nodes, new Set(['scripts', 'scenes']));
        expect(collapsed).toHaveLength(0);
    });

    it('preserves the original node order', () => {
        const collapsed = applyModuleCollapse(nodes, new Set(['scenes']));
        expect(collapsed.map(n => n.nodeKey)).toEqual([
            'res://scripts/player.gd',
            'res://scripts/enemy.gd',
        ]);
    });
});
