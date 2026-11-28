import { describe, expect, it } from 'vitest';
import type { GraphNodeItem, HealthFindingItem } from '@/api/intelligence.api';
import {
    buildNodeHealth,
    classifyGraphNodeKind,
    groupHealthFindingsByPath,
    healthSeverityColorVar,
    nodeAccentColorVar,
    nodeDetailLevel,
    nodeIconClass,
    nodeSoftBgVar,
    normalizeSeverity,
    showsNodePath,
    showsNodeSummary,
    summarizeNodeDetail,
    worstSeverity,
} from './nodeVisuals';

function node(partial: Partial<GraphNodeItem> & Pick<GraphNodeItem, 'nodeKey'>): GraphNodeItem {
    return {
        nodeType: 'asset',
        filePath: partial.nodeKey,
        label: partial.nodeKey,
        inDegree: 0,
        outDegree: 0,
        isMissing: false,
        inCycle: false,
        ...partial,
    };
}

function finding(partial: Partial<HealthFindingItem> & Pick<HealthFindingItem, 'id'>): HealthFindingItem {
    return {
        stableFindingKey: partial.id,
        ruleCode: 'RULE-1',
        category: 'Dependency',
        severity: 'warning',
        filePath: null,
        nodePath: null,
        message: 'msg',
        isSuppressed: false,
        collaborationStatus: 'open',
        priority: 'normal',
        createdAt: '2026-01-01T00:00:00Z',
        ...partial,
    };
}

describe('nodeVisuals classification', () => {
    it('classifies shaders before generic resources (regression: .gdshader must not be a resource)', () => {
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://shaders/water.gdshader', filePath: 'res://shaders/water.gdshader' }))).toBe('shader');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://shaders/water.shader', filePath: 'res://shaders/water.shader' }))).toBe('shader');
    });

    it('classifies .tres and .res as resource', () => {
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://data/config.tres', filePath: 'res://data/config.tres' }))).toBe('resource');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://data/config.res', filePath: 'res://data/config.res' }))).toBe('resource');
    });

    it('classifies scenes, scripts, textures and audio deterministically', () => {
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://scenes/main.tscn', filePath: 'res://scenes/main.tscn' }))).toBe('scene');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://scenes/legacy.scn', filePath: 'res://scenes/legacy.scn' }))).toBe('scene');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://scripts/player.gd', filePath: 'res://scripts/player.gd' }))).toBe('script');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://scripts/player.cs', filePath: 'res://scripts/player.cs' }))).toBe('script');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://art/hero.png', filePath: 'res://art/hero.png' }))).toBe('texture');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://sfx/jump.ogg', filePath: 'res://sfx/jump.ogg' }))).toBe('audio');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://data/blob.bin', filePath: 'res://data/blob.bin' }))).toBe('asset');
    });

    it('classifies missing nodes first, regardless of extension', () => {
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://scenes/main.tscn', filePath: 'res://scenes/main.tscn', isMissing: true }))).toBe('missing');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://x.gd', filePath: 'res://x.gd', isMissing: true }))).toBe('missing');
    });

    it('honours the explicit nodeType when the extension is unknown', () => {
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://a/b', filePath: 'res://a/b', nodeType: 'scene' }))).toBe('scene');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://a/b', filePath: 'res://a/b', nodeType: 'script' }))).toBe('script');
        expect(classifyGraphNodeKind(node({ nodeKey: 'res://a/b', filePath: 'res://a/b', nodeType: 'resource' }))).toBe('resource');
    });
});

describe('nodeVisuals styling maps', () => {
    it('returns a stable accent / soft background / icon for every kind', () => {
        const kinds = ['scene', 'script', 'resource', 'shader', 'texture', 'audio', 'asset', 'missing'] as const;
        for (const kind of kinds) {
            expect(nodeAccentColorVar(kind)).toMatch(/^var\(--gf-/);
            expect(nodeSoftBgVar(kind)).toMatch(/^var\(--gf-/);
            expect(nodeIconClass(kind)).toMatch(/^bi-/);
        }
    });

    it('produces distinct accents for the primary semantic kinds', () => {
        expect(nodeAccentColorVar('scene')).not.toBe(nodeAccentColorVar('script'));
        expect(nodeAccentColorVar('resource')).not.toBe(nodeAccentColorVar('shader'));
    });
});

describe('nodeVisuals detail level mapping', () => {
    it('maps zoom tiers onto detail levels deterministically', () => {
        expect(nodeDetailLevel('low')).toBe('icon');
        expect(nodeDetailLevel('normal')).toBe('summary');
        expect(nodeDetailLevel('high')).toBe('full');
    });

    it('controls summary and path visibility per tier', () => {
        expect(showsNodeSummary('low')).toBe(false);
        expect(showsNodeSummary('normal')).toBe(true);
        expect(showsNodeSummary('high')).toBe(true);

        expect(showsNodePath('low')).toBe(false);
        expect(showsNodePath('normal')).toBe(false);
        expect(showsNodePath('high')).toBe(true);
    });
});

describe('nodeVisuals detail summary mapping', () => {
    it('returns undefined when nothing has been loaded (never fabricates zero)', () => {
        expect(summarizeNodeDetail(null)).toBeUndefined();
        expect(summarizeNodeDetail(undefined)).toBeUndefined();
        expect(summarizeNodeDetail({ nodeKey: 'k', loaded: false })).toBeUndefined();
    });

    it('summarizes loaded script metadata', () => {
        expect(summarizeNodeDetail({ nodeKey: 'k', loaded: true, publicMethodCount: 4, signalCount: 2 })).toBe('4 / 2');
    });

    it('summarizes loaded scene metadata', () => {
        expect(summarizeNodeDetail({ nodeKey: 'k', loaded: true, sceneNodeCount: 12 })).toBe('12');
    });

    it('summarizes loaded asset metadata', () => {
        expect(summarizeNodeDetail({ nodeKey: 'k', loaded: true, assetSizeBytes: 2048 })).toBe('2048');
    });

    it('returns undefined when the payload loaded but carries no countable field', () => {
        expect(summarizeNodeDetail({ nodeKey: 'k', loaded: true })).toBeUndefined();
    });
});

describe('nodeVisuals health severity handling', () => {
    it('normalizes severity aliases', () => {
        expect(normalizeSeverity('critical')).toBe('critical');
        expect(normalizeSeverity('error')).toBe('critical');
        expect(normalizeSeverity('warning')).toBe('warning');
        expect(normalizeSeverity('warn')).toBe('warning');
        expect(normalizeSeverity('info')).toBe('info');
        expect(normalizeSeverity(undefined)).toBe('none');
        expect(normalizeSeverity('unknown-value')).toBe('none');
    });

    it('computes the worst severity across findings', () => {
        expect(worstSeverity([])).toBe('none');
        expect(worstSeverity([finding({ id: 'a', severity: 'info' })])).toBe('info');
        expect(worstSeverity([finding({ id: 'a', severity: 'info' }), finding({ id: 'b', severity: 'warning' })])).toBe('warning');
        expect(worstSeverity([finding({ id: 'a', severity: 'warning' }), finding({ id: 'b', severity: 'critical' })])).toBe('critical');
    });

    it('maps severity to a css variable', () => {
        expect(healthSeverityColorVar('critical')).toBe('var(--gf-danger)');
        expect(healthSeverityColorVar('warning')).toBe('var(--gf-warning)');
        expect(healthSeverityColorVar('info')).toBe('var(--gf-brand)');
        expect(healthSeverityColorVar('none')).toBe('var(--gf-text-muted)');
    });

    it('groups findings by file path', () => {
        const grouped = groupHealthFindingsByPath([
            finding({ id: 'a', filePath: 'scripts/a.gd' }),
            finding({ id: 'b', filePath: 'scripts/a.gd' }),
            finding({ id: 'c', filePath: 'scripts/b.gd' }),
            finding({ id: 'd', filePath: null }),
        ]);
        expect(grouped.get('scripts/a.gd')).toHaveLength(2);
        expect(grouped.get('scripts/b.gd')).toHaveLength(1);
        expect(grouped.has(null as unknown as string)).toBe(false);
        expect(grouped.size).toBe(2);
    });

    it('builds a node health aggregate', () => {
        const aggregate = buildNodeHealth('res://scripts/a.gd', [finding({ id: 'a', severity: 'critical' })]);
        expect(aggregate.nodeKey).toBe('res://scripts/a.gd');
        expect(aggregate.severity).toBe('critical');
        expect(aggregate.findings).toHaveLength(1);
    });

    it('normalizes the res:// prefix so findings match node paths', () => {
        // The health report scopes findings by a plain repository path while
        // nodes are keyed by `res://...`. Both sides must normalize to the
        // same key or no node would ever receive a finding.
        const grouped = groupHealthFindingsByPath([
            finding({ id: 'a', filePath: 'res://scripts/a.gd' }),
            finding({ id: 'b', filePath: 'scripts/a.gd' }),
            finding({ id: 'c', filePath: 'res://scripts/b.gd' }),
        ]);

        expect(grouped.get('scripts/a.gd')).toHaveLength(2);
        expect(grouped.get('scripts/b.gd')).toHaveLength(1);
        expect(grouped.has('res://scripts/a.gd')).toBe(false);
    });
});
