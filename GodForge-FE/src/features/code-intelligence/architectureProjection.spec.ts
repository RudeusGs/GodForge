import { describe, expect, it } from 'vitest';
import type { CodeModule, CodeModuleEdge } from '@/api/codeIntelligence.api';
import {
    buildModuleTree,
    computeModuleDegrees,
    MAX_ARCHITECTURE_EDGES,
    MAX_ARCHITECTURE_NODES,
    projectArchitecture,
} from './architectureProjection';

function module(moduleKey: string, overrides: Partial<CodeModule> = {}): CodeModule {
    const label = moduleKey.split('/').pop() ?? moduleKey;
    return {
        moduleKey,
        label,
        detectionBasis: 'directory',
        fileCount: 1,
        sceneCount: 0,
        scriptCount: 1,
        resourceCount: 0,
        assetCount: 0,
        symbolCount: 2,
        referenceCount: 3,
        ...overrides,
    };
}

function edge(sourceModuleKey: string, targetModuleKey: string, overrides: Partial<CodeModuleEdge> = {}): CodeModuleEdge {
    return {
        sourceModuleKey,
        targetModuleKey,
        relationKind: 'method_call',
        referenceCount: 1,
        fileEdgeCount: 1,
        ...overrides,
    };
}

describe('architectureProjection — projection', () => {
    const modules = [module('scripts'), module('scenes'), module('systems/movement')];
    const edges = [edge('scripts', 'scenes'), edge('systems/movement', 'scripts')];

    it('projects every module into a node', () => {
        const projection = projectArchitecture(modules, edges);
        expect(projection.nodes.map(n => n.id)).toEqual(['scenes', 'scripts', 'systems/movement']);
    });

    it('projects every module edge into an edge', () => {
        const projection = projectArchitecture(modules, edges);
        expect(projection.edges).toHaveLength(2);
        expect(projection.edges[0]!.id).toBe('scripts->scenes:method_call');
    });

    it('reports no truncation for a small project', () => {
        const projection = projectArchitecture(modules, edges);
        expect(projection.isTruncated).toBe(false);
        expect(projection.totalModules).toBe(3);
    });

    it('drops an edge whose endpoint is not rendered', () => {
        const projection = projectArchitecture(modules, [edge('scripts', 'not-rendered')]);
        expect(projection.edges).toHaveLength(0);
    });

    it('drops a self-referencing module edge', () => {
        const projection = projectArchitecture(modules, [edge('scripts', 'scripts')]);
        expect(projection.edges).toHaveLength(0);
    });

    it('truncates explicitly when the node budget is exceeded', () => {
        const many = Array.from({ length: 12 }, (_, i) => module(`m${String(i).padStart(2, '0')}`));
        const projection = projectArchitecture(many, [], 10);
        expect(projection.nodes).toHaveLength(10);
        expect(projection.isTruncated).toBe(true);
        expect(projection.totalModules).toBe(12);
    });

    it('truncates explicitly when the edge budget is exceeded', () => {
        const modules = [module('a'), module('b'), module('c')];
        const edges = [edge('a', 'b'), edge('a', 'c'), edge('b', 'c')];
        const projection = projectArchitecture(modules, edges, MAX_ARCHITECTURE_NODES, 2);
        expect(projection.edges).toHaveLength(2);
        expect(projection.isTruncated).toBe(true);
    });

    it('is deterministic regardless of the input order', () => {
        const a = projectArchitecture([...modules].reverse(), [...edges].reverse());
        const b = projectArchitecture(modules, edges);
        expect(a.nodes.map(n => n.id)).toEqual(b.nodes.map(n => n.id));
        expect(a.edges.map(e => e.id)).toEqual(b.edges.map(e => e.id));
    });

    it('exposes the documented defaults', () => {
        expect(MAX_ARCHITECTURE_NODES).toBeGreaterThan(0);
        expect(MAX_ARCHITECTURE_EDGES).toBeGreaterThan(0);
    });
});

describe('architectureProjection — module tree', () => {
    it('nests a module beneath its parent directory', () => {
        const roots = buildModuleTree([module('systems'), module('systems/movement')]);
        expect(roots).toHaveLength(1);
        expect(roots[0]!.key).toBe('systems');
        expect(roots[0]!.children.map(c => c.key)).toEqual(['systems/movement']);
    });

    it('creates a placeholder parent for a module without one', () => {
        const roots = buildModuleTree([module('systems/movement')]);
        expect(roots).toHaveLength(1);
        expect(roots[0]!.module).toBeNull();
        expect(roots[0]!.children.map(c => c.key)).toEqual(['systems/movement']);
    });

    it('rolls the descendant counts into the parent', () => {
        const roots = buildModuleTree([
            module('systems', { fileCount: 1, scriptCount: 1, symbolCount: 2, referenceCount: 3 }),
            module('systems/movement', { fileCount: 2, scriptCount: 2, symbolCount: 5, referenceCount: 7 }),
        ]);
        expect(roots[0]!.fileCount).toBe(3);
        expect(roots[0]!.scriptCount).toBe(3);
        expect(roots[0]!.symbolCount).toBe(7);
        expect(roots[0]!.referenceCount).toBe(10);
    });

    it('orders the roots lexicographically', () => {
        const roots = buildModuleTree([module('scenes'), module('assets'), module('scripts')]);
        expect(roots.map(r => r.key)).toEqual(['assets', 'scenes', 'scripts']);
    });

    it('returns an empty tree for no modules', () => {
        expect(buildModuleTree([])).toEqual([]);
    });
});

describe('architectureProjection — module degrees', () => {
    it('counts the incoming and outgoing edges of a module', () => {
        const degrees = computeModuleDegrees([
            edge('a', 'b'),
            edge('a', 'b', { relationKind: 'class_reference' }),
            edge('c', 'a'),
        ]);
        expect(degrees.get('a')!.incoming).toBe(1);
        expect(degrees.get('a')!.outgoing).toBe(2);
        expect(degrees.get('b')!.incoming).toBe(2);
    });

    it('accumulates the reference counts, not just the edges', () => {
        const degrees = computeModuleDegrees([edge('a', 'b', { referenceCount: 7 })]);
        expect(degrees.get('a')!.outgoingReferences).toBe(7);
        expect(degrees.get('b')!.incomingReferences).toBe(7);
    });

    it('returns an empty map for no edges', () => {
        expect(computeModuleDegrees([]).size).toBe(0);
    });
});
