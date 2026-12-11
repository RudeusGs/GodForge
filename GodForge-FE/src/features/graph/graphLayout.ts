import dagre from '@dagrejs/dagre';
import type { GraphEdgeItem, GraphNodeItem } from '@/api/intelligence.api';
import {
    classifyGraphNodeKind,
    nodeAccentColorVar,
    nodeIconClass,
    nodeSoftBgVar,
} from './nodeVisuals';
import { deriveModuleAssignment } from './modulePaths';
import type {
    AggregatedDirectionalEdge,
    FileFocusProjection,
    ModuleExplorationProjection,
    ProjectedModuleSummary,
    SceneExplorationProjection,
} from './graphProjection';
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
    showMinimap?: boolean;
    showNodeLabels?: boolean;
    showEdgeLabels?: boolean;
    viewport?: { x: number; y: number; zoom: number };
    positions?: Record<string, NodePosition>;
}

export const NODE_WIDTH = 216;
export const NODE_HEIGHT = 64;

/** Height of a module card in Architecture / Module mode. */
export const MODULE_GROUP_HEIGHT = 82;

/** Width of a module card in Architecture / Module mode. */
export const MODULE_GROUP_WIDTH = 248;

/** Horizontal gap between module containers. */
export const MODULE_GROUP_GAP = 64;

/** Vertical gap between module containers. */
export const MODULE_GROUP_ROW_GAP = 36;

export function classifyGraphNode(node: GraphNodeItem): SemanticNodeKind {
    return classifyGraphNodeKind(node);
}

export { nodeAccentColorVar, nodeIconClass, nodeSoftBgVar };

/** Options accepted by {@link computeGraphLayout}. */
export interface GraphLayoutOptions {
    graphMode?: GraphMode;
    moduleAssignments?: Map<string, ModuleAssignment> | Record<string, ModuleAssignment>;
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
 * Removes/reverses cycle back-edges deterministically via DFS so layered layouts
 * never degenerate into arbitrarily wide chains when circular dependencies exist.
 */
function breakCyclesForLayering(
    nodeIds: readonly string[],
    edges: readonly { source: string; target: string }[],
): { source: string; target: string }[] {
    const idSet = new Set(nodeIds);
    const adj = new Map<string, string[]>();
    for (const id of nodeIds) adj.set(id, []);
    const uniqueEdges: { source: string; target: string }[] = [];
    const seen = new Set<string>();

    for (const e of edges) {
        if (!idSet.has(e.source) || !idSet.has(e.target) || e.source === e.target) continue;
        const pair = `${e.source}->${e.target}`;
        if (seen.has(pair)) continue;
        seen.add(pair);
        uniqueEdges.push(e);
        adj.get(e.source)!.push(e.target);
    }

    const state = new Map<string, 0 | 1 | 2>(); // 0=unvisited, 1=visiting, 2=done
    const backEdges = new Set<string>();

    function dfs(u: string) {
        state.set(u, 1);
        const neighbors = adj.get(u) ?? [];
        for (const v of neighbors) {
            const st = state.get(v) ?? 0;
            if (st === 1) {
                backEdges.add(`${u}->${v}`);
            } else if (st === 0) {
                dfs(v);
            }
        }
        state.set(u, 2);
    }

    for (const id of [...nodeIds].sort((a, b) => a.localeCompare(b))) {
        if ((state.get(id) ?? 0) === 0) dfs(id);
    }

    return uniqueEdges.filter(e => !backEdges.has(`${e.source}->${e.target}`));
}

/**
 * Computes a clean, cycle-aware layered layout for Project Architecture module cards.
 * Connected modules use Dagre with generous inter-module spacing; isolated modules
 * are placed in a tidy compact grid row beneath the connected diagram so the graph
 * stays balanced and never becomes excessively wide.
 */
export function computeArchitectureModuleLayout(
    modules: readonly ProjectedModuleSummary[],
    edges: readonly AggregatedDirectionalEdge[],
    mode: GraphLayoutMode = 'LR',
    savedPositions?: Record<string, NodePosition>,
): Map<string, NodePosition> {
    const result = new Map<string, NodePosition>();
    if (modules.length === 0) return result;

    if (mode === 'radial') {
        const sorted = [...modules].sort(
            (a, b) => (b.inModuleCount + b.outModuleCount + b.nodeCount) - (a.inModuleCount + a.outModuleCount + a.nodeCount)
                || a.moduleKey.localeCompare(b.moduleKey),
        );
        const center = sorted[0]!;
        result.set(center.id, savedPositions?.[center.id] ?? { x: 0, y: 0 });
        const ringCap = 7;
        for (let i = 1; i < sorted.length; i++) {
            const mod = sorted[i]!;
            if (savedPositions?.[mod.id]) {
                result.set(mod.id, savedPositions[mod.id]!);
                continue;
            }
            const ring = Math.floor((i - 1) / ringCap) + 1;
            const idx = (i - 1) % ringCap;
            const total = Math.min(ringCap, sorted.length - 1 - (ring - 1) * ringCap);
            const angle = (idx / Math.max(1, total)) * Math.PI * 2 - Math.PI / 2;
            const radiusX = ring * 340;
            const radiusY = ring * 220;
            result.set(mod.id, {
                x: Math.round(Math.cos(angle) * radiusX),
                y: Math.round(Math.sin(angle) * radiusY),
            });
        }
        return result;
    }

    const connectedIds = new Set<string>();
    for (const e of edges) {
        connectedIds.add(e.source);
        connectedIds.add(e.target);
    }

    const connectedModules = modules.filter(m => connectedIds.has(m.id));
    const isolatedModules = modules.filter(m => !connectedIds.has(m.id));

    let maxBottomY = 40;

    if (connectedModules.length > 0) {
        const g = new dagre.graphlib.Graph({ multigraph: false, compound: false });
        g.setDefaultEdgeLabel(() => ({}));
        g.setGraph({
            rankdir: mode,
            ranker: 'network-simplex',
            nodesep: mode === 'LR' ? 72 : 72,
            ranksep: mode === 'LR' ? 164 : 118,
            marginx: 40,
            marginy: 40,
        });

        for (const mod of connectedModules) {
            g.setNode(mod.id, { width: MODULE_GROUP_WIDTH, height: MODULE_GROUP_HEIGHT });
        }

        const acyclicEdges = breakCyclesForLayering(
            connectedModules.map(m => m.id),
            edges.map(e => ({ source: e.source, target: e.target })),
        );
        for (const e of acyclicEdges) {
            g.setEdge(e.source, e.target);
        }

        dagre.layout(g);

        for (const mod of connectedModules) {
            if (savedPositions?.[mod.id]) {
                result.set(mod.id, savedPositions[mod.id]!);
                continue;
            }
            const pos = g.node(mod.id);
            const x = pos ? Math.round(pos.x - MODULE_GROUP_WIDTH / 2) : 40;
            const y = pos ? Math.round(pos.y - MODULE_GROUP_HEIGHT / 2) : 40;
            result.set(mod.id, { x, y });
            maxBottomY = Math.max(maxBottomY, y + MODULE_GROUP_HEIGHT);
        }
    }

    if (isolatedModules.length > 0) {
        const cols = Math.min(4, Math.max(1, Math.ceil(Math.sqrt(isolatedModules.length))));
        const startY = connectedModules.length > 0 ? maxBottomY + 72 : 40;
        isolatedModules.forEach((mod, idx) => {
            if (savedPositions?.[mod.id]) {
                result.set(mod.id, savedPositions[mod.id]!);
                return;
            }
            const col = idx % cols;
            const row = Math.floor(idx / cols);
            result.set(mod.id, {
                x: 40 + col * (MODULE_GROUP_WIDTH + 48),
                y: startY + row * (MODULE_GROUP_HEIGHT + 36),
            });
        });
    }

    return result;
}

/**
 * Computes Module Exploration layout:
 * - Incoming external modules on the left flank
 * - Active module's internal files arranged cleanly in the center block
 * - Outgoing external modules on the right flank
 * - Expanded external files placed cleanly on their corresponding flank
 */
export function computeModuleExplorationLayout(
    projection: ModuleExplorationProjection,
    mode: GraphLayoutMode = 'LR',
    savedPositions?: Record<string, NodePosition>,
): Map<string, NodePosition> {
    const result = new Map<string, NodePosition>();
    const internalKeys = new Set(projection.internalNodes.map(n => n.nodeKey));

    // 1. Lay out internal files
    const internalEdges: GraphEdgeItem[] = projection.edges
        .filter(e => internalKeys.has(e.source) && internalKeys.has(e.target))
        .map(e => ({ sourceNodeKey: e.source, targetNodeKey: e.target, relation: e.primaryRelation, weight: e.totalCount }));

    const internalPos = computeGraphLayoutInternal(projection.internalNodes, internalEdges, mode, undefined);

    let minX = Number.POSITIVE_INFINITY;
    let minY = Number.POSITIVE_INFINITY;
    let maxX = Number.NEGATIVE_INFINITY;
    let maxY = Number.NEGATIVE_INFINITY;
    for (const pos of internalPos.values()) {
        minX = Math.min(minX, pos.x);
        minY = Math.min(minY, pos.y);
        maxX = Math.max(maxX, pos.x + NODE_WIDTH);
        maxY = Math.max(maxY, pos.y + NODE_HEIGHT);
    }
    if (!Number.isFinite(minX)) {
        minX = 0; minY = 0; maxX = NODE_WIDTH; maxY = NODE_HEIGHT;
    }

    const internalWidth = Math.max(NODE_WIDTH, maxX - minX);
    const internalHeight = Math.max(NODE_HEIGHT, maxY - minY);

    // Determine incoming vs outgoing external collapsed modules and expanded files
    const incomingExternalMods = projection.collapsedExternalModules.filter(
        m => m.externalDirection === 'incoming' || m.externalDirection === 'both',
    );
    const outgoingExternalMods = projection.collapsedExternalModules.filter(
        m => m.externalDirection === 'outgoing',
    );

    const incomingExpanded: GraphNodeItem[] = [];
    const outgoingExpanded: GraphNodeItem[] = [];
    for (const extNode of projection.externalNodes) {
        const feedsActive = projection.edges.some(e => e.source === extNode.nodeKey && internalKeys.has(e.target));
        const fedByActive = projection.edges.some(e => internalKeys.has(e.source) && e.target === extNode.nodeKey);
        if (feedsActive && !fedByActive) incomingExpanded.push(extNode);
        else outgoingExpanded.push(extNode);
    }

    const hasLeftFlank = incomingExternalMods.length > 0 || incomingExpanded.length > 0;
    const centerOffsetX = hasLeftFlank ? MODULE_GROUP_WIDTH + 140 : 40;
    const centerOffsetY = 40;

    for (const node of projection.internalNodes) {
        if (savedPositions?.[node.nodeKey]) {
            result.set(node.nodeKey, savedPositions[node.nodeKey]!);
            continue;
        }
        const pos = internalPos.get(node.nodeKey) ?? { x: 0, y: 0 };
        result.set(node.nodeKey, {
            x: Math.round(centerOffsetX + (pos.x - minX)),
            y: Math.round(centerOffsetY + (pos.y - minY)),
        });
    }

    const centerMidY = centerOffsetY + internalHeight / 2;

    // 2. Left flank (incoming external modules + expanded incoming files)
    const leftItems: { id: string; height: number }[] = [
        ...incomingExternalMods.map(m => ({ id: m.id, height: MODULE_GROUP_HEIGHT })),
        ...incomingExpanded.map(n => ({ id: n.nodeKey, height: NODE_HEIGHT })),
    ];
    const leftTotalHeight = leftItems.reduce((acc, item) => acc + item.height + 24, -24);
    let leftY = Math.round(Math.max(40, centerMidY - Math.max(0, leftTotalHeight) / 2));
    for (const item of leftItems) {
        if (savedPositions?.[item.id]) {
            result.set(item.id, savedPositions[item.id]!);
        } else {
            result.set(item.id, { x: 40, y: leftY });
        }
        leftY += item.height + 24;
    }

    // 3. Right flank (outgoing external modules + expanded outgoing files)
    const rightX = Math.round(centerOffsetX + internalWidth + 140);
    const rightItems: { id: string; height: number }[] = [
        ...outgoingExternalMods.map(m => ({ id: m.id, height: MODULE_GROUP_HEIGHT })),
        ...outgoingExpanded.map(n => ({ id: n.nodeKey, height: NODE_HEIGHT })),
    ];
    const rightTotalHeight = rightItems.reduce((acc, item) => acc + item.height + 24, -24);
    let rightY = Math.round(Math.max(40, centerMidY - Math.max(0, rightTotalHeight) / 2));
    for (const item of rightItems) {
        if (savedPositions?.[item.id]) {
            result.set(item.id, savedPositions[item.id]!);
        } else {
            result.set(item.id, { x: rightX, y: rightY });
        }
        rightY += item.height + 24;
    }

    return result;
}

/**
 * Computes File Focus layout:
 * - Selected file placed cleanly in the center
 * - Incoming dependencies arranged on the left side
 * - Outgoing dependencies arranged on the right side
 * - Multi-column wrapping if a side has >7 neighbors so height stays scannable
 */
export function computeFileFocusLayout(
    projection: FileFocusProjection,
    savedPositions?: Record<string, NodePosition>,
): Map<string, NodePosition> {
    const result = new Map<string, NodePosition>();
    if (!projection.centerNode) return result;

    const leftList = [...projection.incomingNodes, ...projection.bidirectionalNodes];
    const rightList = projection.outgoingNodes;

    const maxPerCol = 7;
    const rowStep = NODE_HEIGHT + 24;
    const colStep = NODE_WIDTH + 48;
    const flankGap = 156;

    const leftCols = Math.max(1, Math.ceil(leftList.length / maxPerCol));
    const centerX = leftList.length > 0 ? 40 + leftCols * colStep + (flankGap - 48) : 40;

    const leftRows = Math.min(maxPerCol, leftList.length);
    const rightRows = Math.min(maxPerCol, rightList.length);
    const maxRows = Math.max(1, leftRows, rightRows);
    const totalHeight = maxRows * rowStep - 24;
    const centerY = Math.round(40 + Math.max(0, totalHeight - NODE_HEIGHT) / 2);

    const centerKey = projection.centerNode.nodeKey;
    result.set(centerKey, savedPositions?.[centerKey] ?? { x: centerX, y: centerY });

    // Place incoming on the left (columns grow right-to-left away from center)
    leftList.forEach((node, idx) => {
        if (savedPositions?.[node.nodeKey]) {
            result.set(node.nodeKey, savedPositions[node.nodeKey]!);
            return;
        }
        const colIdx = Math.floor(idx / maxPerCol);
        const rowIdx = idx % maxPerCol;
        const rowsInCol = Math.min(maxPerCol, leftList.length - colIdx * maxPerCol);
        const colHeight = rowsInCol * rowStep - 24;
        const startY = Math.round(centerY + NODE_HEIGHT / 2 - colHeight / 2);
        const x = centerX - flankGap - NODE_WIDTH - colIdx * colStep;
        result.set(node.nodeKey, { x: Math.round(x), y: startY + rowIdx * rowStep });
    });

    // Place outgoing on the right (columns grow left-to-right away from center)
    rightList.forEach((node, idx) => {
        if (savedPositions?.[node.nodeKey]) {
            result.set(node.nodeKey, savedPositions[node.nodeKey]!);
            return;
        }
        const colIdx = Math.floor(idx / maxPerCol);
        const rowIdx = idx % maxPerCol;
        const rowsInCol = Math.min(maxPerCol, rightList.length - colIdx * maxPerCol);
        const colHeight = rowsInCol * rowStep - 24;
        const startY = Math.round(centerY + NODE_HEIGHT / 2 - colHeight / 2);
        const x = centerX + NODE_WIDTH + flankGap + colIdx * colStep;
        result.set(node.nodeKey, { x: Math.round(x), y: startY + rowIdx * rowStep });
    });

    return result;
}

/**
 * Computes Scene Exploration layout:
 * - Hierarchical TB scene composition for `.tscn` scenes
 * - Attached scripts positioned cohesively beside their owning scene
 * - Related assets clustered neatly below/beside the scene tree
 */
export function computeSceneExplorationLayout(
    projection: SceneExplorationProjection,
    savedPositions?: Record<string, NodePosition>,
): Map<string, NodePosition> {
    if (projection.sceneNodes.length === 0) {
        const fallbackEdges: GraphEdgeItem[] = projection.edges.map(e => ({
            sourceNodeKey: e.source,
            targetNodeKey: e.target,
            relation: e.primaryRelation,
            weight: e.totalCount,
        }));
        return computeGraphLayoutInternal(projection.otherNodes, fallbackEdges, 'TB', savedPositions);
    }

    const result = new Map<string, NodePosition>();
    const sceneKeySet = new Set(projection.sceneNodes.map(n => n.nodeKey));

    // 1. Lay out scene-to-scene composition hierarchy top-to-bottom
    const sceneEdges = projection.edges
        .filter(e => sceneKeySet.has(e.source) && sceneKeySet.has(e.target))
        .map(e => ({ source: e.source, target: e.target }));

    const g = new dagre.graphlib.Graph({ multigraph: false, compound: false });
    g.setDefaultEdgeLabel(() => ({}));
    g.setGraph({
        rankdir: 'TB',
        ranker: 'network-simplex',
        nodesep: 280, // reserve horizontal room beside each scene for its attached script(s)
        ranksep: 132,
        marginx: 40,
        marginy: 40,
    });

    for (const s of projection.sceneNodes) {
        g.setNode(s.nodeKey, { width: NODE_WIDTH, height: NODE_HEIGHT });
    }
    for (const e of breakCyclesForLayering(projection.sceneNodes.map(s => s.nodeKey), sceneEdges)) {
        g.setEdge(e.source, e.target);
    }
    dagre.layout(g);

    let maxBottomY = 40;
    const scenePos = new Map<string, NodePosition>();
    for (const s of projection.sceneNodes) {
        const pos = g.node(s.nodeKey);
        const computed = pos
            ? { x: Math.round(pos.x - NODE_WIDTH / 2), y: Math.round(pos.y - NODE_HEIGHT / 2) }
            : { x: 40, y: 40 };
        scenePos.set(s.nodeKey, computed);
        result.set(s.nodeKey, savedPositions?.[s.nodeKey] ?? computed);
        maxBottomY = Math.max(maxBottomY, computed.y + NODE_HEIGHT);
    }

    // 2. Place attached scripts immediately to the right of their owning scene
    const scriptsByScene = new Map<string, GraphNodeItem[]>();
    for (const script of projection.scriptNodes) {
        const owner = projection.ownerSceneByNodeKey.get(script.nodeKey);
        if (!owner) continue;
        const list = scriptsByScene.get(owner);
        if (list) list.push(script);
        else scriptsByScene.set(owner, [script]);
    }
    for (const [ownerKey, scripts] of scriptsByScene.entries()) {
        const base = scenePos.get(ownerKey) ?? { x: 40, y: 40 };
        scripts.forEach((script, idx) => {
            if (savedPositions?.[script.nodeKey]) {
                result.set(script.nodeKey, savedPositions[script.nodeKey]!);
                return;
            }
            const y = base.y + idx * (NODE_HEIGHT + 16);
            result.set(script.nodeKey, {
                x: base.x + NODE_WIDTH + 56,
                y,
            });
            maxBottomY = Math.max(maxBottomY, y + NODE_HEIGHT);
        });
    }

    // 3. Place related assets in a tidy horizontal band below the scene tree
    if (projection.assetNodes.length > 0) {
        const cols = Math.min(5, Math.max(2, Math.ceil(Math.sqrt(projection.assetNodes.length * 1.6))));
        const startY = maxBottomY + 84;
        projection.assetNodes.forEach((asset, idx) => {
            if (savedPositions?.[asset.nodeKey]) {
                result.set(asset.nodeKey, savedPositions[asset.nodeKey]!);
                return;
            }
            const col = idx % cols;
            const row = Math.floor(idx / cols);
            result.set(asset.nodeKey, {
                x: 40 + col * (NODE_WIDTH + 36),
                y: startY + row * (NODE_HEIGHT + 28),
            });
        });
    }

    return result;
}

/**
 * Legacy module-aware layout preserved for unit test compatibility and flat module grouping.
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

    const buckets = new Map<string, GraphNodeItem[]>();
    for (const node of nodes) {
        const assignment = assignments.get(node.nodeKey);
        const key = assignment?.moduleKey ?? '';
        const bucket = buckets.get(key);
        if (bucket) bucket.push(node);
        else buckets.set(key, [node]);
    }

    for (const bucket of buckets.values()) {
        bucket.sort((a, b) => a.nodeKey.localeCompare(b.nodeKey));
    }

    const moduleKeys = [...buckets.keys()].sort((a, b) => a.localeCompare(b));
    const visibleModules = moduleKeys.filter(key => !collapsed.has(key));

    const perModulePositions = new Map<string, Map<string, NodePosition>>();
    for (const key of visibleModules) {
        const bucket = buckets.get(key)!;
        const bucketKeySet = new Set(bucket.map(n => n.nodeKey));
        const bucketEdges = edges.filter(
            e => bucketKeySet.has(e.sourceNodeKey) && bucketKeySet.has(e.targetNodeKey),
        );
        perModulePositions.set(key, computeGraphLayoutInternal(bucket, bucketEdges, mode, undefined));
    }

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

function normalizeZero(value: number): number {
    return value === 0 ? 0 : value;
}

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
        const sorted = [...nodes].sort(
            (a, b) => (b.inDegree + b.outDegree) - (a.inDegree + a.outDegree) || a.nodeKey.localeCompare(b.nodeKey),
        );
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

    const acyclicEdges = breakCyclesForLayering(
        nodes.map(n => n.nodeKey),
        edges.map(e => ({ source: e.sourceNodeKey, target: e.targetNodeKey })),
    );

    // Fast O(V + E) deterministic topological layered layout for large graphs (>80 nodes)
    if (nodes.length > 80) {
        const outgoing = new Map<string, string[]>();
        const indeg = new Map<string, number>();
        for (const n of nodes) {
            outgoing.set(n.nodeKey, []);
            indeg.set(n.nodeKey, 0);
        }
        for (const e of acyclicEdges) {
            outgoing.get(e.source)!.push(e.target);
            indeg.set(e.target, (indeg.get(e.target) ?? 0) + 1);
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
            const nextRank = Math.min((rank.get(curr) ?? 0) + 1, 10);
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
        const colStep = NODE_WIDTH + 88;
        const rowStep = NODE_HEIGHT + 28;
        for (const [layerIdx, bucket] of [...layers.entries()].sort((a, b) => a[0] - b[0])) {
            bucket.sort((a, b) => a.nodeType.localeCompare(b.nodeType) || a.label.localeCompare(b.label));
            bucket.forEach((n, idx) => {
                if (savedPositions?.[n.nodeKey]) {
                    result.set(n.nodeKey, savedPositions[n.nodeKey]!);
                } else if (mode === 'TB') {
                    result.set(n.nodeKey, { x: 40 + idx * (NODE_WIDTH + 36), y: 40 + layerIdx * (NODE_HEIGHT + 68) });
                } else {
                    result.set(n.nodeKey, { x: 40 + layerIdx * colStep, y: 40 + idx * rowStep });
                }
            });
        }
        return result;
    }

    // Separate isolated nodes from connected component so isolated nodes never create an ultra-wide/tall strip
    const connectedKeys = new Set<string>();
    for (const e of acyclicEdges) {
        connectedKeys.add(e.source);
        connectedKeys.add(e.target);
    }
    const connectedNodes = nodes.filter(n => connectedKeys.has(n.nodeKey));
    const isolatedNodes = nodes.filter(n => !connectedKeys.has(n.nodeKey));

    let maxBottomY = 40;

    if (connectedNodes.length > 0) {
        const g = new dagre.graphlib.Graph({ multigraph: false, compound: false });
        g.setDefaultEdgeLabel(() => ({}));
        g.setGraph({
            rankdir: mode,
            ranker: connectedNodes.length > 50 ? 'longest-path' : 'network-simplex',
            nodesep: mode === 'LR' ? 36 : 44,
            ranksep: mode === 'LR' ? 108 : 84,
            marginx: 40,
            marginy: 40,
        });

        for (const n of connectedNodes) {
            g.setNode(n.nodeKey, { width: NODE_WIDTH, height: NODE_HEIGHT });
        }
        for (const e of acyclicEdges) {
            g.setEdge(e.source, e.target);
        }

        dagre.layout(g);

        for (const n of connectedNodes) {
            if (savedPositions?.[n.nodeKey]) {
                result.set(n.nodeKey, savedPositions[n.nodeKey]!);
                continue;
            }
            const dagreNode = g.node(n.nodeKey);
            const pos = dagreNode
                ? { x: Math.round(dagreNode.x - NODE_WIDTH / 2), y: Math.round(dagreNode.y - NODE_HEIGHT / 2) }
                : { x: 40, y: 40 };
            result.set(n.nodeKey, pos);
            maxBottomY = Math.max(maxBottomY, pos.y + NODE_HEIGHT);
        }
    }

    if (isolatedNodes.length > 0) {
        const cols = Math.min(4, Math.max(1, Math.ceil(Math.sqrt(isolatedNodes.length))));
        const startY = connectedNodes.length > 0 ? maxBottomY + 64 : 40;
        isolatedNodes
            .sort((a, b) => a.label.localeCompare(b.label) || a.nodeKey.localeCompare(b.nodeKey))
            .forEach((n, idx) => {
                if (savedPositions?.[n.nodeKey]) {
                    result.set(n.nodeKey, savedPositions[n.nodeKey]!);
                    return;
                }
                const col = idx % cols;
                const row = Math.floor(idx / cols);
                result.set(n.nodeKey, {
                    x: 40 + col * (NODE_WIDTH + 32),
                    y: startY + row * (NODE_HEIGHT + 24),
                });
            });
    }

    return result;
}

function prefsStorageKey(userId: string, projectId: string, commitSha: string): string {
    return `godforge:graph:v2:${userId}:${projectId}:${commitSha.slice(0, 12)}`;
}

export function loadGraphPrefs(userId: string, projectId: string, commitSha: string): PersistedGraphPrefs | null {
    try {
        const raw = window.localStorage.getItem(prefsStorageKey(userId, projectId, commitSha));
        if (!raw) return null;
        const parsed = JSON.parse(raw) as Partial<PersistedGraphPrefs>;
        if (!parsed || typeof parsed !== 'object') return null;
        return {
            layoutMode: parsed.layoutMode === 'TB' || parsed.layoutMode === 'radial' ? parsed.layoutMode : 'LR',
            showGrid: parsed.showGrid ?? true,
            snapToGrid: parsed.snapToGrid ?? false,
            navigatorOpen: parsed.navigatorOpen ?? true,
            showMinimap: parsed.showMinimap ?? false,
            showNodeLabels: parsed.showNodeLabels ?? true,
            showEdgeLabels: parsed.showEdgeLabels ?? false,
            viewport: parsed.viewport,
            positions: parsed.positions ?? {},
        };
    } catch {
        return null;
    }
}

export function saveGraphPrefs(userId: string, projectId: string, commitSha: string, prefs: PersistedGraphPrefs): void {
    try {
        window.localStorage.setItem(prefsStorageKey(userId, projectId, commitSha), JSON.stringify(prefs));
    } catch {
        // Ignore private browsing or storage quota errors
    }
}

export function clearGraphPrefs(userId: string, projectId: string, commitSha: string): void {
    try {
        window.localStorage.removeItem(prefsStorageKey(userId, projectId, commitSha));
    } catch {
        // Ignore
    }
}
