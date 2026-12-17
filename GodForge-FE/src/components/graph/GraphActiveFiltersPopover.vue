<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ActiveFilterChip } from '@/features/graph/unifiedGraphFilter';

defineProps<{
    chips: ActiveFilterChip[];
}>();

const emit = defineEmits<{
    (e: 'remove-chip', chip: ActiveFilterChip): void;
    (e: 'clear-all'): void;
    (e: 'open-drawer'): void;
}>();

const { t } = useI18n();
const open = ref(false);
const rootRef = ref<HTMLElement | null>(null);

function chipLabel(chip: ActiveFilterChip): string {
    switch (chip.category) {
        case 'sourceType':
            return `${t('intelligence.advancedFilter.sourceShort')}: ${t(`intelligence.advancedFilter.nodeSubtypes.${chip.value}`)}`;
        case 'targetType':
            return `${t('intelligence.advancedFilter.targetShort')}: ${t(`intelligence.advancedFilter.nodeSubtypes.${chip.value}`)}`;
        case 'fileExtension':
            return `${t('intelligence.graph.filterExtShort')}: ${chip.value}`;
        case 'fileRelation':
            return `${t('intelligence.advancedFilter.fileRelShort')}: ${t(`intelligence.graph.relations.${chip.value}`)}`;
        case 'symbolRef':
            return `${t('intelligence.advancedFilter.symRefShort')}: ${t(`intelligence.codeIntelligence.referenceKinds.${chip.value}`)}`;
        case 'sourceModule':
            return `${t('intelligence.advancedFilter.sourceModuleShort')}: ${chip.value}`;
        case 'targetModule':
            return `${t('intelligence.advancedFilter.targetModuleShort')}: ${chip.value}`;
        case 'scope':
            return t(`intelligence.advancedFilter.scopeModes.${chip.value}`);
        case 'direction':
            return `${t('intelligence.advancedFilter.direction')}: ${t(`intelligence.advancedFilter.directions.${chip.value}`)}`;
        case 'depth':
            return `${t('intelligence.graph.depthLabel')}: ${chip.value}`;
        case 'resolution':
            return t(`intelligence.codeIntelligence.resolution.${chip.value}`);
        case 'flag':
            if (chip.value === 'missing') return t('intelligence.graph.filterMissingOnly');
            if (chip.value === 'cycles') return t('intelligence.graph.filterCyclesOnly');
            if (chip.value === 'findings') return t('intelligence.advancedFilter.onlyWithFindings');
            return chip.value;
        case 'revisionDiff':
            return `${t('intelligence.advancedFilter.revisionDiff')}: ${chip.value}`;
        case 'search':
            return `"${chip.value}"`;
        default:
            return chip.value;
    }
}

function onDocClick(e: MouseEvent) {
    if (!open.value) return;
    if (e.target instanceof Node && !rootRef.value?.contains(e.target)) {
        open.value = false;
    }
}

function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Escape' && open.value) open.value = false;
}

onMounted(() => {
    document.addEventListener('click', onDocClick);
    window.addEventListener('keydown', onKeyDown);
});

onUnmounted(() => {
    document.removeEventListener('click', onDocClick);
    window.removeEventListener('keydown', onKeyDown);
});
</script>

<template>
    <div v-if="chips.length > 0" ref="rootRef" class="relative shrink-0" data-testid="active-filters-summary">
        <div class="inline-flex h-8 items-center rounded-md border border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] text-xs font-medium text-[var(--gf-brand)]">
            <button
                type="button"
                class="inline-flex h-full items-center gap-1 px-2 hover:underline"
                :aria-expanded="open"
                :title="t('intelligence.graph.activeFiltersSummaryTooltip')"
                data-testid="active-filters-summary-btn"
                @click.stop="open = !open"
            >
                <span>{{ t('intelligence.graph.activeFilterCount', { count: chips.length }) }}</span>
                <i class="bi bi-chevron-down text-[9px]" aria-hidden="true" />
            </button>
            <button
                type="button"
                class="inline-flex h-full items-center border-l border-[var(--gf-brand)]/25 px-1.5 hover:bg-[var(--gf-brand)]/10"
                :aria-label="t('intelligence.advancedFilter.clearAll')"
                :title="t('intelligence.advancedFilter.clearAll')"
                data-testid="clear-all-filters-btn"
                @click.stop="emit('clear-all'); open = false"
            >
                <i class="bi bi-x text-xs" aria-hidden="true" />
            </button>
        </div>

        <div
            v-if="open"
            class="absolute right-0 top-[calc(100%+6px)] z-50 w-80 max-w-[90vw] rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-3 shadow-[var(--gf-shadow-float)]"
            role="dialog"
            :aria-label="t('intelligence.advancedFilter.activeFilters')"
            data-testid="active-filters-popover"
        >
            <div class="mb-2 flex items-center justify-between gap-2">
                <span class="text-xs font-semibold text-[var(--gf-text)]">
                    {{ t('intelligence.advancedFilter.activeFilters') }} ({{ chips.length }})
                </span>
                <button
                    type="button"
                    class="text-[11px] font-medium text-[var(--gf-text-secondary)] hover:text-[var(--gf-danger)] hover:underline"
                    @click="emit('clear-all'); open = false"
                >
                    {{ t('intelligence.advancedFilter.clearAll') }}
                </button>
            </div>

            <div class="flex max-h-48 flex-wrap gap-1.5 overflow-y-auto overscroll-contain">
                <span
                    v-for="chip in chips"
                    :key="chip.id"
                    class="inline-flex items-center gap-1 rounded border border-[var(--gf-brand)]/30 bg-[var(--gf-brand-soft)] px-2 py-0.5 text-[11px] font-medium text-[var(--gf-brand)]"
                >
                    <span class="max-w-[220px] truncate">{{ chipLabel(chip) }}</span>
                    <button
                        type="button"
                        class="rounded hover:bg-[var(--gf-brand)]/15"
                        :aria-label="t('intelligence.advancedFilter.removeChip')"
                        @click="emit('remove-chip', chip)"
                    >
                        <i class="bi bi-x" aria-hidden="true" />
                    </button>
                </span>
            </div>

            <div class="mt-2.5 flex justify-end border-t border-[var(--gf-border)] pt-2">
                <button
                    type="button"
                    class="text-xs font-medium text-[var(--gf-brand)] hover:underline"
                    @click="open = false; emit('open-drawer')"
                >
                    {{ t('intelligence.graph.editFiltersInDrawer') }}
                </button>
            </div>
        </div>
    </div>
</template>
