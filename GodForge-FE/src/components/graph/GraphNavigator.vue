<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphNodeItem, HealthFindingItem } from '@/api/intelligence.api';
import { classifyGraphNode, nodeIconClass, nodeAccentColorVar } from '@/features/graph/graphLayout';
import { groupHealthFindingsByPath, normalizeSeverity } from '@/features/graph/nodeVisuals';
import type { GraphMode } from '@/features/graph/graphTypes';

const props = defineProps<{
    nodes: GraphNodeItem[];
    selectedNode: GraphNodeItem | null;
    activeModuleKey: string | null;
    graphMode: GraphMode;
    moduleKeys: string[];
    moduleBuckets: Map<string, string[]>;
    healthFindings: HealthFindingItem[];
    totalMatchingNodes?: number;
}>();

const emit = defineEmits<{
    (e: 'select-node', node: GraphNodeItem): void;
    (e: 'focus-module', moduleKey: string): void;
    (e: 'clear-module'): void;
}>();

const search = defineModel<string>('search', { required: true });

const { t } = useI18n();
const isHealthMode = computed(() => props.graphMode === 'health');

/** Modules expanded in the navigator tree (lazy child expansion). */
const expandedTreeModules = ref<Set<string>>(new Set());

watch(
    () => [props.moduleKeys, props.activeModuleKey] as const,
    ([keys, activeMod]) => {
        // Keep the active module expanded; on small projects (<= 6 modules), expand them by default
        if (activeMod && !expandedTreeModules.value.has(activeMod)) {
            const next = new Set(expandedTreeModules.value);
            next.add(activeMod);
            expandedTreeModules.value = next;
        } else if (expandedTreeModules.value.size === 0 && keys.length > 0 && keys.length <= 6) {
            expandedTreeModules.value = new Set(keys);
        }
    },
    { immediate: true },
);

const nodeByKey = computed(() => new Map(props.nodes.map(n => [n.nodeKey, n])));

const nodeSeverity = computed(() => {
    const result = new Map<string, string>();
    if (!isHealthMode.value || props.healthFindings.length === 0) return result;
    const grouped = groupHealthFindingsByPath(props.healthFindings);
    for (const node of props.nodes) {
        const path = (node.filePath || node.nodeKey).replace(/^res:\/\//i, '').replace(/^\/+/, '');
        const findings = grouped.get(path);
        if (!findings?.length) continue;
        let worst = 'none';
        for (const f of findings) {
            const sev = normalizeSeverity(f.severity);
            if (sev === 'critical') { worst = 'critical'; break; }
            if (sev === 'warning') worst = 'warning';
            else if (sev === 'info' && worst === 'none') worst = 'info';
        }
        result.set(node.nodeKey, worst);
    }
    return result;
});

function severityColor(severity: string | undefined): string {
    switch (severity) {
        case 'critical': return 'var(--gf-danger)';
        case 'warning': return 'var(--gf-warning)';
        case 'info': return 'var(--gf-brand)';
        default: return 'transparent';
    }
}

type TreeRow =
    | { kind: 'module'; key: string; moduleKey: string; count: number; expanded: boolean }
    | { kind: 'file'; key: string; moduleKey: string; node: GraphNodeItem };

const queryLower = computed(() => search.value.trim().toLowerCase());

/** Flattened visible rows for deterministic O(1) virtualized scrolling. */
const treeRows = computed<TreeRow[]>(() => {
    const q = queryLower.value;
    const rows: TreeRow[] = [];

    for (const moduleKey of props.moduleKeys) {
        const bucketKeys = props.moduleBuckets.get(moduleKey) ?? [];
        const matchedNodes: GraphNodeItem[] = [];

        for (const nk of bucketKeys) {
            const node = nodeByKey.value.get(nk);
            if (!node) continue;
            if (q) {
                const hay = `${node.label} ${node.filePath} ${moduleKey}`.toLowerCase();
                if (!hay.includes(q)) continue;
            }
            matchedNodes.push(node);
        }

        if (q && matchedNodes.length === 0 && !moduleKey.toLowerCase().includes(q)) {
            continue;
        }

        const isExpanded = q.length > 0 || expandedTreeModules.value.has(moduleKey);
        rows.push({
            kind: 'module',
            key: `mod:${moduleKey}`,
            moduleKey,
            count: matchedNodes.length,
            expanded: isExpanded,
        });

        if (isExpanded) {
            for (const node of matchedNodes) {
                rows.push({
                    kind: 'file',
                    key: `file:${node.nodeKey}`,
                    moduleKey,
                    node,
                });
            }
        }
    }

    return rows;
});

const matchingFileCount = computed(() => {
    if (!queryLower.value) return props.totalMatchingNodes ?? props.nodes.length;
    let count = 0;
    for (const r of treeRows.value) {
        if (r.kind === 'file') count++;
    }
    return count;
});

function toggleModuleExpanded(moduleKey: string) {
    const next = new Set(expandedTreeModules.value);
    if (next.has(moduleKey)) next.delete(moduleKey);
    else next.add(moduleKey);
    expandedTreeModules.value = next;
}

function handleModuleClick(moduleKey: string) {
    // Clicking a module both focuses/loads it on the canvas AND ensures its files are expanded
    if (!expandedTreeModules.value.has(moduleKey)) {
        const next = new Set(expandedTreeModules.value);
        next.add(moduleKey);
        expandedTreeModules.value = next;
    }
    emit('focus-module', moduleKey);
}

function expandAll() {
    expandedTreeModules.value = new Set(props.moduleKeys);
}

function collapseAll() {
    expandedTreeModules.value = new Set();
}

// Lightweight virtualization for large repositories (>100 rows)
const ROW_HEIGHT = 30;
const OVERSCAN = 10;
const listRef = ref<HTMLElement | null>(null);
const scrollTop = ref(0);
const containerHeight = ref(480);

function onScroll() {
    if (listRef.value) scrollTop.value = listRef.value.scrollTop;
}

let resizeObserver: ResizeObserver | null = null;
onMounted(() => {
    if (listRef.value) {
        containerHeight.value = listRef.value.clientHeight || 480;
        if (typeof ResizeObserver !== 'undefined') {
            resizeObserver = new ResizeObserver(() => {
                if (listRef.value) containerHeight.value = listRef.value.clientHeight || 480;
            });
            resizeObserver.observe(listRef.value);
        }
    }
});

onUnmounted(() => {
    resizeObserver?.disconnect();
    resizeObserver = null;
});

const useVirtual = computed(() => treeRows.value.length > 80);

const virtualSlice = computed(() => {
    const rows = treeRows.value;
    if (!useVirtual.value) {
        return { items: rows, topSpacer: 0, bottomSpacer: 0 };
    }
    const startIdx = Math.max(0, Math.floor(scrollTop.value / ROW_HEIGHT) - OVERSCAN);
    const visibleCount = Math.ceil(containerHeight.value / ROW_HEIGHT) + OVERSCAN * 2;
    const endIdx = Math.min(rows.length, startIdx + visibleCount);
    return {
        items: rows.slice(startIdx, endIdx),
        topSpacer: startIdx * ROW_HEIGHT,
        bottomSpacer: Math.max(0, (rows.length - endIdx) * ROW_HEIGHT),
    };
});
</script>

<template>
    <aside
        :aria-label="t('intelligence.graph.navigatorTitle')"
        class="flex h-full min-h-0 flex-col border-r border-[var(--gf-border)] bg-[var(--gf-surface)]"
        data-testid="graph-navigator"
    >
        <!-- Compact Header + Search + Tree Controls (no duplicate filters!) -->
        <div class="shrink-0 space-y-2 border-b border-[var(--gf-border)] p-2.5">
            <div class="flex items-center justify-between gap-1.5">
                <div class="flex min-w-0 items-center gap-1.5">
                    <span class="truncate text-xs font-semibold text-[var(--gf-text)]">
                        {{ t('intelligence.graph.navigatorTitle') }}
                    </span>
                    <span class="rounded bg-[var(--gf-surface-secondary)] px-1.5 py-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]" data-testid="navigator-result-count">
                        {{ matchingFileCount }}
                    </span>
                </div>
                <div class="flex shrink-0 items-center gap-0.5">
                    <button
                        type="button"
                        class="gf-icon-btn !h-6 !w-6"
                        :title="t('intelligence.graph.moduleExpandAll')"
                        :aria-label="t('intelligence.graph.moduleExpandAll')"
                        @click="expandAll"
                    >
                        <i class="bi bi-arrows-expand text-[11px]" aria-hidden="true" />
                    </button>
                    <button
                        type="button"
                        class="gf-icon-btn !h-6 !w-6"
                        :title="t('intelligence.graph.moduleCollapseAll')"
                        :aria-label="t('intelligence.graph.moduleCollapseAll')"
                        @click="collapseAll"
                    >
                        <i class="bi bi-arrows-collapse text-[11px]" aria-hidden="true" />
                    </button>
                </div>
            </div>

            <div class="relative">
                <i class="bi bi-search pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-[11px] text-[var(--gf-text-muted)]" aria-hidden="true" />
                <input
                    v-model="search"
                    type="search"
                    :placeholder="t('intelligence.graph.searchPlaceholder')"
                    :aria-label="t('intelligence.graph.searchPlaceholder')"
                    class="workspace-input mt-0 min-h-7 py-1 pl-7 pr-2 text-xs"
                    data-testid="navigator-search-input"
                />
            </div>

            <!-- Active module scope quick return -->
            <button
                v-if="activeModuleKey"
                type="button"
                class="flex w-full items-center justify-between gap-1.5 rounded-md border border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] px-2 py-1 text-left text-[11px] font-medium text-[var(--gf-brand)] transition hover:bg-[var(--gf-brand)]/15"
                @click="emit('clear-module')"
            >
                <span class="flex min-w-0 items-center gap-1.5">
                    <i class="bi bi-arrow-left text-[10px]" aria-hidden="true" />
                    <span class="truncate">{{ t('intelligence.graph.allModulesOverview') }}</span>
                </span>
            </button>

            <!-- Compact Health Mode indicator when active -->
            <div
                v-if="isHealthMode"
                class="flex items-center justify-between gap-2 rounded border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1 text-[11px] text-[var(--gf-text-secondary)]"
                data-health-chip="true"
            >
                <span class="inline-flex items-center gap-1.5">
                    <i class="bi bi-heart-pulse text-[var(--gf-warning)]" aria-hidden="true" />
                    <span>{{ t('intelligence.graph.healthMode.findingCount', { count: healthFindings.length }) }}</span>
                </span>
            </div>
        </div>

        <!-- Unified Virtualized Module & File Hierarchy -->
        <div
            ref="listRef"
            class="min-h-0 flex-1 overflow-y-auto overscroll-contain p-1.5"
            @scroll.passive="onScroll"
        >
            <div v-if="virtualSlice.topSpacer > 0" :style="{ height: `${virtualSlice.topSpacer}px` }" aria-hidden="true" />

            <div
                v-for="row in virtualSlice.items"
                :key="row.key"
                class="h-[30px]"
            >
                <!-- Module row -->
                <div
                    v-if="row.kind === 'module'"
                    class="flex h-full items-center gap-0.5 rounded-md pr-1.5 transition"
                    :class="activeModuleKey === row.moduleKey
                        ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'
                        : 'text-[var(--gf-text)] hover:bg-[var(--gf-surface-secondary)]'"
                >
                    <button
                        type="button"
                        class="inline-flex h-6 w-5 shrink-0 items-center justify-center rounded text-[var(--gf-text-muted)] hover:text-[var(--gf-text)]"
                        :aria-expanded="row.expanded"
                        :aria-label="row.expanded ? t('intelligence.graph.moduleCollapse') : t('intelligence.graph.moduleExpand')"
                        :data-module-toggle="row.moduleKey"
                        @click.stop="toggleModuleExpanded(row.moduleKey)"
                    >
                        <i class="bi text-[10px]" :class="row.expanded ? 'bi-chevron-down' : 'bi-chevron-right'" aria-hidden="true" />
                    </button>
                    <button
                        type="button"
                        class="flex min-w-0 flex-1 items-center justify-between gap-1.5 py-1 text-left text-xs"
                        :aria-expanded="row.expanded"
                        :data-module-key="row.moduleKey"
                        :title="t('intelligence.graph.clickToExploreModule', { name: row.moduleKey })"
                        @click="handleModuleClick(row.moduleKey)"
                    >
                        <span class="flex min-w-0 items-center gap-1.5">
                            <i
                                class="bi shrink-0 text-[11px]"
                                :class="row.expanded ? 'bi-folder2-open' : 'bi-folder2'"
                                aria-hidden="true"
                            />
                            <span class="truncate font-mono text-[11px] font-semibold">{{ row.moduleKey }}</span>
                        </span>
                        <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ row.count }}</span>
                    </button>
                </div>

                <!-- File row -->
                <button
                    v-else
                    type="button"
                    class="flex h-full w-full items-center justify-between gap-1.5 rounded-md pl-6 pr-2 text-left text-xs transition hover:bg-[var(--gf-surface-secondary)]"
                    :class="selectedNode?.nodeKey === row.node.nodeKey
                        ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]'
                        : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
                    :data-nav-node="row.node.nodeKey"
                    :title="row.node.filePath || row.node.nodeKey"
                    @click="emit('select-node', row.node)"
                >
                    <span class="flex min-w-0 items-center gap-1.5">
                        <span
                            v-if="isHealthMode && nodeSeverity.has(row.node.nodeKey)"
                            class="h-1.5 w-1.5 shrink-0 rounded-full"
                            :style="{ backgroundColor: severityColor(nodeSeverity.get(row.node.nodeKey)) }"
                            aria-hidden="true"
                        />
                        <i
                            class="bi shrink-0 text-[11px]"
                            :class="nodeIconClass(classifyGraphNode(row.node))"
                            :style="{ color: nodeAccentColorVar(classifyGraphNode(row.node)) }"
                            aria-hidden="true"
                        />
                        <span class="truncate font-mono text-[11px]">{{ row.node.label }}</span>
                    </span>
                    <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">
                        {{ row.node.inDegree }}/{{ row.node.outDegree }}
                    </span>
                </button>
            </div>

            <div v-if="virtualSlice.bottomSpacer > 0" :style="{ height: `${virtualSlice.bottomSpacer}px` }" aria-hidden="true" />

            <p v-if="treeRows.length === 0" class="px-3 py-6 text-center text-xs text-[var(--gf-text-muted)]">
                {{ t('intelligence.graph.filterNoMatches') }}
            </p>
        </div>
    </aside>
</template>
