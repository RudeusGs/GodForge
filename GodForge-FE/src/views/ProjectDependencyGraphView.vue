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
import {
    codeIntelligenceApi,
    type CodeSymbol,
    type FilteredGraphResult,
} from '@/api/codeIntelligence.api';
import {
    applyQuickFilterPreset,
    buildActiveFilterChips,
    createDefaultUnifiedGraphFilter,
    isAdvancedFilterActive,
    removeFilterChip,
    toFilteredGraphRequest,
    type ActiveFilterChip,
    type GraphQuickPresetId,
    type UnifiedGraphFilterState,
} from '@/features/graph/unifiedGraphFilter';
import { useAuthStore } from '@/stores/auth.store';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { useGraphSource } from '@/features/graph/useGraphSource';
import {
    classifyGraphNode,
    clearGraphPrefs,
    computeArchitectureModuleLayout,
    computeFileFocusLayout,
    computeGraphLayout,
    computeModuleExplorationLayout,
    computeSceneExplorationLayout,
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
    deriveModuleAssignment,
    groupNodesByModule,
    sortedModuleKeys,
} from '@/features/graph/modulePaths';
import {
    aggregateDirectionalEdges,
    buildArchitectureProjection,
    buildFileFocusProjection,
    buildModuleExplorationProjection,
    buildSceneExplorationProjection,
    extractModuleKey,
    isModuleNodeId,
    type AggregatedDirectionalEdge,
} from '@/features/graph/graphProjection';
import {
    buildNodeHealth,
    groupHealthFindingsByPath,
} from '@/features/graph/nodeVisuals';
import { normalizeRelationKind, relationLabelKeyFor } from '@/features/graph/relationLabels';
import { createZoomTierResolver, tierChanged } from '@/features/graph/zoomHysteresis';
import type {
    AssetVisualMode,
    GraphFlowEdgeData,
    GraphFlowNodeData,
    GraphMode,
    GraphModuleNodeData,
    SelectedGraphRelationship,
    ZoomTier,
} from '@/features/graph/graphTypes';
import { isPreviewableImagePath, isPreviewableMediaPath } from '@/api/media.api';
import { isTextSourcePath, normalizeRepoPath } from '@/utils/codeTokenizer';

import ResourceState from '@/components/workspace/ResourceState.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';
import SplitPane from '@/layouts/SplitPane.vue';
import StudioInspector, { type InspectorTab } from '@/components/studio/StudioInspector.vue';
import EnhancedDependencyNode from '@/components/graph/EnhancedDependencyNode.vue';
import GraphRelationEdge from '@/components/graph/GraphRelationEdge.vue';
import GraphModuleGroupNode from '@/components/graph/GraphModuleGroupNode.vue';
import GraphModeSelector from '@/components/graph/GraphModeSelector.vue';
import GraphPresetDropdown from '@/components/graph/GraphPresetDropdown.vue';
import GraphActiveFiltersPopover from '@/components/graph/GraphActiveFiltersPopover.vue';
import GraphStatusBar from '@/components/graph/GraphStatusBar.vue';
import GraphNavigator from '@/components/graph/GraphNavigator.vue';
import GraphCanvasToolbar from '@/components/graph/GraphCanvasToolbar.vue';
import GraphInspectorContent from '@/components/graph/GraphInspectorContent.vue';
import GraphRelationshipInspectorContent from '@/components/graph/GraphRelationshipInspectorContent.vue';
import GraphTableView from '@/components/graph/GraphTableView.vue';
import GraphContextMenu from '@/components/graph/GraphContextMenu.vue';
import GraphAdvancedFilterPanel from '@/components/graph/GraphAdvancedFilterPanel.vue';
import AiContextExportDialog from '@/components/code-intelligence/AiContextExportDialog.vue';
import DependencyPathFinder from '@/components/code-intelligence/DependencyPathFinder.vue';

const router = useRouter();
const auth = useAuthStore();
const { t } = useI18n();
const focusMode = inject<Ref<boolean>>('studioFocusMode', ref(false));
const { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion, canExport } = useProjectIntelligenceContext();

const assetVisualMode = ref<AssetVisualMode>('icons');
const userSelectedAssetVisualMode = ref(false);

function setAssetVisualMode(mode: AssetVisualMode) {
    assetVisualMode.value = mode;
    userSelectedAssetVisualMode.value = true;
    updateNodeVisualFlags();
}

const edgeTypes = { relation: markRaw(GraphRelationEdge) };

const {
    fitView,
    zoomIn,
    zoomOut,
    zoomTo,
    setCenter,
    setViewport,
    viewport,
    onNodesInitialized,
    onNodeDragStop,
    onNodeClick,
    onEdgeClick,
    onNodeContextMenu,
    onPaneClick,
} = useVueFlow({ id: 'godforge-dependency-canvas' });

const graph = shallowRef<BoundedDependencyGraph | null>(null);
const filteredResult = shallowRef<FilteredGraphResult | null>(null);
const unifiedFilter = ref<UnifiedGraphFilterState>(createDefaultUnifiedGraphFilter(null));
const advancedFilterOpen = ref(false);
const exportDialogOpen = ref(false);
const pathFinderOpen = ref(false);
const graphLoading = ref(false);
const viewMode = ref<'canvas' | 'table'>('canvas');
const search = ref('');
const depth = ref(2);

const activeTool = ref<'select' | 'pan'>('select');
const spacePressed = ref(false);
const layoutMode = ref<GraphLayoutMode>('LR');
const showGrid = ref(true);
const snapToGrid = ref(false);
const showMinimap = ref(false);
const showNodeLabels = ref(true);
const showEdgeLabels = ref(false);
const showLegend = ref(false);
const navigatorOpen = ref(true);
const inspectorOpen = ref(false);
const inspectorFullscreen = ref(false);
const highlightDirection = ref<'none' | 'outbound' | 'inbound'>('none');
const impactMode = ref(false);

const nodePositions = ref<Record<string, NodePosition>>({});
const flowNodes = shallowRef<Node[]>([]);
const flowEdges = shallowRef<Edge<GraphFlowEdgeData>[]>([]);
const selectedNode = ref<GraphNodeItem | null>(null);
const selectedRelationship = ref<SelectedGraphRelationship | null>(null);
const inspectorTab = ref('code');
const highlightSourceLine = ref<number | null>(null);
const toastMessage = ref('');

/** Exploration mode — starts in Project Architecture (collapsed modules). */
const graphMode = ref<GraphMode>(DEFAULT_GRAPH_MODE);

/** Active module when exploring inside Module Mode. */
const activeModuleKey = ref<string | null>(null);

/** External modules explicitly expanded on demand in Module Mode. */
const expandedExternalModules = ref<Set<string>>(new Set<string>());

/** Current zoom detail tier (hysteresis-protected). */
const zoomTier = ref<ZoomTier>('normal');
const zoomResolver = createZoomTierResolver(1);

/** Deterministic health findings for the current revision. */
const healthFindings = computed<HealthFindingItem[]>(() => loadedHealthFindings.value ?? []);
const healthOnlyFilter = ref(false);
const healthFindingsByPath = computed(() => groupHealthFindingsByPath(healthFindings.value));

/** Indexed symbols for the currently selected script node. */
const nodeSymbols = ref<CodeSymbol[]>([]);
const symbolsLoading = ref(false);
let symbolsRequestGen = 0;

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
    invalidateBlobLoad,
    clearSourceWorkspace,
    openSourceFile,
    loadNodeMetadata,
    loadHealthFindings,
    selectCodeTab,
    closeCodeTab,
    closeOtherCodeTabs,
} = useGraphSource(project, selectedCommit, selectedNode);

const currentUserId = computed(() => auth.user?.id ?? 'anon');
const currentRevision = computed(() => revisions.value.find(r => r.commitSha === selectedCommit.value) ?? null);
const currentBranch = computed(() => currentRevision.value?.branch ?? null);
const currentZoomPct = computed(() => Math.round((viewport.value?.zoom ?? 1) * 100));

/** Only populated when the backend reports an actual incomplete/failed analysis status. */
const incompleteAnalysisMessage = computed<string | null>(() => {
    const rev = currentRevision.value;
    if (!rev) return null;
    const st = (rev.status || '').toLowerCase();
    if (st && !['ready', 'completed', 'succeeded', 'valid'].includes(st)) {
        return t('intelligence.graph.incompleteAnalysisStatus', { status: rev.status });
    }
    return null;
});

const activeFilterChips = computed(() => buildActiveFilterChips(unifiedFilter.value));
const advancedFilterActive = computed(() => isAdvancedFilterActive(unifiedFilter.value));

const visibleRawNodes = computed(() => graph.value?.nodes ?? []);
const visibleNodeLookup = computed(() => new Map(visibleRawNodes.value.map(n => [n.nodeKey, n])));

const moduleAssignments = computed(() => {
    const result = new Map<string, ReturnType<typeof deriveModuleAssignment>>();
    for (const node of visibleRawNodes.value) {
        result.set(node.nodeKey, deriveModuleAssignment(node.filePath || node.nodeKey));
    }
    return result;
});

const visibleModuleKeys = computed(() => sortedModuleKeys(visibleRawNodes.value));
const moduleBuckets = computed(() => groupNodesByModule(visibleRawNodes.value));

const availableFilterModules = computed(() => {
    const set = new Set<string>(visibleModuleKeys.value);
    for (const f of filteredResult.value?.moduleFacets ?? []) set.add(f.key);
    return [...set].sort();
});

const availableExtensions = computed(() => {
    const set = new Set<string>();
    for (const n of visibleRawNodes.value) {
        const p = n.filePath || n.nodeKey;
        const idx = p.lastIndexOf('.');
        if (idx >= 0 && idx < p.length - 1) {
            set.add(p.slice(idx).toLowerCase());
        }
    }
    return [...set].sort();
});

const nodeHealthMap = computed(() => {
    const result = new Map<string, ReturnType<typeof buildNodeHealth>>();
    for (const node of visibleRawNodes.value) {
        const path = normalizeRepoPath(node.filePath || node.nodeKey);
        const findings = healthFindingsByPath.value.get(path) ?? [];
        if (findings.length === 0) continue;
        result.set(node.nodeKey, buildNodeHealth(node.nodeKey, findings));
    }
    return result;
});

const visibleRawEdges = computed(() => {
    const edges = graph.value?.edges ?? [];
    const keys = new Set(visibleRawNodes.value.map(n => n.nodeKey));
    return edges.filter(e => keys.has(e.sourceNodeKey) && keys.has(e.targetNodeKey));
});

function isEdgeMissing(edge: GraphEdgeItem): boolean {
    return Boolean(visibleNodeLookup.value.get(edge.targetNodeKey)?.isMissing);
}

function isEdgeCycle(edge: GraphEdgeItem): boolean {
    const source = visibleNodeLookup.value.get(edge.sourceNodeKey);
    const target = visibleNodeLookup.value.get(edge.targetNodeKey);
    return Boolean(source?.inCycle && target?.inCycle);
}

const selectedInbound = computed(() =>
    selectedNode.value ? visibleRawEdges.value.filter(e => e.targetNodeKey === selectedNode.value!.nodeKey) : [],
);

const selectedOutbound = computed(() =>
    selectedNode.value ? visibleRawEdges.value.filter(e => e.sourceNodeKey === selectedNode.value!.nodeKey) : [],
);

const highlightedKeySet = computed(() => {
    if (selectedRelationship.value) {
        return new Set<string>([selectedRelationship.value.sourceKey, selectedRelationship.value.targetKey]);
    }
    if (!selectedNode.value) return null;
    if (highlightDirection.value === 'outbound') {
        const set = new Set<string>([selectedNode.value.nodeKey]);
        for (const e of selectedOutbound.value) set.add(e.targetNodeKey);
        return set;
    }
    if (highlightDirection.value === 'inbound') {
        const set = new Set<string>([selectedNode.value.nodeKey]);
        for (const e of selectedInbound.value) set.add(e.sourceNodeKey);
        return set;
    }
    // Subtle neighbor highlight when any file node is selected
    const set = new Set<string>([selectedNode.value.nodeKey]);
    for (const e of selectedInbound.value) set.add(e.sourceNodeKey);
    for (const e of selectedOutbound.value) set.add(e.targetNodeKey);
    return set;
});

/** Contextual inspector tabs — never shows irrelevant tabs for unsupported node types. */
const inspectorTabs = computed<InspectorTab[]>(() => {
    if (selectedRelationship.value) return [];
    const node = selectedNode.value;
    if (!node) return [];

    const tabs: InspectorTab[] = [];
    const path = node.filePath || node.nodeKey;
    const kind = classifyGraphNode(node);
    const canViewText = !node.isMissing && isTextSourcePath(path);
    const canViewMedia = !node.isMissing && isPreviewableMediaPath(normalizeRepoPath(path));

    tabs.push({ id: 'overview', label: t('intelligence.graph.tabOverview'), icon: 'bi-info-circle' });

    if (canViewText || canViewMedia) {
        tabs.push({
            id: 'code',
            label: canViewMedia ? t('intelligence.media.tabImage') : t('intelligence.graph.tabCode'),
            icon: canViewMedia ? 'bi-image' : 'bi-file-earmark-code',
        });
    }

    tabs.push({
        id: 'dependencies',
        label: t('intelligence.graph.tabDependencies'),
        icon: 'bi-diagram-2',
        badge: selectedInbound.value.length + selectedOutbound.value.length,
    });

    if (kind === 'script' && !node.isMissing) {
        tabs.push({
            id: 'symbols',
            label: t('intelligence.codeIntelligence.modes.symbols'),
            icon: 'bi-braces',
            badge: nodeSymbols.value.length || scriptMeta.value?.symbols?.length || null,
        });
    }

    if (kind === 'scene' && !node.isMissing) {
        tabs.push({
            id: 'scene',
            label: t('intelligence.graph.tabScene'),
            icon: 'bi-boxes',
            badge: sceneDetail.value?.nodes.length ?? null,
        });
    }

    const nodeFindingsCount = nodeHealthMap.value.get(node.nodeKey)?.findings.length ?? 0;
    if (nodeFindingsCount > 0 || graphMode.value === 'health') {
        tabs.push({
            id: 'findings',
            label: t('intelligence.graph.tabFindings'),
            icon: 'bi-heart-pulse',
            badge: nodeFindingsCount || null,
        });
    }

    return tabs;
});

const inspectorTitle = computed(() => {
    if (selectedRelationship.value) {
        return `${selectedRelationship.value.sourceLabel} → ${selectedRelationship.value.targetLabel}`;
    }
    return selectedNode.value ? selectedNode.value.label : t('intelligence.graph.inspectorTitle');
});

const inspectorSubtitle = computed(() => {
    if (selectedRelationship.value) {
        return t('intelligence.graph.edgeRelationsCount', { count: selectedRelationship.value.totalCount });
    }
    return selectedNode.value ? (selectedNode.value.filePath || selectedNode.value.nodeKey) : '';
});

const inspectorIcon = computed(() => {
    if (selectedRelationship.value) return 'bi-arrow-left-right';
    return selectedNode.value ? nodeIconClass(classifyGraphNode(selectedNode.value)) : 'bi-sliders';
});

function showToast(msg: string) {
    toastMessage.value = msg;
    setTimeout(() => {
        if (toastMessage.value === msg) toastMessage.value = '';
    }, 2200);
}

function persistVisualPrefs() {
    if (!project.value || !selectedCommit.value) return;
    saveGraphPrefs(currentUserId.value, project.value.id, selectedCommit.value, {
        layoutMode: layoutMode.value,
        showGrid: showGrid.value,
        snapToGrid: snapToGrid.value,
        navigatorOpen: navigatorOpen.value,
        showMinimap: showMinimap.value,
        showNodeLabels: showNodeLabels.value,
        showEdgeLabels: showEdgeLabels.value,
        viewport: {
            x: Math.round(viewport.value.x),
            y: Math.round(viewport.value.y),
            zoom: Number(viewport.value.zoom.toFixed(3)),
        },
        positions: nodePositions.value,
    });
}

function edgeStrokeColor(edge: AggregatedDirectionalEdge, connected: boolean): string {
    if (edge.missing) return 'var(--gf-danger)';
    if (edge.cycle) return 'var(--gf-warning)';
    if (connected) return 'var(--gf-brand)';
    return 'var(--gf-border-strong)';
}

function buildVueFlowEdge(
    agg: AggregatedDirectionalEdge,
    focusSet: Set<string> | null,
    impactedSet: Set<string>,
): Edge<GraphFlowEdgeData> {
    const isSelected = selectedRelationship.value?.edgeId === agg.id;
    const touchesSelectedNode = selectedNode.value
        ? (agg.source === selectedNode.value.nodeKey || agg.target === selectedNode.value.nodeKey)
        : false;
    const connected = isSelected || touchesSelectedNode;
    const dimmed = Boolean(
        (selectedRelationship.value && !isSelected)
        || (selectedNode.value && !touchesSelectedNode)
        || (focusSet && !connected && (!focusSet.has(agg.source) || !focusSet.has(agg.target)))
        || (impactMode.value && impactedSet.size > 0 && !impactedSet.has(agg.source) && !impactedSet.has(agg.target)),
    );
    const strokeColor = edgeStrokeColor(agg, connected);
    const relationKind = normalizeRelationKind(agg.primaryRelation);

    return {
        id: agg.id,
        source: agg.source,
        target: agg.target,
        type: 'relation',
        selectable: true,
        animated: agg.cycle || (impactMode.value && !dimmed),
        label: relationLabelKeyFor(agg.primaryRelation),
        markerEnd: { type: MarkerType.ArrowClosed, width: 13, height: 13, color: strokeColor },
        style: {
            stroke: strokeColor,
            strokeWidth: isSelected ? 2.6 : connected || agg.cycle || agg.missing ? 2 : 1.35,
            strokeDasharray: agg.missing ? '5 4' : undefined,
            opacity: dimmed ? 0.14 : connected ? 1 : 0.85,
        },
        data: {
            relation: agg.primaryRelation,
            relationKind,
            missing: agg.missing,
            cycle: agg.cycle,
            connected,
            selected: isSelected,
            dimmed,
            totalCount: agg.totalCount,
            relations: agg.relations,
            isBidirectional: agg.isBidirectional,
            curveOffset: agg.curveOffset,
            showLabel: showEdgeLabels.value,
            zoomTier: zoomTier.value,
            isModuleEdge: agg.isModuleEdge,
            sourceModuleKey: agg.sourceModuleKey,
            targetModuleKey: agg.targetModuleKey,
            sourceNodeKey: agg.isModuleEdge ? undefined : agg.source,
            targetNodeKey: agg.isModuleEdge ? undefined : agg.target,
            resolutionStatus: agg.resolutionStatus,
            filteredEdges: agg.filteredEdges,
        },
    };
}

/**
 * Determines whether Architecture Mode should render collapsed module nodes.
 * Fine-grained presets/filters (like `function_calls`, `scene_script`, `signal_flow`)
 * render file nodes directly unless the user explicitly picked `module_dependencies`.
 */
const usesCollapsedArchitectureModules = computed(() => {
    if (graphMode.value !== 'architecture') return false;
    if (!advancedFilterActive.value) return true;
    return unifiedFilter.value.activePresetId === 'module_dependencies';
});

function rebuildFlowElements(recomputeLayout = false) {
    const rawNodes = visibleRawNodes.value;
    const rawEdges = visibleRawEdges.value;
    const filteredEdges = filteredResult.value?.edges;
    const impactedSet = new Set(graph.value?.impactedNodeKeys ?? []);
    const focusSet = highlightedKeySet.value;
    const tier = zoomTier.value;
    const activeProjectId = project.value?.id ?? '';
    const activeCommitSha = selectedCommit.value ?? '';

    if (!userSelectedAssetVisualMode.value) {
        const imageNodeCount = rawNodes.filter(n => !n.isMissing && isPreviewableImagePath(n.filePath || n.nodeKey)).length;
        const isAssetFocused =
            unifiedFilter.value.activePresetId === 'asset_usage'
            || graphMode.value === 'focus';
        assetVisualMode.value = isAssetFocused && imageNodeCount > 0 && imageNodeCount <= 36 ? 'thumbnails' : 'icons';
    }
    const visualMode = assetVisualMode.value;
    const saved = recomputeLayout ? undefined : nodePositions.value;
    const nextPositions: Record<string, NodePosition> = recomputeLayout ? {} : { ...nodePositions.value };

    const makeFileFlowNode = (
        n: GraphNodeItem,
        pos: NodePosition,
        roleBadge: GraphFlowNodeData['roleBadge'] = null,
    ): Node<GraphFlowNodeData> => {
        const isSelected = selectedNode.value?.nodeKey === n.nodeKey;
        const isImpacted = impactMode.value && impactedSet.has(n.nodeKey);
        const dimmed = Boolean(
            (focusSet && !focusSet.has(n.nodeKey))
            || (impactMode.value && impactedSet.size > 0 && !isImpacted && !isSelected),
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
                showLabel: showNodeLabels.value,
                roleBadge,
                module: moduleAssignments.value.get(n.nodeKey),
                health: nodeHealthMap.value.get(n.nodeKey),
                projectId: activeProjectId,
                commitSha: activeCommitSha,
                assetVisualMode: visualMode,
            },
        };
    };

    const makeModuleFlowNode = (
        mod: ReturnType<typeof buildArchitectureProjection>['modules'][number],
        pos: NodePosition,
    ): Node<GraphModuleNodeData> => {
        const dimmed = Boolean(focusSet && !focusSet.has(mod.id));
        return {
            id: mod.id,
            type: 'module-group',
            position: pos,
            draggable: true,
            selectable: true,
            data: {
                moduleKey: mod.moduleKey,
                moduleLabel: mod.moduleLabel,
                nodeCount: mod.nodeCount,
                sceneCount: mod.sceneCount,
                scriptCount: mod.scriptCount,
                assetCount: mod.assetCount,
                inModuleCount: mod.inModuleCount,
                outModuleCount: mod.outModuleCount,
                collapsed: true,
                selected: activeModuleKey.value === mod.moduleKey,
                dimmed,
                inCycle: mod.inCycle,
                findingCount: mod.findingCount,
                worstSeverity: mod.worstSeverity,
                zoomTier: tier,
                isExternal: mod.isExternal,
                externalDirection: mod.externalDirection,
                linkCount: mod.linkCount,
                showLabel: showNodeLabels.value,
            },
        };
    };

    let builtNodes: Node[] = [];
    let builtAggEdges: AggregatedDirectionalEdge[] = [];

    if (usesCollapsedArchitectureModules.value) {
        const arch = buildArchitectureProjection(rawNodes, rawEdges, healthFindingsByPath.value, filteredEdges);
        const posMap = computeArchitectureModuleLayout(arch.modules, arch.edges, layoutMode.value, saved);
        for (const [k, p] of posMap.entries()) nextPositions[k] = p;
        builtNodes = arch.modules.map(m => makeModuleFlowNode(m, posMap.get(m.id) ?? { x: 40, y: 40 }));
        builtAggEdges = arch.edges;
    } else if (graphMode.value === 'module') {
        const targetMod = activeModuleKey.value ?? visibleModuleKeys.value[0] ?? null;
        if (targetMod) {
            if (!activeModuleKey.value) activeModuleKey.value = targetMod;
            const proj = buildModuleExplorationProjection(
                rawNodes,
                rawEdges,
                targetMod,
                expandedExternalModules.value,
                healthFindingsByPath.value,
                filteredEdges,
            );
            const posMap = computeModuleExplorationLayout(proj, layoutMode.value, saved);
            for (const [k, p] of posMap.entries()) nextPositions[k] = p;
            builtNodes = [
                ...proj.internalNodes.map(n => makeFileFlowNode(n, posMap.get(n.nodeKey) ?? { x: 40, y: 40 }, null)),
                ...proj.externalNodes.map(n => makeFileFlowNode(n, posMap.get(n.nodeKey) ?? { x: 40, y: 40 }, 'external')),
                ...proj.collapsedExternalModules.map(m => makeModuleFlowNode(m, posMap.get(m.id) ?? { x: 40, y: 40 })),
            ];
            builtAggEdges = proj.edges;
        }
    } else if (graphMode.value === 'focus') {
        const focusKey = selectedNode.value?.nodeKey ?? rawNodes[0]?.nodeKey ?? null;
        const proj = buildFileFocusProjection(rawNodes, rawEdges, focusKey, filteredEdges);
        const posMap = computeFileFocusLayout(proj, saved);
        for (const [k, p] of posMap.entries()) nextPositions[k] = p;
        const focusNodes = [
            ...(proj.centerNode ? [proj.centerNode] : []),
            ...proj.incomingNodes,
            ...proj.bidirectionalNodes,
            ...proj.outgoingNodes,
        ];
        builtNodes = focusNodes.map(n => makeFileFlowNode(n, posMap.get(n.nodeKey) ?? { x: 40, y: 40 }, proj.nodeRoles.get(n.nodeKey) ?? null));
        builtAggEdges = proj.edges;
    } else if (graphMode.value === 'scene') {
        const proj = buildSceneExplorationProjection(rawNodes, rawEdges, filteredEdges);
        const posMap = computeSceneExplorationLayout(proj, saved);
        for (const [k, p] of posMap.entries()) nextPositions[k] = p;
        const allSceneViewNodes = proj.sceneNodes.length > 0
            ? [...proj.sceneNodes, ...proj.scriptNodes, ...proj.assetNodes]
            : proj.otherNodes;
        builtNodes = allSceneViewNodes.map(n => makeFileFlowNode(n, posMap.get(n.nodeKey) ?? { x: 40, y: 40 }));
        builtAggEdges = proj.edges;
    } else {
        // Health mode OR filtered file-level view in Architecture mode
        let nodesToShow = rawNodes;
        if (graphMode.value === 'health' && healthOnlyFilter.value) {
            nodesToShow = nodesToShow.filter(n => nodeHealthMap.value.has(n.nodeKey));
        }
        const keySet = new Set(nodesToShow.map(n => n.nodeKey));
        const scopedEdges = rawEdges.filter(e => keySet.has(e.sourceNodeKey) && keySet.has(e.targetNodeKey));
        const posMap = computeGraphLayout(nodesToShow, scopedEdges, layoutMode.value, saved);
        for (const [k, p] of posMap.entries()) nextPositions[k] = p;
        builtNodes = nodesToShow.map(n => makeFileFlowNode(n, posMap.get(n.nodeKey) ?? { x: 40, y: 40 }));
        builtAggEdges = aggregateDirectionalEdges(scopedEdges, visibleNodeLookup.value, filteredEdges);
    }

    nodePositions.value = nextPositions;

    // Viewport culling for large graphs (>120 rendered nodes)
    const bounds = builtNodes.length > 120 ? viewportBounds.value : null;
    if (bounds) {
        builtNodes = builtNodes.filter(fn => fn.type === 'module-group' || isNodeWithinBounds(fn.position, bounds));
    }
    const renderedIds = new Set(builtNodes.map(fn => fn.id));
    const visibleAggEdges = builtAggEdges.filter(e => renderedIds.has(e.source) && renderedIds.has(e.target));

    flowNodes.value = builtNodes;
    flowEdges.value = visibleAggEdges.map(e => buildVueFlowEdge(e, focusSet, impactedSet));
}

function updateNodeVisualFlags() {
    const impactedSet = new Set(graph.value?.impactedNodeKeys ?? []);
    const focusSet = highlightedKeySet.value;
    const tier = zoomTier.value;

    flowNodes.value = flowNodes.value.map(fn => {
        if (fn.type === 'module-group') {
            const d = fn.data as GraphModuleNodeData;
            return {
                ...fn,
                data: {
                    ...d,
                    selected: activeModuleKey.value === d.moduleKey,
                    dimmed: Boolean(focusSet && !focusSet.has(fn.id)),
                    zoomTier: tier,
                    showLabel: showNodeLabels.value,
                },
            };
        }
        const d = fn.data as GraphFlowNodeData;
        const n = d.node;
        const isSelected = selectedNode.value?.nodeKey === n.nodeKey;
        const isImpacted = impactMode.value && impactedSet.has(n.nodeKey);
        const dimmed = Boolean(
            (focusSet && !focusSet.has(n.nodeKey))
            || (impactMode.value && impactedSet.size > 0 && !isImpacted && !isSelected),
        );
        return {
            ...fn,
            data: {
                ...d,
                selected: isSelected,
                dimmed,
                impacted: isImpacted,
                zoomTier: tier,
                showLabel: showNodeLabels.value,
                health: nodeHealthMap.value.get(n.nodeKey),
                projectId: project.value?.id ?? '',
                commitSha: selectedCommit.value ?? '',
                assetVisualMode: assetVisualMode.value,
            },
        };
    });

    flowEdges.value = flowEdges.value.map(fe => {
        const d = fe.data!;
        const isSelected = selectedRelationship.value?.edgeId === fe.id;
        const touchesSelectedNode = selectedNode.value
            ? (fe.source === selectedNode.value.nodeKey || fe.target === selectedNode.value.nodeKey)
            : false;
        const connected = isSelected || touchesSelectedNode;
        const dimmed = Boolean(
            (selectedRelationship.value && !isSelected)
            || (selectedNode.value && !touchesSelectedNode)
            || (focusSet && !connected && (!focusSet.has(fe.source) || !focusSet.has(fe.target)))
            || (impactMode.value && impactedSet.size > 0 && !impactedSet.has(fe.source) && !impactedSet.has(fe.target)),
        );
        const strokeColor = d.missing
            ? 'var(--gf-danger)'
            : d.cycle
                ? 'var(--gf-warning)'
                : connected
                    ? 'var(--gf-brand)'
                    : 'var(--gf-border-strong)';
        return {
            ...fe,
            markerEnd: { type: MarkerType.ArrowClosed, width: 13, height: 13, color: strokeColor },
            style: {
                ...(fe.style as Record<string, unknown>),
                stroke: strokeColor,
                strokeWidth: isSelected ? 2.6 : connected || d.cycle || d.missing ? 2 : 1.35,
                opacity: dimmed ? 0.14 : connected ? 1 : 0.85,
            },
            data: {
                ...d,
                connected,
                selected: isSelected,
                dimmed,
                showLabel: showEdgeLabels.value,
                zoomTier: tier,
            },
        };
    });
}

async function loadSymbolsForNode(node: GraphNodeItem) {
    nodeSymbols.value = [];
    if (!project.value || !selectedCommit.value || node.isMissing) return;
    if (classifyGraphNode(node) !== 'script') return;
    const gen = ++symbolsRequestGen;
    symbolsLoading.value = true;
    const targetPath = normalizeRepoPath(node.filePath || node.nodeKey);
    const modKey = deriveModuleAssignment(targetPath).moduleKey;
    try {
        const res = await codeIntelligenceApi.searchSymbols(project.value.id, {
            commitSha: selectedCommit.value,
            moduleKey: modKey === '(root)' ? undefined : modKey,
            page: 1,
            pageSize: 100,
        });
        if (gen !== symbolsRequestGen) return;
        nodeSymbols.value = (res.data ?? []).filter(s => normalizeRepoPath(s.filePath) === targetPath);
    } catch {
        if (gen === symbolsRequestGen) nodeSymbols.value = [];
    } finally {
        if (gen === symbolsRequestGen) symbolsLoading.value = false;
    }
}

async function selectNode(node: GraphNodeItem, centerOnCanvas = false, preferCodeTab = true) {
    selectedRelationship.value = null;
    selectedNode.value = node;
    highlightSourceLine.value = null;
    inspectorOpen.value = true;

    // If the user clicked a file in the navigator that isn't currently displayed
    // (either in collapsed Architecture view or in a different Module view),
    // switch smoothly into that file's Module view so the selected file is visible.
    const targetMod = deriveModuleAssignment(node.filePath || node.nodeKey).moduleKey;
    const currentlyRendered = flowNodes.value.some(fn => fn.id === node.nodeKey);
    if (usesCollapsedArchitectureModules.value || (graphMode.value === 'module' && !currentlyRendered && activeModuleKey.value !== targetMod)) {
        activeModuleKey.value = targetMod;
        graphMode.value = 'module';
        expandedExternalModules.value = new Set<string>();
        rebuildFlowElements(true);
        scheduleFitView();
    } else {
        updateNodeVisualFlags();
    }

    if (centerOnCanvas) {
        const pos = nodePositions.value[node.nodeKey];
        if (pos) {
            void setCenter(pos.x + 108, pos.y + 32, { zoom: Math.max(viewport.value.zoom, 1), duration: 240 });
        }
    }

    const rawPath = node.filePath || node.nodeKey;
    const normPath = normalizeRepoPath(rawPath);
    const canViewText = !node.isMissing && isTextSourcePath(rawPath);
    const canViewMedia = !node.isMissing && isPreviewableMediaPath(normPath);

    if (canViewText && preferCodeTab) {
        inspectorTab.value = 'code';
        await Promise.all([
            openSourceFile(rawPath),
            loadNodeMetadata(node),
            loadSymbolsForNode(node),
        ]);
    } else if (canViewMedia) {
        inspectorTab.value = preferCodeTab ? 'code' : 'overview';
        invalidateBlobLoad();
        currentSource.value = null;
        await loadNodeMetadata(node);
    } else {
        inspectorTab.value = 'overview';
        invalidateBlobLoad();
        currentSource.value = null;
        await Promise.all([
            loadNodeMetadata(node),
            loadSymbolsForNode(node),
        ]);
    }
}

function selectRelationshipEdge(edge: Edge<GraphFlowEdgeData>) {
    const d = edge.data;
    if (!d) return;
    invalidateBlobLoad();
    currentSource.value = null;
    selectedNode.value = null;
    const srcNode = visibleNodeLookup.value.get(edge.source);
    const tgtNode = visibleNodeLookup.value.get(edge.target);

    selectedRelationship.value = {
        edgeId: edge.id,
        sourceKey: edge.source,
        targetKey: edge.target,
        sourceLabel: d.isModuleEdge && d.sourceModuleKey
            ? d.sourceModuleKey
            : (srcNode?.label ?? extractModuleKey(edge.source)),
        targetLabel: d.isModuleEdge && d.targetModuleKey
            ? d.targetModuleKey
            : (tgtNode?.label ?? extractModuleKey(edge.target)),
        sourceFilePath: d.isModuleEdge ? null : (srcNode?.filePath ?? edge.source),
        targetFilePath: d.isModuleEdge ? null : (tgtNode?.filePath ?? edge.target),
        isModuleEdge: Boolean(d.isModuleEdge),
        sourceModuleKey: d.sourceModuleKey,
        targetModuleKey: d.targetModuleKey,
        totalCount: d.totalCount ?? 1,
        relations: d.relations ?? [{ relation: d.relation, relationKind: d.relationKind, layer: 'file', count: d.totalCount ?? 1 }],
        resolutionStatus: d.resolutionStatus ?? (d.missing ? 'unresolved' : 'resolved'),
        missing: d.missing,
        cycle: d.cycle,
        filteredEdges: d.filteredEdges ?? [],
    };
    inspectorOpen.value = true;
    updateNodeVisualFlags();
}

function inspectRawEdgeFromList(rawEdge: GraphEdgeItem) {
    const existing = flowEdges.value.find(
        fe => fe.source === rawEdge.sourceNodeKey && fe.target === rawEdge.targetNodeKey,
    );
    if (existing) {
        selectRelationshipEdge(existing);
        return;
    }
    const srcNode = visibleNodeLookup.value.get(rawEdge.sourceNodeKey);
    const tgtNode = visibleNodeLookup.value.get(rawEdge.targetNodeKey);
    selectedNode.value = null;
    selectedRelationship.value = {
        edgeId: `edge:${rawEdge.sourceNodeKey}=>${rawEdge.targetNodeKey}`,
        sourceKey: rawEdge.sourceNodeKey,
        targetKey: rawEdge.targetNodeKey,
        sourceLabel: srcNode?.label ?? rawEdge.sourceNodeKey,
        targetLabel: tgtNode?.label ?? rawEdge.targetNodeKey,
        sourceFilePath: srcNode?.filePath ?? rawEdge.sourceNodeKey,
        targetFilePath: tgtNode?.filePath ?? rawEdge.targetNodeKey,
        isModuleEdge: false,
        totalCount: Math.max(1, rawEdge.weight),
        relations: [{
            relation: rawEdge.relation,
            relationKind: normalizeRelationKind(rawEdge.relation),
            layer: 'file',
            count: Math.max(1, rawEdge.weight),
        }],
        resolutionStatus: isEdgeMissing(rawEdge) ? 'unresolved' : 'resolved',
        missing: isEdgeMissing(rawEdge),
        cycle: isEdgeCycle(rawEdge),
        filteredEdges: [],
    };
    inspectorOpen.value = true;
    updateNodeVisualFlags();
}

function focusModuleOnCanvas(moduleKey: string) {
    activeModuleKey.value = moduleKey;
    expandedExternalModules.value = new Set<string>();
    selectedRelationship.value = null;
    graphMode.value = 'module';
    rebuildFlowElements(true);
    scheduleFitView();
}

function clearModuleScope() {
    activeModuleKey.value = null;
    expandedExternalModules.value = new Set<string>();
    graphMode.value = 'architecture';
    rebuildFlowElements(true);
    scheduleFitView();
}

function expandExternalModule(moduleKey: string) {
    const next = new Set(expandedExternalModules.value);
    if (next.has(moduleKey)) next.delete(moduleKey);
    else next.add(moduleKey);
    expandedExternalModules.value = next;
    rebuildFlowElements(true);
    scheduleFitView();
}

const effectiveRootNodeKey = computed<string | undefined>(() => {
    if (graphMode.value === 'focus' && selectedNode.value) return selectedNode.value.nodeKey;
    if (impactMode.value && selectedNode.value) return selectedNode.value.nodeKey;
    return undefined;
});

async function switchGraphMode(nextMode: GraphMode) {
    const normalized = normalizeGraphMode(nextMode);
    if (normalized === graphMode.value) return;

    graphMode.value = normalized;
    selectedRelationship.value = null;

    if (normalized === 'module' && !activeModuleKey.value) {
        activeModuleKey.value = selectedNode.value
            ? deriveModuleAssignment(selectedNode.value.filePath || selectedNode.value.nodeKey).moduleKey
            : (visibleModuleKeys.value[0] ?? null);
        expandedExternalModules.value = new Set<string>();
    }
    if (normalized === 'architecture') {
        activeModuleKey.value = null;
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
    scheduleFitView();
}

function toggleHealthOnlyFilter() {
    if (graphMode.value !== 'health') return;
    healthOnlyFilter.value = !healthOnlyFilter.value;
    rebuildFlowElements(true);
}

/** Canvas host for ResizeObserver. */
const canvasHost = ref<HTMLElement | null>(null);
const canvasSize = ref({ width: 0, height: 0 });

const viewportBounds = computed(() => {
    if (canvasSize.value.width <= 0 || canvasSize.value.height <= 0) return null;
    return computeViewportBounds(viewport.value, canvasSize.value.width, canvasSize.value.height, 140);
});

function handleViewportChange() {
    const zoom = viewport.value?.zoom ?? 1;
    const nextTier = zoomResolver.update(zoom);
    if (!tierChanged(zoomTier.value, nextTier)) return;
    zoomTier.value = nextTier;
    updateNodeVisualFlags();
}

function measureCanvas() {
    const el = canvasHost.value;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const width = Math.round(rect.width);
    const height = Math.round(rect.height);
    if (width === canvasSize.value.width && height === canvasSize.value.height) return;
    canvasSize.value = { width, height };
}

const currentFilteredSpec = computed(() => toFilteredGraphRequest({
    ...unifiedFilter.value,
    commitSha: selectedCommit.value || null,
}));

function handleSelectPreset(presetId: GraphQuickPresetId) {
    unifiedFilter.value = applyQuickFilterPreset(unifiedFilter.value, presetId);
    void loadGraph(true);
}

function handleClearPreset() {
    unifiedFilter.value = createDefaultUnifiedGraphFilter(selectedCommit.value || null);
    void loadGraph(true);
}

function handleRemoveFilterChip(chip: ActiveFilterChip) {
    unifiedFilter.value = removeFilterChip(unifiedFilter.value, chip);
    void loadGraph(true);
}

function handleClearAllFilters() {
    unifiedFilter.value = createDefaultUnifiedGraphFilter(selectedCommit.value || null);
    search.value = '';
    void loadGraph(true);
}

function handleAdvancedFilterPage(nextPage: number) {
    unifiedFilter.value = { ...unifiedFilter.value, page: Math.max(1, nextPage) };
    void loadGraph(true);
}

async function loadGraph(resetSaved = false) {
    if (!project.value || !selectedCommit.value) {
        graph.value = null;
        filteredResult.value = null;
        flowNodes.value = [];
        flowEdges.value = [];
        return;
    }
    const gen = ++graphRequestGen;
    graphLoading.value = true;
    try {
        const useUnified = isAdvancedFilterActive(unifiedFilter.value);
        if (useUnified) {
            const spec = toFilteredGraphRequest({
                ...unifiedFilter.value,
                commitSha: selectedCommit.value,
                focusNodeKey: effectiveRootNodeKey.value ?? unifiedFilter.value.focusNodeKey,
                search: unifiedFilter.value.search.trim() || search.value.trim(),
            });
            const res = await codeIntelligenceApi.queryFilteredGraph(project.value.id, spec);
            if (gen !== graphRequestGen) return;
            filteredResult.value = res.data;
            graph.value = {
                graphSnapshotId: res.data.graphSnapshotId,
                commitSha: res.data.commitSha,
                graphHash: res.data.graphHash,
                totalNodes: res.data.totalIndexedNodes,
                totalEdges: res.data.totalMatchingRelationships,
                cycleCount: res.data.nodes.filter(n => n.inCycle).length,
                isTruncated: res.data.isPaginated,
                focusNodeKey: spec.focusNodeKey ?? null,
                impactMode: impactMode.value || unifiedFilter.value.activePresetId === 'change_impact',
                nodes: res.data.nodes.map(n => ({
                    nodeKey: n.nodeKey,
                    nodeType: n.nodeType,
                    filePath: n.filePath ?? n.nodeKey,
                    label: n.label,
                    inDegree: n.inDegree,
                    outDegree: n.outDegree,
                    isMissing: n.isMissing,
                    inCycle: n.inCycle,
                })),
                edges: res.data.edges.map(e => ({
                    sourceNodeKey: e.sourceNodeKey,
                    targetNodeKey: e.targetNodeKey,
                    relation: e.relationKind,
                    weight: Math.max(1, e.symbolReferenceCount || e.fileEdgeCount),
                })),
                impactedNodeKeys: [],
            };
        } else {
            filteredResult.value = null;
            const res = await intelligenceApi.getGraph(project.value.id, selectedCommit.value, {
                search: search.value.trim() || undefined,
                rootNodeKey: effectiveRootNodeKey.value,
                depth: depth.value,
                impact: impactMode.value,
            });
            if (gen !== graphRequestGen) return;
            graph.value = res.data;
        }

        if (selectedNode.value && graph.value && !graph.value.nodes.some(n => n.nodeKey === selectedNode.value!.nodeKey)) {
            selectedNode.value = null;
            highlightDirection.value = 'none';
            if (!selectedRelationship.value) inspectorOpen.value = false;
        }

        const saved = resetSaved || useUnified ? null : loadGraphPrefs(currentUserId.value, project.value.id, selectedCommit.value);
        if (saved && !resetSaved) {
            layoutMode.value = saved.layoutMode;
            showGrid.value = saved.showGrid;
            snapToGrid.value = saved.snapToGrid;
            navigatorOpen.value = saved.navigatorOpen;
            if (saved.showMinimap !== undefined) showMinimap.value = saved.showMinimap;
            if (saved.showNodeLabels !== undefined) showNodeLabels.value = saved.showNodeLabels;
            if (saved.showEdgeLabels !== undefined) showEdgeLabels.value = saved.showEdgeLabels;
            nodePositions.value = saved.positions ?? {};
        }

        rebuildFlowElements(resetSaved || useUnified);
        await nextTick();
        if (saved?.viewport && !resetSaved && !impactMode.value && !useUnified) {
            await setViewport(saved.viewport, { duration: 0 });
        } else {
            scheduleFitView();
        }
    } catch {
        if (gen === graphRequestGen) {
            graph.value = null;
            filteredResult.value = null;
        }
    } finally {
        if (gen === graphRequestGen) graphLoading.value = false;
    }
}

async function runAutoLayout(mode: GraphLayoutMode) {
    layoutMode.value = mode;
    rebuildFlowElements(true);
    persistVisualPrefs();
    await nextTick();
    await fitView({ padding: 0.2, duration: 240 });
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
        selectedNode.value = node;
        impactMode.value = true;
        highlightDirection.value = 'none';
        if (graphMode.value === 'architecture') graphMode.value = 'focus';
        await loadGraph(false);
    } else {
        impactMode.value = false;
        await loadGraph(false);
    }
}

async function enterFocusForNode(node: GraphNodeItem) {
    selectedNode.value = node;
    selectedRelationship.value = null;
    graphMode.value = 'focus';
    await loadGraph(true);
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

function openFileByPath(rawPath: string) {
    const norm = normalizeRepoPath(rawPath);
    const matched = visibleRawNodes.value.find(
        n => normalizeRepoPath(n.filePath || n.nodeKey) === norm,
    );
    if (matched) {
        void selectNode(matched, true, true);
    }
}

function jumpToSymbolLine(line: number | null) {
    highlightSourceLine.value = line;
    inspectorTab.value = 'code';
    if (selectedNode.value && !currentSource.value) {
        void openSourceFile(selectedNode.value.filePath || selectedNode.value.nodeKey);
    }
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
    void router.push({
        name: 'projectScenes',
        params: { organizationId: org.value.id, projectId: project.value.id },
        query: selectedCommit.value ? { commit: selectedCommit.value } : undefined,
    });
}

function navigateToAssetExplorer() {
    if (!org.value || !project.value) return;
    const targetPath = selectedNode.value
        ? normalizeRepoPath(selectedNode.value.filePath || selectedNode.value.nodeKey)
        : undefined;
    void router.push({
        name: 'projectAssets',
        params: { organizationId: org.value.id, projectId: project.value.id },
        query: {
            commit: selectedCommit.value || undefined,
            path: targetPath || undefined,
        },
    });
}

const pendingFitView = ref(false);

onNodesInitialized(() => {
    if (!pendingFitView.value) return;
    pendingFitView.value = false;
    void fitView({ padding: 0.14, duration: 180 });
});

function scheduleFitView() {
    pendingFitView.value = true;
    void nextTick().then(() => {
        void fitView({ padding: 0.14, duration: 200 });
    });
}

onNodeClick(({ node }) => {
    if (node.type === 'module-group' || isModuleNodeId(node.id)) {
        const modKey = extractModuleKey(node.id);
        const modData = node.data as GraphModuleNodeData | undefined;
        if (modData?.isExternal) {
            expandExternalModule(modKey);
        } else {
            focusModuleOnCanvas(modKey);
        }
        return;
    }
    const raw = (node.data as GraphFlowNodeData | undefined)?.node;
    if (raw) void selectNode(raw, false, true);
});

onEdgeClick(({ edge }) => {
    selectRelationshipEdge(edge as Edge<GraphFlowEdgeData>);
});

onNodeContextMenu(({ event, node }) => {
    event.preventDefault();
    if (node.type === 'module-group') return;
    const mouse = event as MouseEvent;
    const raw = (node.data as GraphFlowNodeData | undefined)?.node;
    if (raw) ctxMenu.value = { open: true, x: mouse.clientX, y: mouse.clientY, node: raw };
});

onPaneClick(() => {
    ctxMenu.value.open = false;
    if (selectedNode.value || selectedRelationship.value) {
        selectedNode.value = null;
        selectedRelationship.value = null;
        highlightDirection.value = 'none';
        inspectorOpen.value = false;
        inspectorFullscreen.value = false;
        updateNodeVisualFlags();
    }
});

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
        pathFinderOpen.value = false;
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
    selectedRelationship.value = null;
    inspectorOpen.value = false;
    inspectorFullscreen.value = false;
    impactMode.value = false;
    highlightDirection.value = 'none';
    nodePositions.value = {};
    activeModuleKey.value = null;
    expandedExternalModules.value = new Set<string>();
    void loadGraph(false);
    if (graphMode.value === 'health') void loadHealthFindings();
});

watch(inspectorOpen, (open) => {
    if (!open) {
        invalidateBlobLoad();
    }
});

watch(inspectorTab, (tab) => {
    if (tab !== 'code') {
        invalidateBlobLoad();
    }
});

watch(() => project.value?.id, () => {
    clearSourceWorkspace();
    selectedNode.value = null;
    selectedRelationship.value = null;
    inspectorOpen.value = false;
    inspectorFullscreen.value = false;
    impactMode.value = false;
    nodePositions.value = {};
    activeModuleKey.value = null;
    expandedExternalModules.value = new Set<string>();
});

watch(highlightDirection, () => { updateNodeVisualFlags(); });
watch(viewport, () => {
    handleViewportChange();
}, { deep: false });
watch(search, () => {
    if (searchDebounce) clearTimeout(searchDebounce);
    searchDebounce = setTimeout(() => {
        if (isAdvancedFilterActive(unifiedFilter.value)) {
            void loadGraph(false);
        }
    }, 260);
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
            <!-- Consolidated Single-Row Compact Studio Toolbar -->
            <header
                class="flex h-11 shrink-0 items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface)] px-3"
                data-testid="dependency-canvas-toolbar"
            >
                <h1 class="sr-only">{{ t('intelligence.graph.title') }}</h1>
                <!-- Left: Project & Revision Selector + Exploration Mode Selector -->
                <div class="flex min-w-0 items-center gap-2">
                    <span
                        v-if="focusMode"
                        class="hidden max-w-[140px] truncate text-xs font-semibold text-[var(--gf-text)] sm:inline"
                    >
                        {{ project.name }}
                    </span>
                    <select
                        v-if="revisions.length"
                        v-model="selectedCommit"
                        :aria-label="$t('ui.revision')"
                        class="workspace-input mt-0 min-h-8 w-36 shrink-0 py-0.5 font-mono text-xs sm:w-44"
                        data-testid="revision-selector"
                    >
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">
                            {{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}
                        </option>
                    </select>

                    <GraphModeSelector
                        :model-value="graphMode"
                        :disabled="graphLoading"
                        @change="switchGraphMode"
                    />
                </div>

                <!-- Right: Presets + Active Summary + Filter Drawer + Graph/Table + Export + Fullscreen -->
                <div class="flex shrink-0 items-center gap-1.5">
                    <GraphPresetDropdown
                        :active-preset-id="unifiedFilter.activePresetId"
                        @select="handleSelectPreset"
                        @clear="handleClearPreset"
                    />

                    <GraphActiveFiltersPopover
                        :chips="activeFilterChips"
                        @remove-chip="handleRemoveFilterChip"
                        @clear-all="handleClearAllFilters"
                        @open-drawer="advancedFilterOpen = true"
                    />

                    <button
                        type="button"
                        class="inline-flex h-8 shrink-0 items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition"
                        :class="advancedFilterOpen || activeFilterChips.length > 0
                            ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'
                            : 'border-[var(--gf-border-strong)] bg-[var(--gf-surface)] text-[var(--gf-text)] hover:bg-[var(--gf-surface-secondary)]'"
                        :aria-expanded="advancedFilterOpen"
                        :title="t('intelligence.advancedFilter.title')"
                        data-testid="toggle-advanced-filter-panel"
                        @click="advancedFilterOpen = !advancedFilterOpen"
                    >
                        <i class="bi bi-funnel text-xs" aria-hidden="true" />
                        <span class="hidden md:inline">{{ t('intelligence.graph.filtersButton') }}</span>
                        <span
                            v-if="activeFilterChips.length > 0"
                            class="rounded-full bg-[var(--gf-brand)] px-1.5 font-mono text-[10px] font-semibold text-[var(--gf-brand-contrast)]"
                        >
                            {{ activeFilterChips.length }}
                        </span>
                    </button>

                    <!-- Graph / Table switch -->
                    <div
                        class="inline-flex h-8 shrink-0 items-center rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5 text-xs"
                        role="group"
                        :aria-label="$t('ui.viewMode')"
                    >
                        <button
                            type="button"
                            class="inline-flex h-full items-center gap-1 rounded px-2 font-medium transition"
                            :class="viewMode === 'canvas' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
                            :aria-current="viewMode === 'canvas' ? 'page' : undefined"
                            @click="viewMode = 'canvas'"
                        >
                            <i class="bi bi-diagram-3 text-[11px]" aria-hidden="true" />
                            <span class="hidden sm:inline">{{ t('intelligence.graph.viewGraph') }}</span>
                        </button>
                        <button
                            type="button"
                            class="inline-flex h-full items-center gap-1 rounded px-2 font-medium transition"
                            :class="viewMode === 'table' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
                            :aria-current="viewMode === 'table' ? 'page' : undefined"
                            @click="viewMode = 'table'"
                        >
                            <i class="bi bi-table text-[11px]" aria-hidden="true" />
                            <span class="hidden sm:inline">{{ t('intelligence.graph.viewTable') }}</span>
                        </button>
                    </div>

                    <!-- Export Action -->
                    <button
                        v-if="canExport"
                        type="button"
                        class="inline-flex h-8 shrink-0 items-center gap-1.5 rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] px-2.5 text-xs font-medium text-[var(--gf-text)] transition hover:border-[var(--gf-brand)] hover:text-[var(--gf-brand)]"
                        :title="t('intelligence.advancedFilter.exportMatching')"
                        data-testid="export-filtered-graph-btn"
                        @click="exportDialogOpen = true"
                    >
                        <i class="bi bi-box-arrow-up-right text-xs" aria-hidden="true" />
                        <span class="hidden lg:inline">{{ t('intelligence.graph.exportButton') }}</span>
                    </button>

                    <!-- Fullscreen / Studio Focus Action -->
                    <button
                        type="button"
                        class="gf-icon-btn !h-8 !w-8 shrink-0 border border-[var(--gf-border)]"
                        :aria-label="t('common.nav.focusMode')"
                        :aria-pressed="focusMode"
                        :title="t('common.nav.focusMode')"
                        data-testid="studio-fullscreen-btn"
                        @click="focusMode = !focusMode"
                    >
                        <i class="bi text-xs" :class="focusMode ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen'" aria-hidden="true" />
                    </button>
                </div>
            </header>

            <!-- Compact Impact Mode Banner (only while Impact Analysis is explicitly active) -->
            <div
                v-if="impactMode && selectedNode"
                class="flex shrink-0 items-center justify-between gap-2 border-b border-[var(--gf-accent)]/35 bg-[var(--gf-accent-soft)] px-3 py-1 text-xs"
            >
                <span class="truncate font-medium text-[var(--gf-text)]">
                    <i class="bi bi-bullseye mr-1.5 text-[var(--gf-accent)]" aria-hidden="true" />
                    <strong>{{ t('intelligence.graph.impactBannerTitle') }}:</strong>
                    {{ t('intelligence.graph.impactBannerDesc', { node: selectedNode.label, depth }) }}
                </span>
                <button type="button" class="workspace-button min-h-6 shrink-0 px-2 py-0.5 text-[11px]" @click="toggleImpact(selectedNode)">
                    {{ t('intelligence.graph.exitImpact') }}
                </button>
            </div>

            <div v-if="!graphLoading && !graph" class="flex flex-1 items-center justify-center p-8">
                <GfEmptyState :title="t('intelligence.graph.emptyTitle')" :description="t('intelligence.graph.emptyDesc')" icon="bi-diagram-3" />
            </div>

            <!-- Interactive Studio Canvas Workspace -->
            <SplitPane
                v-else-if="graph && viewMode === 'canvas'"
                :open="navigatorOpen && !focusMode"
                preference="graph-navigator"
                :toolbar="false"
                :size="228"
                :min="184"
                :max="340"
                :primary-min="inspectorOpen ? 700 : 420"
                :label="t('intelligence.graph.navigatorTitle')"
                @update:open="navigatorOpen = $event"
            >
                <template #side>
                    <GraphNavigator
                        v-model:search="search"
                        :nodes="visibleRawNodes"
                        :selected-node="selectedNode"
                        :active-module-key="activeModuleKey"
                        :graph-mode="graphMode"
                        :module-keys="visibleModuleKeys"
                        :module-buckets="moduleBuckets"
                        :health-findings="healthFindings"
                        :total-matching-nodes="filteredResult?.totalMatchingNodes"
                        @select-node="selectNode($event, true, true)"
                        @focus-module="focusModuleOnCanvas"
                        @clear-module="clearModuleScope"
                    />
                </template>

                <SplitPane
                    :open="inspectorOpen"
                    :fullscreen="inspectorFullscreen"
                    :toolbar="false"
                    end
                    :size="420"
                    :min="310"
                    :max="760"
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
                            <Background v-if="showGrid" :variant="BackgroundVariant.Dots" :gap="20" :size="1.15" pattern-color="var(--gf-grid-line)" />
                            <template #node-blueprint="nodeProps">
                                <EnhancedDependencyNode :id="nodeProps.id" :data="nodeProps.data" />
                            </template>
                            <template #node-module-group="nodeProps">
                                <GraphModuleGroupNode
                                    :id="nodeProps.id"
                                    :data="nodeProps.data as GraphModuleNodeData"
                                    @focus-module="focusModuleOnCanvas"
                                    @expand="expandExternalModule"
                                />
                            </template>
                            <MiniMap
                                v-if="showMinimap && !focusMode"
                                pannable
                                zoomable
                                position="bottom-right"
                                class="!mb-3 !mr-3 !rounded-lg !border !border-[var(--gf-border-strong)] !bg-[var(--gf-surface)] !shadow-[var(--gf-shadow-sm)]"
                                node-color="var(--gf-brand)"
                                mask-color="color-mix(in srgb, var(--gf-bg) 65%, transparent)"
                            />
                        </VueFlow>

                        <!-- Single Compact Floating Canvas Control Pill -->
                        <GraphCanvasToolbar
                            v-if="!inspectorFullscreen"
                            :navigator-open="navigatorOpen"
                            :inspector-open="inspectorOpen"
                            :active-tool="activeTool"
                            :layout-mode="layoutMode"
                            :show-node-labels="showNodeLabels"
                            :show-edge-labels="showEdgeLabels"
                            :show-grid="showGrid"
                            :snap-to-grid="snapToGrid"
                            :show-minimap="showMinimap"
                            :show-legend="showLegend"
                            :asset-visual-mode="assetVisualMode"
                            :toast-message="toastMessage"
                            :graph-mode="graphMode"
                            :health-only="healthOnlyFilter"
                            :health-finding-count="healthFindings.length"
                            @toggle-navigator="navigatorOpen = !navigatorOpen; persistVisualPrefs()"
                            @toggle-inspector="inspectorOpen = !inspectorOpen"
                            @set-tool="activeTool = $event"
                            @auto-layout="runAutoLayout"
                            @reset-layout="resetLayout"
                            @fit-view="fitView({ padding: 0.2, duration: 220 })"
                            @toggle-node-labels="showNodeLabels = !showNodeLabels; updateNodeVisualFlags(); persistVisualPrefs()"
                            @toggle-edge-labels="showEdgeLabels = !showEdgeLabels; updateNodeVisualFlags(); persistVisualPrefs()"
                            @toggle-grid="showGrid = !showGrid; persistVisualPrefs()"
                            @toggle-snap="snapToGrid = !snapToGrid; persistVisualPrefs()"
                            @toggle-minimap="showMinimap = !showMinimap; persistVisualPrefs()"
                            @toggle-legend="showLegend = !showLegend"
                            @set-asset-visual-mode="setAssetVisualMode"
                            @toggle-health-only="toggleHealthOnlyFilter"
                            @open-path-finder="pathFinderOpen = true"
                        />

                        <!-- Compact Zoom Cluster at bottom-left -->
                        <div v-if="!inspectorFullscreen" class="graph-zoom-cluster" role="group" :aria-label="t('intelligence.graph.toolNavigationGroup')">
                            <button
                                type="button"
                                class="gf-icon-btn !h-7 !w-7"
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
                                :title="t('intelligence.graph.toolFit')"
                                @click="handleZoomPreset('fit')"
                            >
                                {{ currentZoomPct }}%
                            </button>
                            <button
                                type="button"
                                class="gf-icon-btn !h-7 !w-7"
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
                            :title="inspectorTitle"
                            :subtitle="inspectorSubtitle"
                            :icon="inspectorIcon"
                            :tabs="inspectorTabs"
                            :active-tab="inspectorTab"
                            :fullscreen="inspectorFullscreen"
                            @update:active-tab="inspectorTab = $event"
                            @toggle-fullscreen="inspectorFullscreen = !inspectorFullscreen"
                            @close="inspectorOpen = false; inspectorFullscreen = false; selectedNode = null; selectedRelationship = null; updateNodeVisualFlags()"
                        >
                            <GraphRelationshipInspectorContent
                                v-if="selectedRelationship"
                                :project-id="project.id"
                                :commit-sha="selectedCommit"
                                :relationship="selectedRelationship"
                                :fullscreen="inspectorFullscreen"
                                @toggle-fullscreen="inspectorFullscreen = !inspectorFullscreen"
                                @open-file="openFileByPath"
                                @focus-module="focusModuleOnCanvas"
                            />
                            <GraphInspectorContent
                                v-else
                                :project-id="project.id"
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
                                :node-symbols="nodeSymbols"
                                :symbols-loading="symbolsLoading"
                                :highlight-line="highlightSourceLine"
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
                                @focus-node-mode="enterFocusForNode"
                                @find-paths="pathFinderOpen = true"
                                @set-highlight="highlightDirection = $event"
                                @copy-path="copyNodePath"
                                @open-repo="navigateToNodeInRepo"
                                @open-assets="navigateToAssetExplorer"
                                @open-scenes="navigateToSceneExplorer"
                                @select-node="(n, center, preferCode) => void selectNode(n, center, preferCode)"
                                @inspect-edge="inspectRawEdgeFromList"
                                @open-scene-script="path => { inspectorTab = 'code'; void openSourceFile(path); }"
                                @jump-to-symbol="jumpToSymbolLine"
                            />
                        </StudioInspector>
                    </template>
                </SplitPane>
            </SplitPane>

            <!-- Accessible Tabular Relationship View -->
            <GraphTableView
                v-else-if="graph && viewMode === 'table'"
                :nodes="visibleRawNodes"
                :edges="visibleRawEdges"
                :is-edge-missing="isEdgeMissing"
                :is-edge-cycle="isEdgeCycle"
                :graph-mode="graphMode"
                :node-health-map="nodeHealthMap"
                @select-node="n => { viewMode = 'canvas'; void selectNode(n, true, true); }"
            />

            <!-- Single Unobtrusive Bottom Status Bar -->
            <GraphStatusBar
                :graph="graph"
                :filtered-result="filteredResult"
                :graph-mode="graphMode"
                :active-module-key="activeModuleKey"
                :displayed-node-count="flowNodes.length"
                :displayed-edge-count="flowEdges.length"
                :loading="graphLoading"
                :incomplete-analysis-message="incompleteAnalysisMessage"
                @change-page="handleAdvancedFilterPage"
                @switch-table="viewMode = 'table'"
                @clear-module="clearModuleScope"
            />

            <!-- Slide-over Advanced Filter Drawer -->
            <GraphAdvancedFilterPanel
                v-model="unifiedFilter"
                v-model:open="advancedFilterOpen"
                :result="filteredResult"
                :loading="graphLoading"
                :available-modules="availableFilterModules"
                :available-extensions="availableExtensions"
                :available-revisions="revisions"
                @apply="loadGraph(true)"
            />

            <!-- Node Context Menu -->
            <GraphContextMenu
                :open="ctxMenu.open"
                :x="ctxMenu.x"
                :y="ctxMenu.y"
                :node="ctxMenu.node"
                @close="ctxMenu.open = false"
                @inspect="n => selectNode(n, false, false)"
                @view-code="n => selectNode(n, false, true)"
                @copy-path="copyNodePath"
                @focus="enterFocusForNode"
                @highlight-outbound="n => { selectedNode = n; highlightDirection = 'outbound'; }"
                @highlight-inbound="n => { selectedNode = n; highlightDirection = 'inbound'; }"
                @impact="toggleImpact"
                @open-repo="navigateToNodeInRepo"
                @open-scene="navigateToSceneExplorer"
            />

            <!-- Dependency Path Finder Quick Dialog -->
            <Teleport to="body">
                <div v-if="pathFinderOpen" class="fixed inset-0 z-50 flex items-center justify-center p-4" data-testid="path-finder-dialog">
                    <button type="button" tabindex="-1" class="fixed inset-0 bg-black/30 backdrop-blur-[1px]" :aria-label="t('common.actions.close')" @click="pathFinderOpen = false" />
                    <div class="relative z-10 flex max-h-[85vh] w-full max-w-3xl flex-col overflow-hidden rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]">
                        <header class="flex items-center justify-between border-b border-[var(--gf-border)] px-4 py-2.5">
                            <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.paths.title') }}</h2>
                            <button type="button" class="gf-icon-btn" :aria-label="t('common.actions.close')" @click="pathFinderOpen = false">
                                <i class="bi bi-x-lg text-xs" aria-hidden="true" />
                            </button>
                        </header>
                        <div class="min-h-0 flex-1 overflow-y-auto p-4">
                            <DependencyPathFinder
                                :project-id="project.id"
                                :commit-sha="selectedCommit"
                                :available-modules="availableFilterModules"
                                @open-file="p => { pathFinderOpen = false; openFileByPath(p); }"
                                @open-module="m => { pathFinderOpen = false; focusModuleOnCanvas(m); }"
                            />
                        </div>
                    </div>
                </div>
            </Teleport>

            <!-- Filtered JSON / XML / Markdown / ZIP Export Dialog -->
            <AiContextExportDialog
                v-model:open="exportDialogOpen"
                :project-id="project.id"
                :commit-sha="selectedCommit"
                :available-modules="availableFilterModules"
                :available-revisions="revisions"
                :initial-scope="advancedFilterActive ? 'filtered_graph' : 'full_project'"
                :initial-graph-filter="advancedFilterActive ? currentFilteredSpec : null"
            />
        </div>
    </ResourceState>
</template>
