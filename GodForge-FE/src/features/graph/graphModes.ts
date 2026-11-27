import type { GraphMode } from './graphTypes';

/**
 * The four visual exploration modes offered by the Dependency Canvas.
 *
 * The order is stable and drives the mode selector rendering order.
 */
export const GRAPH_MODES: readonly GraphMode[] = ['hierarchy', 'module', 'focus', 'health'] as const;

/** The mode the canvas starts in. */
export const DEFAULT_GRAPH_MODE: GraphMode = 'hierarchy';

/**
 * True when the mode requires the backend to return a bounded neighbourhood
 * rooted at the selected node (focus mode).
 */
export function modeRequiresRootedGraph(mode: GraphMode): boolean {
    return mode === 'focus';
}

/** True when the mode requires the deterministic health report to be loaded. */
export function modeRequiresHealthData(mode: GraphMode): boolean {
    return mode === 'health';
}

/** True when the mode groups nodes into collapsible module containers. */
export function modeUsesModuleGrouping(mode: GraphMode): boolean {
    return mode === 'module';
}

/**
 * True when switching between the two modes requires a backend refetch.
 *
 * Focus mode changes the graph root, health mode changes the data set — both
 * need a new payload. Module and hierarchy modes are pure client-side
 * projections of the same payload, so they never refetch.
 */
export function modeChangeRequiresRefetch(mode: GraphMode): boolean {
    return mode === 'focus';
}

/** i18n key prefix for graph mode labels. */
export const GRAPH_MODE_LABEL_KEY_PREFIX = 'intelligence.graph.modes';

/** i18n key for a graph mode label. */
export function graphModeLabelKey(mode: GraphMode): string {
    return `${GRAPH_MODE_LABEL_KEY_PREFIX}.${mode}`;
}

/** i18n key for a graph mode description. */
export function graphModeDescriptionKey(mode: GraphMode): string {
    return `${GRAPH_MODE_LABEL_KEY_PREFIX}.${mode}Desc`;
}

/** Bootstrap icon glyph used by the mode selector. */
export function graphModeIconClass(mode: GraphMode): string {
    switch (mode) {
        case 'hierarchy': return 'bi-diagram-3';
        case 'module': return 'bi-folder2-open';
        case 'focus': return 'bi-bullseye';
        case 'health': return 'bi-heart-pulse';
        default: return 'bi-diagram-3';
    }
}

/** Normalizes an arbitrary value into a known graph mode. */
export function normalizeGraphMode(raw: string | null | undefined): GraphMode {
    const normalized = (raw || '').trim().toLowerCase();
    return (GRAPH_MODES as readonly string[]).includes(normalized)
        ? (normalized as GraphMode)
        : DEFAULT_GRAPH_MODE;
}
