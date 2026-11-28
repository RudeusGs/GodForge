import type { GraphRelationKind } from './graphTypes';

/**
 * The seven canonical relation kinds emitted by the deterministic parser
 * (`DependencyGraphBuilder`). The parser is the source of truth for these
 * strings — this module only maps them onto localized labels.
 */
export const GRAPH_RELATION_KINDS: readonly GraphRelationKind[] = [
    'instances',
    'attaches',
    'uses',
    'references',
    'extends',
    'preload',
    'load',
] as const;

/** i18n key prefix used for relation labels. */
export const RELATION_LABEL_KEY_PREFIX = 'intelligence.graph.relations';

/**
 * Normalizes an arbitrary relation string emitted by the backend into one of
 * the seven canonical relation kinds.
 *
 * Unknown values fall back to `references` — the backend's default relation —
 * so an unexpected parser value never crashes or blanks the UI.
 */
export function normalizeRelationKind(raw: string | null | undefined): GraphRelationKind {
    switch ((raw || '').trim().toLowerCase()) {
        case 'instance':
        case 'instances':
            return 'instances';
        case 'attach':
        case 'attaches':
            return 'attaches';
        case 'use':
        case 'uses':
            return 'uses';
        case 'reference':
        case 'references':
            return 'references';
        case 'extend':
        case 'extends':
            return 'extends';
        case 'preload':
        case 'preloads':
            return 'preload';
        case 'load':
        case 'loads':
            return 'load';
        default:
            return 'references';
    }
}

/** True when the value maps onto one of the seven canonical relations. */
export function isKnownRelationKind(raw: string | null | undefined): boolean {
    const normalized = (raw || '').trim().toLowerCase();
    return (GRAPH_RELATION_KINDS as readonly string[]).includes(normalized);
}

/** i18n key for a relation kind, e.g. `intelligence.graph.relations.instances`. */
export function relationLabelKey(kind: GraphRelationKind): string {
    return `${RELATION_LABEL_KEY_PREFIX}.${kind}`;
}

/** i18n key for an arbitrary raw relation string. */
export function relationLabelKeyFor(raw: string | null | undefined): string {
    return relationLabelKey(normalizeRelationKind(raw));
}

/** CSS variable used to colour an edge by its relation kind. */
export function relationColorVar(kind: GraphRelationKind): string {
    switch (kind) {
        case 'instances': return 'var(--gf-node-scene)';
        case 'attaches': return 'var(--gf-node-script)';
        case 'uses': return 'var(--gf-node-resource)';
        case 'references': return 'var(--gf-text-secondary)';
        case 'extends': return 'var(--gf-accent)';
        case 'preload': return 'var(--gf-brand)';
        case 'load': return 'var(--gf-warning)';
        default: return 'var(--gf-border-strong)';
    }
}

/** Bootstrap icon glyph used in the legend / inspector for a relation kind. */
export function relationIconClass(kind: GraphRelationKind): string {
    switch (kind) {
        case 'instances': return 'bi-diagram-2';
        case 'attaches': return 'bi-file-earmark-code';
        case 'uses': return 'bi-box-seam';
        case 'references': return 'bi-link-45deg';
        case 'extends': return 'bi-arrow-up-right-circle';
        case 'preload': return 'bi-box-arrow-in-down';
        case 'load': return 'bi-box-arrow-in-down-left';
        default: return 'bi-link-45deg';
    }
}

/**
 * All relation kinds with their display metadata, in canonical order.
 * Used by the legend and by the relation coverage test.
 */
export function relationLegendEntries(): { kind: GraphRelationKind; colorVar: string; iconClass: string }[] {
    return GRAPH_RELATION_KINDS.map(kind => ({
        kind,
        colorVar: relationColorVar(kind),
        iconClass: relationIconClass(kind),
    }));
}
