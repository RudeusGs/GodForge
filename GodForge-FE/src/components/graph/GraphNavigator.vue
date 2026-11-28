<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphNodeItem, BoundedDependencyGraph, HealthFindingItem } from '@/api/intelligence.api';
import { classifyGraphNode, nodeIconClass, nodeAccentColorVar } from '@/features/graph/graphLayout';
import { groupHealthFindingsByPath, normalizeSeverity } from '@/features/graph/nodeVisuals';
import type { GraphMode } from '@/features/graph/graphTypes';

const props = defineProps<{
    graph: BoundedDependencyGraph;
    visibleRawNodes: GraphNodeItem[];
    selectedNode: GraphNodeItem | null;
    graphMode: GraphMode;
    moduleKeys: string[];
    moduleBuckets: Map<string, string[]>;
    collapsedModules: Set<string>;
    healthFindings: HealthFindingItem[];
}>();

const emit = defineEmits<{
    select: [node: GraphNodeItem];
    'toggle-module': [moduleKey: string];
    'collapse-all-modules': [];
    'expand-all-modules': [];
}>();

const search = defineModel<string>('search', { required: true });
const depth = defineModel<number>('depth', { required: true });
const nodeTypeFilter = defineModel<string>('nodeTypeFilter', { required: true });
const missingOnly = defineModel<boolean>('missingOnly', { required: true });
const cyclesOnly = defineModel<boolean>('cyclesOnly', { required: true });

const { t } = useI18n();

const isModuleMode = computed(() => props.graphMode === 'module');
const isHealthMode = computed(() => props.graphMode === 'health');

/** Node keys that carry at least one deterministic finding. */
const findingNodeKeys = computed(() => {
    if (!isHealthMode.value) return new Set<string>();
    const grouped = groupHealthFindingsByPath(props.healthFindings);
    const result = new Set<string>();
    for (const node of props.visibleRawNodes) {
        const path = (node.filePath || node.nodeKey).replace(/^res:\/\//i, '').replace(/^\/+/, '');
        if (grouped.has(path)) result.add(node.nodeKey);
    }
    return result;
});

/** Worst severity per node key (Health Mode). */
const nodeSeverity = computed(() => {
    const grouped = groupHealthFindingsByPath(props.healthFindings);
    const result = new Map<string, string>();
    for (const node of props.visibleRawNodes) {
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

/** Number of deterministic findings recorded for a node. */
function nodeHealthCount(nodeKey: string): number {
    const grouped = groupHealthFindingsByPath(props.healthFindings);
    for (const node of props.visibleRawNodes) {
        if (node.nodeKey !== nodeKey) continue;
        const path = (node.filePath || node.nodeKey).replace(/^res:\/\//i, '').replace(/^\/+/, '');
        return grouped.get(path)?.length ?? 0;
    }
    return 0;
}
</script>

<template>
    <aside
        :aria-label="t('intelligence.graph.navigatorTitle')"
        class="flex h-full min-h-0 flex-col border-r border-[var(--gf-border)] bg-[var(--gf-surface)]"
    >
        <div class="space-y-2 border-b border-[var(--gf-border)] p-3">
            <div class="flex items-center justify-between">
                <span class="text-xs font-semibold text-[var(--gf-text)]">{{ t('intelligence.graph.navigatorTitle') }}</span>
                <span class="font-mono text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.graph.visibleStat', { count: visibleRawNodes.length }) }}</span>
            </div>
            <input
                v-model="search"
                type="search"
                :placeholder="t('intelligence.graph.searchPlaceholder')"
                :aria-label="t('intelligence.graph.searchPlaceholder')"
                class="workspace-input mt-0 min-h-8 py-1 text-xs"
            />
            <div class="grid grid-cols-[minmax(0,1.22fr)_minmax(0,0.78fr)] gap-1.5">
                <select v-model="nodeTypeFilter" :aria-label="t('intelligence.graph.allTypes')" class="workspace-input mt-0 min-h-7 px-2 py-1 text-[11px]">
                    <option value="">{{ t('intelligence.graph.allTypes') }}</option>
                    <option value="scene">{{ t('intelligence.graph.typeScene') }}</option>
                    <option value="script">{{ t('intelligence.graph.typeScript') }}</option>
                    <option value="resource">{{ t('intelligence.graph.typeResource') }}</option>
                    <option value="asset">{{ t('intelligence.graph.typeAsset') }}</option>
                </select>
                <select v-model.number="depth" :aria-label="t('intelligence.graph.depthLabel')" class="workspace-input mt-0 min-h-7 px-1.5 py-1 font-mono text-[11px]">
                    <option :value="1">{{ t('intelligence.graph.depthLabel') }} 1</option>
                    <option :value="2">{{ t('intelligence.graph.depthLabel') }} 2</option>
                    <option :value="3">{{ t('intelligence.graph.depthLabel') }} 3</option>
                    <option :value="4">{{ t('intelligence.graph.depthLabel') }} 4</option>
                </select>
            </div>
            <div class="flex flex-wrap gap-3 text-[11px] text-[var(--gf-text-secondary)]">
                <label class="inline-flex cursor-pointer items-center gap-1.5">
                    <input v-model="missingOnly" type="checkbox" /> {{ t('intelligence.graph.filterMissingOnly') }}
                </label>
                <label class="inline-flex cursor-pointer items-center gap-1.5">
                    <input v-model="cyclesOnly" type="checkbox" /> {{ t('intelligence.graph.filterCyclesOnly') }}
                </label>
            </div>

            <!-- Health Mode: findings summary chip -->
            <div
                v-if="isHealthMode"
                class="flex items-center gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1.5 text-[11px] text-[var(--gf-text-secondary)]"
                data-health-chip="true"
            >
                <i class="bi bi-heart-pulse text-[var(--gf-warning)]" aria-hidden="true" />
                <span>{{ t('intelligence.graph.healthMode.findingCount', { count: healthFindings.length }) }}</span>
                <span class="ml-auto font-mono text-[10px] text-[var(--gf-text-muted)]">
                    {{ t('intelligence.graph.healthMode.filterChip') }}
                </span>
            </div>

            <!-- Module Mode: collapse / expand all controls -->
            <div v-if="isModuleMode" class="flex items-center gap-1.5">
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2 py-0.5 text-[11px]"
                    :title="t('intelligence.graph.moduleCollapseAll')"
                    @click="emit('collapse-all-modules')"
                >
                    <i class="bi bi-arrows-collapse" aria-hidden="true" />
                    <span class="ml-1">{{ t('intelligence.graph.moduleCollapseAll') }}</span>
                </button>
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2 py-0.5 text-[11px]"
                    :title="t('intelligence.graph.moduleExpandAll')"
                    @click="emit('expand-all-modules')"
                >
                    <i class="bi bi-arrows-expand" aria-hidden="true" />
                    <span class="ml-1">{{ t('intelligence.graph.moduleExpandAll') }}</span>
                </button>
            </div>
        </div>

        <div v-if="graph.isTruncated" class="border-b border-[var(--gf-border)] bg-[var(--gf-warning-soft)] px-3 py-2 text-[11px] text-[var(--gf-warning)]">
            {{ t('intelligence.graph.truncatedNotice', { loaded: graph.nodes.length, total: graph.totalNodes }) }}
        </div>

        <!-- Module Mode: module tree -->
        <div v-if="isModuleMode" class="flex min-h-0 flex-1 flex-col">
            <div class="border-b border-[var(--gf-border)] px-3 py-1.5 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('intelligence.graph.moduleTree') }}
            </div>
            <ul class="max-h-1/2 space-y-0.5 overflow-y-auto p-2">
                <li v-for="moduleKey in moduleKeys" :key="moduleKey">
                    <button
                        type="button"
                        class="flex w-full items-center justify-between gap-2 rounded-md px-2 py-1.5 text-left text-xs transition hover:bg-[var(--gf-surface-secondary)]"
                        :aria-expanded="!collapsedModules.has(moduleKey)"
                        :data-module-key="moduleKey"
                        @click="emit('toggle-module', moduleKey)"
                    >
                        <span class="flex min-w-0 items-center gap-2">
                            <i
                                class="bi shrink-0 text-xs text-[var(--gf-text-secondary)]"
                                :class="collapsedModules.has(moduleKey) ? 'bi-folder2' : 'bi-folder2-open'"
                                aria-hidden="true"
                            />
                            <span class="truncate font-mono text-[11px]">{{ moduleKey }}</span>
                        </span>
                        <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">
                            {{ moduleBuckets.get(moduleKey)?.length ?? 0 }}
                        </span>
                    </button>
                </li>
            </ul>
        </div>

        <ul class="flex-1 space-y-0.5 overflow-y-auto p-2" :class="isModuleMode ? 'max-h-1/2 border-t border-[var(--gf-border)]' : ''">
            <li v-for="n in visibleRawNodes" :key="n.nodeKey">
                <button
                    type="button"
                    class="flex w-full items-center justify-between gap-2 rounded-md px-2 py-1.5 text-left text-xs transition hover:bg-[var(--gf-surface-secondary)]"
                    :class="selectedNode?.nodeKey === n.nodeKey ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text)]'"
                    @click="emit('select', n)"
                >
                    <span class="flex min-w-0 items-center gap-2">
                        <span
                            v-if="isHealthMode"
                            class="h-2 w-2 shrink-0 rounded-full"
                            :style="{ backgroundColor: severityColor(nodeSeverity.get(n.nodeKey)) }"
                            :title="findingNodeKeys.has(n.nodeKey) ? t('intelligence.graph.healthMode.findingCount', { count: nodeHealthCount(n.nodeKey) }) : t('intelligence.graph.healthMode.severityNone')"
                            aria-hidden="true"
                        />
                        <i class="bi shrink-0 text-xs" :class="nodeIconClass(classifyGraphNode(n))" :style="{ color: nodeAccentColorVar(classifyGraphNode(n)) }" aria-hidden="true" />
                        <span class="truncate font-mono text-[11px]">{{ n.label }}</span>
                    </span>
                    <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ n.inDegree }}/{{ n.outDegree }}</span>
                </button>
            </li>
        </ul>
    </aside>
</template>
