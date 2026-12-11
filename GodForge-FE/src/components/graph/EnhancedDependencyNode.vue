<script setup lang="ts">
import { computed, ref } from 'vue';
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
import { isPreviewableImagePath } from '@/api/media.api';
import AssetThumbnail from '@/components/media/AssetThumbnail.vue';

const props = defineProps<{
    id: string;
    data: GraphFlowNodeData;
}>();

const hovered = ref(false);
const kind = computed(() => classifyGraphNodeKind(props.data.node));
const accent = computed(() => nodeAccentColorVar(kind.value));
const softBg = computed(() => nodeSoftBgVar(kind.value));
const icon = computed(() => nodeIconClass(kind.value));
const isLowZoom = computed(() => !showsNodeSummary(props.data.zoomTier));
const isHighZoom = computed(() => showsNodePath(props.data.zoomTier));
const showLabel = computed(() => props.data.showLabel !== false);
const mediaPath = computed(() => props.data.node.filePath || props.data.node.nodeKey);

const canShowAssetThumb = computed(() =>
    Boolean(
        !props.data.node.isMissing
        && props.data.projectId
        && props.data.commitSha
        && isPreviewableImagePath(mediaPath.value),
    ),
);

/**
 * Semantic zoom discipline:
 * Never render hundreds of thumbnails at low zoom. Inline thumbnails only render
 * at normal/high zoom when thumbnail mode is active; hover previews only appear
 * on explicit hover at normal/high zoom.
 */
const showInlineThumb = computed(() =>
    !isLowZoom.value && canShowAssetThumb.value && props.data.assetVisualMode === 'thumbnails',
);
const showHoverThumb = computed(() =>
    !isLowZoom.value && canShowAssetThumb.value && props.data.assetVisualMode === 'hover' && hovered.value,
);

const healthColor = computed(() =>
    props.data.health && props.data.health.severity !== 'none'
        ? healthSeverityColorVar(props.data.health.severity)
        : null,
);
const healthFindingCount = computed(() => props.data.health?.findings.length ?? 0);
</script>

<template>
    <div
        class="blueprint-node group relative flex w-[216px] select-none overflow-hidden rounded-lg border bg-[var(--gf-surface)] transition-[box-shadow,border-color,opacity] duration-150"
        :class="[
            data.selected
                ? 'border-[var(--gf-selection)] shadow-[0_0_0_2px_var(--gf-brand-soft),var(--gf-shadow-md)]'
                : data.roleBadge === 'center'
                    ? 'border-[var(--gf-brand)] shadow-[0_0_0_2px_var(--gf-brand-soft)]'
                    : data.impacted
                        ? 'border-[var(--gf-accent)] shadow-[var(--gf-shadow-sm)]'
                        : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-brand)]/75 shadow-[var(--gf-shadow-xs)]',
            data.dimmed ? 'opacity-25' : 'opacity-100',
            isLowZoom ? 'min-h-[46px]' : 'min-h-[60px]',
        ]"
        :title="data.node.filePath || data.node.nodeKey"
        :data-node-key="data.node.nodeKey"
        :data-node-kind="kind"
        :data-zoom-tier="data.zoomTier"
        @mouseenter="hovered = true"
        @mouseleave="hovered = false"
    >
        <!-- Optional hover thumbnail popover (normal/high zoom only) -->
        <div
            v-if="showHoverThumb && data.projectId && data.commitSha"
            class="pointer-events-none absolute -top-24 left-1/2 z-40 h-20 w-20 -translate-x-1/2 overflow-hidden rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-1 shadow-[var(--gf-shadow-md)]"
        >
            <AssetThumbnail
                :project-id="data.projectId"
                :commit-sha="data.commitSha"
                :path="mediaPath"
                :size="128"
                eager
                :alt="data.node.label"
            />
        </div>

        <!-- Read-only semantic handles -->
        <Handle type="target" :position="Position.Left" :connectable="false" class="blueprint-handle" :style="{ background: accent }" />
        <Handle type="source" :position="Position.Right" :connectable="false" class="blueprint-handle" :style="{ background: accent }" />

        <!-- Left 3px Semantic Accent Strip -->
        <div class="w-1 shrink-0" :style="{ backgroundColor: accent }" aria-hidden="true" />

        <div class="flex min-w-0 flex-1 flex-col justify-center px-2.5 py-2">
            <div class="flex items-center gap-2">
                <div
                    v-if="showInlineThumb && data.projectId && data.commitSha"
                    class="h-7 w-7 shrink-0 overflow-hidden rounded border border-[var(--gf-border)]"
                >
                    <AssetThumbnail
                        :project-id="data.projectId"
                        :commit-sha="data.commitSha"
                        :path="mediaPath"
                        :size="64"
                        :alt="data.node.label"
                    />
                </div>
                <span
                    v-else
                    class="flex h-6 w-6 shrink-0 items-center justify-center rounded-md"
                    :style="{ backgroundColor: softBg, color: accent }"
                    aria-hidden="true"
                >
                    <i class="bi text-xs" :class="icon" />
                </span>

                <div v-if="showLabel" class="min-w-0 flex-1">
                    <p
                        class="truncate font-mono font-semibold text-[var(--gf-text)]"
                        :class="isLowZoom ? 'text-[13px]' : 'text-xs'"
                    >
                        {{ data.node.label }}
                    </p>
                    <p v-if="!isLowZoom" class="flex items-center gap-1.5 text-[10px] text-[var(--gf-text-muted)]">
                        <span class="truncate">{{ formatEntityTypeLabel(kind) }}</span>
                        <span>·</span>
                        <span class="shrink-0 font-mono">{{ data.node.inDegree }}↙ {{ data.node.outDegree }}↗</span>
                    </p>
                </div>
                <div v-else class="min-w-0 flex-1">
                    <span class="font-mono text-[10px] text-[var(--gf-text-muted)]">{{ formatEntityTypeLabel(kind) }}</span>
                </div>

                <!-- Minimal semantic indicators (only when actionable) -->
                <span
                    v-if="healthColor"
                    class="flex h-4 min-w-4 shrink-0 items-center justify-center gap-0.5 rounded px-1 text-[9px] font-semibold"
                    :style="{ backgroundColor: `color-mix(in srgb, ${healthColor} 16%, transparent)`, color: healthColor }"
                    :title="$t('intelligence.graph.healthMode.findingCount', { count: healthFindingCount })"
                >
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

            <!-- High zoom detail footer: full relative path -->
            <p
                v-if="isHighZoom && showLabel && data.node.filePath"
                class="mt-1.5 truncate border-t border-[var(--gf-border)] pt-1 font-mono text-[10px] text-[var(--gf-text-muted)]"
            >
                {{ data.node.filePath }}
            </p>
        </div>
    </div>
</template>

<style scoped>
.blueprint-handle {
    width: 6px !important;
    height: 6px !important;
    border: 1.5px solid var(--gf-surface) !important;
    pointer-events: none;
}
</style>
