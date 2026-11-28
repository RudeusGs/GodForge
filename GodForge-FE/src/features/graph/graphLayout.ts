import dagre from '@dagrejs/dagre';
import type { GraphEdgeItem, GraphNodeItem } from '@/api/intelligence.api';
import {
    classifyGraphNodeKind,
    nodeAccentColorVar,
    nodeIconClass,
    nodeSoftBgVar,
} from './nodeVisuals';
import { deriveModuleAssignment } from './modulePaths';
import type { GraphMode, ModuleAssignment, ViewportBounds } from './graphTypes';

export type GraphLayoutMode = 'LR' | 'TB' | 'radial';
export type SemanticNodeKind = ReturnType<typeof classifyGraphNodeKind>;

export interface NodePosition {
    x: number;
    y: number;
}

export interface PersistedGraphPrefs {
    layoutMode: GraphLayoutMode;
    showGrid: boolean;
    snapToGrid: boolean;
    navigatorOpen: boolean;
    viewport?: { x: number; y: number; zoom: number };
    positions?: Record<string, NodePosition>;
}

export const NODE_WIDTH = 212;
export const NODE_HEIGHT = 68;

/** Height of a collapsed module container header. */
export const MODULE_GROUP_HEIGHT = 40;

/** Width of a collapsed module container. */
export const MODULE_GROUP_WIDTH = 240;

/** Horizontal gap between module containers. */
export const MODULE_GROUP_GAP = 48;

/** Vertical gap between module containers. */
export const MODULE_GROUP_ROW_GAP = 32;

/**
 * Backwards-compatible classifier.
 *
 * The authoritative implementation lives in `nodeVisuals.ts`; this re-export
 * keeps existing call sites (navigator, inspector, tests) working.
 */
export function classifyGraphNode(node: GraphNodeItem): SemanticNodeKind {
    return classifyGraphNodeKind(node);
}

export { nodeAccentColorVar, nodeIconClass, nodeSoftBgVar };

/** Options accepted by {@link computeGraphLayout}. */
export interface GraphLayoutOptions {
    /** Active visualization mode. Module mode uses module-aware layout. */
    graphMode?: GraphMode;
    /**
     * Pre-computed module assignments keyed by node key. When omitted, module
     * assignments are derived from the node paths.
     */
    moduleAssignments?: Map<string, ModuleAssignment> | Record<string, ModuleAssignment>;
    /**
     * Modules that are currently collapsed. Nodes of collapsed modules are
     * excluded from the layout and replaced by a container node.
     */
    collapsedModules?: ReadonlySet<string>;
}

export function computeGraphLayout(
    nodes: GraphNodeItem[],
    edges: GraphEdgeItem[],
    mode: GraphLayoutMode,
    savedPositions?: Record<string, NodePosition>,
    options: GraphLayoutOptions = {},
): Map<string, NodePosition> {
    if (options.graphMode === 'module') {
        return computeModuleLayout(nodes, edges, mode, savedPositions, options);
    }
    return computeGraphLayoutInternal(nodes, edges, mode, savedPositions);
}

/**
 * Module-aware layout.
 *
 * Nodes are grouped by their derived module. Modules are laid out in
 * lexicographic order (never insertion order) so the layout is deterministic
 * and stable across reloads. Each module renders as a container block; the
 * nodes inside it are laid out with the regular layered algorithm.
 *
 * The implementation is cycle-safe: dependency cycles between modules are
 * broken by laying out modules in lexicographic order rather than by
 * topological sorting, so a cycle can never cause an infinite loop or a
 * dropped module.
 */
function computeModuleLayout(
    nodes: GraphNodeItem[],
    edges: GraphEdgeItem[],
    mode: GraphLayoutMode,
    savedPositions?: Record<string, NodePosition>,
    options: GraphLayoutOptions = {},
): Map<string, NodePosition> {
    const result = new Map<string, NodePosition>();
    if (nodes.length === 0) return result;

    const assignments = resolveModuleAssignments(nodes, options.moduleAssignments);
    const collapsed = options.collapsedModules ?? new Set<string>();

    // Bucket nodes by module key, then sort module keys lexicographically.
    const buckets = new Map<string, GraphNodeItem[]>();
    for (const node of nodes) {
        const assignment = assignments.get(node.nodeKey);
        const key = assignment?.moduleKey ?? '';
        const bucket = buckets.get(key);
        if (bucket) bucket.push(node);
        else buckets.set(key, [node]);
    }

    // Sort each bucket lexicographically by node key so the internal layout is
    // independent of the node insertion order.
    for (const bucket of buckets.values()) {
        bucket.sort((a, b) => a.nodeKey.localeCompare(b.nodeKey));
    }

    const moduleKeys = [...buckets.keys()].sort((a, b) => a.localeCompare(b));
    const visibleModules = moduleKeys.filter(key => !collapsed.has(key));

    // Lay out each module's internal nodes first (bounded per module).
    const perModulePositions = new Map<string, Map<string, NodePosition>>();
    for (const key of visibleModules) {
        const bucket = buckets.get(key)!;
        const bucketEdges = edges.filter(
            e => bucket.some(n => n.nodeKey === e.sourceNodeKey) && bucket.some(n => n.nodeKey === e.targetNodeKey),
        );
        // Saved positions are applied per node below, so they are not passed here.
        perModulePositions.set(key, computeGraphLayoutInternal(bucket, bucketEdges, mode, undefined));
    }

    // Place module containers in lexicographic order, one module band per row.
    // Vertical stacking keeps the lexicographic order directly readable on the
    // canvas and guarantees a deterministic, overlap-free placement.
    let cursorY = 40;

    for (const key of visibleModules) {
        const bucket = buckets.get(key)!;
        const positions = perModulePositions.get(key)!;

        let minX = Number.POSITIVE_INFINITY;
        let minY = Number.POSITIVE_INFINITY;
        let maxX = Number.NEGATIVE_INFINITY;
        let maxY = Number.NEGATIVE_INFINITY;
        for (const node of bucket) {
            const pos = positions.get(node.nodeKey);
            if (!pos) continue;
            minX = Math.min(minX, pos.x);
            minY = Math.min(minY, pos.y);
            maxX = Math.max(maxX, pos.x + NODE_WIDTH);
            maxY = Math.max(maxY, pos.y + NODE_HEIGHT);
        }
        if (!Number.isFinite(minX)) continue;

        const width = Math.max(MODULE_GROUP_WIDTH, maxX - minX);
        const height = Math.max(MODULE_GROUP_HEIGHT, maxY - minY);

        // Center the module band inside its container width so that modules of
        // differing sizes share a common visual axis.
        const offsetX = Math.round((width - (maxX - minX)) / 2);

        for (const node of bucket) {
            const pos = positions.get(node.nodeKey);
            if (!pos) continue;
            const saved = savedPositions?.[node.nodeKey];
            if (saved) {
                result.set(node.nodeKey, saved);
                continue;
            }
            result.set(node.nodeKey, {
                x: Math.round(40 + offsetX + (pos.x - minX)),
                y: Math.round(cursorY + (pos.y - minY)),
            });
        }

        cursorY += height + MODULE_GROUP_ROW_GAP;
    }

    return result;
}

function resolveModuleAssignments(
    nodes: readonly GraphNodeItem[],
    provided?: Map<string, ModuleAssignment> | Record<string, ModuleAssignment>,
): Map<string, ModuleAssignment> {
    if (provided instanceof Map) return provided;
    if (provided && typeof provided === 'object') {
        return new Map(Object.entries(provided));
    }
    const result = new Map<string, ModuleAssignment>();
    for (const node of nodes) {
        result.set(node.nodeKey, deriveModuleAssignment(node.filePath || node.nodeKey));
    }
    return result;
}

/**
 * Computes the viewport rectangle (in flow coordinates) that is currently
 * visible, so that off-screen nodes can be culled from the render tree.
 *
 * The bounds are computed from the viewport transform: flow coordinates are
 * recovered by inverting the pan/zoom transform.
 */
export function computeViewportBounds(
    viewport: { x: number; y: number; zoom: number } | undefined | null,
    canvasWidth: number,
    canvasHeight: number,
    padding = 0,
): ViewportBounds {
    const zoom = viewport?.zoom && viewport.zoom > 0 ? viewport.zoom : 1;
    const panX = viewport?.x ?? 0;
    const panY = viewport?.y ?? 0;
    const width = Math.max(0, canvasWidth) / zoom;
    const height = Math.max(0, canvasHeight) / zoom;
    const x = -panX / zoom - padding;
    const y = -panY / zoom - padding;
    return {
        x: normalizeZero(Math.round(x)),
        y: normalizeZero(Math.round(y)),
        width: Math.round(width + padding * 2),
        height: Math.round(height + padding * 2),
    };
}

/** Normalizes `-0` to `0` so bounds comparisons stay stable. */
function normalizeZero(value: number): number {
    return value === 0 ? 0 : value;
}

/**
 * True when a node's bounding box intersects the viewport bounds.
 * A node outside the viewport is a culling candidate.
 */
export function isNodeWithinBounds(
    position: NodePosition | undefined,
    bounds: ViewportBounds | null | undefined,
    width = NODE_WIDTH,
    height = NODE_HEIGHT,
): boolean {
    if (!bounds) return true;
    if (!position) return false;
    const nodeLeft = position.x;
    const nodeTop = position.y;
    const nodeRight = position.x + width;
    const nodeBottom = position.y + height;
    return (
        nodeRight >= bounds.x &&
        nodeLeft <= bounds.x + bounds.width &&
        nodeBottom >= bounds.y &&
        nodeTop <= bounds.y + bounds.height
    );
}

/**
 * Selects the nodes that intersect the viewport bounds.
 *
 * Culling is a pure rendering optimization — it never changes the underlying
 * graph payload, the selection state or the layout.
 */
export function cullNodesToViewport(
    nodes: readonly GraphNodeItem[],
    positions: Map<string, NodePosition>,
    bounds: ViewportBounds | null | undefined,
): GraphNodeItem[] {
    if (!bounds) return [...nodes];
    return nodes.filter(node => isNodeWithinBounds(positions.get(node.nodeKey), bounds));
}

function computeGraphLayoutInternal(
    nodes: GraphNodeItem[],
    edges: GraphEdgeItem[],
    mode: GraphLayoutMode,
    savedPositions?: Record<string, NodePosition>,
): Map<string, NodePosition> {
    const result = new Map<string, NodePosition>();
    if (nodes.length === 0) return result;

    if (mode === 'radial') {
        const sorted = [...nodes].sort((a, b) => (b.inDegree + b.outDegree) - (a.inDegree + a.outDegree));
        const center = sorted[0]!;
        result.set(center.nodeKey, savedPositions?.[center.nodeKey] ?? { x: 0, y: 0 });

        const ringCapacity = 8;
        for (let i = 1; i < sorted.length; i++) {
            const node = sorted[i]!;
            if (savedPositions?.[node.nodeKey]) {
                result.set(node.nodeKey, savedPositions[node.nodeKey]!);
                continue;
            }
            const ring = Math.floor((i - 1) / ringCapacity) + 1;
            const indexInRing = (i - 1) % ringCapacity;
            const totalInRing = Math.min(ringCapacity, sorted.length - 1 - (ring - 1) * ringCapacity);
            const angle = (indexInRing / Math.max(1, totalInRing)) * Math.PI * 2;
            const radius = ring * 280;
            result.set(node.nodeKey, {
                x: Math.round(Math.cos(angle) * radius),
                y: Math.round(Math.sin(angle) * radius * 0.72),
            });
        }
        return result;
    }

    // Fast O(V + E) deterministic topological layered layout for large graphs (>80 nodes)
    // avoids Dagre dummy-node explosion on deep dependency chains while guaranteeing zero overlap.
    if (nodes.length > 80) {
        const outgoing = new Map<string, string[]>();
        const indeg = new Map<string, number>();
        for (const n of nodes) {
            outgoing.set(n.nodeKey, []);
            indeg.set(n.nodeKey, 0);
        }
        for (const e of edges) {
            if (!outgoing.has(e.sourceNodeKey) || !outgoing.has(e.targetNodeKey) || e.sourceNodeKey === e.targetNodeKey) continue;
            outgoing.get(e.sourceNodeKey)!.push(e.targetNodeKey);
            indeg.set(e.targetNodeKey, (indeg.get(e.targetNodeKey) ?? 0) + 1);
        }
        const rank = new Map<string, number>();
        const queue: string[] = [];
        for (const n of nodes) {
            if ((indeg.get(n.nodeKey) ?? 0) === 0) {
                rank.set(n.nodeKey, 0);
                queue.push(n.nodeKey);
            }
        }
        let head = 0;
        while (head < queue.length) {
            const curr = queue[head++]!;
            const nextRank = Math.min((rank.get(curr) ?? 0) + 1, 14);
            for (const next of outgoing.get(curr) ?? []) {
                if ((rank.get(next) ?? -1) < nextRank) rank.set(next, nextRank);
                const rem = (indeg.get(next) ?? 1) - 1;
                indeg.set(next, rem);
                if (rem === 0) queue.push(next);
            }
        }
        const layers = new Map<number, GraphNodeItem[]>();
        for (const n of nodes) {
            const r = rank.get(n.nodeKey) ?? 0;
            const bucket = layers.get(r) ?? [];
            bucket.push(n);
            layers.set(r, bucket);
        }
        const colStep = NODE_WIDTH + 96;
        const rowStep = NODE_HEIGHT + 34;
        for (const [layerIdx, bucket] of [...layers.entries()].sort((a, b) => a[0] - b[0])) {
            bucket.sort((a, b) => a.nodeType.localeCompare(b.nodeType) || a.label.localeCompare(b.label));
            bucket.forEach((n, idx) => {
                if (savedPositions?.[n.nodeKey]) {
                    result.set(n.nodeKey, savedPositions[n.nodeKey]!);
                } else if (mode === 'TB') {
                    result.set(n.nodeKey, { x: 40 + idx * (NODE_WIDTH + 40), y: 40 + layerIdx * (NODE_HEIGHT + 72) });
                } else {
                    result.set(n.nodeKey, { x: 40 + layerIdx * colStep, y: 40 + idx * rowStep });
                }
            });
        }
        return result;
    }

    const g = new dagre.graphlib.Graph({ multigraph: false, compound: false });
    g.setDefaultEdgeLabel(() => ({}));
    g.setGraph({
        rankdir: mode,
        ranker: nodes.length > 60 ? 'longest-path' : 'network-simplex',
        nodesep: mode === 'LR' ? 44 : 52,
        ranksep: mode === 'LR' ? 115 : 88,
        marginx: 40,
        marginy: 40,
    });

    const nodeKeys = new Set<string>();
    for (const n of nodes) {
        nodeKeys.add(n.nodeKey);
        g.setNode(n.nodeKey, { width: NODE_WIDTH, height: NODE_HEIGHT });
    }

    const seenEdges = new Set<string>();
    for (const e of edges) {
        if (!nodeKeys.has(e.sourceNodeKey) || !nodeKeys.has(e.targetNodeKey)) continue;
        if (e.sourceNodeKey === e.targetNodeKey) continue;
        const pair = `${e.sourceNodeKey}->${e.targetNodeKey}`;
        if (seenEdges.has(pair)) continue;
        seenEdges.add(pair);
        g.setEdge(e.sourceNodeKey, e.targetNodeKey);
    }

    dagre.layout(g);

    for (const n of nodes) {
        if (savedPositions?.[n.nodeKey]) {
            result.set(n.nodeKey, savedPositions[n.nodeKey]!);
            continue;
        }
        const placed = g.node(n.nodeKey);
        if (placed && Number.isFinite(placed.x) && Number.isFinite(placed.y)) {
            result.set(n.nodeKey, {
                x: Math.round(placed.x - NODE_WIDTH / 2),
                y: Math.round(placed.y - NODE_HEIGHT / 2),
            });
        } else {
            result.set(n.nodeKey, { x: 0, y: 0 });
        }
    }

    return result;
}

function prefsStorageKey(userId: string, projectId: string, commitSha: string): string {
    return `godforge-graph-prefs:v1:${userId || 'anon'}:${projectId}:${commitSha.slice(0, 12)}`;
}

export function loadGraphPrefs(userId: string, projectId: string, commitSha: string): PersistedGraphPrefs | null {
    try {
        const raw = window.localStorage.getItem(prefsStorageKey(userId, projectId, commitSha));
        if (!raw) return null;
        const parsed = JSON.parse(raw) as Partial<PersistedGraphPrefs>;
        if (!parsed || typeof parsed !== 'object') return null;
        return {
            layoutMode: parsed.layoutMode === 'TB' || parsed.layoutMode === 'radial' ? parsed.layoutMode : 'LR',
            showGrid: parsed.showGrid !== false,
            snapToGrid: Boolean(parsed.snapToGrid),
            navigatorOpen: parsed.navigatorOpen !== false,
            viewport: parsed.viewport,
            positions: parsed.positions,
        };
    } catch {
        return null;
    }
}

export function saveGraphPrefs(userId: string, projectId: string, commitSha: string, prefs: PersistedGraphPrefs): void {
    try {
        // Store visual presentation state ONLY — never source code, tokens, or signed URLs.
        const boundedPositions: Record<string, NodePosition> = {};
        if (prefs.positions) {
            for (const [k, pos] of Object.entries(prefs.positions).slice(0, 300)) {
                if (Number.isFinite(pos.x) && Number.isFinite(pos.y)) {
                    boundedPositions[k] = { x: Math.round(pos.x), y: Math.round(pos.y) };
                }
            }
        }
        window.localStorage.setItem(
            prefsStorageKey(userId, projectId, commitSha),
            JSON.stringify({
                layoutMode: prefs.layoutMode,
                showGrid: prefs.showGrid,
                snapToGrid: prefs.snapToGrid,
                navigatorOpen: prefs.navigatorOpen,
                viewport: prefs.viewport,
                positions: boundedPositions,
            }),
        );
    } catch { /* ignore storage quota errors */ }
}

export function clearGraphPrefs(userId: string, projectId: string, commitSha: string): void {
    try {
        window.localStorage.removeItem(prefsStorageKey(userId, projectId, commitSha));
    } catch { /* ignore */ }
}
