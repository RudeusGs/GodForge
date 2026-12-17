<script setup lang="ts">
import { useI18n } from 'vue-i18n';

defineProps<{
    availableYears: number[];
    rangeMode: 'last_12_months' | 'year' | string;
    selectedYear: number | null;
}>();

const emit = defineEmits<{
    selectRange: [payload: { range: 'last_12_months' | 'year'; year: number | null }];
}>();

const { t } = useI18n();
</script>

<template>
    <div class="flex flex-wrap items-center gap-1.5" role="group" :aria-label="t('workspace.profile.yearSelectorAria')">
        <button
            type="button"
            class="rounded-md px-2.5 py-1 text-xs font-medium transition"
            :class="rangeMode === 'last_12_months'
                ? 'bg-[var(--gf-brand)] text-white shadow-sm'
                : 'border border-[var(--gf-border)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] hover:border-[var(--gf-brand)] hover:text-[var(--gf-text)]'"
            @click="emit('selectRange', { range: 'last_12_months', year: null })"
        >
            {{ t('workspace.profile.last12Months') }}
        </button>
        <button
            v-for="yr in availableYears"
            :key="yr"
            type="button"
            class="rounded-md px-2.5 py-1 text-xs font-medium transition"
            :class="rangeMode === 'year' && selectedYear === yr
                ? 'bg-[var(--gf-brand)] text-white shadow-sm'
                : 'border border-[var(--gf-border)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] hover:border-[var(--gf-brand)] hover:text-[var(--gf-text)]'"
            @click="emit('selectRange', { range: 'year', year: yr })"
        >
            {{ yr }}
        </button>
    </div>
</template>
