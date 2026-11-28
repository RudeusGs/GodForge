<script setup lang="ts">
import { computed } from 'vue';
import { Handle, Position } from '@vue-flow/core';
import {
    classifyGraphNodeKind,
    healthSeverityColorVar,
    nodeAccentColorVar,
    nodeIconClass,
    nodeSoftBgVar,
    showsNodePath,
    showsNodeSummary,
} from '@/features/graph/nodeVisuals';
import { formatEntityTypeLabel } from '@/i18n/labels';
import type { GraphFlowNodeData } from '@/features/graph/graphTypes';

const props = defineProps<{
    id: string;
    data: GraphFlowNodeData;
}>();

const kind = computed(() => classifyGraphNodeKind(props.data.node));
const accent = computed(() => nodeAccentColorVar(kind.value));
const softBg = computed(() => nodeSoftBgVar(kind.value));
const icon = computed(() => nodeIconClass(kind.value));
const isLowZoom = computed(() => !showsNodeSummary(props.data.zoomTier));
const isHighZoom = computed(() => showsNodePath(props.data.zoomTier));
const healthColor = computed(() =>
    props.data.health && props.data.health.severity !== 'none'
        ? healthSeverityColorVar(props.data.health.severity)
        : null,
);
const healthFindingCount = computed(() => props.data.health?.findings.length ?? 0);
</script>

<template>
    <div
        class="blueprint-node group relative flex w-[212px] select-none overflow-hidden rounded-lg border bg-[var(--gf-surface)] transition-[box-shadow,border-color,opacity] duration-150"
        :class="[
            data.selected
                ? 'border-[var(--gf-selection)] shadow-[0_0_0_2px_var(--gf-brand-soft),var(--gf-shadow-md)]'
                : data.impacted
                    ? 'border-[var(--gf-accent)] shadow-[var(--gf-shadow-sm)]'
                    : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-brand)]/70 shadow-[var(--gf-shadow-xs)]',
            data.dimmed ? 'opacity-30' : 'opacity-100',
        ]"
        :title="data.node.filePath || data.node.nodeKey"
        :data-node-key="data.node.nodeKey"
        :data-node-kind="kind"
    >
        <!-- Read-only semantic handles (never allow fake graph mutation) -->
        <Handle type="target" :position="Position.Left" :connectable="false" class="blueprint-handle" :style="{ background: accent }" />
        <Handle type="source" :position="Position.Right" :connectable="false" class="blueprint-handle" :style="{ background: accent }" />

        <!-- Left 3px Semantic Accent Strip -->
        <div class="w-1 shrink-0" :style="{ backgroundColor: accent }" aria-hidden="true" />

        <div class="min-w-0 flex-1 px-2.5 py-2">
            <div class="flex items-center gap-2">
                <span
                    class="flex h-6 w-6 shrink-0 items-center justify-center rounded-md"
                    :style="{ backgroundColor: softBg, color: accent }"
                    aria-hidden="true"
                >
                    <i class="bi text-xs" :class="icon" />
                </span>
                <div class="min-w-0 flex-1">
                    <p class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">
                        {{ data.node.label }}
                    </p>
                    <p v-if="!isLowZoom" class="flex items-center gap-1.5 text-[10px] text-[var(--gf-text-muted)]">
                        <span>{{ formatEntityTypeLabel(kind) }}</span>
                        <span>·</span>
                        <span class="font-mono">{{ $t('ui.inLabelLabel') }} {{ data.node.inDegree }} {{ $t('ui.out') }} {{ data.node.outDegree }}</span>
                    </p>
                </div>
                <span
                    v-if="healthColor"
                    class="flex h-4 min-w-4 shrink-0 items-center justify-center gap-0.5 rounded px-1 text-[9px] font-semibold"
                    :style="{ backgroundColor: `color-mix(in srgb, ${healthColor} 18%, transparent)`, color: healthColor }"
                    :title="`${$t('intelligence.graph.healthMode.findingCount', { count: healthFindingCount })}`"
                >
                    <i class="bi bi-heart-pulse text-[9px]" aria-hidden="true" />
                    <span class="font-mono">{{ healthFindingCount }}</span>
                </span>
                <span
                    v-if="data.node.isMissing"
                    class="flex h-4 w-4 shrink-0 items-center justify-center rounded bg-[var(--gf-danger-soft)] text-[var(--gf-danger)]"
                    :title="$t('ui.missingResource')"
                >
                    <i class="bi bi-exclamation-triangle-fill text-[9px]" aria-hidden="true" />
                </span>
                <span
                    v-else-if="data.node.inCycle"
                    class="flex h-4 w-4 shrink-0 items-center justify-center rounded bg-[var(--gf-warning-soft)] text-[var(--gf-warning)]"
                    :title="$t('ui.circularDependency')"
                >
                    <i class="bi bi-arrow-repeat text-[10px]" aria-hidden="true" />
                </span>
            </div>

            <p
                v-if="isHighZoom && data.node.filePath"
                class="mt-1.5 truncate border-t border-[var(--gf-border)] pt-1 font-mono text-[10px] text-[var(--gf-text-muted)]"
            >
                {{ data.node.filePath }}
            </p>
        </div>
    </div>
</template>

<style scoped>
.blueprint-handle {
    width: 7px !important;
    height: 7px !important;
    border: 1.5px solid var(--gf-surface) !important;
    pointer-events: none;
}
</style>
