<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { GRAPH_MODES, graphModeIconClass } from '@/features/graph/graphModes';
import type { GraphMode } from '@/features/graph/graphTypes';

const props = defineProps<{
    modelValue: GraphMode;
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
        class="inline-flex shrink-0 items-center gap-0.5 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5"
        data-testid="graph-mode-selector"
    >
        <button
            v-for="mode in GRAPH_MODES"
            :key="mode"
            type="button"
            class="inline-flex h-7 items-center gap-1.5 rounded px-2 text-xs font-medium transition disabled:cursor-not-allowed disabled:opacity-60"
            :class="modelValue === mode
                ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]'
                : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
            :aria-pressed="modelValue === mode"
            :aria-current="modelValue === mode ? 'true' : undefined"
            :disabled="disabled"
            :title="`${t(`intelligence.graph.modes.${mode}`)} — ${t(`intelligence.graph.modes.${mode}Desc`)}`"
            :data-graph-mode="mode"
            @click="select(mode)"
        >
            <i class="bi text-xs" :class="graphModeIconClass(mode)" aria-hidden="true" />
            <span class="hidden xl:inline">{{ t(`intelligence.graph.modes.${mode}`) }}</span>
        </button>
    </div>
</template>
