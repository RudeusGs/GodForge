<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    MATRIX_METRICS,
    codeIntelligenceApi,
    type DependencyMatrix,
    type MatrixCell,
    type MatrixMetric,
} from '@/api/codeIntelligence.api';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    projectId: string;
    commitSha: string;
}>();

const emit = defineEmits<{
    (e: 'open-module-edge', sourceModuleKey: string, targetModuleKey: string): void;
    (e: 'open-module', moduleKey: string): void;
}>();

const { t } = useI18n();
const metric = ref<MatrixMetric>('symbol_references');
const search = ref('');
const sort = ref<'name' | 'outgoing' | 'incoming' | 'files'>('outgoing');
const page = ref(1);
const pageSize = 20;
const loading = ref(false);
const error = ref(false);
const matrix = ref<DependencyMatrix | null>(null);
const selectedCell = ref<MatrixCell | null>(null);

let reqGen = 0;

async function loadMatrix() {
    if (!props.projectId) return;
    const gen = ++reqGen;
    loading.value = true;
    error.value = false;
    try {
        const res = await codeIntelligenceApi.getDependencyMatrix(props.projectId, {
            commitSha: props.commitSha || undefined,
            metric: metric.value,
            search: search.value.trim() || undefined,
            sort: sort.value,
            page: page.value,
            pageSize,
        });
        if (gen !== reqGen) return;
        matrix.value = res.data;
        selectedCell.value = null;
    } catch {
        if (gen === reqGen) error.value = true;
    } finally {
        if (gen === reqGen) loading.value = false;
    }
}

watch(() => [props.projectId, props.commitSha, metric.value, sort.value], () => {
    if (page.value !== 1) {
        page.value = 1;
        return;
    }
    void loadMatrix();
}, { immediate: true });

watch(page, () => {
    void loadMatrix();
});

let searchTimer: ReturnType<typeof setTimeout> | null = null;
watch(search, () => {
    if (searchTimer) clearTimeout(searchTimer);
    searchTimer = setTimeout(() => {
        if (page.value !== 1) {
            page.value = 1;
        } else {
            void loadMatrix();
        }
    }, 220);
});

onBeforeUnmount(() => {
    if (searchTimer) {
        clearTimeout(searchTimer);
        searchTimer = null;
    }
});

const cellLookup = computed(() => {
    const map = new Map<string, MatrixCell>();
    for (const c of matrix.value?.cells ?? []) {
        map.set(`${c.sourceModuleKey}::${c.targetModuleKey}`, c);
    }
    return map;
});

const maxCellCount = computed(() => {
    let max = 1;
    for (const c of matrix.value?.cells ?? []) {
        if (c.primaryCount > max) max = c.primaryCount;
    }
    return max;
});

function isBidirectional(cell: MatrixCell): boolean {
    if (cell.sourceModuleKey === cell.targetModuleKey) return false;
    const rev = cellLookup.value.get(`${cell.targetModuleKey}::${cell.sourceModuleKey}`);
    return Boolean(rev && rev.primaryCount > 0);
}

const totalPages = computed(() => {
    const m = matrix.value;
    if (!m || m.pageSize <= 0) return 1;
    return Math.max(1, Math.ceil(m.totalModules / m.pageSize));
});

function cellIntensityStyle(cell: MatrixCell | undefined): Record<string, string> {
    if (!cell || cell.primaryCount <= 0) return {};
    const ratio = Math.min(1, Math.log1p(cell.primaryCount) / Math.log1p(maxCellCount.value));
    const alpha = Math.round((0.12 + ratio * 0.45) * 100) / 100;
    return {
        backgroundColor: isBidirectional(cell)
            ? `rgba(217, 119, 6, ${alpha})`
            : `rgba(59, 130, 246, ${alpha})`,
    };
}

function handleCellClick(srcKey: string, tgtKey: string) {
    const cell = cellLookup.value.get(`${srcKey}::${tgtKey}`);
    if (!cell || cell.primaryCount <= 0) return;
    selectedCell.value = cell;
    emit('open-module-edge', srcKey, tgtKey);
}
</script>

<template>
    <div class="flex min-h-0 flex-1 flex-col overflow-hidden p-4" data-testid="dependency-matrix-view">
        <!-- Matrix Controls -->
        <div class="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-2.5 text-xs">
            <div class="flex flex-wrap items-center gap-2">
                <label class="inline-flex items-center gap-1.5">
                    <span class="font-medium text-[var(--gf-text-muted)]">{{ t('intelligence.matrix.metricLabel') }}</span>
                    <select v-model="metric" class="workspace-input mt-0 min-h-7 py-0.5 text-xs" data-testid="matrix-metric-select">
                        <option v-for="m in MATRIX_METRICS" :key="m" :value="m">
                            {{ t(`intelligence.matrix.metrics.${m}`) }}
                        </option>
                    </select>
                </label>

                <label class="inline-flex items-center gap-1.5">
                    <span class="font-medium text-[var(--gf-text-muted)]">{{ t('intelligence.matrix.sortLabel') }}</span>
                    <select v-model="sort" class="workspace-input mt-0 min-h-7 py-0.5 text-xs">
                        <option value="outgoing">{{ t('intelligence.matrix.sorts.outgoing') }}</option>
                        <option value="incoming">{{ t('intelligence.matrix.sorts.incoming') }}</option>
                        <option value="files">{{ t('intelligence.matrix.sorts.files') }}</option>
                        <option value="name">{{ t('intelligence.matrix.sorts.name') }}</option>
                    </select>
                </label>

                <input
                    v-model="search"
                    type="search"
                    class="workspace-input mt-0 min-h-7 w-48 py-0.5 text-xs"
                    :placeholder="t('intelligence.exploration.searchModulesPlaceholder')"
                />

                <GfBadge v-if="matrix" tone="neutral">
                    {{ matrix.metricLayer === 'file' ? t('intelligence.matrix.layerFile') : t('intelligence.matrix.layerSymbol') }}
                </GfBadge>
            </div>

            <div v-if="matrix" class="flex items-center gap-2 text-[11px] text-[var(--gf-text-secondary)]">
                <span>{{ t('intelligence.matrix.moduleTotal', { count: matrix.totalModules }) }}</span>
                <template v-if="totalPages > 1">
                    <button type="button" class="workspace-button min-h-6 px-2 text-[11px]" :disabled="page <= 1" @click="page--">‹</button>
                    <span class="font-mono">{{ page }} / {{ totalPages }}</span>
                    <button type="button" class="workspace-button min-h-6 px-2 text-[11px]" :disabled="page >= totalPages" @click="page++">›</button>
                </template>
            </div>
        </div>

        <p class="mb-2 text-[11px] text-[var(--gf-text-muted)]">
            {{ t('intelligence.matrix.axisHint') }}
        </p>

        <div v-if="loading" class="py-10 text-center text-sm text-[var(--gf-text-muted)]" role="status">{{ t('common.status.loading') }}</div>
        <div v-else-if="error || !matrix" class="py-10 text-center">
            <button type="button" class="workspace-button" @click="loadMatrix">{{ t('common.actions.retry') }}</button>
        </div>
        <div v-else-if="matrix.modules.length === 0" class="py-10 text-center text-sm text-[var(--gf-text-muted)]">
            {{ t('intelligence.matrix.empty') }}
        </div>
        <div v-else class="min-h-0 flex-1 overflow-auto rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]">
            <table class="border-collapse text-xs">
                <thead>
                    <tr>
                        <th class="sticky left-0 top-0 z-20 min-w-44 border-b border-r border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-2.5 py-2 text-left font-semibold text-[var(--gf-text)]">
                            {{ t('intelligence.matrix.sourceTargetHeader') }}
                        </th>
                        <th
                            v-for="col in matrix.modules"
                            :key="col.moduleKey"
                            class="sticky top-0 z-10 min-w-16 max-w-24 border-b border-r border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-1.5 py-2 text-center font-mono text-[10px] font-medium text-[var(--gf-text-secondary)]"
                            :title="col.moduleKey"
                        >
                            <div class="truncate">{{ col.label }}</div>
                            <div class="text-[9px] text-[var(--gf-text-muted)]">↓{{ col.incomingTotal }}</div>
                        </th>
                    </tr>
                </thead>
                <tbody>
                    <tr v-for="row in matrix.modules" :key="row.moduleKey" class="hover:bg-[var(--gf-canvas)]/50">
                        <th class="sticky left-0 z-10 border-b border-r border-[var(--gf-border)] bg-[var(--gf-surface)] px-2.5 py-1.5 text-left font-normal">
                            <button type="button" class="block w-full text-left hover:text-[var(--gf-brand)]" @click="emit('open-module', row.moduleKey)">
                                <div class="flex items-center justify-between gap-2">
                                    <span class="truncate font-medium text-[var(--gf-text)]">{{ row.label }}</span>
                                    <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">→{{ row.outgoingTotal }}</span>
                                </div>
                                <div class="truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ row.moduleKey }}</div>
                            </button>
                        </th>
                        <td
                            v-for="col in matrix.modules"
                            :key="`${row.moduleKey}::${col.moduleKey}`"
                            class="border-b border-r border-[var(--gf-border)] p-0 text-center"
                        >
                            <template v-if="cellLookup.get(`${row.moduleKey}::${col.moduleKey}`)">
                                <button
                                    type="button"
                                    class="flex h-9 w-full items-center justify-center font-mono text-[11px] font-semibold text-[var(--gf-text)] transition hover:ring-2 hover:ring-inset hover:ring-[var(--gf-brand)]"
                                    :style="cellIntensityStyle(cellLookup.get(`${row.moduleKey}::${col.moduleKey}`))"
                                    :data-matrix-cell="`${row.moduleKey}->${col.moduleKey}`"
                                    :title="`${row.moduleKey} → ${col.moduleKey}: ${cellLookup.get(`${row.moduleKey}::${col.moduleKey}`)?.primaryCount}`"
                                    @click="handleCellClick(row.moduleKey, col.moduleKey)"
                                >
                                    {{ cellLookup.get(`${row.moduleKey}::${col.moduleKey}`)?.primaryCount }}
                                </button>
                            </template>
                            <span
                                v-else
                                class="flex h-9 items-center justify-center text-[10px] text-[var(--gf-text-muted)]/40"
                                :class="row.moduleKey === col.moduleKey ? 'bg-[var(--gf-surface-secondary)]/60' : ''"
                            >
                                {{ row.moduleKey === col.moduleKey ? '·' : '' }}
                            </span>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>

        <div v-if="selectedCell" class="mt-2 flex flex-wrap items-center justify-between gap-2 rounded-md border border-[var(--gf-brand)]/30 bg-[var(--gf-brand-soft)] px-3 py-1.5 text-xs">
            <span>
                <strong class="font-mono">{{ selectedCell.sourceModuleKey }} → {{ selectedCell.targetModuleKey }}</strong>:
                {{ selectedCell.primaryCount }} ({{ selectedCell.fileDependencyCount }} {{ t('intelligence.exploration.statFileDepsShort') }} · {{ selectedCell.totalSymbolReferences }} {{ t('intelligence.exploration.statReferences').toLowerCase() }})
            </span>
            <GfBadge v-if="isBidirectional(selectedCell)" tone="warning">{{ t('intelligence.matrix.bidirectionalCycle') }}</GfBadge>
        </div>
    </div>
</template>
