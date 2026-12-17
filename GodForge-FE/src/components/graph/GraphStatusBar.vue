<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { BoundedDependencyGraph } from '@/api/intelligence.api';
import type { FilteredGraphResult } from '@/api/codeIntelligence.api';
import type { GraphMode } from '@/features/graph/graphTypes';

const props = defineProps<{
    graph: BoundedDependencyGraph | null;
    filteredResult: FilteredGraphResult | null;
    graphMode: GraphMode;
    activeModuleKey: string | null;
    displayedNodeCount: number;
    displayedEdgeCount: number;
    loading: boolean;
    incompleteAnalysisMessage?: string | null;
}>();

const emit = defineEmits<{
    (e: 'change-page', page: number): void;
    (e: 'switch-table'): void;
    (e: 'clear-module'): void;
}>();

const { t } = useI18n();

const totalPages = computed(() => {
    const r = props.filteredResult;
    if (!r || r.pageSize <= 0) return 1;
    return Math.max(1, Math.ceil(r.totalMatchingRelationships / r.pageSize));
});

const isPaginated = computed(() => Boolean(props.filteredResult && totalPages.value > 1));

const totalIndexedNodes = computed(() =>
    props.filteredResult?.totalIndexedNodes ?? props.graph?.totalNodes ?? 0,
);

const totalMatchingNodes = computed(() =>
    props.filteredResult?.totalMatchingNodes ?? props.graph?.nodes.length ?? 0,
);

const totalMatchingRelationships = computed(() =>
    props.filteredResult?.totalMatchingRelationships ?? props.graph?.totalEdges ?? 0,
);

const displayedRelationships = computed(() =>
    props.filteredResult?.displayedRelationships ?? props.displayedEdgeCount,
);

const cycleCount = computed(() => props.graph?.cycleCount ?? 0);
</script>

<template>
    <footer
        v-if="graph"
        class="flex h-7 shrink-0 items-center justify-between gap-3 border-t border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 text-[11px] text-[var(--gf-text-secondary)]"
        role="status"
        data-testid="graph-status-bar"
    >
        <div class="flex min-w-0 items-center gap-2 overflow-hidden">
            <!-- Active scope indicator -->
            <span v-if="graphMode === 'module' && activeModuleKey" class="inline-flex shrink-0 items-center gap-1 font-mono text-[var(--gf-brand)]">
                <i class="bi bi-folder2-open text-[11px]" aria-hidden="true" />
                <span class="max-w-[160px] truncate font-medium">{{ activeModuleKey }}</span>
                <button
                    type="button"
                    class="ml-0.5 rounded px-1 text-[10px] text-[var(--gf-text-muted)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]"
                    :title="t('intelligence.graph.backToArchitecture')"
                    @click="emit('clear-module')"
                >
                    ×
                </button>
            </span>

            <span v-if="graphMode === 'module' && activeModuleKey" class="text-[var(--gf-border-strong)]" aria-hidden="true">·</span>

            <!-- Primary accurate metrics line -->
            <span class="truncate font-mono" data-testid="graph-status-metrics">
                <template v-if="filteredResult">
                    {{
                        t('intelligence.graph.statusFilteredLine', {
                            displayedRels: displayedRelationships,
                            matchingRels: totalMatchingRelationships,
                            matchingNodes: totalMatchingNodes,
                            indexedNodes: totalIndexedNodes,
                        })
                    }}
                </template>
                <template v-else>
                    {{
                        t('intelligence.graph.statusDefaultLine', {
                            displayedNodes: displayedNodeCount,
                            indexedNodes: totalIndexedNodes,
                            displayedRels: displayedEdgeCount,
                            totalRels: totalMatchingRelationships,
                        })
                    }}
                </template>
            </span>

            <template v-if="cycleCount > 0">
                <span class="text-[var(--gf-border-strong)]" aria-hidden="true">·</span>
                <span class="inline-flex shrink-0 items-center gap-1 font-medium text-[var(--gf-warning)]">
                    <i class="bi bi-arrow-repeat text-[10px]" aria-hidden="true" />
                    {{ t('intelligence.graph.cyclesStat', { count: cycleCount }) }}
                </span>
            </template>

            <!-- Only displayed when actual incomplete analysis is reported by the server -->
            <template v-if="incompleteAnalysisMessage">
                <span class="text-[var(--gf-border-strong)]" aria-hidden="true">·</span>
                <span class="inline-flex shrink-0 items-center gap-1 text-[var(--gf-danger)]" data-testid="incomplete-analysis-notice">
                    <i class="bi bi-exclamation-circle text-[10px]" aria-hidden="true" />
                    <span class="max-w-[260px] truncate">{{ incompleteAnalysisMessage }}</span>
                </span>
            </template>
        </div>

        <!-- Right side: pagination when paginated (never styled as an error) -->
        <div class="flex shrink-0 items-center gap-2">
            <template v-if="isPaginated && filteredResult">
                <span class="font-mono text-[var(--gf-text-muted)]" data-testid="graph-status-pagination">
                    {{ t('intelligence.graph.statusPageOf', { page: filteredResult.page, total: totalPages }) }}
                </span>
                <div class="inline-flex items-center gap-0.5">
                    <button
                        type="button"
                        class="inline-flex h-5 w-5 items-center justify-center rounded border border-[var(--gf-border)] bg-[var(--gf-canvas)] text-[var(--gf-text)] hover:border-[var(--gf-brand)] disabled:opacity-40"
                        :disabled="loading || filteredResult.page <= 1"
                        :aria-label="t('common.actions.previous')"
                        @click="emit('change-page', filteredResult.page - 1)"
                    >
                        ‹
                    </button>
                    <button
                        type="button"
                        class="inline-flex h-5 w-5 items-center justify-center rounded border border-[var(--gf-border)] bg-[var(--gf-canvas)] text-[var(--gf-text)] hover:border-[var(--gf-brand)] disabled:opacity-40"
                        :disabled="loading || filteredResult.page >= totalPages"
                        :aria-label="t('common.actions.next')"
                        @click="emit('change-page', filteredResult.page + 1)"
                    >
                        ›
                    </button>
                </div>
                <button
                    type="button"
                    class="text-[11px] font-medium text-[var(--gf-brand)] hover:underline"
                    @click="emit('switch-table')"
                >
                    {{ t('intelligence.graph.viewTable') }}
                </button>
            </template>
            <span v-else-if="graph.isTruncated && !filteredResult" class="hidden font-mono text-[var(--gf-text-muted)] sm:inline">
                {{ t('intelligence.graph.statusBoundedHint', { loaded: graph.nodes.length, total: graph.totalNodes }) }}
            </span>
        </div>
    </footer>
</template>
