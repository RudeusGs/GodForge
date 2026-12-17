<script setup lang="ts">
import { computed, inject, nextTick, onMounted, onUnmounted, ref, shallowRef, watch, type Ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import {
    codeIntelligenceApi,
    type AiContextExportScope,
    type ArchitectureSummary,
    type FeatureGraph,
} from '@/api/codeIntelligence.api';
import { normalizeRepoPath } from '@/utils/codeTokenizer';
import { CODE_SYMBOL_KINDS } from '@/api/codeIntelligence.api';
import { VueFlow, useVueFlow, MarkerType, type Edge, type Node } from '@vue-flow/core';
import { Background, BackgroundVariant } from '@vue-flow/background';
import { MiniMap } from '@vue-flow/minimap';
import '@vue-flow/core/dist/style.css';
import '@vue-flow/core/dist/theme-default.css';
import '@vue-flow/minimap/dist/style.css';

import type {
    CodeReference,
    CodeSymbol,
    CallHierarchyNode,
} from '@/api/codeIntelligence.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { useCodeIntelligence, type RevisionSource } from '@/features/code-intelligence/useCodeIntelligence';
import {
    buildModuleTree,
    computeModuleDegrees,
    projectArchitecture,
    type ArchitectureEdge,
} from '@/features/code-intelligence/architectureProjection';
import {
    computeArchitectureLayout,
    findModuleCycles,
    type ArchitectureLayoutMode,
} from '@/features/code-intelligence/architectureLayout';
import {
    roleForReferenceKind,
} from '@/features/code-intelligence/sourceRanges';

import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';
import SplitPane from '@/layouts/SplitPane.vue';
import StudioInspector, { type InspectorTab } from '@/components/studio/StudioInspector.vue';
import ArchitectureModuleNode from '@/components/code-intelligence/ArchitectureModuleNode.vue';
import CodeEvidenceViewer, { type LineHighlight } from '@/components/code-intelligence/CodeEvidenceViewer.vue';
import CodeRelationshipInspector from '@/components/code-intelligence/CodeRelationshipInspector.vue';
import CallHierarchyPanel from '@/components/code-intelligence/CallHierarchyPanel.vue';
import VariableUsagePanel from '@/components/code-intelligence/VariableUsagePanel.vue';
import SignalExplorerPanel from '@/components/code-intelligence/SignalExplorerPanel.vue';
import FeatureDependencyMap from '@/components/code-intelligence/FeatureDependencyMap.vue';
import ArchitectureSummaryHome from '@/components/code-intelligence/ArchitectureSummaryHome.vue';
import DependencyMatrixView from '@/components/code-intelligence/DependencyMatrixView.vue';
import DependencyPathFinder from '@/components/code-intelligence/DependencyPathFinder.vue';
import ArchitectureHotspotsPanel from '@/components/code-intelligence/ArchitectureHotspotsPanel.vue';
import AiContextExportDialog from '@/components/code-intelligence/AiContextExportDialog.vue';
import AssetPreview from '@/components/media/AssetPreview.vue';
import { isPreviewableMediaPath } from '@/api/media.api';

const { t, locale } = useI18n();
const route = useRoute();
const router = useRouter();
const vi = computed(() => locale.value.startsWith('vi'));
const tr = (en: string, vn: string) => vi.value ? vn : en;
const focusMode = inject<Ref<boolean>>('studioFocusMode', ref(false));
const { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion, canExport } = useProjectIntelligenceContext();

const {
    fitView,
    zoomIn,
    zoomOut,
    zoomTo,
    viewport,
} = useVueFlow({ id: 'godforge-code-intelligence-canvas' });

type StudioMode = 'overview' | 'architecture' | 'matrix' | 'paths' | 'hotspots' | 'symbols' | 'signals';
const STUDIO_MODES: StudioMode[] = ['overview', 'architecture', 'matrix', 'paths', 'hotspots', 'symbols', 'signals'];

const studioMode = ref<StudioMode>('overview');

// Deterministic revision-bound architecture summary (Code Intelligence Home)
const summary = ref<ArchitectureSummary | null>(null);
const summaryLoading = ref(false);
const summaryError = ref(false);
let summaryGen = 0;

// Exploration history (back / forward)
interface ExplorationEntry {
    mode: StudioMode;
    moduleKey: string | null;
    featureOpen: boolean;
}
const historyStack = ref<ExplorationEntry[]>([{ mode: 'overview', moduleKey: null, featureOpen: false }]);
const historyIndex = ref(0);
let restoringHistory = false;

const canGoBack = computed(() => historyIndex.value > 0);
const canGoForward = computed(() => historyIndex.value < historyStack.value.length - 1);

function pushHistory(entry: ExplorationEntry) {
    if (restoringHistory) return;
    const current = historyStack.value[historyIndex.value];
    if (current && current.mode === entry.mode && current.moduleKey === entry.moduleKey && current.featureOpen === entry.featureOpen) return;
    historyStack.value = [...historyStack.value.slice(0, historyIndex.value + 1), entry].slice(-30);
    historyIndex.value = historyStack.value.length - 1;
}

// AI Context Export dialog state
const exportDialogOpen = ref(false);
const exportInitialScope = ref<AiContextExportScope>('full_project');
const exportInitialModuleKeys = ref<string[]>([]);
const exportInitialFilePaths = ref<string[]>([]);
const exportInitialSymbolIds = ref<string[]>([]);

function openExportDialog(
    initialScope: AiContextExportScope = 'full_project',
    opts: { moduleKeys?: string[]; filePaths?: string[]; symbolIds?: string[] } = {},
) {
    exportInitialScope.value = initialScope;
    exportInitialModuleKeys.value = opts.moduleKeys ?? [];
    exportInitialFilePaths.value = opts.filePaths ?? [];
    exportInitialSymbolIds.value = opts.symbolIds ?? [];
    exportDialogOpen.value = true;
}

const availableModuleKeys = computed(() => codeIntel.modules.value.map(m => m.moduleKey));

async function loadSummary() {
    if (!projectId.value) return;
    const gen = ++summaryGen;
    summaryLoading.value = true;
    summaryError.value = false;
    try {
        const res = await codeIntelligenceApi.getArchitectureSummary(projectId.value, selectedCommit.value || undefined);
        if (gen !== summaryGen) return;
        summary.value = res.data;
    } catch {
        if (gen === summaryGen) {
            summary.value = null;
            summaryError.value = true;
        }
    } finally {
        if (gen === summaryGen) summaryLoading.value = false;
    }
}

const layoutMode = ref<ArchitectureLayoutMode>('LR');
const selectedModuleKey = ref<string | null>(null);
const selectedSymbol = ref<CodeSymbol | null>(null);
const activeReference = ref<CodeReference | null>(null);
const activeReferenceId = ref<string | null>(null);
const callDepth = ref(1);
const referencePage = ref(1);
const moduleSearch = ref('');
const architectureMap = ref(false);
const featureOpen = ref(false);
const featureGraph = ref<FeatureGraph | null>(null);
const signalSearch = ref('');
const moduleEvidenceLoading = ref(false);
const featureLoading = ref(false);
const featureError = ref(false);
const comparisonOpen = ref(false);
const detailReturn = ref<{mode: StudioMode; feature: boolean} | null>(null);
const comparisonTarget = ref<RevisionSource | null>(null);
const comparisonTargetMediaPath = ref<string | null>(null);
const comparisonDeclaration = ref<CodeSymbol | null>(null);
const comparisonLoading = ref(false);
const sourceMediaPath = ref<string | null>(null);
let selectionGen = 0;
let featureGen = 0;
const featureFiles = computed(() => {
    const graph = featureGraph.value;
    if (!graph) return null;
    const byKey = new Map(graph.nodes.map(n => [n.nodeKey, n]));
    return { files: graph.files, relationships: graph.edges.flatMap(edge => {
        const source = byKey.get(edge.sourceNodeKey), target = byKey.get(edge.targetNodeKey);
        return source && target ? [{ edge, source, target }] : [];
    }) };
});
const matchingModules = computed(() => codeIntel.modules.value.filter(m => `${m.label} ${m.moduleKey}`.toLowerCase().includes(moduleSearch.value.trim().toLowerCase())));
const comparisonReferences = computed(() => codeIntel.evidence.value?.references ?? codeIntel.references.value?.references ?? []);
const comparisonIndex = computed(() => comparisonReferences.value.findIndex(r => r.referenceId === activeReferenceId.value));


const inspectorOpen = ref(false);
const inspectorFullscreen = ref(false);
const navigatorOpen = ref(true);
const inspectorTab = ref('evidence');

const flowNodes = shallowRef<Node[]>([]);
const flowEdges = shallowRef<Edge[]>([]);

const sourcePanel = ref<{ source: RevisionSource | null; loading: boolean; error: string | null }>({
    source: null,
    loading: false,
    error: null,
});

const projectId = computed(() => project.value?.id ?? '');
const codeIntel = useCodeIntelligence(projectId, selectedCommit);

const architecture = computed(() => codeIntel.architecture.value);
const projection = computed(() => projectArchitecture(
    matchingModules.value,
    codeIntel.moduleEdges.value,
    24, 72,
));
const moduleDegrees = computed(() => computeModuleDegrees(codeIntel.moduleEdges.value));
const moduleTree = computed(() => buildModuleTree(codeIntel.modules.value));
const moduleCycles = computed(() => findModuleCycles(projection.value.edges));

/** The symbol kind filter options of the symbol search. */
const symbolKindOptions = CODE_SYMBOL_KINDS;

const selectedModule = computed(() =>
    codeIntel.modules.value.find(m => m.moduleKey === selectedModuleKey.value) ?? null);

/**
 * The highlights rendered in the evidence source viewer.
 *
 * The highlights come from the exact source ranges produced by the
 * deterministic analyzer. They are never derived from a text search.
 */
const evidenceHighlights = computed<LineHighlight[]>(() => {
    const source = sourcePanel.value.source;
    if (!source || source.commitSha !== selectedCommit.value) return [];
    const reference = activeReference.value;
    if (reference && normalizeRepoPath(reference.sourceFilePath) === source.path) {
        const role = roleForReferenceKind(reference.referenceKind, reference.resolutionStatus);
        const highlights: LineHighlight[] = [{ line: reference.identifierRange.startLine, range: reference.identifierRange, role }];
        if (reference.range.startLine === reference.identifierRange.startLine && reference.range.startColumn < reference.identifierRange.startColumn - 1) {
            highlights.push({ line: reference.range.startLine, range: { ...reference.range, endLine: reference.identifierRange.startLine, endColumn: reference.identifierRange.startColumn - 1 }, role: 'read' });
        }
        return highlights;
    }
    const declaration = selectedSymbol.value;
    return declaration && normalizeRepoPath(declaration.filePath) === source.path
        ? [{ line: declaration.identifierRange.startLine, range: declaration.identifierRange, role: 'declaration' }]
        : [];
});
const targetHighlights = computed<LineHighlight[]>(() => {
    const d = comparisonDeclaration.value;
    const target = comparisonTarget.value;
    return d && target && target.commitSha === selectedCommit.value && normalizeRepoPath(d.filePath) === target.path
        ? [{ line: d.identifierRange.startLine, range: d.identifierRange, role: 'declaration' }]
        : [];
});
const evidenceFocusLine = computed<number | null>(() => activeReference.value?.range.startLine ?? selectedSymbol.value?.identifierRange.startLine ?? null);
const evidenceFocus = ref<number | null>(null);

/** The inspector tabs of the current selection. */
const inspectorTabs = computed<InspectorTab[]>(() => {
    const tabs: InspectorTab[] = [];
    if (codeIntel.moduleEvidence.value) {
        tabs.push({ id: 'module-edge', label: t('intelligence.codeIntelligence.tabs.moduleEdge'), icon: 'bi-diagram-2' });
    }
    if (codeIntel.evidence.value) {
        tabs.push({ id: 'evidence', label: t('intelligence.codeIntelligence.tabs.evidence'), icon: 'bi-code-square' });
    }
    if (selectedSymbol.value) {
        tabs.push({ id: 'symbol', label: t('intelligence.codeIntelligence.tabs.symbol'), icon: 'bi-code-square' });
    }
    if (selectedSymbol.value && isCallableSymbol(selectedSymbol.value)) {
        tabs.push({ id: 'calls', label: t('intelligence.codeIntelligence.tabs.calls'), icon: 'bi-diagram-3' });
    }
    if (selectedSymbol.value && isVariableSymbol(selectedSymbol.value)) {
        tabs.push({ id: 'variables', label: t('intelligence.codeIntelligence.tabs.variables'), icon: 'bi-braces' });
    }
    return tabs;
});

function isCallableSymbol(symbol: CodeSymbol): boolean {
    return ['function', 'method', 'static_method'].includes(symbol.symbolKind);
}

function isVariableSymbol(symbol: CodeSymbol): boolean {
    return ['member_variable', 'local_variable', 'exported_property', 'constant', 'parameter'].includes(symbol.symbolKind);
}

/** Rebuilds the architecture canvas from the current projection. */
function rebuildFlowElements() {
    const nodes = projection.value.nodes;
    const pairs = new Map<string, ArchitectureEdge>();
    for (const edge of projection.value.edges) {
        const key = JSON.stringify([edge.source, edge.target]);
        const existing = pairs.get(key);
        if (existing) {
            existing.referenceCount += edge.referenceCount;
            existing.fileEdgeCount += edge.fileEdgeCount;
            existing.relationKind = 'mixed';
        } else pairs.set(key, { ...edge, id: key });
    }
    const edges = [...pairs.values()];

    const positions = computeArchitectureLayout(nodes, edges, layoutMode.value);

    const selected = selectedModuleKey.value;
    const focusSet = selected
        ? new Set<string>([
            selected,
            ...edges.filter(e => e.source === selected || e.target === selected).flatMap(e => [e.source, e.target]),
        ])
        : null;

    flowNodes.value = nodes.map((node) => {
        const position = positions.get(node.id) ?? { x: 0, y: 0 };
        const degree = moduleDegrees.value.get(node.id);
        return {
            id: node.id,
            type: 'relation',
            position,
            draggable: true,
            selectable: true,
            data: {
                node,
                selected: selected === node.id,
                dimmed: Boolean(focusSet && !focusSet.has(node.id)),
                incoming: degree?.incoming ?? 0,
                outgoing: degree?.outgoing ?? 0,
                incomingReferences: degree?.incomingReferences ?? 0,
                outgoingReferences: degree?.outgoingReferences ?? 0,
            },
        };
    });

    flowEdges.value = edges.map((edge: ArchitectureEdge) => {
        const connected = Boolean(selected && (edge.source === selected || edge.target === selected));
        const dimmed = Boolean(focusSet && (!focusSet.has(edge.source) || !focusSet.has(edge.target)));
        const stroke = connected ? 'var(--gf-brand)' : 'var(--gf-border-strong)';
        return {
            id: edge.id,
            source: edge.source,
            target: edge.target,
            animated: false,
            label: `${projection.value.isTruncated ? "≥" : ""}${edge.referenceCount}`,
            labelStyle: { fontSize: '10px', fill: 'var(--gf-text-secondary)', fontFamily: 'JetBrains Mono, monospace' },
            labelBgStyle: { fill: 'var(--gf-surface)', fillOpacity: 0.92 },
            markerEnd: { type: MarkerType.ArrowClosed, width: 14, height: 14, color: stroke },
            style: {
                stroke,
                strokeWidth: connected ? 2.2 : 1.4,
                opacity: dimmed ? 0.15 : 0.9,
            },
            data: { relationKind: edge.relationKind, referenceCount: edge.referenceCount },
        };
    });
}

function resetSelection() {
    selectionGen++;
    moduleEvidenceLoading.value = false;
    codeIntel.clearDetails();
    comparisonOpen.value = false;
    comparisonTarget.value = null;
    comparisonTargetMediaPath.value = null;
    comparisonDeclaration.value = null;
    comparisonLoading.value = false;
    selectedSymbol.value = null;
    activeReference.value = null;
    activeReferenceId.value = null;
    sourcePanel.value = { source: null, loading: false, error: null };
    sourceMediaPath.value = null;
    evidenceFocus.value = null;
    referencePage.value = 1;
}

async function loadSourcePanel(path: string, line: number | null, gen: number) {
    const clean = normalizeRepoPath(path);
    if (isPreviewableMediaPath(clean)) {
        sourceMediaPath.value = clean;
        sourcePanel.value = { source: null, loading: false, error: null };
        evidenceFocus.value = null;
        return;
    }
    sourceMediaPath.value = null;
    sourcePanel.value = { source: null, loading: true, error: null };
    evidenceFocus.value = line;
    const source = await codeIntel.loadSource(path);
    if (gen !== selectionGen) return;
    sourcePanel.value = { source, loading: false, error: source ? null : t('intelligence.codeIntelligence.source.unavailable') };
}

async function openSource(path: string, line: number | null = null) {
    if (!path) return;
    const gen = ++selectionGen;
    comparisonOpen.value = false;
    activeReference.value = null;
    activeReferenceId.value = null;
    if (!detailReturn.value) detailReturn.value = { mode: studioMode.value, feature: featureOpen.value };
    studioMode.value = 'architecture';
    featureOpen.value = false;
    architectureMap.value = true;
    inspectorFullscreen.value = true;
    inspectorOpen.value = true;
    inspectorTab.value = 'symbol';
    await loadSourcePanel(path, line, gen);
}

async function openReference(reference: CodeReference) {
    const gen = ++selectionGen;
    activeReference.value = reference;
    activeReferenceId.value = reference.referenceId;
    comparisonOpen.value = true;
    comparisonTarget.value = null;
    comparisonTargetMediaPath.value = null;
    comparisonDeclaration.value = null;
    comparisonLoading.value = true;
    const sourcePromise = loadSourcePanel(reference.sourceFilePath, reference.range.startLine, gen);
    try {
        const definition = reference.targetSymbolId ? await codeIntel.loadDefinition(reference.targetSymbolId) : null;
        if (gen !== selectionGen) return;
        const declaration = definition?.symbol && definition.symbol.symbolId === reference.targetSymbolId ? definition.symbol : null;
        comparisonDeclaration.value = declaration;
        const targetPath = declaration?.filePath ?? reference.targetFilePath;
        if (targetPath && isPreviewableMediaPath(targetPath)) {
            comparisonTargetMediaPath.value = normalizeRepoPath(targetPath);
            comparisonTarget.value = null;
        } else {
            const target = targetPath ? await codeIntel.loadSource(targetPath) : null;
            if (gen !== selectionGen) return;
            comparisonTarget.value = target;
        }
    } finally {
        if (gen === selectionGen) comparisonLoading.value = false;
    }
    await sourcePromise;
}

async function openSymbol(symbol: CodeSymbol) {
    resetSelection();
    const gen = selectionGen;
    selectedSymbol.value = symbol;
    if (!detailReturn.value) detailReturn.value = { mode: studioMode.value, feature: featureOpen.value };
    studioMode.value = 'architecture';
    featureOpen.value = false;
    architectureMap.value = true;
    inspectorFullscreen.value = true;
    inspectorOpen.value = true;
    inspectorTab.value = 'symbol';
    const requests: Promise<unknown>[] = [codeIntel.loadDefinition(symbol.symbolId), codeIntel.loadReferences(symbol.symbolId), loadSourcePanel(symbol.filePath, symbol.identifierRange.startLine, gen)];
    if (isCallableSymbol(symbol)) requests.push(codeIntel.loadCallHierarchy(symbol.symbolId, callDepth.value));
    if (isVariableSymbol(symbol)) requests.push(codeIntel.loadVariableUsage(symbol.symbolId));
    await Promise.all(requests);
}

async function openModuleEdge(sourceModuleKey: string, targetModuleKey: string) {
    resetSelection();
    const gen = selectionGen;
    inspectorOpen.value = true;
    inspectorTab.value = 'module-edge';
    moduleEvidenceLoading.value = true;
    await codeIntel.loadModuleEvidence(sourceModuleKey, targetModuleKey);
    if (gen !== selectionGen) return;
    moduleEvidenceLoading.value = false;
}

async function changeModuleEvidencePage(page: number) {
    const current = codeIntel.moduleEvidence.value;
    if (!current || moduleEvidenceLoading.value) return;
    const gen = selectionGen;
    moduleEvidenceLoading.value = true;
    await codeIntel.loadModuleEvidence(current.sourceModuleKey, current.targetModuleKey, page);
    if (gen === selectionGen) moduleEvidenceLoading.value = false;
}

async function openFileRelationship(source: string, target: string, kind?: string, resolvedOnly = false, page = 1) {
    const gen = ++selectionGen;
    activeReference.value = null;
    activeReferenceId.value = null;
    selectedSymbol.value = null;
    const evidence = await codeIntel.loadEvidence(source, target, kind, resolvedOnly, page);
    if (gen !== selectionGen) return;
    if (evidence?.references.length) { await openReference(evidence.references[0]!); return; }
    // File-level resource edges may not have a symbol source range. Never invent one.
    comparisonOpen.value = true;
    comparisonDeclaration.value = null;
    comparisonTarget.value = null;
    comparisonTargetMediaPath.value = null;
    comparisonLoading.value = true;
    const cleanTarget = normalizeRepoPath(target);
    if (isPreviewableMediaPath(cleanTarget)) {
        comparisonTargetMediaPath.value = cleanTarget;
        await loadSourcePanel(source, null, gen);
    } else {
        await Promise.all([loadSourcePanel(source, null, gen), codeIntel.loadSource(target).then(value => {
            if (gen === selectionGen) comparisonTarget.value = value;
        })]);
    }
    if (gen === selectionGen) comparisonLoading.value = false;
}

async function changeEvidencePage(page: number) {
    const evidence = codeIntel.evidence.value;
    if (!evidence) return;
    await openFileRelationship(evidence.sourceFilePath, evidence.targetFilePath, evidence.kindFilter ?? undefined, evidence.resolvedOnly, page);
}

async function openSignalSymbol(id: string) {
    const gen = selectionGen, project = projectId.value, commit = selectedCommit.value;
    const result = await codeIntel.loadDefinition(id);
    if (gen === selectionGen && project === projectId.value && commit === selectedCommit.value && result?.symbol) await openSymbol(result.symbol);
}

async function selectModule(moduleKey: string) {
    resetSelection();
    selectedModuleKey.value = moduleKey;
    inspectorOpen.value = false;
    featureOpen.value = true;
    architectureMap.value = false;
    featureGraph.value = null;
    await loadFeature(1);
}

async function loadFeature(filePage: number, focusNodeKey?: string, relationshipPage = 1) {
    const moduleKey = selectedModuleKey.value;
    if (!moduleKey || !selectedCommit.value) return;
    featureLoading.value = true;
    featureError.value = false;
    const gen = ++featureGen;
    const project = projectId.value, commitSha = selectedCommit.value;
    try {
        const response = await codeIntelligenceApi.getFeature(project, { commitSha, moduleKey, filePage, focusNodeKey, relationshipPage });
        if (gen === featureGen && project === projectId.value && commitSha === selectedCommit.value) featureGraph.value = response.data ?? null;
    } catch {
        if (gen === featureGen) featureError.value = true;
    } finally {
        if (gen === featureGen) featureLoading.value = false;
    }
}

function closeDetail() {
    inspectorOpen.value = false;
    inspectorFullscreen.value = false;
    if (detailReturn.value) {
        studioMode.value = detailReturn.value.mode;
        featureOpen.value = detailReturn.value.feature;
        architectureMap.value = false;
        detailReturn.value = null;
    }
}

function backToArchitecture() {
    detailReturn.value = null;
    inspectorFullscreen.value = false;
    featureGen++;
    resetSelection();
    selectedModuleKey.value = null;
    featureOpen.value = false;
    architectureMap.value = false;
    inspectorOpen.value = false;
}

async function changeReferencePage(page: number) {
    if (!selectedSymbol.value || page < 1) return;
    const gen = selectionGen;
    const result = await codeIntel.loadReferences(selectedSymbol.value.symbolId, undefined, page);
    if (result && gen === selectionGen) referencePage.value = page;
}

/** Switches the primary mode of the studio. */
async function switchMode(mode: StudioMode) {
    comparisonOpen.value = false;
    studioMode.value = mode;
    if (mode !== 'architecture') {
        featureOpen.value = false;
    }
    pushHistory({ mode, moduleKey: selectedModuleKey.value, featureOpen: featureOpen.value });
    if (mode === 'overview' && !summary.value && !summaryLoading.value) {
        await loadSummary();
    }
    if (mode === 'symbols' && !codeIntel.symbolResults.value.length) {
        await codeIntel.searchSymbols(1);
    }
    if (mode === 'signals' && !codeIntel.signals.value.length) {
        await codeIntel.loadSignals(signalSearch.value);
    }
}

async function restoreHistoryEntry(entry: ExplorationEntry) {
    restoringHistory = true;
    try {
        comparisonOpen.value = false;
        studioMode.value = entry.mode;
        if (entry.mode === 'architecture' && entry.featureOpen && entry.moduleKey) {
            await selectModule(entry.moduleKey);
        } else {
            featureOpen.value = false;
            selectedModuleKey.value = entry.moduleKey;
        }
    } finally {
        restoringHistory = false;
    }
}

function goBack() {
    if (!canGoBack.value) return;
    historyIndex.value--;
    void restoreHistoryEntry(historyStack.value[historyIndex.value]!);
}

function goForward() {
    if (!canGoForward.value) return;
    historyIndex.value++;
    void restoreHistoryEntry(historyStack.value[historyIndex.value]!);
}

async function openModuleFromAnyView(moduleKey: string) {
    studioMode.value = 'architecture';
    await selectModule(moduleKey);
    pushHistory({ mode: 'architecture', moduleKey, featureOpen: true });
}

async function openModuleEdgeFromAnyView(sourceModuleKey: string, targetModuleKey: string) {
    studioMode.value = 'architecture';
    architectureMap.value = true;
    featureOpen.value = false;
    await openModuleEdge(sourceModuleKey, targetModuleKey);
}

async function openSymbolByIdFromHotspot(symbolId: string) {
    const def = await codeIntel.loadDefinition(symbolId);
    if (def?.symbol) {
        await openSymbol(def.symbol);
    }
}

function navigateToFullGraph() {
    void router.push({ name: 'projectDependencyGraph', params: route.params, query: { commit: selectedCommit.value } });
}

/** Runs the symbol search with the current filters. */
async function runSymbolSearch() {
    await codeIntel.searchSymbols(1);
}

function handleZoomPreset(val: string) {
    if (val === 'fit') {
        void fitView({ padding: 0.2, duration: 220 });
    } else {
        const numeric = Number(val);
        if (Number.isFinite(numeric)) void zoomTo(numeric, { duration: 180 });
    }
}

watch([projectId, selectedCommit], async () => {
    featureGen++;
    detailReturn.value = null;
    inspectorFullscreen.value = false;
    resetSelection();
    featureOpen.value = false;
    architectureMap.value = false;
    codeIntel.clearAll();
    selectedModuleKey.value = null;
    selectedSymbol.value = null;
    activeReference.value = null;
    inspectorOpen.value = false;
    await Promise.all([codeIntel.loadArchitecture(), loadSummary()]);
    if (studioMode.value === 'symbols') await codeIntel.searchSymbols(1);
    if (studioMode.value === 'signals') await codeIntel.loadSignals(signalSearch.value);
    rebuildFlowElements();
});

watch(realtimeVersion, () => {
    if (!architecture.value) void codeIntel.loadArchitecture();
    if (!summary.value) void loadSummary();
});
watch([projection, architectureMap], async () => {
    rebuildFlowElements();
    if (architectureMap.value && !featureOpen.value && !comparisonOpen.value) {
        await nextTick();
        await fitView({ padding: 0.15, duration: 180 });
    }
});

watch(callDepth, async () => {
    if (selectedSymbol.value && isCallableSymbol(selectedSymbol.value)) {
        await codeIntel.loadCallHierarchy(selectedSymbol.value.symbolId, callDepth.value);
    }
});

watch(studioMode, async () => {
    await nextTick();
    if (studioMode.value === 'architecture') {
        rebuildFlowElements();
        await nextTick();
        await fitView({ padding: 0.2, duration: 220 });
    }
});

async function init() {
    const prevProjectId = projectId.value;
    const prevCommit = selectedCommit.value;
    await loadContext();
    if (projectId.value === prevProjectId && selectedCommit.value === prevCommit) {
        await Promise.all([codeIntel.loadArchitecture(), loadSummary()]);
        rebuildFlowElements();
    }
    await nextTick();
    await fitView({ padding: 0.2, duration: 240 });
}

function onKeyDown(e: KeyboardEvent) {
    const target = e.target as HTMLElement | null;
    if (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) return;
    if (e.key === 'Escape') {
        if (comparisonOpen.value) { comparisonOpen.value = false; return; }
        if (detailReturn.value) { closeDetail(); return; }
        backToArchitecture();
        if (inspectorFullscreen.value) inspectorFullscreen.value = false;
        rebuildFlowElements();
    }
}

onMounted(() => {
    window.addEventListener('keydown', onKeyDown);
    void init();
});

onUnmounted(() => {
    window.removeEventListener('keydown', onKeyDown);
    featureGen++;
    selectionGen++;
    codeIntel.clearAll();
});
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div v-if="project && org" class="flex h-full min-h-0 flex-col bg-[var(--gf-canvas)]">
            <!-- Studio header -->
            <div class="editor-toolbar">
                <div class="flex min-w-0 items-center gap-2.5">
                    <button
                        type="button"
                        class="gf-icon-btn"
                        :aria-label="t('common.nav.focusMode')"
                        :aria-pressed="focusMode"
                        :title="t('common.nav.focusMode')"
                        @click="focusMode = !focusMode"
                    >
                        <i class="bi" :class="focusMode ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen'" aria-hidden="true" />
                    </button>
                    <h1 class="truncate text-sm font-semibold text-[var(--gf-text)]">
                        {{ project.name }} — {{ t('intelligence.codeIntelligence.title') }}
                    </h1>
                    <div v-if="architecture" class="hidden flex-wrap items-center gap-1.5 xl:flex">
                        <GfBadge tone="brand">{{ t('intelligence.codeIntelligence.architecture.moduleCount', { count: architecture.modules.length }) }}</GfBadge>
                        <GfBadge tone="neutral">{{ t('intelligence.codeIntelligence.architecture.symbolCount', { count: architecture.symbolCount }) }}</GfBadge>
                        <GfBadge tone="neutral">{{ t('intelligence.codeIntelligence.architecture.referenceCount', { count: architecture.referenceCount }) }}</GfBadge>
                        <GfBadge v-if="architecture.unresolvedReferenceCount > 0" tone="warning">
                            {{ t('intelligence.codeIntelligence.architecture.unresolvedCount', { count: architecture.unresolvedReferenceCount }) }}
                        </GfBadge>
                    </div>
                </div>

                <div class="flex flex-wrap items-center gap-1.5">
                    <div class="inline-flex items-center gap-0.5">
                        <button
                            type="button"
                            class="gf-icon-btn h-7 w-7"
                            :disabled="!canGoBack"
                            :title="t('intelligence.exploration.historyBack')"
                            :aria-label="t('intelligence.exploration.historyBack')"
                            @click="goBack"
                        >
                            <i class="bi bi-arrow-left text-xs" aria-hidden="true" />
                        </button>
                        <button
                            type="button"
                            class="gf-icon-btn h-7 w-7"
                            :disabled="!canGoForward"
                            :title="t('intelligence.exploration.historyForward')"
                            :aria-label="t('intelligence.exploration.historyForward')"
                            @click="goForward"
                        >
                            <i class="bi bi-arrow-right text-xs" aria-hidden="true" />
                        </button>
                    </div>
                    <div class="inline-flex flex-wrap rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)] p-0.5 text-xs" role="group" :aria-label="$t('intelligence.codeIntelligence.modeSelector')">
                        <button
                            v-for="mode in STUDIO_MODES"
                            :key="mode"
                            type="button"
                            class="rounded px-2 py-1 font-medium transition"
                            :class="studioMode === mode ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)]'"
                            :aria-pressed="studioMode === mode"
                            :data-studio-mode="mode"
                            @click="switchMode(mode)"
                        >
                            {{ t(`intelligence.codeIntelligence.modes.${mode}`) }}
                        </button>
                    </div>
                    <select v-if="revisions.length" v-model="selectedCommit" :aria-label="$t('ui.revision')" class="workspace-input mt-0 min-h-8 w-40 py-1 font-mono text-xs">
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                    <button
                        v-if="canExport"
                        type="button"
                        class="workspace-button-primary min-h-8 gap-1 px-2.5 text-xs"
                        data-testid="studio-export-ai-btn"
                        @click="openExportDialog(featureOpen && selectedModuleKey ? 'modules' : 'full_project', featureOpen && selectedModuleKey ? { moduleKeys: [selectedModuleKey] } : {})"
                    >
                        <i class="bi bi-box-arrow-up-right" aria-hidden="true" />
                        <span>{{ t('intelligence.aiExport.triggerButton') }}</span>
                    </button>
                </div>
            </div>

            <div v-if="architecture && studioMode === 'architecture'" class="flex shrink-0 flex-wrap items-center gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2 text-xs">
                <button class="workspace-button min-h-8" type="button" @click="backToArchitecture">{{ tr('Architecture', 'Kiến trúc') }}</button>
                <span v-if="featureOpen && selectedModule" class="font-semibold">/ {{ selectedModule.label }}</span>
                <input v-if="!featureOpen" v-model="moduleSearch" class="workspace-input mt-0 min-h-8 w-48" type="search" :placeholder="tr('Find module…', 'Tìm module…')" :aria-label="tr('Find module', 'Tìm module')" />
                <button v-if="!featureOpen" type="button" class="workspace-button min-h-8" @click="architectureMap = !architectureMap; inspectorOpen = false">{{ architectureMap ? tr('Module list', 'Danh sách module') : tr('Dependency map', 'Bản đồ phụ thuộc') }}</button>
                <RouterLink :to="{ name: 'projectDependencyGraph', params: route.params, query: { commit: selectedCommit } }" class="ml-auto text-[var(--gf-brand)] hover:underline">{{ tr('Advanced full graph', 'Đồ thị đầy đủ (nâng cao)') }}</RouterLink>
            </div>
            <div v-if="comparisonOpen" class="flex min-h-0 flex-1 flex-col gap-2 overflow-auto p-3" data-testid="relationship-comparison">
                <div class="flex shrink-0 flex-wrap items-center gap-2">
                    <button class="workspace-button" type="button" @click="comparisonOpen = false">← {{ tr('Back', 'Quay lại') }}</button>
                    <h2 class="text-sm font-semibold">{{ tr('Source relationship', 'Liên kết mã nguồn') }}</h2>
                    <span v-if="activeReference" class="text-xs text-[var(--gf-text-secondary)]">{{ activeReference.referenceKind }} · {{ activeReference.resolutionStatus }}</span>
                    <div v-if="comparisonIndex >= 0" class="ml-auto flex items-center gap-2">
                        <button class="workspace-button" :disabled="comparisonIndex === 0" @click="openReference(comparisonReferences[comparisonIndex - 1]!)">‹</button>
                        <span class="text-xs">{{ comparisonIndex + 1 }} / {{ comparisonReferences.length }}</span>
                        <button class="workspace-button" :disabled="comparisonIndex >= comparisonReferences.length - 1" @click="openReference(comparisonReferences[comparisonIndex + 1]!)">›</button>
                    </div>
                </div>
                <p v-if="!activeReference" class="text-xs text-[var(--gf-text-muted)]">{{ tr('File dependency only — no indexed source range available.', 'Quan hệ cấp file — chưa có vị trí symbol được lập chỉ mục.') }}</p>
                <p v-else-if="!comparisonDeclaration && !comparisonLoading" class="text-xs text-[var(--gf-warning)]">{{ tr('Target declaration not resolved; no declaration highlight.', 'Chưa xác định được khai báo đích; không highlight suy đoán.') }}</p>
                <div class="gf-comparison-grid min-h-0 flex-1">
                    <div class="min-w-0 min-h-0 flex flex-col gap-1">
                        <h3 class="text-xs font-semibold">{{ tr('Reference', 'Nơi sử dụng') }}</h3>
                        <AssetPreview v-if="sourceMediaPath && projectId" :project-id="projectId" :commit-sha="selectedCommit" :path="sourceMediaPath" compact />
                        <CodeEvidenceViewer v-else :file-path="sourcePanel.source?.path ?? activeReference?.sourceFilePath ?? ''" :commit-sha="selectedCommit" :content="sourcePanel.source?.content ?? null" :loading="sourcePanel.loading" :error="sourcePanel.error" :highlights="evidenceHighlights" :focus-line="evidenceFocus" />
                    </div>
                    <div class="min-w-0 min-h-0 flex flex-col gap-1">
                        <h3 class="text-xs font-semibold">{{ tr('Declaration / target', 'Khai báo / file đích') }}</h3>
                        <AssetPreview v-if="comparisonTargetMediaPath && projectId" :project-id="projectId" :commit-sha="selectedCommit" :path="comparisonTargetMediaPath" compact />
                        <CodeEvidenceViewer v-else :file-path="comparisonTarget?.path ?? activeReference?.targetFilePath ?? ''" :commit-sha="selectedCommit" :content="comparisonTarget?.content ?? null" :loading="comparisonLoading" :error="!comparisonLoading && !comparisonTarget ? t('intelligence.codeIntelligence.source.unavailable') : null" :highlights="targetHighlights" :focus-line="comparisonDeclaration?.identifierRange.startLine ?? null" />
                    </div>
                </div>
                <CodeRelationshipInspector v-if="codeIntel.evidence.value" :evidence="codeIntel.evidence.value" :active-reference-id="activeReferenceId" @page="changeEvidencePage" @select-reference="openReference" @open-symbol="openSymbol" @open-source="openSource" />
            </div>
            <ArchitectureSummaryHome
                v-else-if="studioMode === 'overview'"
                :summary="summary"
                :loading="summaryLoading"
                :error="summaryError"
                :can-export="canExport"
                @retry="loadSummary"
                @open-module="openModuleFromAnyView"
                @open-file="path => openSource(path)"
                @open-module-edge="openModuleEdgeFromAnyView"
                @navigate-mode="switchMode"
                @open-full-graph="navigateToFullGraph"
                @open-export="scope => openExportDialog(scope ?? 'full_project')"
            />
            <DependencyMatrixView
                v-else-if="studioMode === 'matrix'"
                :project-id="projectId"
                :commit-sha="selectedCommit"
                @open-module="openModuleFromAnyView"
                @open-module-edge="openModuleEdgeFromAnyView"
            />
            <DependencyPathFinder
                v-else-if="studioMode === 'paths'"
                :project-id="projectId"
                :commit-sha="selectedCommit"
                :available-modules="availableModuleKeys"
                @open-file="(path, line) => openSource(path, line ?? undefined)"
                @open-module="openModuleFromAnyView"
            />
            <ArchitectureHotspotsPanel
                v-else-if="studioMode === 'hotspots'"
                :project-id="projectId"
                :commit-sha="selectedCommit"
                :revisions="revisions"
                @open-file="path => openSource(path)"
                @open-module="openModuleFromAnyView"
                @open-symbol="openSymbolByIdFromHotspot"
            />
            <div v-else-if="studioMode === 'architecture' && featureOpen" class="min-h-0 flex-1 overflow-auto p-4">
                <h2 class="text-lg font-semibold">{{ selectedModule?.label }}</h2>
                <p class="mb-3 text-xs text-[var(--gf-text-muted)]">{{ tr('Directory-based grouping. This list contains files indexed in the analyzed graph.', 'Nhóm theo thư mục. Danh sách gồm các file đã có trong chỉ mục đồ thị.') }}</p>
                <p v-if="featureLoading" role="status">{{ tr('Loading feature…', 'Đang tải module…') }}</p>
                <button v-else-if="featureError || !featureGraph" class="workspace-button" @click="selectedModuleKey && selectModule(selectedModuleKey)">{{ tr('Could not load. Retry', 'Tải thất bại. Thử lại') }}</button>
                <template v-else-if="featureFiles">
                    <div v-if="featureGraph" class="mb-3 flex flex-wrap items-center justify-between gap-2 text-xs">
                        <span>{{ tr('Indexed graph files', 'File trong đồ thị của module') }}: {{ featureGraph.totalFiles }} · {{ tr('Page', 'Trang') }} {{ featureGraph.filePage }}/{{ Math.max(1, Math.ceil(featureGraph.totalFiles / featureGraph.filePageSize)) }}</span>
                        <div class="flex gap-1"><button class="workspace-button" :disabled="featureGraph.filePage <= 1 || featureLoading" @click="loadFeature(featureGraph.filePage - 1)">{{ tr('Previous', 'Trước') }}</button><button class="workspace-button" :disabled="featureGraph.filePage * featureGraph.filePageSize >= featureGraph.totalFiles || featureLoading" @click="loadFeature(featureGraph.filePage + 1)">{{ tr('Next', 'Sau') }}</button></div>
                    </div>
                    <FeatureDependencyMap v-if="featureGraph" :files="featureFiles.files" :relationships="featureFiles.relationships" :focus-key="featureGraph.focusNodeKey" :total-relationships="featureGraph.totalRelationships" @select-focus="key => loadFeature(featureGraph?.filePage ?? 1, key)" @open-source="openSource" @open-relationship="openFileRelationship" />
                    <div v-if="featureGraph" class="mb-3 flex flex-wrap items-center justify-between gap-2 text-xs"><span>{{ tr('Direct relationships of selected file', 'Quan hệ trực tiếp của file đã chọn') }}: {{ featureGraph.totalRelationships }} · {{ tr('Page', 'Trang') }} {{ featureGraph.relationshipPage }}/{{ Math.max(1, Math.ceil(featureGraph.totalRelationships / featureGraph.relationshipPageSize)) }}</span><div class="flex gap-1"><button class="workspace-button" :disabled="featureGraph.relationshipPage <= 1 || featureLoading" @click="loadFeature(featureGraph.filePage, featureGraph.focusNodeKey ?? undefined, featureGraph.relationshipPage - 1)">{{ tr('Previous', 'Trước') }}</button><button class="workspace-button" :disabled="featureGraph.relationshipPage * featureGraph.relationshipPageSize >= featureGraph.totalRelationships || featureLoading" @click="loadFeature(featureGraph.filePage, featureGraph.focusNodeKey ?? undefined, featureGraph.relationshipPage + 1)">{{ tr('Next', 'Sau') }}</button></div></div>
                    <div class="grid gap-4 lg:grid-cols-2">
                        <section class="min-w-0"><h3 class="mb-2 font-semibold">{{ tr('Files on this page', 'Tệp trong trang này') }} ({{ featureFiles.files.length }})</h3>
                            <div class="max-h-[60vh] overflow-auto rounded border border-[var(--gf-border)]"><button v-for="file in featureFiles.files" :key="file.nodeKey" class="flex w-full gap-2 border-b border-[var(--gf-border)] p-2 text-left text-xs hover:bg-[var(--gf-surface-secondary)]" @click="openSource(file.filePath)"><span class="shrink-0 text-[var(--gf-text-muted)]">{{ file.nodeType }}</span><span class="min-w-0 break-all">{{ file.filePath }}</span></button></div>
                        </section>
                        <section class="min-w-0"><h3 class="mb-2 font-semibold">{{ tr('Direct relationships on this page', 'Quan hệ trực tiếp trong trang này') }} ({{ featureFiles.relationships.length }})</h3>
                            <div class="max-h-[60vh] overflow-auto rounded border border-[var(--gf-border)]"><button v-for="(item, i) in featureFiles.relationships" :key="i" class="block w-full border-b border-[var(--gf-border)] p-2 text-left text-xs hover:bg-[var(--gf-surface-secondary)]" @click="openFileRelationship(item.source.filePath, item.target.filePath)"><span class="block break-all font-medium">{{ item.source.filePath }}</span><span class="block text-[var(--gf-brand)]">→ {{ item.edge.relation }}</span><span class="block break-all">{{ item.target.filePath }}</span></button></div>
                        </section>
                    </div>
                </template>
            </div>
            <div v-else-if="studioMode === 'architecture' && !architectureMap" class="min-h-0 flex-1 overflow-auto p-4">
                <div class="mb-4"><h2 class="text-lg font-semibold">{{ tr('Explore project architecture', 'Khám phá kiến trúc dự án') }}</h2><p class="mt-1 text-xs text-[var(--gf-text-muted)]">{{ tr('Choose a module to inspect its files and dependencies. Groups are based on directories.', 'Chọn module để xem file và quan hệ. Các nhóm được xác định theo thư mục.') }}</p></div>
                <p v-if="codeIntel.architectureLoading.value" role="status">{{ tr('Loading…', 'Đang tải…') }}</p>
                <button v-else-if="codeIntel.architectureError.value || !architecture" class="workspace-button" @click="init">{{ tr('Analysis unavailable — retry or analyze this revision', 'Chưa có dữ liệu phân tích — thử lại hoặc phân tích revision') }}</button>
                <p v-else-if="!matchingModules.length" class="text-sm text-[var(--gf-text-muted)]">{{ moduleSearch ? tr('No matching modules', 'Không có module phù hợp') : tr('No indexed modules. Reanalyze this revision.', 'Chưa có module được lập chỉ mục. Hãy phân tích lại revision này.') }}</p>
                <div v-else class="grid gap-2 sm:grid-cols-2 xl:grid-cols-3">
                    <button v-for="m in matchingModules" :key="m.moduleKey" class="flex min-w-0 flex-col gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3 text-left hover:border-[var(--gf-brand)]" @click="selectModule(m.moduleKey)">
                        <span class="flex items-center gap-2 text-sm font-semibold"><i class="bi bi-folder2 text-[var(--gf-brand)]"/><span class="min-w-0 break-all">{{ m.label }}</span><i class="bi bi-chevron-right ml-auto"/></span>
                        <span class="break-all font-mono text-xs text-[var(--gf-text-muted)]">{{ m.moduleKey }}</span>
                        <span class="flex flex-wrap gap-3 text-xs text-[var(--gf-text-secondary)]"><span>{{ m.fileCount }} {{ tr('files','file') }}</span><span>{{ m.scriptCount }} scripts</span><span>{{ m.sceneCount }} scenes</span></span>
                    </button>
                </div>
            </div>
            <div v-if="studioMode === 'architecture' && architectureMap && !comparisonOpen && projection.isTruncated" class="px-3 py-1 text-xs text-[var(--gf-warning)]">{{ t('intelligence.codeIntelligence.architecture.truncated', { loaded: projection.nodes.length, total: projection.totalModules }) }}</div>
            <SplitPane
                v-if="studioMode === 'architecture' && architectureMap && !comparisonOpen && !featureOpen"
                :open="navigatorOpen && !focusMode && !inspectorFullscreen"
                preference="code-intelligence-navigator"
                :toolbar="false"
                :size="256"
                :primary-min="inspectorOpen ? 720 : 420"
                :label="t('intelligence.codeIntelligence.navigator')"
                @update:open="navigatorOpen = $event"
            >
                <template #side>
                    <aside class="flex h-full min-h-0 flex-col border-r border-[var(--gf-border)] bg-[var(--gf-surface)]">
                        <div class="border-b border-[var(--gf-border)] p-3">
                            <h2 class="text-xs font-semibold text-[var(--gf-text)]">{{ t('intelligence.codeIntelligence.navigator') }}</h2>
                            <p class="mt-0.5 text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.navigatorHint') }}</p>
                        </div>
                        <div class="min-h-0 flex-1 overflow-y-auto p-2">
                            <ul class="space-y-0.5">
                                <li v-for="node in moduleTree" :key="node.key">
                                    <button
                                        type="button"
                                        class="flex w-full items-center justify-between gap-2 rounded-md px-2 py-1.5 text-left text-xs transition hover:bg-[var(--gf-surface-secondary)]"
                                        :class="selectedModuleKey === node.key ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text)]'"
                                        :data-module-key="node.key"
                                        @click="selectModule(node.key)"
                                    >
                                        <span class="flex min-w-0 items-center gap-2">
                                            <i class="bi bi-folder2 text-xs text-[var(--gf-text-secondary)]" aria-hidden="true" />
                                            <span class="truncate font-mono text-[11px]">{{ node.key }}</span>
                                        </span>
                                        <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ node.fileCount }}</span>
                                    </button>
                                </li>
                            </ul>
                        </div>
                    </aside>
                </template>

                <SplitPane
                    :open="inspectorOpen"
                    :fullscreen="inspectorFullscreen"
                    :toolbar="false"
                    end
                    :size="460"
                    :min="320"
                    :max="760"
                    :primary-min="420"
                    preference="code-intelligence-inspector"
                    :label="t('intelligence.codeIntelligence.inspector')"
                    @update:open="inspectorOpen = $event"
                >
                    <div class="relative min-w-0 flex-1 overflow-hidden bg-[var(--gf-canvas)]">
                        <VueFlow
                            id="godforge-code-intelligence-canvas"
                            v-model:nodes="flowNodes"
                            v-model:edges="flowEdges"
                            :min-zoom="0.2"
                            :max-zoom="2.5"
                            :nodes-connectable="false"
                            :delete-key-code="null"
                            class="h-full w-full"
                            @node-click="({ node }) => selectModule(String(node.id))"
                            @edge-click="({ edge }) => openModuleEdge(String(edge.source), String(edge.target))"
                        >
                            <Background :variant="BackgroundVariant.Dots" :gap="20" :size="1.2" pattern-color="var(--gf-grid-line)" />
                            <template #node-relation="nodeProps">
                                <ArchitectureModuleNode :id="nodeProps.id" :data="nodeProps.data" />
                            </template>
                            <MiniMap
                                v-if="!focusMode"
                                pannable
                                zoomable
                                position="bottom-right"
                                class="!mb-16 !mr-3 !rounded-lg !border !border-[var(--gf-border-strong)] !bg-[var(--gf-surface)] !shadow-[var(--gf-shadow-sm)]"
                                node-color="var(--gf-brand)"
                                mask-color="color-mix(in srgb, var(--gf-bg) 65%, transparent)"
                            />
                        </VueFlow>

                        <!-- Layout controls -->
                        <div class="absolute left-3 top-3 flex items-center gap-1.5 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-1 shadow-[var(--gf-shadow-sm)]">
                            <button
                                v-for="option in (['LR', 'TB'] as ArchitectureLayoutMode[])"
                                :key="option"
                                type="button"
                                class="workspace-button min-h-6 px-2 py-0.5 font-mono text-[10px]"
                                :aria-pressed="layoutMode === option"
                                @click="layoutMode = option; rebuildFlowElements(); nextTick(() => fitView({ padding: 0.2, duration: 220 }))"
                            >
                                {{ option }}
                            </button>
                            <span class="h-4 w-px bg-[var(--gf-border)]" aria-hidden="true" />
                            <button type="button" class="gf-icon-btn h-6 w-6" :aria-label="t('intelligence.graph.toolFit')" :title="t('intelligence.graph.toolFit')" @click="fitView({ padding: 0.2, duration: 220 })">
                                <i class="bi bi-arrows-fullscreen text-[10px]" aria-hidden="true" />
                            </button>
                            <button type="button" class="gf-icon-btn h-6 w-6" :aria-label="t('intelligence.graph.toolResetLayout')" :title="t('intelligence.graph.toolResetLayout')" @click="selectedModuleKey = null; rebuildFlowElements(); nextTick(() => fitView({ padding: 0.2, duration: 220 }))">
                                <i class="bi bi-arrow-counterclockwise text-[10px]" aria-hidden="true" />
                            </button>
                        </div>

                        <div class="graph-zoom-cluster" role="group" :aria-label="t('intelligence.graph.toolNavigationGroup')">
                            <button type="button" class="gf-icon-btn" :aria-label="t('intelligence.graph.zoomOut')" @click="zoomOut({ duration: 150 })">
                                <i class="bi bi-dash-lg text-xs" aria-hidden="true" />
                            </button>
                            <button type="button" class="graph-zoom-value" :aria-label="t('intelligence.graph.zoomPreset')" @click="handleZoomPreset('fit')">
                                {{ Math.round((viewport?.zoom ?? 1) * 100) }}%
                            </button>
                            <button type="button" class="gf-icon-btn" :aria-label="t('intelligence.graph.zoomIn')" @click="zoomIn({ duration: 150 })">
                                <i class="bi bi-plus-lg text-xs" aria-hidden="true" />
                            </button>
                        </div>
                    </div>

                    <template #side>
                        <StudioInspector
                            :open="inspectorOpen"
                            :title="selectedModule?.label ?? selectedSymbol?.qualifiedName ?? t('intelligence.codeIntelligence.inspector')"
                            :subtitle="selectedModule?.moduleKey ?? selectedSymbol?.filePath ?? ''"
                            icon="bi-diagram-3"
                            :tabs="inspectorTabs"
                            :active-tab="inspectorTab"
                            :fullscreen="inspectorFullscreen"
                            @update:active-tab="inspectorTab = $event"
                            @toggle-fullscreen="inspectorFullscreen = !inspectorFullscreen"
                            @close="closeDetail"
                        >
                            <div class="space-y-4">
                                <!-- Module overview -->
                                <div v-if="selectedModule" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                                    <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                        {{ t('intelligence.codeIntelligence.architecture.moduleOverview') }}
                                    </h3>
                                    <dl class="mt-2 grid grid-cols-2 gap-1.5 text-xs">
                                        <div class="flex justify-between gap-2"><dt class="text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.files') }}</dt><dd class="font-mono font-semibold">{{ selectedModule.fileCount }}</dd></div>
                                        <div class="flex justify-between gap-2"><dt class="text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.scripts') }}</dt><dd class="font-mono font-semibold">{{ selectedModule.scriptCount }}</dd></div>
                                        <div class="flex justify-between gap-2"><dt class="text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.scenes') }}</dt><dd class="font-mono font-semibold">{{ selectedModule.sceneCount }}</dd></div>
                                        <div class="flex justify-between gap-2"><dt class="text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.symbols') }}</dt><dd class="font-mono font-semibold">{{ selectedModule.symbolCount }}</dd></div>
                                    </dl>
                                    <p class="mt-2 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                        {{ t('intelligence.codeIntelligence.architecture.detectionBasis') }}: {{ selectedModule.detectionBasis }}
                                    </p>
                                    <div class="mt-2 flex flex-wrap gap-1.5">
                                        <GfBadge tone="neutral">{{ t('intelligence.codeIntelligence.architecture.incoming', { count: moduleDegrees.get(selectedModule.moduleKey)?.incoming ?? 0 }) }}</GfBadge>
                                        <GfBadge tone="neutral">{{ t('intelligence.codeIntelligence.architecture.outgoing', { count: moduleDegrees.get(selectedModule.moduleKey)?.outgoing ?? 0 }) }}</GfBadge>
                                        <GfBadge v-if="moduleCycles.has(selectedModule.moduleKey)" tone="warning">
                                            {{ t('intelligence.codeIntelligence.architecture.inCycle') }}
                                        </GfBadge>
                                    </div>
                                </div>

                                <!-- Module edge drill-down: the file relationships behind an aggregated edge. -->
                                <div v-if="inspectorTab === 'module-edge' && codeIntel.moduleEvidence.value" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                                    <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                        {{ t('intelligence.codeIntelligence.moduleEdge.title') }}
                                    </h3>
                                    <p class="mt-1 font-mono text-[11px] text-[var(--gf-text)]">
                                        {{ codeIntel.moduleEvidence.value.sourceModuleKey }} → {{ codeIntel.moduleEvidence.value.targetModuleKey }}
                                    </p>
                                    <div class="mt-2 flex flex-wrap gap-1.5">
                                        <GfBadge tone="neutral">
                                            {{ tr('File pairs', 'Cặp file') }}: {{ codeIntel.moduleEvidence.value.totalFilePairs }}
                                        </GfBadge>
                                        <GfBadge tone="brand">
                                            {{ t('intelligence.codeIntelligence.moduleEdge.totalReferences', { count: codeIntel.moduleEvidence.value.totalReferenceCount }) }}
                                        </GfBadge>
                                    </div>
                                    <div class="mt-2 space-y-1 rounded border border-[var(--gf-border)] p-2 text-xs">
                                        <div v-for="kind in codeIntel.moduleEvidence.value.kindCounts" :key="kind.relationKind" class="flex justify-between gap-2"><span>{{ t(`intelligence.codeIntelligence.referenceKinds.${kind.relationKind}`, kind.relationKind) }}</span><strong>{{ kind.referenceCount }}</strong></div>
                                    </div>
                                    <div class="mt-2 flex flex-wrap items-center justify-between gap-1 text-xs"><span>{{ tr('Page', 'Trang') }} {{ codeIntel.moduleEvidence.value.page }}/{{ Math.max(1, Math.ceil(codeIntel.moduleEvidence.value.fileRelationshipCount / codeIntel.moduleEvidence.value.pageSize)) }}</span><div class="flex gap-1"><button class="workspace-button" :disabled="moduleEvidenceLoading || codeIntel.moduleEvidence.value.page <= 1" @click="changeModuleEvidencePage(codeIntel.moduleEvidence.value.page - 1)">{{ tr('Previous', 'Trước') }}</button><button class="workspace-button" :disabled="moduleEvidenceLoading || !codeIntel.moduleEvidence.value.isTruncated" @click="changeModuleEvidencePage(codeIntel.moduleEvidence.value.page + 1)">{{ tr('Next', 'Sau') }}</button></div></div>
                                    <ul class="mt-2 space-y-1">
                                        <li v-for="relationship in codeIntel.moduleEvidence.value.fileRelationships" :key="`${relationship.sourceFilePath}->${relationship.targetFilePath}:${relationship.relationKind}`">
                                            <button
                                                type="button"
                                                class="flex w-full flex-col items-start gap-0.5 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                                                @click="openFileRelationship(relationship.sourceFilePath, relationship.targetFilePath, relationship.relationKind, true)"
                                            >
                                                <span class="truncate font-mono text-[10px] text-[var(--gf-text)]">{{ relationship.sourceFilePath }}</span>
                                                <span class="truncate font-mono text-[10px] text-[var(--gf-text-muted)]">→ {{ relationship.targetFilePath }}</span>
                                                <span class="font-mono text-[10px] text-[var(--gf-text-muted)]">
                                                    {{ t(`intelligence.codeIntelligence.referenceKinds.${relationship.relationKind}`, relationship.relationKind) }} · {{ t('intelligence.codeIntelligence.moduleEdge.referenceCount', { count: relationship.referenceCount }) }}
                                                </span>
                                            </button>
                                        </li>
                                    </ul>
                                </div>

                                <!-- Relationship evidence -->
                                <CodeRelationshipInspector
                                    v-if="inspectorTab === 'evidence' && codeIntel.evidence.value"
                                    :evidence="codeIntel.evidence.value"
                                    :active-reference-id="activeReferenceId"
                                    @page="changeEvidencePage"
                                    @select-reference="openReference"
                                    @open-symbol="openSymbol"
                                    @open-source="(path, line) => openSource(path, line)"
                                />

                                <!-- Symbol detail -->
                                <div v-if="selectedSymbol" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                                    <h3 class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ selectedSymbol.qualifiedName }}</h3>
                                    <p class="mt-0.5 truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ selectedSymbol.filePath }}:{{ selectedSymbol.identifierRange.startLine }}</p>
                                    <div class="mt-2 flex flex-wrap gap-1.5">
                                        <GfBadge tone="neutral">{{ selectedSymbol.symbolKind }}</GfBadge>
                                        <GfBadge v-if="selectedSymbol.declaredType" tone="brand">{{ selectedSymbol.declaredType }}</GfBadge>
                                        <GfBadge v-if="selectedSymbol.moduleKey" tone="neutral">{{ selectedSymbol.moduleKey }}</GfBadge>
                                    </div>
                                    <p v-if="selectedSymbol.signature" class="mt-2 break-all font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ selectedSymbol.signature }}</p>
                                </div>

                                <!-- Call hierarchy -->
                                <CallHierarchyPanel
                                    v-if="inspectorTab === 'calls'"
                                    :hierarchy="codeIntel.callHierarchy.value"
                                    :depth="callDepth"
                                    @update:depth="callDepth = $event"
                                    @open-symbol="(node: CallHierarchyNode) => openSymbol({
                                        symbolId: node.symbolId,
                                        filePath: node.filePath,
                                        symbolKind: node.symbolKind,
                                        name: node.name,
                                        qualifiedName: node.qualifiedName,
                                        parentSymbolId: null,
                                        scopePath: node.qualifiedName,
                                        declaredType: node.declaredType,
                                        signature: null,
                                        declarationRange: node.identifierRange,
                                        identifierRange: node.identifierRange,
                                        moduleKey: node.moduleKey,
                                    })"
                                />

                                <!-- Variable usage -->
                                <VariableUsagePanel
                                    v-if="inspectorTab === 'variables'"
                                    :usage="codeIntel.variableUsage.value"
                                    @page="page => selectedSymbol && codeIntel.loadVariableUsage(selectedSymbol.symbolId, page)"
                                    @open-reference="openReference"
                                />

                                <!-- Source evidence (or authorized media preview for binary game assets) -->
                                <div>
                                    <h3 class="mb-1.5 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                        {{ t('intelligence.codeIntelligence.source.evidence') }}
                                    </h3>
                                    <AssetPreview
                                        v-if="sourceMediaPath && projectId"
                                        :project-id="projectId"
                                        :commit-sha="selectedCommit"
                                        :path="sourceMediaPath"
                                        compact
                                    />
                                    <CodeEvidenceViewer
                                        v-else
                                        class="h-[340px]"
                                        :file-path="sourcePanel.source?.path ?? ''"
                                        :commit-sha="sourcePanel.source?.commitSha ?? selectedCommit"
                                        :content="sourcePanel.source?.content ?? null"
                                        :loading="sourcePanel.loading"
                                        :error="sourcePanel.error"
                                        :highlights="evidenceHighlights"
                                        :focus-line="evidenceFocus ?? evidenceFocusLine"
                                        :caption="sourcePanel.source ? `${sourcePanel.source.path}:${evidenceFocus ?? 1}` : null"
                                    />
                                </div>

                                <!-- References of the selected symbol -->
                                <div v-if="codeIntel.references.value">
                                    <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                        {{ t('intelligence.codeIntelligence.references.title', { count: codeIntel.references.value.totalCount }) }}
                                    </h3>
                                    <ul class="mt-1.5 space-y-1">
                                        <li v-for="reference in codeIntel.references.value.references" :key="reference.referenceId">
                                            <button
                                                type="button"
                                                class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                                                @click="openReference(reference)"
                                            >
                                                <span class="truncate font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ reference.sourceFilePath }}</span>
                                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ reference.range.startLine }}</span>
                                            </button>
                                        </li>
                                    </ul>
                                    <div class="mt-2 flex items-center gap-2"><button class="workspace-button" :disabled="referencePage <= 1" @click="changeReferencePage(referencePage - 1)">‹</button><span class="text-xs">{{ referencePage }} / {{ Math.max(1, Math.ceil(codeIntel.references.value.totalCount / 200)) }}</span><button class="workspace-button" :disabled="referencePage * 200 >= codeIntel.references.value.totalCount" @click="changeReferencePage(referencePage + 1)">›</button></div>
                                    <p v-if="codeIntel.references.value.isTruncated" class="mt-1.5 text-[10px] text-[var(--gf-warning)]">
                                        {{ t('intelligence.codeIntelligence.references.truncated') }}
                                    </p>
                                </div>
                            </div>
                        </StudioInspector>
                    </template>
                </SplitPane>
            </SplitPane>

            <!-- Symbol search mode -->
            <div v-else-if="studioMode === 'symbols' && !comparisonOpen" class="flex min-h-0 flex-1 flex-col">
                <div class="flex shrink-0 flex-wrap items-center gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-4 py-2">
                    <input
                        v-model="codeIntel.symbolQuery.value"
                        type="search"
                        class="workspace-input mt-0 min-h-8 w-64 py-1 text-xs"
                        :placeholder="t('intelligence.codeIntelligence.symbols.searchPlaceholder')"
                        :aria-label="t('intelligence.codeIntelligence.symbols.searchPlaceholder')"
                        @keydown.enter.prevent="runSymbolSearch"
                    />
                    <select v-model="codeIntel.symbolKind.value" class="workspace-input mt-0 min-h-8 w-40 py-1 text-xs" :aria-label="t('intelligence.codeIntelligence.symbols.kindFilter')">
                        <option value="">{{ t('intelligence.codeIntelligence.symbols.allKinds') }}</option>
                        <option v-for="kind in symbolKindOptions" :key="kind" :value="kind">{{ kind }}</option>
                    </select>
                    <button type="button" class="workspace-button min-h-8 px-3 py-1 text-xs" @click="runSymbolSearch">
                        {{ t('intelligence.codeIntelligence.symbols.search') }}
                    </button>
                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.symbols.resultCount', { count: codeIntel.symbolTotal.value }) }}
                    </span>
                </div>

                <div class="flex items-center gap-2 border-b border-[var(--gf-border)] px-3 py-2"><button class="workspace-button" :disabled="codeIntel.symbolLoading.value || codeIntel.symbolPage.value <= 1" @click="codeIntel.searchSymbols(codeIntel.symbolPage.value - 1)">‹</button><span class="text-xs">{{ codeIntel.symbolPage.value }} / {{ Math.max(1, Math.ceil(codeIntel.symbolTotal.value / 50)) }}</span><button class="workspace-button" :disabled="codeIntel.symbolLoading.value || codeIntel.symbolPage.value * 50 >= codeIntel.symbolTotal.value" @click="codeIntel.searchSymbols(codeIntel.symbolPage.value + 1)">›</button></div>
                <div class="min-h-0 flex-1 overflow-y-auto p-3">
                    <ul v-if="codeIntel.symbolResults.value.length" class="space-y-1">
                        <li v-for="symbol in codeIntel.symbolResults.value" :key="symbol.symbolId">
                            <button
                                type="button"
                                class="flex w-full items-center justify-between gap-3 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2 text-left hover:border-[var(--gf-brand)]/60"
                                @click="openSymbol(symbol)"
                            >
                                <span class="min-w-0">
                                    <span class="block truncate font-mono text-xs font-semibold text-[var(--gf-text)]">{{ symbol.qualifiedName }}</span>
                                    <span class="block truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ symbol.filePath }}:{{ symbol.identifierRange.startLine }}</span>
                                </span>
                                <span class="flex shrink-0 items-center gap-1.5">
                                    <GfBadge tone="neutral">{{ symbol.symbolKind }}</GfBadge>
                                    <GfBadge v-if="symbol.moduleKey" tone="brand">{{ symbol.moduleKey }}</GfBadge>
                                </span>
                            </button>
                        </li>
                    </ul>
                    <GfEmptyState
                        v-else
                        :title="t('intelligence.codeIntelligence.symbols.emptyTitle')"
                        :description="t('intelligence.codeIntelligence.symbols.emptyDesc')"
                        icon="bi-search"
                    />
                </div>
            </div>

            <!-- Signal explorer mode -->
            <div v-else-if="studioMode === 'signals' && !comparisonOpen" class="flex min-h-0 flex-1 flex-col">
                <div class="flex shrink-0 flex-wrap items-center gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-4 py-2">
                    <span class="text-xs font-semibold text-[var(--gf-text)]">{{ t('intelligence.codeIntelligence.signals.title') }}</span>
                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.signals.signalCount', { count: codeIntel.signalTotal.value }) }}
                    </span>
                </div>
                <div class="flex flex-wrap items-center gap-2 border-b border-[var(--gf-border)] p-2 text-xs">
                    <form class="flex min-w-0 flex-1 gap-1" @submit.prevent="codeIntel.loadSignals(signalSearch, 1)"><input v-model="signalSearch" class="workspace-input mt-0 min-w-0 flex-1" :placeholder="tr('Search signals or paths', 'Tìm signal hoặc đường dẫn')" /><button class="workspace-button" type="submit">{{ tr('Search', 'Tìm') }}</button></form>
                    <span>{{ tr('Page', 'Trang') }} {{ codeIntel.signalPage.value }}/{{ Math.max(1, Math.ceil(codeIntel.signalTotal.value / codeIntel.signalPageSize.value)) }}</span>
                    <button class="workspace-button" :disabled="codeIntel.signalLoading.value || codeIntel.signalPage.value <= 1" @click="codeIntel.loadSignals(signalSearch, codeIntel.signalPage.value - 1)">{{ tr('Previous', 'Trước') }}</button>
                    <button class="workspace-button" :disabled="codeIntel.signalLoading.value || codeIntel.signalPage.value * codeIntel.signalPageSize.value >= codeIntel.signalTotal.value" @click="codeIntel.loadSignals(signalSearch, codeIntel.signalPage.value + 1)">{{ tr('Next', 'Sau') }}</button>
                </div>
                <div class="min-h-0 flex-1 overflow-y-auto p-3">
                    <button v-if="codeIntel.signalError.value" class="workspace-button" @click="codeIntel.loadSignals(signalSearch, codeIntel.signalPage.value)">{{ tr('Could not load. Retry', 'Tải thất bại. Thử lại') }}</button>
                    <SignalExplorerPanel v-else
                        :signals="codeIntel.signals.value" :loading="codeIntel.signalLoading.value"
                        @open-symbol="openSignalSymbol"
                        @open-reference="openReference"
                        @open-source="(path, line) => openSource(path, line)"
                    />
                </div>
            </div>

            <AiContextExportDialog
                v-model:open="exportDialogOpen"
                :project-id="projectId"
                :commit-sha="selectedCommit"
                :available-modules="availableModuleKeys"
                :available-revisions="revisions"
                :initial-scope="exportInitialScope"
                :initial-module-keys="exportInitialModuleKeys"
                :initial-file-paths="exportInitialFilePaths"
                :initial-symbol-ids="exportInitialSymbolIds"
            />
        </div>
    </ResourceState>
</template>

<style scoped>
.gf-comparison-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; min-height: 380px; flex: 0 0 min(58vh, 650px); }
@media (max-width: 800px) { .gf-comparison-grid { grid-template-columns: minmax(0, 1fr); grid-template-rows: repeat(2, minmax(280px, 1fr)); min-height: 600px; flex-basis: 600px; } }
</style>
