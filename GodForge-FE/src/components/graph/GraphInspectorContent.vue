<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphEdgeItem, GraphNodeItem, SceneDetail, ScriptSummary } from '@/api/intelligence.api';
import type { CodeSymbol } from '@/api/codeIntelligence.api';
import { classifyGraphNode } from '@/features/graph/graphLayout';
import { healthSeverityColorVar, normalizeSeverity } from '@/features/graph/nodeVisuals';
import { normalizeRelationKind } from '@/features/graph/relationLabels';
import type { GraphNodeDetail, GraphNodeHealth, GraphMode } from '@/features/graph/graphTypes';
import type { CachedSourceEntry } from '@/features/graph/useGraphSource';
import { formatEntityTypeLabel } from '@/i18n/labels';
import { isBinaryAssetPath, normalizeRepoPath } from '@/utils/codeTokenizer';
import { isPreviewableMediaPath } from '@/api/media.api';
import GfBadge from '@/components/ui/GfBadge.vue';
import StudioCodeViewer, { type CodeViewerTab } from '@/components/studio/StudioCodeViewer.vue';
import AssetPreview from '@/components/media/AssetPreview.vue';

const props = defineProps<{
    projectId?: string;
    selectedNode: GraphNodeItem | null;
    inspectorTab: string;
    selectedCommit: string;
    currentBranch: string | null;
    currentSource: CachedSourceEntry | null;
    sourceLoading: boolean;
    sourceError: string | null;
    codeTabs: CodeViewerTab[];
    activeCodeTabId: string | null;
    inspectorFullscreen: boolean;
    scriptMeta: ScriptSummary | null;
    sceneDetail: SceneDetail | null;
    nodeDetail: GraphNodeDetail | null;
    nodeSymbols?: CodeSymbol[];
    symbolsLoading?: boolean;
    highlightLine?: number | null;
    impactMode: boolean;
    graphMode: GraphMode;
    nodeHealth: GraphNodeHealth | null;
    highlightDirection: 'none' | 'outbound' | 'inbound';
    selectedInbound: GraphEdgeItem[];
    selectedOutbound: GraphEdgeItem[];
    visibleRawNodes: GraphNodeItem[];
    isEdgeMissing: (edge: GraphEdgeItem) => boolean;
}>();

const emit = defineEmits<{
    (e: 'select-code-tab', tabId: string): void;
    (e: 'close-code-tab', tabId: string): void;
    (e: 'close-other-code-tabs', keepId: string): void;
    (e: 'toggle-fullscreen'): void;
    (e: 'toggle-impact', node: GraphNodeItem): void;
    (e: 'focus-node-mode', node: GraphNodeItem): void;
    (e: 'find-paths', node: GraphNodeItem): void;
    (e: 'set-highlight', direction: 'none' | 'outbound' | 'inbound'): void;
    (e: 'copy-path', node: GraphNodeItem): void;
    (e: 'open-repo', node: GraphNodeItem): void;
    (e: 'open-assets'): void;
    (e: 'open-scenes'): void;
    (e: 'select-node', node: GraphNodeItem, center: boolean, preferCode: boolean): void;
    (e: 'inspect-edge', edge: GraphEdgeItem): void;
    (e: 'open-scene-script', path: string): void;
    (e: 'jump-to-symbol', line: number | null): void;
}>();

const { t } = useI18n();

const metadataRows = computed(() => {
    const detail = props.nodeDetail;
    const script = props.scriptMeta;
    const scene = props.sceneDetail?.scene;
    if (!detail && !script && !scene) return [];

    const rows: { label: string; value: string | null }[] = [];
    const push = (label: string, value: number | string | null | undefined) => {
        if (value === null || value === undefined) return;
        rows.push({ label, value: String(value) });
    };

    push(t('intelligence.graph.nodeMeta.methods'), detail?.publicMethodCount ?? script?.publicMethodCount);
    push(t('intelligence.graph.nodeMeta.signals'), detail?.signalCount ?? script?.signalCount);
    push(t('intelligence.graph.nodeMeta.exportedProperties'), detail?.exportedPropertyCount ?? script?.exportedPropertyCount);
    push(t('intelligence.graph.nodeMeta.sceneNodes'), detail?.sceneNodeCount ?? scene?.nodeCount);
    push(t('intelligence.graph.nodeMeta.sceneConnections'), detail?.sceneConnectionCount ?? scene?.connectionCount);
    push(t('intelligence.graph.nodeMeta.assetSize'), detail?.assetSizeBytes);
    push(t('intelligence.graph.nodeMeta.assetType'), detail?.assetType);
    push(t('intelligence.graph.nodeMeta.lineCount'), detail?.lineCount ?? script?.lineCount);

    return rows;
});

const extendsType = computed<string | null>(() => {
    const value = props.nodeDetail?.extendsType ?? props.scriptMeta?.extendsType ?? null;
    return value && value.trim().length > 0 ? value : null;
});

const healthRows = computed(() => props.nodeHealth?.findings ?? []);
const healthSeverity = computed(() => normalizeSeverity(props.nodeHealth?.severity));

const selectedMediaPath = computed(() => {
    if (!props.selectedNode || props.selectedNode.isMissing || !props.projectId || !props.selectedCommit) return null;
    const candidate = normalizeRepoPath(props.selectedNode.filePath || props.selectedNode.nodeKey);
    return isPreviewableMediaPath(candidate) ? candidate : null;
});

const displayedSymbols = computed(() => {
    if (props.nodeSymbols && props.nodeSymbols.length > 0) {
        return props.nodeSymbols.map(s => ({
            id: s.symbolId,
            name: s.qualifiedName || s.name,
            kind: s.symbolKind,
            signature: s.signature,
            line: s.identifierRange?.startLine ?? s.declarationRange?.startLine ?? null,
        }));
    }
    return (props.scriptMeta?.symbols ?? []).map((s, idx) => ({
        id: `script-sym-${idx}`,
        name: s.name,
        kind: s.symbolType,
        signature: s.signature ?? null,
        line: s.lineNumber ?? null,
    }));
});

function relationTone(edge: GraphEdgeItem): 'danger' | 'warning' | 'neutral' | 'brand' {
    if (props.isEdgeMissing(edge)) return 'danger';
    const kind = normalizeRelationKind(edge.relation);
    if (kind === 'extends') return 'brand';
    if (kind === 'load') return 'warning';
    return 'neutral';
}
</script>

<template>
    <div v-if="!selectedNode" class="flex flex-1 flex-col items-center justify-center px-4 py-10 text-center">
        <span class="flex h-10 w-10 items-center justify-center rounded-lg bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]">
            <i class="bi bi-cursor text-lg" aria-hidden="true" />
        </span>
        <p class="mt-3 text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.graph.inspectorEmptyTitle') }}</p>
        <p class="mt-1 text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.graph.inspectorEmptyBody') }}</p>
    </div>

    <!-- Source Code / Media Preview Tab -->
    <template v-else-if="inspectorTab === 'code'">
        <div v-if="selectedMediaPath && projectId" class="min-w-0 p-1">
            <AssetPreview
                :project-id="projectId"
                :commit-sha="selectedCommit"
                :path="selectedMediaPath"
                compact
            />
        </div>
        <div v-else class="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden">
            <StudioCodeViewer
                :file-path="currentSource?.path || normalizeRepoPath(selectedNode.filePath || selectedNode.nodeKey)"
                :commit-sha="currentSource?.commitSha || selectedCommit"
                :branch="currentBranch"
                :content="currentSource?.content ?? null"
                :size-bytes="currentSource?.sizeBytes ?? null"
                :loading="sourceLoading"
                :error="sourceError"
                :tabs="codeTabs"
                :active-tab-id="activeCodeTabId"
                expandable
                :expanded="inspectorFullscreen"
                :highlight-line="highlightLine ?? null"
                @select-tab="emit('select-code-tab', $event)"
                @close-tab="emit('close-code-tab', $event)"
                @close-other-tabs="emit('close-other-code-tabs', $event)"
                @toggle-expand="emit('toggle-fullscreen')"
            />
        </div>
    </template>

    <!-- Overview Tab -->
    <template v-else-if="inspectorTab === 'overview'">
        <div class="space-y-4">
            <div class="flex flex-wrap items-center gap-1.5">
                <GfBadge tone="brand">{{ formatEntityTypeLabel(classifyGraphNode(selectedNode)) }}</GfBadge>
                <GfBadge v-if="selectedNode.isMissing" tone="danger">{{ t('intelligence.graph.missingBadge') }}</GfBadge>
                <GfBadge v-if="selectedNode.inCycle" tone="warning">{{ t('intelligence.graph.inCycleBadge') }}</GfBadge>
                <GfBadge v-if="healthRows.length > 0" :tone="healthSeverity === 'critical' ? 'danger' : healthSeverity === 'warning' ? 'warning' : 'brand'">
                    {{ t('intelligence.graph.healthMode.findingCount', { count: healthRows.length }) }}
                </GfBadge>
            </div>

            <div v-if="selectedNode.isMissing" class="rounded-lg border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]">
                {{ t('intelligence.graph.missingExplainer', { sha: selectedCommit.slice(0, 8) }) }}
            </div>

            <AssetPreview
                v-else-if="selectedMediaPath && projectId"
                :project-id="projectId"
                :commit-sha="selectedCommit"
                :path="selectedMediaPath"
                compact
            />

            <div v-else-if="isBinaryAssetPath(selectedNode.filePath || selectedNode.nodeKey)" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-secondary)]">
                {{ t('intelligence.graph.binaryExplainer') }}
            </div>

            <dl class="space-y-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs">
                <div class="flex justify-between gap-2">
                    <dt class="text-[var(--gf-text-muted)]">{{ t('intelligence.graph.inDegree') }}</dt>
                    <dd class="font-mono font-semibold">{{ selectedNode.inDegree }}</dd>
                </div>
                <div class="flex justify-between gap-2">
                    <dt class="text-[var(--gf-text-muted)]">{{ t('intelligence.graph.outDegree') }}</dt>
                    <dd class="font-mono font-semibold">{{ selectedNode.outDegree }}</dd>
                </div>
                <div v-if="extendsType" class="flex justify-between gap-2 border-t border-[var(--gf-border)] pt-2">
                    <dt class="text-[var(--gf-text-muted)]">{{ $t('intelligence.graph.nodeMeta.extendsType') }}</dt>
                    <dd class="font-mono">{{ extendsType }}</dd>
                </div>
            </dl>

            <div v-if="metadataRows.length" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                <dl class="space-y-1.5 text-xs">
                    <div v-for="row in metadataRows" :key="row.label" class="flex justify-between gap-2">
                        <dt class="text-[var(--gf-text-muted)]">{{ row.label }}</dt>
                        <dd class="font-mono font-semibold">{{ row.value }}</dd>
                    </div>
                </dl>
            </div>

            <div class="space-y-2">
                <div class="grid grid-cols-2 gap-2">
                    <button type="button" class="gf-btn-primary text-xs" @click="emit('focus-node-mode', selectedNode)">
                        <i class="bi bi-bullseye text-xs" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.modes.focus') }}</span>
                    </button>
                    <button type="button" class="workspace-button text-xs" @click="emit('toggle-impact', selectedNode)">
                        <i class="bi bi-activity text-xs" aria-hidden="true" />
                        <span>{{ impactMode ? t('intelligence.graph.exitImpact') : t('intelligence.graph.enterImpact') }}</span>
                    </button>
                </div>
                <div class="grid grid-cols-2 gap-2">
                    <button type="button" class="workspace-button text-xs" :aria-pressed="highlightDirection === 'outbound'" @click="emit('set-highlight', highlightDirection === 'outbound' ? 'none' : 'outbound')">
                        {{ t('intelligence.graph.showDependencies') }}
                    </button>
                    <button type="button" class="workspace-button text-xs" :aria-pressed="highlightDirection === 'inbound'" @click="emit('set-highlight', highlightDirection === 'inbound' ? 'none' : 'inbound')">
                        {{ t('intelligence.graph.showDependents') }}
                    </button>
                </div>
                <div class="flex flex-wrap gap-2 pt-1">
                    <button type="button" class="workspace-button flex-1 text-xs" @click="emit('find-paths', selectedNode)">
                        <i class="bi bi-signpost-split text-xs" aria-hidden="true" /> {{ t('intelligence.paths.title') }}
                    </button>
                    <button type="button" class="workspace-button flex-1 text-xs" @click="emit('copy-path', selectedNode)">
                        <i class="bi bi-clipboard text-xs" aria-hidden="true" /> {{ t('intelligence.graph.copyPath') }}
                    </button>
                    <button v-if="!selectedNode.isMissing" type="button" class="workspace-button w-full text-xs" @click="emit('open-repo', selectedNode)">
                        <i class="bi bi-git text-xs" aria-hidden="true" /> {{ t('intelligence.graph.openInRepo') }}
                    </button>
                    <button v-if="isBinaryAssetPath(selectedNode.filePath || selectedNode.nodeKey)" type="button" class="workspace-button w-full text-xs" @click="emit('open-assets')">
                        <i class="bi bi-images text-xs" aria-hidden="true" /> {{ t('intelligence.graph.openInAssetExplorer') }}
                    </button>
                </div>
            </div>
        </div>
    </template>

    <!-- Dependencies Tab -->
    <template v-else-if="inspectorTab === 'dependencies'">
        <div class="space-y-4">
            <div>
                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.graph.inboundRefs', { count: selectedInbound.length }) }}
                </h3>
                <ul v-if="selectedInbound.length" class="mt-2 space-y-1">
                    <li v-for="(edge, idx) in selectedInbound" :key="`in-${idx}`" class="flex items-center gap-1">
                        <button
                            type="button"
                            class="flex min-w-0 flex-1 items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-1.5 text-left font-mono text-[11px] transition hover:border-[var(--gf-brand)]"
                            @click="(() => { const found = visibleRawNodes.find(n => n.nodeKey === edge.sourceNodeKey); if (found) emit('select-node', found, true, true); })()"
                        >
                            <span class="truncate">{{ edge.sourceNodeKey }}</span>
                            <GfBadge :tone="relationTone(edge)">{{ t(`intelligence.graph.relations.${normalizeRelationKind(edge.relation)}`) }}</GfBadge>
                        </button>
                        <button
                            type="button"
                            class="gf-icon-btn !h-7 !w-7 shrink-0 border border-[var(--gf-border)]"
                            :title="t('intelligence.graph.inspectRelationshipEvidence')"
                            @click="emit('inspect-edge', edge)"
                        >
                            <i class="bi bi-search text-[11px]" aria-hidden="true" />
                        </button>
                    </li>
                </ul>
                <p v-else class="mt-1.5 text-xs text-[var(--gf-text-muted)]">—</p>
            </div>

            <div>
                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.graph.outboundRefs', { count: selectedOutbound.length }) }}
                </h3>
                <ul v-if="selectedOutbound.length" class="mt-2 space-y-1">
                    <li v-for="(edge, idx) in selectedOutbound" :key="`out-${idx}`" class="flex items-center gap-1">
                        <button
                            type="button"
                            class="flex min-w-0 flex-1 items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-1.5 text-left font-mono text-[11px] transition hover:border-[var(--gf-brand)]"
                            @click="(() => { const found = visibleRawNodes.find(n => n.nodeKey === edge.targetNodeKey); if (found) emit('select-node', found, true, true); })()"
                        >
                            <span class="truncate">{{ edge.targetNodeKey }}</span>
                            <GfBadge :tone="relationTone(edge)">{{ t(`intelligence.graph.relations.${normalizeRelationKind(edge.relation)}`) }}</GfBadge>
                        </button>
                        <button
                            type="button"
                            class="gf-icon-btn !h-7 !w-7 shrink-0 border border-[var(--gf-border)]"
                            :title="t('intelligence.graph.inspectRelationshipEvidence')"
                            @click="emit('inspect-edge', edge)"
                        >
                            <i class="bi bi-search text-[11px]" aria-hidden="true" />
                        </button>
                    </li>
                </ul>
                <p v-else class="mt-1.5 text-xs text-[var(--gf-text-muted)]">—</p>
            </div>
        </div>
    </template>

    <!-- Symbols Tab (Contextual for Scripts) -->
    <template v-else-if="inspectorTab === 'symbols'">
        <div class="space-y-2">
            <div v-if="symbolsLoading" class="space-y-2" role="status">
                <div class="h-7 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
                <div class="h-7 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            </div>
            <ul v-else-if="displayedSymbols.length" class="space-y-1">
                <li v-for="sym in displayedSymbols" :key="sym.id">
                    <button
                        type="button"
                        class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-1.5 text-left transition hover:border-[var(--gf-brand)]"
                        @click="emit('jump-to-symbol', sym.line)"
                    >
                        <div class="min-w-0 flex-1">
                            <p class="truncate font-mono text-xs font-medium text-[var(--gf-text)]">{{ sym.name }}</p>
                            <p v-if="sym.signature" class="truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ sym.signature }}</p>
                        </div>
                        <div class="flex shrink-0 items-center gap-1.5">
                            <GfBadge tone="neutral">{{ sym.kind }}</GfBadge>
                            <span v-if="sym.line" class="font-mono text-[10px] text-[var(--gf-text-muted)]">L{{ sym.line }}</span>
                        </div>
                    </button>
                </li>
            </ul>
            <p v-else class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-muted)]">
                {{ t('intelligence.codeIntelligence.symbols.emptyTitle') }}
            </p>
        </div>
    </template>

    <!-- Scene Tree Tab (Contextual for Scenes) -->
    <template v-else-if="inspectorTab === 'scene'">
        <div v-if="sceneDetail" class="space-y-4 text-xs">
            <ul class="space-y-1 font-mono">
                <li v-for="sn in sceneDetail.nodes" :key="sn.id" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-canvas)] px-2 py-1" :style="{ paddingLeft: `${sn.depth * 14 + 8}px` }">
                    <span class="truncate">
                        <strong class="text-[var(--gf-text)]">{{ sn.nodeName }}</strong>
                        <span class="ml-1.5 text-[10px] text-[var(--gf-text-muted)]">{{ sn.nodeType }}</span>
                    </span>
                    <button
                        v-if="sn.scriptPath"
                        type="button"
                        class="shrink-0 rounded bg-[var(--gf-node-script-soft)] px-1.5 py-0.5 text-[10px] font-medium text-[var(--gf-node-script)] hover:underline"
                        @click="emit('open-scene-script', sn.scriptPath!)"
                    >
                        {{ sn.scriptPath.split('/').pop() }}
                    </button>
                </li>
            </ul>
            <div v-if="sceneDetail.connections.length">
                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.signalConnections') }}</h3>
                <ul class="mt-1.5 space-y-1 font-mono text-[11px]">
                    <li v-for="c in sceneDetail.connections" :key="c.id" class="rounded bg-[var(--gf-canvas)] px-2 py-1">
                        <span class="text-[var(--gf-brand)]">{{ c.fromNodePath }}</span>.{{ c.signalName }} → {{ c.toNodePath }}.{{ c.methodName }}()
                    </li>
                </ul>
            </div>
            <button type="button" class="workspace-button w-full text-xs" @click="emit('open-scenes')">
                {{ t('intelligence.graph.openInSceneExplorer') }}
            </button>
        </div>
        <p v-else class="text-xs text-[var(--gf-text-muted)]">…</p>
    </template>

    <!-- Findings Tab (Contextual when node has findings or Health Mode active) -->
    <template v-else-if="inspectorTab === 'findings'">
        <div class="space-y-2">
            <ul v-if="healthRows.length" class="space-y-2">
                <li
                    v-for="finding in healthRows"
                    :key="finding.id"
                    class="rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2 text-xs"
                >
                    <div class="mb-1 flex items-center gap-1.5">
                        <span
                            class="h-2 w-2 shrink-0 rounded-full"
                            :style="{ backgroundColor: healthSeverityColorVar(normalizeSeverity(finding.severity)) }"
                            aria-hidden="true"
                        />
                        <span class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ finding.ruleCode }}</span>
                        <GfBadge :tone="normalizeSeverity(finding.severity) === 'critical' ? 'danger' : normalizeSeverity(finding.severity) === 'warning' ? 'warning' : 'neutral'">
                            {{ t(`intelligence.graph.healthMode.severity${normalizeSeverity(finding.severity).charAt(0).toUpperCase()}${normalizeSeverity(finding.severity).slice(1)}`) }}
                        </GfBadge>
                    </div>
                    <p class="text-[var(--gf-text-secondary)]">{{ finding.message }}</p>
                    <p v-if="finding.nodePath" class="mt-1 truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ finding.nodePath }}</p>
                </li>
            </ul>
            <p v-else class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-muted)]">
                {{ t('intelligence.graph.healthMode.noNodeFindings') }}
            </p>
        </div>
    </template>
</template>
