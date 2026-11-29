<script setup lang="ts">
import { computed, inject, markRaw, nextTick, onMounted, onUnmounted, ref, shallowRef, watch, type Ref } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { VueFlow, useVueFlow, MarkerType, type Edge, type Node } from '@vue-flow/core';
import { Background, BackgroundVariant } from '@vue-flow/background';
import { MiniMap } from '@vue-flow/minimap';
import '@vue-flow/core/dist/style.css';
import '@vue-flow/core/dist/theme-default.css';
import '@vue-flow/minimap/dist/style.css';

import {
    intelligenceApi,
    type BoundedDependencyGraph,
    type GraphEdgeItem,
    type GraphNodeItem,
    type HealthFindingItem,
} from '@/api/intelligence.api';
import { useAuthStore } from '@/stores/auth.store';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { useGraphSource } from '@/features/graph/useGraphSource';
import {
    classifyGraphNode,
    clearGraphPrefs,
    computeGraphLayout,
    computeViewportBounds,
    isNodeWithinBounds,
    loadGraphPrefs,
    nodeIconClass,
    saveGraphPrefs,
    type GraphLayoutMode,
    type NodePosition,
} from '@/features/graph/graphLayout';
import {
    DEFAULT_GRAPH_MODE,
    modeChangeRequiresRefetch,
    modeRequiresHealthData,
    normalizeGraphMode,
} from '@/features/graph/graphModes';
import {
    applyModuleCollapse,
    deriveModuleAssignment,
    groupNodesByModule,
    sortedModuleKeys,
} from '@/features/graph/modulePaths';
import {
    buildNodeHealth,
    groupHealthFindingsByPath,
} from '@/features/graph/nodeVisuals';
import { normalizeRelationKind, relationLabelKeyFor } from '@/features/graph/relationLabels';
import { createZoomTierResolver, tierChanged } from '@/features/graph/zoomHysteresis';
import type {
    GraphFlowEdgeData,
    GraphFlowNodeData,
    GraphMode,
    ZoomTier,
} from '@/features/graph/graphTypes';
import { isTextSourcePath, normalizeRepoPath } from '@/utils/codeTokenizer';

import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';
import SplitPane from '@/layouts/SplitPane.vue';
import StudioInspector, { type InspectorTab } from '@/components/studio/StudioInspector.vue';
import EnhancedDependencyNode from '@/components/graph/EnhancedDependencyNode.vue';
import GraphRelationEdge from '@/components/graph/GraphRelationEdge.vue';
import GraphModuleGroupNode, { type ModuleGroupNodeData } from '@/components/graph/GraphModuleGroupNode.vue';
import GraphNavigator from '@/components/graph/GraphNavigator.vue';
import GraphCanvasToolbar from '@/components/graph/GraphCanvasToolbar.vue';
import GraphInspectorContent from '@/components/graph/GraphInspectorContent.vue';
import GraphTableView from '@/components/graph/GraphTableView.vue';
import GraphContextMenu from '@/components/graph/GraphContextMenu.vue';

const router = useRouter();
const auth = useAuthStore();
const { t } = useI18n();
const focusMode = inject<Ref<boolean>>('studioFocusMode', ref(false));
const { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion } = useProjectIntelligenceContext();

/**
 * Custom edge type that renders the localized relation name.
 *
 * Vue Flow resolves edge slots as `edge-${type}`, so the relation label has
 * to come from a dedicated edge component rather than a generic
 * `#edge-label` slot. The component is marked raw so Vue does not make it a
 * reactive proxy, which would break the Vue Flow component resolution and
 * warn about unnecessary reactivity overhead.
 */
const edgeTypes = { relation: markRaw(GraphRelationEdge) };

const {
    fitView,
    zoomIn,
    zoomOut,
    zoomTo,
    setCenter,
    setViewport,
    viewport,
    onNodeDragStop,
    onNodeClick,
    onNodeContextMenu,
    onPaneClick,
} = useVueFlow({ id: 'godforge-dependency-canvas' });

const graph = shallowRef<BoundedDependencyGraph | null>(null);
const graphLoading = ref(false);
const viewMode = ref<'canvas' | 'table'>('canvas');
const nodeTypeFilter = ref('');
const search = ref('');
const missingOnly = ref(false);
const cyclesOnly = ref(false);
const depth = ref(3);

const activeTool = ref<'select' | 'pan'>('select');
const spacePressed = ref(false);
const layoutMode = ref<GraphLayoutMode>('LR');
const showGrid = ref(true);
const snapToGrid = ref(false);
const showLegend = ref(false);
const navigatorOpen = ref(true);
const inspectorOpen = ref(false);
const inspectorFullscreen = ref(false);
const highlightDirection = ref<'none' | 'outbound' | 'inbound'>('none');
const impactMode = ref(false);
const preImpactState = ref<{ nodeType: string; search: string } | null>(null);

const nodePositions = ref<Record<string, NodePosition>>({});
const flowNodes = shallowRef<Node<GraphFlowNodeData>[]>([]);
const flowEdges = shallowRef<Edge<GraphFlowEdgeData>[]>([]);
const selectedNode = ref<GraphNodeItem | null>(null);
const inspectorTab = ref('code');
const toastMessage = ref('');

/**
 * Visualization mode.
 *
 * - `hierarchy` : full dependency graph (default)
 * - `module`    : nodes grouped by folder module, collapsible
 * - `focus`     : bounded neighbourhood around the selected node
 * - `health`    : nodes coloured by deterministic health findings
 */
const graphMode = ref<GraphMode>(DEFAULT_GRAPH_MODE);

/**
 * Current zoom detail tier.
 *
 * Updated through the hysteresis resolver so the tier never flickers while
 * the zoom oscillates around a threshold.
 */
const zoomTier = ref<ZoomTier>('normal');
const zoomResolver = createZoomTierResolver(1);

/** Modules collapsed in Module Mode. */
const collapsedModules = ref<Set<string>>(new Set<string>());

/** Deterministic health findings for the current revision (Health Mode). */
const healthFindings = computed<HealthFindingItem[]>(() => loadedHealthFindings.value ?? []);

/** When true, only nodes with deterministic findings are shown (Health Mode). */
const healthOnlyFilter = ref(false);

/** Health findings currently applied to the rendered nodes. */
const healthFindingsByPath = computed(() => groupHealthFindingsByPath(healthFindings.value));

let graphRequestGen = 0;
let searchDebounce: ReturnType<typeof setTimeout> | null = null;

const ctxMenu = ref<{ open: boolean; x: number; y: number; node: GraphNodeItem | null }>({
    open: false,
    x: 0,
    y: 0,
    node: null,
});

const {
    codeTabs,
    activeCodeTabId,
    sourceLoading,
    sourceError,
    currentSource,
    sceneDetail,
    scriptMeta,
    nodeDetail,
    healthFindings: loadedHealthFindings,
    clearSourceWorkspace,
    openSourceFile,
    loadSupplementalNodeMetadata,
    loadNodeDetail,
    loadHealthFindings,
    selectCodeTab,
    closeCodeTab,
    closeOtherCodeTabs,
} = useGraphSource(project, selectedCommit, selectedNode);

const currentUserId = computed(() => auth.user?.id ?? 'anon');
const currentBranch = computed(() => revisions.value.find(r => r.commitSha === selectedCommit.value)?.branch ?? null);
const currentZoomPct = computed(() => Math.round((viewport.value?.zoom ?? 1) * 100));

function isEdgeMissing(edge: GraphEdgeItem): boolean {
    const target = graph.value?.nodes.find(n => n.nodeKey === edge.targetNodeKey);
    return Boolean(target?.isMissing);
}

function isEdgeCycle(edge: GraphEdgeItem): boolean {
    const source = graph.value?.nodes.find(n => n.nodeKey === edge.sourceNodeKey);
    const target = graph.value?.nodes.find(n => n.nodeKey === edge.targetNodeKey);
    return Boolean(source?.inCycle && target?.inCycle);
}

const visibleRawNodes = computed(() => {
    const all = graph.value?.nodes ?? [];
    return all.filter(n => {
        if (missingOnly.value && !n.isMissing) return false;
        if (cyclesOnly.value && !n.inCycle) return false;
        return true;
    });
});

/**
 * Module assignments for the currently visible nodes.
 * Derived from the node path — never fabricated by the client.
 */
const moduleAssignments = computed(() => {
    const result = new Map<string, ReturnType<typeof deriveModuleAssignment>>();
    for (const node of visibleRawNodes.value) {
        result.set(node.nodeKey, deriveModuleAssignment(node.filePath || node.nodeKey));
    }
    return result;
});

/** Module keys of the visible nodes, in lexicographic order. */
const visibleModuleKeys = computed(() => sortedModuleKeys(visibleRawNodes.value));

/** Node buckets per module, in lexicographic module order. */
const moduleBuckets = computed(() => groupNodesByModule(visibleRawNodes.value));

/** Nodes that carry deterministic health findings for the current revision. */
const nodeHealthMap = computed(() => {
    const result = new Map<string, ReturnType<typeof buildNodeHealth>>();
    if (graphMode.value !== 'health') return result;
    for (const node of visibleRawNodes.value) {
        const path = normalizeRepoPath(node.filePath || node.nodeKey);
        const findings = healthFindingsByPath.value.get(path) ?? [];
        if (findings.length === 0) continue;
        result.set(node.nodeKey, buildNodeHealth(node.nodeKey, findings));
    }
    return result;
});

/**
 * Nodes actually rendered on the canvas.
 *
 * Applies the Module Mode collapse projection and the Health Mode
 * findings-only filter. The underlying graph payload is never mutated.
 */
const renderedNodes = computed(() => {
    let nodes = visibleRawNodes.value;
    if (graphMode.value === 'module') {
        nodes = applyModuleCollapse(nodes, collapsedModules.value);
    }
    if (graphMode.value === 'health' && healthOnlyFilter.value) {
        nodes = nodes.filter(n => nodeHealthMap.value.has(n.nodeKey));
    }
    return nodes;
});

const visibleNodeKeySet = computed(() => new Set(renderedNodes.value.map(n => n.nodeKey)));

const visibleRawEdges = computed(() => {
    const edges = graph.value?.edges ?? [];
    const keys = visibleNodeKeySet.value;
    return edges.filter(e => keys.has(e.sourceNodeKey) && keys.has(e.targetNodeKey));
});

const selectedInbound = computed(() =>
    selectedNode.value ? visibleRawEdges.value.filter(e => e.targetNodeKey === selectedNode.value!.nodeKey) : []
);

const selectedOutbound = computed(() =>
    selectedNode.value ? visibleRawEdges.value.filter(e => e.sourceNodeKey === selectedNode.value!.nodeKey) : []
);

const highlightedKeySet = computed(() => {
    if (!selectedNode.value || highlightDirection.value === 'none') return null;
    const set = new Set<string>([selectedNode.value.nodeKey]);
    if (highlightDirection.value === 'outbound') {
        for (const e of selectedOutbound.value) set.add(e.targetNodeKey);
    } else if (highlightDirection.value === 'inbound') {
        for (const e of selectedInbound.value) set.add(e.sourceNodeKey);
    }
    return set;
});

const inspectorTabs = computed<InspectorTab[]>(() => {
    const node = selectedNode.value;
    if (!node) return [];
    const tabs: InspectorTab[] = [];
    const path = node.filePath || node.nodeKey;
    if (!node.isMissing && isTextSourcePath(path)) {
        tabs.push({ id: 'code', label: t('intelligence.graph.tabCode'), icon: 'bi-file-earmark-code' });
    }
    tabs.push({ id: 'overview', label: t('intelligence.graph.tabOverview'), icon: 'bi-info-circle' });
    tabs.push({
        id: 'dependencies',
        label: t('intelligence.graph.tabDependencies'),
        icon: 'bi-diagram-2',
        badge: selectedInbound.value.length + selectedOutbound.value.length,
    });
    if (node.nodeType === 'scene' && !node.isMissing) {
        tabs.push({
            id: 'scene',
            label: t('intelligence.graph.tabScene'),
            icon: 'bi-boxes',
            badge: sceneDetail.value?.nodes.length ?? null,
        });
    }
    return tabs;
});

function showToast(msg: string) {
    toastMessage.value = msg;
    setTimeout(() => {
        if (toastMessage.value === msg) toastMessage.value = '';
    }, 2400);
}

function persistVisualPrefs() {
    if (!project.value || !selectedCommit.value) return;
    saveGraphPrefs(currentUserId.value, project.value.id, selectedCommit.value, {
        layoutMode: layoutMode.value,
        showGrid: showGrid.value,
        snapToGrid: snapToGrid.value,
        navigatorOpen: navigatorOpen.value,
        viewport: {
            x: Math.round(viewport.value.x),
            y: Math.round(viewport.value.y),
            zoom: Number(viewport.value.zoom.toFixed(3)),
        },
        positions: nodePositions.value,
    });
}

function edgeColor(missingEdge: boolean, cycleEdge: boolean, connected: boolean): string {
    return missingEdge
        ? 'var(--gf-danger)'
        : cycleEdge
            ? 'var(--gf-warning)'
            : connected
                ? 'var(--gf-brand)'
                : 'var(--gf-border-strong)';
}

function rebuildFlowElements(recomputeLayout = false) {
    const nodes = renderedNodes.value;
    const edges = visibleRawEdges.value;
    const positionsMap = computeGraphLayout(
        nodes,
        edges,
        layoutMode.value,
        recomputeLayout ? undefined : nodePositions.value,
        {
            graphMode: graphMode.value,
            moduleAssignments: moduleAssignments.value,
            collapsedModules: collapsedModules.value,
        },
    );

    const updatedPositions: Record<string, NodePosition> = recomputeLayout ? {} : { ...nodePositions.value };
    for (const [k, pos] of positionsMap.entries()) updatedPositions[k] = pos;
    nodePositions.value = updatedPositions;

    const impactedSet = new Set(graph.value?.impactedNodeKeys ?? []);
    const focusSet = highlightedKeySet.value;
    const tier = zoomTier.value;

    const renderedFlowNodes: Node<GraphFlowNodeData>[] = nodes.map(n => {
        const pos = positionsMap.get(n.nodeKey) ?? { x: 0, y: 0 };
        const isSelected = selectedNode.value?.nodeKey === n.nodeKey;
        const isImpacted = impactMode.value && impactedSet.has(n.nodeKey);
        const dimmed = Boolean(
            (focusSet && !focusSet.has(n.nodeKey)) ||
            (impactMode.value && impactedSet.size > 0 && !isImpacted && !isSelected)
        );
        return {
            id: n.nodeKey,
            type: 'blueprint',
            position: pos,
            draggable: true,
            selectable: true,
            data: {
                node: n,
                selected: isSelected,
                dimmed,
                impacted: isImpacted,
                zoomTier: tier,
                module: moduleAssignments.value.get(n.nodeKey),
                health: nodeHealthMap.value.get(n.nodeKey),
            },
        };
    });

    // Collapsed modules render as a single container node so the canvas keeps
    // a navigable overview of the whole project.
    if (graphMode.value === 'module') {
        for (const moduleKey of visibleModuleKeys.value) {
            if (!collapsedModules.value.has(moduleKey)) continue;
            const bucket = moduleBuckets.value.get(moduleKey) ?? [];
            const assignment = moduleAssignments.value.get(bucket[0] ?? '');
            renderedFlowNodes.push({
                id: `module-group:${moduleKey}`,
                type: 'module-group',
                position: { x: 40, y: 40 },
                draggable: true,
                selectable: true,
                data: {
                    node: {
                        nodeKey: `module-group:${moduleKey}`,
                        nodeType: 'module',
                        filePath: moduleKey,
                        label: assignment?.moduleLabel ?? moduleKey,
                        inDegree: 0,
                        outDegree: bucket.length,
                        isMissing: false,
                        inCycle: false,
                    },
                    selected: false,
                    dimmed: false,
                    impacted: false,
                    zoomTier: tier,
                    module: assignment,
                },
            });
        }
    }

    flowNodes.value = renderedFlowNodes;

    // Viewport culling: nodes fully outside the visible rectangle are removed
    // from the render tree only. The underlying graph payload, the selection
    // state and the layout are never affected.
    const bounds = viewportBounds.value;
    if (bounds) {
        flowNodes.value = flowNodes.value.filter(fn => {
            if (fn.type === 'module-group') return true;
            return isNodeWithinBounds(fn.position, bounds);
        });
    }

    const renderedKeys = new Set(flowNodes.value.map(fn => fn.id));
    const edgesToRender = bounds
        ? edges.filter(e => renderedKeys.has(e.sourceNodeKey) && renderedKeys.has(e.targetNodeKey))
        : edges;

    flowEdges.value = edgesToRender.map((e, idx) => {
        const connected = selectedNode.value
            ? (e.sourceNodeKey === selectedNode.value.nodeKey || e.targetNodeKey === selectedNode.value.nodeKey)
            : false;
        const dimmed = Boolean(
            (focusSet && (!focusSet.has(e.sourceNodeKey) || !focusSet.has(e.targetNodeKey))) ||
            (impactMode.value && impactedSet.size > 0 && !impactedSet.has(e.sourceNodeKey) && !impactedSet.has(e.targetNodeKey))
        );
        const missingEdge = isEdgeMissing(e);
        const cycleEdge = isEdgeCycle(e);
        const strokeColor = edgeColor(missingEdge, cycleEdge, connected);
        const relationKind = normalizeRelationKind(e.relation);

        return {
            id: `e-${idx}-${e.sourceNodeKey}-${e.targetNodeKey}`,
            source: e.sourceNodeKey,
            target: e.targetNodeKey,
            type: 'relation',
            animated: cycleEdge || (impactMode.value && !dimmed),
            // The label must always be present so VueFlow invokes the
            // `#edge-label` slot, which renders the localized relation name.
            label: relationLabelKeyFor(e.relation),
            labelStyle: { fontSize: '10px', fill: 'var(--gf-text-secondary)', fontFamily: 'JetBrains Mono, monospace' },
            labelBgStyle: { fill: 'var(--gf-surface)', fillOpacity: 0.92 },
            markerEnd: { type: MarkerType.ArrowClosed, width: 14, height: 14, color: strokeColor },
            style: {
                stroke: strokeColor,
                strokeWidth: connected || cycleEdge || missingEdge ? 2 : 1.35,
                strokeDasharray: missingEdge ? '5 4' : undefined,
                opacity: dimmed ? 0.16 : 0.9,
            },
            data: {
                relation: e.relation,
                relationKind,
                missing: missingEdge,
                cycle: cycleEdge,
                connected,
                dimmed,
            },
        };
    });
}

/**
 * Updates only the visual flags of the rendered nodes and edges.
 *
 * Positions are never recomputed here — the node rebuild budget (<100ms on a
 * zoom tier change) is met because only the data payload is replaced.
 */
function updateNodeVisualFlags() {
    const impactedSet = new Set(graph.value?.impactedNodeKeys ?? []);
    const focusSet = highlightedKeySet.value;
    const tier = zoomTier.value;

    flowNodes.value = flowNodes.value.map(fn => {
        const n = fn.data!.node;
        const isSelected = selectedNode.value?.nodeKey === n.nodeKey;
        const isImpacted = impactMode.value && impactedSet.has(n.nodeKey);
        const dimmed = Boolean(
            (focusSet && !focusSet.has(n.nodeKey)) ||
            (impactMode.value && impactedSet.size > 0 && !isImpacted && !isSelected)
        );
        return {
            ...fn,
            data: {
                ...fn.data!,
                selected: isSelected,
                dimmed,
                impacted: isImpacted,
                zoomTier: tier,
                module: moduleAssignments.value.get(n.nodeKey),
                health: nodeHealthMap.value.get(n.nodeKey),
            },
        };
    });

    flowEdges.value = flowEdges.value.map(fe => {
        const raw = visibleRawEdges.value.find(e => e.sourceNodeKey === fe.source && e.targetNodeKey === fe.target);
        const connected = selectedNode.value
            ? (fe.source === selectedNode.value.nodeKey || fe.target === selectedNode.value.nodeKey)
            : false;
        const dimmed = Boolean(
            (focusSet && (!focusSet.has(fe.source) || !focusSet.has(fe.target))) ||
            (impactMode.value && impactedSet.size > 0 && !impactedSet.has(fe.source) && !impactedSet.has(fe.target))
        );
        const missingEdge = raw ? isEdgeMissing(raw) : false;
        const cycleEdge = raw ? isEdgeCycle(raw) : false;
        const strokeColor = edgeColor(missingEdge, cycleEdge, connected);
        return {
            ...fe,
            label: connected ? raw?.relation : undefined,
            markerEnd: { type: MarkerType.ArrowClosed, width: 14, height: 14, color: strokeColor },
            style: {
                ...(fe.style as Record<string, unknown>),
                stroke: strokeColor,
                strokeWidth: connected || cycleEdge || missingEdge ? 2 : 1.35,
                opacity: dimmed ? 0.16 : 0.9,
            },
            data: {
                ...(fe.data ?? {
                    relation: raw?.relation ?? '',
                    relationKind: normalizeRelationKind(raw?.relation),
                    missing: missingEdge,
                    cycle: cycleEdge,
                }),
                relation: raw?.relation ?? '',
                relationKind: normalizeRelationKind(raw?.relation),
                missing: missingEdge,
                cycle: cycleEdge,
                connected,
                dimmed,
            },
        };
    });
}

async function selectNode(node: GraphNodeItem, centerOnCanvas = false, preferCodeTab = true) {
    selectedNode.value = node;
    inspectorOpen.value = true;
    updateNodeVisualFlags();

    if (centerOnCanvas) {
        const pos = nodePositions.value[node.nodeKey];
        if (pos) {
            void setCenter(pos.x + 106, pos.y + 34, { zoom: Math.max(viewport.value.zoom, 1), duration: 240 });
        }
    }

    const rawPath = node.filePath || node.nodeKey;
    const canViewText = !node.isMissing && isTextSourcePath(rawPath);

    if (canViewText && preferCodeTab) {
        inspectorTab.value = 'code';
        await Promise.all([
            openSourceFile(rawPath),
            loadSupplementalNodeMetadata(node),
            loadNodeDetail(node),
        ]);
    } else {
        inspectorTab.value = 'overview';
        currentSource.value = null;
        sourceError.value = null;
        await Promise.all([
            loadSupplementalNodeMetadata(node),
            loadNodeDetail(node),
        ]);
    }
}

/**
 * The graph root sent to the backend.
 *
 * The root is derived from the *active mode*, never from the legacy impact
 * flag alone: Focus Mode roots the graph at the selected node, while Impact
 * Mode keeps its own root. Decoupling the root from `impactMode` prevents the
 * two features from overwriting each other's request parameters.
 */
const effectiveRootNodeKey = computed<string | undefined>(() => {
    if (graphMode.value === 'focus' && selectedNode.value) return selectedNode.value.nodeKey;
    if (impactMode.value && selectedNode.value) return selectedNode.value.nodeKey;
    return undefined;
});

/**
 * Switches the visualization mode.
 *
 * Focus Mode refetches a rooted neighbourhood; Health Mode loads the
 * deterministic health report; Module Mode is a pure client-side projection
 * and never refetches.
 */
async function switchGraphMode(nextMode: GraphMode) {
    const normalized = normalizeGraphMode(nextMode);
    if (normalized === graphMode.value) return;

    graphMode.value = normalized;

    if (normalized === 'module') {
        collapsedModules.value = new Set<string>();
    }

    if (modeRequiresHealthData(normalized)) {
        await loadHealthFindings();
    } else {
        healthOnlyFilter.value = false;
    }

    if (modeChangeRequiresRefetch(normalized)) {
        await loadGraph(false);
        return;
    }

    rebuildFlowElements(true);
    await nextTick();
    await fitView({ padding: 0.2, duration: 220 });
}

/**
 * Toggles the collapse state of a module in Module Mode.
 */
function toggleModuleCollapsed(moduleKey: string) {
    if (graphMode.value !== 'module') return;
    const next = new Set(collapsedModules.value);
    if (next.has(moduleKey)) next.delete(moduleKey);
    else next.add(moduleKey);
    collapsedModules.value = next;
    rebuildFlowElements(true);
    void nextTick().then(() => fitView({ padding: 0.2, duration: 200 }));
}

/** Expands every module in Module Mode. */
function expandAllModules() {
    if (graphMode.value !== 'module') return;
    collapsedModules.value = new Set<string>();
    rebuildFlowElements(true);
}

/** Collapses every module in Module Mode. */
function collapseAllModules() {
    if (graphMode.value !== 'module') return;
    collapsedModules.value = new Set(visibleModuleKeys.value);
    rebuildFlowElements(true);
}

/** Toggles the Health Mode "findings only" filter. */
function toggleHealthOnlyFilter() {
    if (graphMode.value !== 'health') return;
    healthOnlyFilter.value = !healthOnlyFilter.value;
    rebuildFlowElements(true);
}

/** Canvas element used to derive the viewport size for culling. */
const canvasHost = ref<HTMLElement | null>(null);
const canvasSize = ref({ width: 0, height: 0 });

/**
 * Viewport bounds in flow coordinates.
 *
 * `null` disables culling (e.g. before the canvas has been measured).
 */
const viewportBounds = computed(() => {
    if (canvasSize.value.width <= 0 || canvasSize.value.height <= 0) return null;
    return computeViewportBounds(
        viewport.value,
        canvasSize.value.width,
        canvasSize.value.height,
        120,
    );
});

/**
 * Handles a viewport change.
 *
 * The zoom tier is resolved through the hysteresis resolver so the node body
 * never flickers between two detail levels while the zoom hovers around a
 * threshold.
 */
function handleViewportChange() {
    const zoom = viewport.value?.zoom ?? 1;
    const nextTier = zoomResolver.update(zoom);
    if (!tierChanged(zoomTier.value, nextTier)) return;
    zoomTier.value = nextTier;
    updateNodeVisualFlags();
}

/** Measures the canvas host so viewport culling can be computed. */
function measureCanvas() {
    const el = canvasHost.value;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const width = Math.round(rect.width);
    const height = Math.round(rect.height);
    if (width === canvasSize.value.width && height === canvasSize.value.height) return;
    canvasSize.value = { width, height };
    rebuildFlowElements(false);
}

/**
 * Re-applies viewport culling after a pan/zoom.
 *
 * The flow elements are only rebuilt when the visible node set actually
 * changed, so panning over an already-rendered region costs nothing.
 */
function refreshCulledNodes() {
    const bounds = viewportBounds.value;
    if (!bounds) return;

    const nextKeys = new Set(
        renderedNodes.value
            .filter(n => isNodeWithinBounds(nodePositions.value[n.nodeKey], bounds))
            .map(n => n.nodeKey),
    );

    const currentKeys = new Set(flowNodes.value.map(fn => fn.id).filter(id => !id.startsWith('module-group:')));
    if (nextKeys.size === currentKeys.size) {
        let identical = true;
        for (const key of nextKeys) {
            if (!currentKeys.has(key)) { identical = false; break; }
        }
        if (identical) return;
    }

    rebuildFlowElements(false);
}

async function loadGraph(resetSaved = false) {
    if (!project.value || !selectedCommit.value) {
        graph.value = null;
        flowNodes.value = [];
        flowEdges.value = [];
        return;
    }
    const gen = ++graphRequestGen;
    graphLoading.value = true;
    try {
        const res = await intelligenceApi.getGraph(project.value.id, selectedCommit.value, {
            nodeType: nodeTypeFilter.value || undefined,
            search: search.value.trim() || undefined,
            rootNodeKey: effectiveRootNodeKey.value,
            depth: depth.value,
            impact: impactMode.value,
        });
        if (gen !== graphRequestGen) return;
        graph.value = res.data;

        if (selectedNode.value && !res.data.nodes.some(n => n.nodeKey === selectedNode.value!.nodeKey)) {
            selectedNode.value = null;
            highlightDirection.value = 'none';
            inspectorOpen.value = false;
        }

        const saved = resetSaved ? null : loadGraphPrefs(currentUserId.value, project.value.id, selectedCommit.value);
        if (saved && !resetSaved) {
            layoutMode.value = saved.layoutMode;
            showGrid.value = saved.showGrid;
            snapToGrid.value = saved.snapToGrid;
            navigatorOpen.value = saved.navigatorOpen;
            nodePositions.value = saved.positions ?? {};
        }

        rebuildFlowElements(resetSaved);
        await nextTick();
        if (saved?.viewport && !resetSaved && !impactMode.value) {
            await setViewport(saved.viewport, { duration: 0 });
        } else {
            await fitView({ padding: 0.2, duration: 220 });
        }
    } catch {
        if (gen === graphRequestGen) graph.value = null;
    } finally {
        if (gen === graphRequestGen) graphLoading.value = false;
    }
}

async function runAutoLayout(mode: GraphLayoutMode) {
    layoutMode.value = mode;
    rebuildFlowElements(true);
    persistVisualPrefs();
    await nextTick();
    await fitView({ padding: 0.2, duration: 260 });
}

async function resetLayout() {
    if (project.value && selectedCommit.value) {
        clearGraphPrefs(currentUserId.value, project.value.id, selectedCommit.value);
    }
    nodePositions.value = {};
    highlightDirection.value = 'none';
    rebuildFlowElements(true);
    await nextTick();
    await fitView({ padding: 0.2, duration: 240 });
    showToast(t('intelligence.graph.toolResetLayout'));
}

async function toggleImpact(node: GraphNodeItem) {
    if (!impactMode.value) {
        preImpactState.value = { nodeType: nodeTypeFilter.value, search: search.value };
        selectedNode.value = node;
        impactMode.value = true;
        highlightDirection.value = 'none';
        await loadGraph(false);
    } else {
        impactMode.value = false;
        if (preImpactState.value) {
            nodeTypeFilter.value = preImpactState.value.nodeType;
            search.value = preImpactState.value.search;
            preImpactState.value = null;
        }
        await loadGraph(false);
    }
}

function handleZoomPreset(val: string) {
    if (val === 'fit') {
        void fitView({ padding: 0.2, duration: 220 });
    } else {
        const numeric = Number(val);
        if (Number.isFinite(numeric)) void zoomTo(numeric, { duration: 180 });
    }
}

function copyNodePath(node: GraphNodeItem) {
    void navigator.clipboard?.writeText(node.filePath || node.nodeKey).catch(() => {});
    showToast(t('common.actions.copied'));
}

function navigateToNodeInRepo(node: GraphNodeItem) {
    if (!org.value || !project.value) return;
    void router.push({
        name: 'projectRepository',
        params: { organizationId: org.value.id, projectId: project.value.id },
        query: { path: normalizeRepoPath(node.filePath || node.nodeKey), commit: selectedCommit.value },
    });
}

function navigateToSceneExplorer() {
    if (!org.value || !project.value) return;
    void router.push({ name: 'projectScenes', params: { organizationId: org.value.id, projectId: project.value.id } });
}

function navigateToAssetExplorer() {
    if (!org.value || !project.value) return;
    void router.push({ name: 'projectAssets', params: { organizationId: org.value.id, projectId: project.value.id } });
}

onNodeClick(({ node }) => {
    const raw = node.data?.node as GraphNodeItem | undefined;
    if (raw) void selectNode(raw, false, true);
});

onNodeContextMenu(({ event, node }) => {
    event.preventDefault();
    const mouse = event as MouseEvent;
    const raw = node.data?.node as GraphNodeItem | undefined;
    if (raw) ctxMenu.value = { open: true, x: mouse.clientX, y: mouse.clientY, node: raw };
});

onPaneClick(() => { ctxMenu.value.open = false; });

onNodeDragStop(({ node }) => {
    nodePositions.value = {
        ...nodePositions.value,
        [node.id]: { x: Math.round(node.position.x), y: Math.round(node.position.y) },
    };
    persistVisualPrefs();
});

function onKeyDown(e: KeyboardEvent) {
    const target = e.target as HTMLElement | null;
    if (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) return;
    if (e.code === 'Space') spacePressed.value = true;
    else if (e.key.toLowerCase() === 'v') activeTool.value = 'select';
    else if (e.key.toLowerCase() === 'h') activeTool.value = 'pan';
    else if (e.key === 'Escape') {
        ctxMenu.value.open = false;
        highlightDirection.value = 'none';
        if (inspectorFullscreen.value) inspectorFullscreen.value = false;
    }
}

function onKeyUp(e: KeyboardEvent) {
    if (e.code === 'Space') spacePressed.value = false;
}

watch([selectedCommit, realtimeVersion], () => {
    clearSourceWorkspace();
    selectedNode.value = null;
    inspectorOpen.value = false;
    impactMode.value = false;
    highlightDirection.value = 'none';
    nodePositions.value = {};
    collapsedModules.value = new Set<string>();
    void loadGraph(false);
});

watch(() => project.value?.id, () => {
    clearSourceWorkspace();
    selectedNode.value = null;
    inspectorOpen.value = false;
    impactMode.value = false;
    nodePositions.value = {};
    collapsedModules.value = new Set<string>();
});

watch([nodeTypeFilter, depth], () => { void loadGraph(false); });
watch([missingOnly, cyclesOnly], () => { rebuildFlowElements(false); });
watch(highlightDirection, () => { updateNodeVisualFlags(); });
watch(viewport, () => {
    handleViewportChange();
    // Re-evaluate culling only when the visible node set actually changes.
    // Rebuilding on every pan/zoom frame would defeat the culling budget.
    void nextTick(() => refreshCulledNodes());
}, { deep: false });
watch(search, () => {
    if (searchDebounce) clearTimeout(searchDebounce);
    searchDebounce = setTimeout(() => { void loadGraph(false); }, 220);
});

async function init() { await loadContext(); }

let resizeObserver: ResizeObserver | null = null;

onMounted(() => {
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('keyup', onKeyUp);
    void init();
    void nextTick(() => {
        measureCanvas();
        if (typeof ResizeObserver === 'undefined' || !canvasHost.value) return;
        resizeObserver = new ResizeObserver(() => measureCanvas());
        resizeObserver.observe(canvasHost.value);
    });
});

onUnmounted(() => {
    window.removeEventListener('keydown', onKeyDown);
    window.removeEventListener('keyup', onKeyUp);
    if (searchDebounce) clearTimeout(searchDebounce);
    resizeObserver?.disconnect();
    resizeObserver = null;
    clearSourceWorkspace();
});
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div v-if="project && org" class="flex h-full min-h-0 flex-col bg-[var(--gf-canvas)]">
            <!-- Compact Canvas Header Strip -->
            <div class="editor-toolbar">
                <div class="flex min-w-0 items-center gap-2.5">
                    <button type="button" class="gf-icon-btn" :aria-label="t('common.nav.focusMode')" :aria-pressed="focusMode" :title="t('common.nav.focusMode')" @click="focusMode = !focusMode">
                        <i class="bi" :class="focusMode ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen'" aria-hidden="true" />
                    </button>
                    <h1 class="truncate text-sm font-semibold text-[var(--gf-text)]">
                        {{ project.name }} — {{ t('intelligence.graph.title') }}
                    </h1>
                    <div v-if="graph" class="hidden flex-wrap items-center gap-1.5 md:flex">
                        <GfBadge tone="brand">{{ t('intelligence.graph.nodesStat', { count: graph.totalNodes }) }}</GfBadge>
                        <GfBadge tone="neutral">{{ t('intelligence.graph.edgesStat', { count: graph.totalEdges }) }}</GfBadge>
                        <GfBadge :tone="graph.cycleCount > 0 ? 'warning' : 'success'">{{ t('intelligence.graph.cyclesStat', { count: graph.cycleCount }) }}</GfBadge>
                        <GfBadge v-if="graph.isTruncated" tone="warning">{{ t('intelligence.graph.loadedStat', { loaded: graph.nodes.length, total: graph.totalNodes }) }}</GfBadge>
                        <GfBadge v-if="impactMode && selectedNode" tone="accent">{{ t('intelligence.graph.impactModeBadge', { count: graph.impactedNodeKeys.length }) }}</GfBadge>
                    </div>
                </div>

                <div class="flex flex-wrap items-center gap-1.5">
                    <select v-if="revisions.length" v-model="selectedCommit" :aria-label="$t('ui.revision')" class="workspace-input mt-0 min-h-8 w-44 py-1 font-mono text-xs">
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                    <div class="inline-flex rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)] p-0.5 text-xs" role="group" :aria-label="$t('ui.viewMode')">
                        <button type="button" class="rounded px-2.5 py-1 font-medium transition" :class="viewMode === 'canvas' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)]'" :aria-current="viewMode === 'canvas' ? 'page' : undefined" @click="viewMode = 'canvas'">
                            {{ t('intelligence.graph.viewGraph') }}
                        </button>
                        <button type="button" class="rounded px-2.5 py-1 font-medium transition" :class="viewMode === 'table' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)]'" :aria-current="viewMode === 'table' ? 'page' : undefined" @click="viewMode = 'table'">
                            {{ t('intelligence.graph.viewTable') }}
                        </button>
                    </div>
                </div>
            </div>

            <!-- Impact Mode Strip -->
            <div v-if="impactMode && selectedNode" class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-accent)]/35 bg-[var(--gf-accent-soft)] px-4 py-1.5 text-xs">
                <span class="font-medium text-[var(--gf-text)]">
                    <i class="bi bi-bullseye mr-1.5 text-[var(--gf-accent)]" aria-hidden="true" />
                    <strong>{{ t('intelligence.graph.impactBannerTitle') }}:</strong>
                    {{ t('intelligence.graph.impactBannerDesc', { node: selectedNode.label, depth }) }}
                </span>
                <button type="button" class="workspace-button min-h-7 px-2.5 py-0.5 text-xs" @click="toggleImpact(selectedNode)">
                    {{ t('intelligence.graph.exitImpact') }}
                </button>
            </div>

            <!-- Visualization Mode Banner -->
            <div
                v-if="graphMode !== 'hierarchy'"
                class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-4 py-1.5 text-xs"
            >
                <span class="font-medium text-[var(--gf-text)]">
                    <i class="bi bi-layers mr-1.5 text-[var(--gf-brand)]" aria-hidden="true" />
                    <template v-if="graphMode === 'module'">{{ t('intelligence.graph.modeModuleActive') }}</template>
                    <template v-else-if="graphMode === 'focus'">{{ t('intelligence.graph.modeFocusActive', { node: selectedNode?.label ?? '' }) }}</template>
                    <template v-else>{{ t('intelligence.graph.modeHealthActive') }}</template>
                </span>
                <div class="flex items-center gap-2">
                    <GfBadge v-if="graphMode === 'health'" tone="warning">
                        {{ t('intelligence.graph.healthMode.findingCount', { count: healthFindings.length }) }}
                    </GfBadge>
                    <GfBadge tone="neutral">{{ t(`intelligence.graph.zoomTier${zoomTier.charAt(0).toUpperCase()}${zoomTier.slice(1)}`) }}</GfBadge>
                </div>
            </div>

            <div v-if="!graphLoading && !graph" class="flex flex-1 items-center justify-center p-8">
                <GfEmptyState :title="t('intelligence.graph.emptyTitle')" :description="t('intelligence.graph.emptyDesc')" icon="bi-diagram-3" />
            </div>

            <!-- Interactive Canvas Workspace -->
            <SplitPane
                v-else-if="graph && viewMode === 'canvas'"
                :open="navigatorOpen && !focusMode"
                preference="graph-navigator"
                :toolbar="false"
                :size="232"
                :primary-min="inspectorOpen ? 760 : 420"
                :label="t('intelligence.graph.navigatorTitle')"
                @update:open="navigatorOpen = $event"
            >
                <template #side>
                    <GraphNavigator
                        v-model:search="search"
                        v-model:depth="depth"
                        v-model:node-type-filter="nodeTypeFilter"
                        v-model:missing-only="missingOnly"
                        v-model:cycles-only="cyclesOnly"
                        :graph="graph"
                        :visible-raw-nodes="visibleRawNodes"
                        :selected-node="selectedNode"
                        :graph-mode="graphMode"
                        :module-keys="visibleModuleKeys"
                        :module-buckets="moduleBuckets"
                        :collapsed-modules="collapsedModules"
                        :health-findings="healthFindings"
                        @select="selectNode($event, true)"
                        @toggle-module="toggleModuleCollapsed"
                        @collapse-all-modules="collapseAllModules"
                        @expand-all-modules="expandAllModules"
                    />
                </template>

                <SplitPane
                    :open="inspectorOpen"
                    :fullscreen="inspectorFullscreen"
                    :toolbar="false"
                    end
                    :size="430"
                    :min="300"
                    :max="720"
                    :primary-min="420"
                    preference="graph-inspector"
                    :label="t('intelligence.graph.toolInspector')"
                    @update:open="inspectorOpen = $event"
                >
                    <div ref="canvasHost" class="relative min-w-0 flex-1 overflow-hidden bg-[var(--gf-canvas)]">
                        <VueFlow
                            v-model:nodes="flowNodes"
                            v-model:edges="flowEdges"
                            :min-zoom="0.15"
                            :max-zoom="3"
                            :snap-to-grid="snapToGrid"
                            :snap-grid="[20, 20]"
                            :pan-on-drag="activeTool === 'pan' || spacePressed || [1, 2]"
                            :selection-on-drag="activeTool === 'select' && !spacePressed"
                            :pan-on-scroll="false"
                            :zoom-on-scroll="true"
                            :zoom-on-pinch="true"
                            :nodes-connectable="false"
                            :delete-key-code="null"
                            :edge-types="edgeTypes"
                            class="h-full w-full"
                        >
                            <Background v-if="showGrid" :variant="BackgroundVariant.Dots" :gap="20" :size="1.2" pattern-color="var(--gf-grid-line)" />                            <template #node-blueprint="nodeProps">
                                <EnhancedDependencyNode :id="nodeProps.id" :data="nodeProps.data" />
                            </template>
                            <template #node-module-group="nodeProps">
                                <GraphModuleGroupNode
                                    :id="nodeProps.id"
                                    :data="nodeProps.data as ModuleGroupNodeData"
                                    @expand="toggleModuleCollapsed"
                                />
                            </template>
                            <MiniMap
                                v-if="!focusMode"
                                pannable
                                zoomable
                                position="bottom-right"
                                class="!mb-20 !mr-3 !rounded-lg !border !border-[var(--gf-border-strong)] !bg-[var(--gf-surface)] !shadow-[var(--gf-shadow-sm)]"
                                node-color="var(--gf-brand)"
                                mask-color="color-mix(in srgb, var(--gf-bg) 65%, transparent)"
                            />
                        </VueFlow>

                        <GraphCanvasToolbar
                            :navigator-open="navigatorOpen"
                            :inspector-open="inspectorOpen"
                            :active-tool="activeTool"
                            :layout-mode="layoutMode"
                            :show-grid="showGrid"
                            :snap-to-grid="snapToGrid"
                            :show-legend="showLegend"
                            :toast-message="toastMessage"
                            :graph-mode="graphMode"
                            :zoom-tier="zoomTier"
                            :health-only="healthOnlyFilter"
                            :health-finding-count="healthFindings.length"
                            @toggle-navigator="navigatorOpen = !navigatorOpen; persistVisualPrefs()"
                            @toggle-inspector="inspectorOpen = !inspectorOpen"
                            @set-tool="activeTool = $event"
                            @auto-layout="runAutoLayout"
                            @toggle-grid="showGrid = !showGrid; persistVisualPrefs()"
                            @toggle-snap="snapToGrid = !snapToGrid; persistVisualPrefs()"
                            @fit-view="fitView({ padding: 0.2, duration: 220 })"
                            @reset-layout="resetLayout"
                            @toggle-legend="showLegend = !showLegend"
                            @change-mode="switchGraphMode"
                            @toggle-health-only="toggleHealthOnlyFilter"
                        />

                        <!-- Zoom cluster lives bottom-LEFT so it can never overlap the minimap. -->
                        <div class="graph-zoom-cluster" role="group" :aria-label="t('intelligence.graph.toolNavigationGroup')">
                            <button
                                type="button"
                                class="gf-icon-btn"
                                :aria-label="t('intelligence.graph.zoomOut')"
                                :title="t('intelligence.graph.zoomOut')"
                                @click="zoomOut({ duration: 150 })"
                            >
                                <i class="bi bi-dash-lg text-xs" aria-hidden="true" />
                            </button>
                            <button
                                type="button"
                                class="graph-zoom-value"
                                :aria-label="t('intelligence.graph.zoomPreset')"
                                :title="t('intelligence.graph.zoomPreset')"
                                @click="handleZoomPreset('fit')"
                            >
                                {{ currentZoomPct }}%
                            </button>
                            <button
                                type="button"
                                class="gf-icon-btn"
                                :aria-label="t('intelligence.graph.zoomIn')"
                                :title="t('intelligence.graph.zoomIn')"
                                @click="zoomIn({ duration: 150 })"
                            >
                                <i class="bi bi-plus-lg text-xs" aria-hidden="true" />
                            </button>
                        </div>
                    </div>

                    <template #side>
                        <StudioInspector
                            :open="inspectorOpen"
                            :title="selectedNode ? selectedNode.label : t('intelligence.graph.inspectorTitle')"
                            :subtitle="selectedNode ? (selectedNode.filePath || selectedNode.nodeKey) : ''"
                            :icon="selectedNode ? nodeIconClass(classifyGraphNode(selectedNode)) : 'bi-sliders'"
                            :tabs="inspectorTabs"
                            :active-tab="inspectorTab"
                            :fullscreen="inspectorFullscreen"
                            @update:active-tab="inspectorTab = $event"
                            @toggle-fullscreen="inspectorFullscreen = !inspectorFullscreen"
                            @close="inspectorOpen = false; inspectorFullscreen = false"
                        >
                            <GraphInspectorContent
                                :selected-node="selectedNode"
                                :inspector-tab="inspectorTab"
                                :selected-commit="selectedCommit"
                                :current-branch="currentBranch"
                                :current-source="currentSource"
                                :source-loading="sourceLoading"
                                :source-error="sourceError"
                                :code-tabs="codeTabs"
                                :active-code-tab-id="activeCodeTabId"
                                :inspector-fullscreen="inspectorFullscreen"
                                :script-meta="scriptMeta"
                                :scene-detail="sceneDetail"
                                :node-detail="nodeDetail"
                                :impact-mode="impactMode"
                                :graph-mode="graphMode"
                                :node-health="selectedNode ? nodeHealthMap.get(selectedNode.nodeKey) ?? null : null"
                                :highlight-direction="highlightDirection"
                                :selected-inbound="selectedInbound"
                                :selected-outbound="selectedOutbound"
                                :visible-raw-nodes="visibleRawNodes"
                                :is-edge-missing="isEdgeMissing"
                                @select-code-tab="selectCodeTab"
                                @close-code-tab="closeCodeTab"
                                @close-other-code-tabs="closeOtherCodeTabs"
                                @toggle-fullscreen="inspectorFullscreen = !inspectorFullscreen"
                                @toggle-impact="toggleImpact"
                                @set-highlight="highlightDirection = $event"
                                @copy-path="copyNodePath"
                                @open-repo="navigateToNodeInRepo"
                                @open-assets="navigateToAssetExplorer"
                                @open-scenes="navigateToSceneExplorer"
                                @select-node="(n, center, preferCode) => void selectNode(n, center, preferCode)"
                                @open-scene-script="path => { inspectorTab = 'code'; void openSourceFile(path); }"
                            />
                        </StudioInspector>
                    </template>
                </SplitPane>
            </SplitPane>

            <!-- Accessible Tabular Relationship Alternative -->
            <GraphTableView
                v-else-if="graph && viewMode === 'table'"
                :nodes="renderedNodes"
                :edges="visibleRawEdges"
                :is-edge-missing="isEdgeMissing"
                :is-edge-cycle="isEdgeCycle"
                :graph-mode="graphMode"
                :node-health-map="nodeHealthMap"
                @select-node="n => { viewMode = 'canvas'; void selectNode(n, true, true); }"
            />

            <GraphContextMenu
                :open="ctxMenu.open"
                :x="ctxMenu.x"
                :y="ctxMenu.y"
                :node="ctxMenu.node"
                @close="ctxMenu.open = false"
                @inspect="n => selectNode(n, false, false)"
                @view-code="n => selectNode(n, false, true)"
                @copy-path="copyNodePath"
                @focus="n => selectNode(n, true, false)"
                @highlight-outbound="n => { selectedNode = n; highlightDirection = 'outbound'; }"
                @highlight-inbound="n => { selectedNode = n; highlightDirection = 'inbound'; }"
                @impact="toggleImpact"
                @open-repo="navigateToNodeInRepo"
                @open-scene="navigateToSceneExplorer"
            />
        </div>
    </ResourceState>
</template>
