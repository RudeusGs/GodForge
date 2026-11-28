<script setup lang="ts">
import { BaseEdge, EdgeLabelRenderer, getBezierPath, type EdgeProps } from '@vue-flow/core';
import { computed } from 'vue';
import EdgeLabel from './EdgeLabel.vue';

/**
 * Custom smoothstep edge that renders the localized relation name.
 *
 * Vue Flow resolves edge slots as `edge-${type}`, so the relation label has
 * to be rendered by a custom edge component rather than a generic
 * `#edge-label` slot. `EdgeLabelRenderer` teleports the label into the
 * Vue Flow label layer so it stays aligned with the edge while panning.
 */
const props = defineProps<EdgeProps>();

const path = computed(() => getBezierPath({
    sourceX: props.sourceX,
    sourceY: props.sourceY,
    sourcePosition: props.sourcePosition,
    targetX: props.targetX,
    targetY: props.targetY,
    targetPosition: props.targetPosition,
    curvature: 0.25,
}));

const relation = computed(() => String(props.data?.relation ?? ''));
</script>

<template>
    <BaseEdge :id="id" :path="path[0]" :marker-end="markerEnd" :style="style" />
    <EdgeLabelRenderer>
        <EdgeLabel
            :relation="relation"
            show-icon
            :style="{
                position: 'absolute',
                transform: `translate(-50%, -50%) translate(${path[1]}px, ${path[2]}px)`,
                pointerEvents: 'none',
            }"
        />
    </EdgeLabelRenderer>
</template>
