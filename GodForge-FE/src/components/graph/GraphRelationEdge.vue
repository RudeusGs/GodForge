<script setup lang="ts">
import { computed, ref } from 'vue';
import { BaseEdge, EdgeLabelRenderer, getBezierPath, type EdgeProps } from '@vue-flow/core';
import { useI18n } from 'vue-i18n';
import EdgeLabel from './EdgeLabel.vue';
import type { GraphFlowEdgeData } from '@/features/graph/graphTypes';
import { normalizeRelationKind } from '@/features/graph/relationLabels';

const props = defineProps<EdgeProps<GraphFlowEdgeData>>();
const { t } = useI18n();
const hovered = ref(false);

const curveOffset = computed(() => Number(props.data?.curveOffset ?? 0));

/**
 * Computes either a standard smooth bezier path or an offset quadratic bezier
 * when a reverse edge exists (`A -> B` and `B -> A`) so opposite directions
 * remain visually separated and never merge.
 */
const computedPath = computed<[string, number, number]>(() => {
    const offset = curveOffset.value;
    if (offset !== 0) {
        const dx = props.targetX - props.sourceX;
        const dy = props.targetY - props.sourceY;
        const len = Math.hypot(dx, dy) || 1;
        // Normal vector pointing consistently to the right of the directed segment
        const nx = -dy / len;
        const ny = dx / len;
        const mx = (props.sourceX + props.targetX) / 2;
        const my = (props.sourceY + props.targetY) / 2;
        const cx = mx + nx * offset;
        const cy = my + ny * offset;
        const d = `M ${props.sourceX} ${props.sourceY} Q ${cx} ${cy} ${props.targetX} ${props.targetY}`;
        // Point on quadratic bezier at t = 0.5
        const lx = 0.25 * props.sourceX + 0.5 * cx + 0.25 * props.targetX;
        const ly = 0.25 * props.sourceY + 0.5 * cy + 0.25 * props.targetY;
        return [d, lx, ly];
    }

    const [d, lx, ly] = getBezierPath({
        sourceX: props.sourceX,
        sourceY: props.sourceY,
        sourcePosition: props.sourcePosition,
        targetX: props.targetX,
        targetY: props.targetY,
        targetPosition: props.targetPosition,
        curvature: 0.24,
    });
    return [d, lx, ly];
});

const relation = computed(() => String(props.data?.relation ?? ''));
const totalCount = computed(() => Number(props.data?.totalCount ?? 1));
const distinctRelationCount = computed(() => props.data?.relations?.length ?? 1);
const isModuleEdge = computed(() => Boolean(props.data?.isModuleEdge));
const isSelected = computed(() => Boolean(props.selected || props.data?.selected));
const isConnected = computed(() => Boolean(props.data?.connected));
const isDimmed = computed(() => Boolean(props.data?.dimmed) && !hovered.value && !isSelected.value);
const zoomTier = computed(() => props.data?.zoomTier ?? 'normal');

/**
 * Label visibility rules:
 * - Always show full label on edge selection or hover.
 * - Never flood low zoom with text labels (except selected/hovered or module count).
 * - Show full label when global `showLabel` is explicitly enabled (at normal/high zoom)
 *   or when the edge is directly connected to the selected node (at normal/high zoom).
 * - For module architecture edges, show a compact numeric count badge by default at
 *   normal/high zoom and expand to full label on hover/selection.
 */
const showFullLabel = computed(() => {
    if (isSelected.value || hovered.value) return true;
    if (zoomTier.value === 'low') return false;
    if (props.data?.showLabel === true) return true;
    // Direct mount without zoom/showLabel flags (backwards-compatible unit test default)
    if (props.data?.showLabel === undefined && props.data?.zoomTier === undefined) return true;
    if (isConnected.value && !isModuleEdge.value) return true;
    return false;
});

const showCountBadgeOnly = computed(() => {
    if (showFullLabel.value) return false;
    if (isDimmed.value) return false;
    if (zoomTier.value === 'low') return false;
    if (isModuleEdge.value) return true;
    return totalCount.value > 1 && isConnected.value;
});

const edgeStyle = computed(() => {
    const base = (props.style ?? {}) as Record<string, string | number | undefined>;
    if (hovered.value || isSelected.value) {
        return {
            ...base,
            stroke: props.data?.missing
                ? 'var(--gf-danger)'
                : props.data?.cycle
                    ? 'var(--gf-warning)'
                    : 'var(--gf-brand)',
            strokeWidth: isSelected.value ? 2.6 : 2.2,
            opacity: 1,
        };
    }
    return base;
});

const compactSummaryText = computed(() => {
    if (distinctRelationCount.value > 1) {
        return t('intelligence.graph.edgeRelationsCount', { count: totalCount.value });
    }
    const base = t(`intelligence.graph.relations.${normalizeRelationKind(relation.value)}`);
    return totalCount.value > 1 ? `${base} · ${totalCount.value}` : base;
});
</script>

<template>
    <g
        class="gf-relation-edge"
        @mouseenter="hovered = true"
        @mouseleave="hovered = false"
    >
        <!-- Wide invisible hit target so clicking/hovering thin edges feels effortless -->
        <path
            :d="computedPath[0]"
            fill="none"
            stroke="transparent"
            :stroke-width="14"
            class="cursor-pointer"
        />
        <BaseEdge :id="id" :path="computedPath[0]" :marker-end="markerEnd" :style="edgeStyle" />
    </g>

    <EdgeLabelRenderer v-if="showFullLabel || showCountBadgeOnly">
        <div
            :style="{
                position: 'absolute',
                transform: `translate(-50%, -50%) translate(${computedPath[1]}px, ${computedPath[2]}px)`,
                pointerEvents: 'none',
                zIndex: isSelected || hovered ? 30 : 10,
            }"
        >
            <div
                v-if="showFullLabel"
                class="inline-flex items-center gap-1 rounded border px-1.5 py-0.5 shadow-[var(--gf-shadow-xs)] transition-colors"
                :class="isSelected || hovered
                    ? 'border-[var(--gf-brand)] bg-[var(--gf-surface)] text-[var(--gf-brand)]'
                    : 'border-[var(--gf-border)] bg-[var(--gf-surface)]/95 text-[var(--gf-text-secondary)]'"
                data-edge-label="full"
            >
                <template v-if="distinctRelationCount > 1">
                    <i class="bi bi-diagram-2 text-[9px]" aria-hidden="true" />
                    <span class="whitespace-nowrap font-mono text-[10px] font-medium">{{ compactSummaryText }}</span>
                </template>
                <template v-else>
                    <EdgeLabel :relation="relation" show-icon />
                    <span
                        v-if="totalCount > 1"
                        class="rounded bg-[var(--gf-surface-secondary)] px-1 font-mono text-[9px] font-semibold text-[var(--gf-text)]"
                    >
                        {{ totalCount }}
                    </span>
                </template>
            </div>

            <span
                v-else-if="showCountBadgeOnly"
                class="inline-flex min-w-5 items-center justify-center rounded-full border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] px-1.5 py-0.5 font-mono text-[10px] font-semibold text-[var(--gf-text-secondary)] shadow-[var(--gf-shadow-xs)]"
                data-edge-label="count"
            >
                {{ totalCount }}
            </span>
        </div>
    </EdgeLabelRenderer>
</template>
