<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { normalizeRelationKind, relationColorVar, relationIconClass } from '@/features/graph/relationLabels';
import type { GraphRelationKind } from '@/features/graph/graphTypes';

/**
 * Localized edge label.
 *
 * The raw relation string emitted by the deterministic parser is mapped onto
 * one of the seven canonical relations and rendered with its localized name.
 */
const props = defineProps<{
    relation: string;
    /** Renders the relation glyph next to the label. */
    showIcon?: boolean;
    /** Renders the label on a solid background chip. */
    variant?: 'chip' | 'plain';
}>();

const { t } = useI18n();

const kind = computed<GraphRelationKind>(() => normalizeRelationKind(props.relation));
const label = computed(() => t(`intelligence.graph.relations.${kind.value}`));
const color = computed(() => relationColorVar(kind.value));
const icon = computed(() => relationIconClass(kind.value));
</script>

<template>
    <span
        class="graph-edge-label inline-flex items-center gap-1 whitespace-nowrap font-mono text-[10px]"
        :class="variant === 'chip' ? 'rounded border px-1.5 py-0.5' : ''"
        :style="variant === 'chip'
            ? { borderColor: `color-mix(in srgb, ${color} 45%, transparent)`, backgroundColor: `color-mix(in srgb, ${color} 12%, transparent)`, color }
            : { color: 'var(--gf-text-secondary)' }"
    >
        <i v-if="showIcon" class="bi text-[9px]" :class="icon" aria-hidden="true" />
        <span>{{ label }}</span>
    </span>
</template>
