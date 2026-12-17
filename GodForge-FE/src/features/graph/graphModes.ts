import type { GraphMode } from './graphTypes';

/**
 * The five visual exploration modes offered by the Dependency Canvas.
 *
 * The order is stable and drives the mode selector rendering order.
 * - `architecture`: Project architecture (collapsed modules, aggregated directional edges)
 * - `module`: Module exploration (selected module contents + collapsible external modules)
 * - `focus`: File focus (selected file centered, incoming left, outgoing right)
 * - `scene`: Scene exploration (hierarchical scene composition, attached scripts, assets)
 * - `health`: Health overlay (deterministic findings severity coloring)
 */
export const GRAPH_MODES: readonly GraphMode[] = ['architecture', 'module', 'focus', 'scene', 'health'] as const;

/** The mode the canvas starts in — collapsed project architecture instead of flat node soup. */
export const DEFAULT_GRAPH_MODE: GraphMode = 'architecture';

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
    return mode === 'architecture' || mode === 'module';
}

/**
 * True when switching to the target mode requires a backend refetch.
 *
 * Focus mode changes the graph root; Architecture, Module, Scene and Health
 * modes project the loaded graph client-side (Health also loads findings).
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
        case 'architecture': return 'bi-diagram-3';
        case 'module': return 'bi-folder2-open';
        case 'focus': return 'bi-bullseye';
        case 'scene': return 'bi-boxes';
        case 'health': return 'bi-heart-pulse';
        default: return 'bi-diagram-3';
    }
}

/** Normalizes an arbitrary value into a known graph mode (maps legacy `hierarchy` to `architecture`). */
export function normalizeGraphMode(raw: string | null | undefined): GraphMode {
    const normalized = (raw || '').trim().toLowerCase();
    if (normalized === 'hierarchy') return 'architecture';
    return (GRAPH_MODES as readonly string[]).includes(normalized)
        ? (normalized as GraphMode)
        : DEFAULT_GRAPH_MODE;
}
