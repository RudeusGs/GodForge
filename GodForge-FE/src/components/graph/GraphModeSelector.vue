<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { GRAPH_MODES, graphModeIconClass } from '@/features/graph/graphModes';
import type { GraphMode } from '@/features/graph/graphTypes';

const props = defineProps<{
    modelValue: GraphMode;
    /** Disables the selector while a refetch is in flight. */
    disabled?: boolean;
}>();

const emit = defineEmits<{
    (e: 'update:modelValue', mode: GraphMode): void;
    (e: 'change', mode: GraphMode): void;
}>();

const { t } = useI18n();

function select(mode: GraphMode) {
    if (props.disabled || mode === props.modelValue) return;
    emit('update:modelValue', mode);
    emit('change', mode);
}
</script>

<template>
    <div
        role="group"
        :aria-label="t('intelligence.graph.modes.selectorLabel')"
        class="inline-flex max-w-full flex-wrap items-center gap-0.5 rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)] p-0.5"
    >
        <button
            v-for="mode in GRAPH_MODES"
            :key="mode"
            type="button"
            class="inline-flex items-center gap-1 rounded px-2 py-1 text-[11px] font-medium transition disabled:cursor-not-allowed disabled:opacity-60"
            :class="modelValue === mode
                ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]'
                : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
            :aria-pressed="modelValue === mode"
            :aria-current="modelValue === mode ? 'true' : undefined"
            :disabled="disabled"
            :title="t(`intelligence.graph.modes.${mode}Desc`)"
            :data-graph-mode="mode"
            @click="select(mode)"
        >
            <i class="bi text-[11px]" :class="graphModeIconClass(mode)" aria-hidden="true" />
            <span class="hidden lg:inline">{{ t(`intelligence.graph.modes.${mode}`) }}</span>
        </button>
    </div>
</template>
