<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import type { GraphLayoutMode } from '@/features/graph/graphLayout';
import { relationLegendEntries } from '@/features/graph/relationLabels';
import type { GraphMode, ZoomTier } from '@/features/graph/graphTypes';
import GraphModeSelector from '@/components/graph/GraphModeSelector.vue';

defineProps<{
    navigatorOpen: boolean;
    inspectorOpen: boolean;
    activeTool: 'select' | 'pan';
    layoutMode: GraphLayoutMode;
    showGrid: boolean;
    snapToGrid: boolean;
    showLegend: boolean;
    toastMessage: string;
    currentZoomPct: number;
    graphMode: GraphMode;
    zoomTier: ZoomTier;
    healthOnly: boolean;
    healthFindingCount: number;
}>();

const emit = defineEmits<{
    (e: 'toggle-navigator'): void;
    (e: 'toggle-inspector'): void;
    (e: 'set-tool', tool: 'select' | 'pan'): void;
    (e: 'auto-layout', mode: GraphLayoutMode): void;
    (e: 'toggle-grid'): void;
    (e: 'toggle-snap'): void;
    (e: 'fit-view'): void;
    (e: 'reset-layout'): void;
    (e: 'toggle-legend'): void;
    (e: 'zoom-in'): void;
    (e: 'zoom-out'): void;
    (e: 'zoom-preset', value: string): void;
    (e: 'change-mode', mode: GraphMode): void;
    (e: 'toggle-health-only'): void;
}>();

const { t } = useI18n();

function onZoomSelect(event: Event) {
    const val = (event.target as HTMLSelectElement).value;
    if (val) emit('zoom-preset', val);
}
</script>

<template>
    <!-- Floating Top-Left Visualization Mode Switcher -->
    <div class="absolute left-3 top-3 z-20 flex items-center gap-1.5">
        <GraphModeSelector
            :model-value="graphMode"
            @update:model-value="emit('change-mode', $event)"
            @change="emit('change-mode', $event)"
        />
        <button
            v-if="graphMode === 'health'"
            type="button"
            class="gf-icon-btn"
            :aria-pressed="healthOnly"
            :aria-label="t('intelligence.graph.healthMode.filterChip')"
            :title="healthOnly ? t('intelligence.graph.healthMode.filterChipActive') : t('intelligence.graph.healthMode.filterChip')"
            :data-health-only="healthOnly ? 'true' : 'false'"
            @click="emit('toggle-health-only')"
        >
            <i class="bi bi-funnel text-xs" aria-hidden="true" />
            <span v-if="healthFindingCount" class="ml-0.5 font-mono text-[10px]">{{ healthFindingCount }}</span>
        </button>
        <span
            class="hidden rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)]/90 px-2 py-1 text-[10px] text-[var(--gf-text-muted)] lg:inline-flex lg:items-center lg:gap-1"
            :title="t(`intelligence.graph.zoomTier${zoomTier.charAt(0).toUpperCase()}${zoomTier.slice(1)}Desc`)"
        >
            <i class="bi bi-layers text-[10px]" aria-hidden="true" />
            {{ t(`intelligence.graph.zoomTier${zoomTier.charAt(0).toUpperCase()}${zoomTier.slice(1)}`) }}
        </span>
    </div>

    <!-- Floating Top-Center Contextual Toolbar -->
    <div
        role="toolbar"
        :aria-label="$t('ui.canvasTools')"
        class="absolute left-1/2 top-3 z-20 flex max-w-[calc(100%-24px)] -translate-x-1/2 items-center gap-1 overflow-x-auto rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)]/95 p-1 shadow-[var(--gf-shadow-float)] backdrop-blur-sm"
    >
        <button type="button" class="gf-icon-btn" :aria-pressed="navigatorOpen" :aria-label="t('intelligence.graph.toolNavigator')" :title="t('intelligence.graph.toolNavigator')" @click="emit('toggle-navigator')">
            <i class="bi bi-layout-sidebar-inset text-xs" aria-hidden="true" />
        </button>
        <span class="mx-0.5 h-4 w-px bg-[var(--gf-border)]" aria-hidden="true" />
        <button type="button" class="gf-icon-btn" :aria-pressed="activeTool === 'select'" :aria-label="t('intelligence.graph.toolSelect')" :title="t('intelligence.graph.toolSelect')" @click="emit('set-tool', 'select')">
            <i class="bi bi-cursor text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-pressed="activeTool === 'pan'" :aria-label="t('intelligence.graph.toolPan')" :title="t('intelligence.graph.toolPan')" @click="emit('set-tool', 'pan')">
            <i class="bi bi-hand-index text-xs" aria-hidden="true" />
        </button>
        <span class="mx-0.5 h-4 w-px bg-[var(--gf-border)]" aria-hidden="true" />
        <button type="button" class="gf-icon-btn" :aria-pressed="layoutMode === 'LR'" :aria-label="t('intelligence.graph.toolLayoutLR')" :title="`${t('intelligence.graph.toolAutoLayout')}: ${t('intelligence.graph.toolLayoutLR')}`" @click="emit('auto-layout', 'LR')">
            <i class="bi bi-diagram-3 text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-pressed="layoutMode === 'TB'" :aria-label="t('intelligence.graph.toolLayoutTB')" :title="`${t('intelligence.graph.toolAutoLayout')}: ${t('intelligence.graph.toolLayoutTB')}`" @click="emit('auto-layout', 'TB')">
            <i class="bi bi-diagram-2 text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-pressed="layoutMode === 'radial'" :aria-label="t('intelligence.graph.toolLayoutRadial')" :title="`${t('intelligence.graph.toolAutoLayout')}: ${t('intelligence.graph.toolLayoutRadial')}`" @click="emit('auto-layout', 'radial')">
            <i class="bi bi-record-circle text-xs" aria-hidden="true" />
        </button>
        <span class="mx-0.5 h-4 w-px bg-[var(--gf-border)]" aria-hidden="true" />
        <button type="button" class="gf-icon-btn" :aria-pressed="showGrid" :aria-label="t('intelligence.graph.toolGrid')" :title="t('intelligence.graph.toolGrid')" @click="emit('toggle-grid')">
            <i class="bi bi-grid-3x3 text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-pressed="snapToGrid" :aria-label="t('intelligence.graph.toolSnap')" :title="t('intelligence.graph.toolSnap')" @click="emit('toggle-snap')">
            <i class="bi bi-magnet text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-label="t('intelligence.graph.toolResetLayout')" :title="t('intelligence.graph.toolResetLayout')" @click="emit('reset-layout')">
            <i class="bi bi-arrow-counterclockwise text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-pressed="showLegend" :aria-label="t('intelligence.graph.toolLegend')" :title="t('intelligence.graph.toolLegend')" @click="emit('toggle-legend')">
            <i class="bi bi-palette text-xs" aria-hidden="true" />
        </button>
        <button type="button" class="gf-icon-btn" :aria-pressed="inspectorOpen" :aria-label="t('intelligence.graph.toolInspector')" :title="t('intelligence.graph.toolInspector')" @click="emit('toggle-inspector')">
            <i class="bi bi-layout-sidebar-inset-reverse text-xs" aria-hidden="true" />
        </button>
    </div>

    <!-- Floating Legend Popover -->
    <div v-if="showLegend" class="absolute left-3 top-14 z-20 w-64 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-3 text-xs shadow-[var(--gf-shadow-float)]">
        <p class="mb-2 font-semibold text-[var(--gf-text)]">{{ t('intelligence.graph.toolLegend') }}</p>
        <ul class="space-y-1.5 text-[11px] text-[var(--gf-text-secondary)]">
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-scene)]" /> {{ t('intelligence.graph.typeScene') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-script)]" /> {{ t('intelligence.graph.typeScript') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-resource)]" /> {{ t('intelligence.graph.typeResource') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-shader)]" /> {{ t('intelligence.graph.typeShader') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-texture)]" /> {{ t('intelligence.graph.typeTexture') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-audio)]" /> {{ t('intelligence.graph.typeAudio') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-missing)]" /> {{ t('intelligence.graph.typeMissing') }}</li>
        </ul>

        <p class="mb-1.5 mt-3 border-t border-[var(--gf-border)] pt-2 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
            {{ t('intelligence.graph.tableRelation') }}
        </p>
        <ul class="space-y-1 text-[11px] text-[var(--gf-text-secondary)]">
            <li v-for="entry in relationLegendEntries()" :key="entry.kind" class="flex items-center gap-2">
                <span class="h-2.5 w-2.5 rounded-full" :style="{ backgroundColor: entry.colorVar }" />
                <i class="bi text-[10px]" :class="entry.iconClass" aria-hidden="true" />
                {{ t(`intelligence.graph.relations.${entry.kind}`) }}
            </li>
        </ul>

        <p class="mb-1.5 mt-3 border-t border-[var(--gf-border)] pt-2 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
            {{ t('intelligence.graph.healthMode.title') }}
        </p>
        <ul class="space-y-1 text-[11px] text-[var(--gf-text-secondary)]">
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-danger)]" /> {{ t('intelligence.graph.healthMode.severityCritical') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-warning)]" /> {{ t('intelligence.graph.healthMode.severityWarning') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-brand)]" /> {{ t('intelligence.graph.healthMode.severityInfo') }}</li>
            <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-text-muted)]" /> {{ t('intelligence.graph.healthMode.severityNone') }}</li>
        </ul>

        <p class="mt-2.5 border-t border-[var(--gf-border)] pt-2 text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.graph.layoutSavedHint') }}</p>
    </div>

    <!-- Floating Bottom-Left Read-only Notice / Toast -->
    <div class="pointer-events-none absolute bottom-3 left-3 z-20 flex items-center gap-2">
        <span v-if="toastMessage" role="status" class="rounded-md border border-[var(--gf-brand)]/40 bg-[var(--gf-surface)] px-2.5 py-1 text-xs font-medium text-[var(--gf-brand)] shadow-[var(--gf-shadow-sm)]">
            {{ toastMessage }}
        </span>
        <span v-else class="hidden max-w-64 truncate rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)]/90 px-2.5 py-1 text-[10px] text-[var(--gf-text-muted)] 2xl:inline-block">
            {{ t('intelligence.graph.layoutSavedHint') }}
        </span>
    </div>

    <!-- Single Bottom-Right Zoom & Fit Control Bar -->
    <div class="absolute bottom-3 right-3 z-20 flex items-center gap-1 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)]/95 p-1 shadow-[var(--gf-shadow-sm)]">
        <button type="button" class="gf-icon-btn h-7 w-7" :aria-label="t('intelligence.graph.zoomOut')" :title="t('intelligence.graph.zoomOut')" @click="emit('zoom-out')">
            <i class="bi bi-dash text-sm" aria-hidden="true" />
        </button>
        <select
            :aria-label="t('intelligence.graph.zoomPreset')"
            class="h-7 cursor-pointer rounded bg-transparent px-1 font-mono text-xs font-medium text-[var(--gf-text)] focus:outline-none"
            :value="''"
            @change="onZoomSelect"
        >
            <option value="" disabled>{{ currentZoomPct }}%</option>
            <option value="0.25">25%</option>
            <option value="0.5">50%</option>
            <option value="0.75">75%</option>
            <option value="1">100%</option>
            <option value="1.5">150%</option>
            <option value="2">200%</option>
            <option value="fit">{{ t('intelligence.graph.toolFit') }}</option>
        </select>
        <button type="button" class="gf-icon-btn h-7 w-7" :aria-label="t('intelligence.graph.zoomIn')" :title="t('intelligence.graph.zoomIn')" @click="emit('zoom-in')">
            <i class="bi bi-plus text-sm" aria-hidden="true" />
        </button>
        <button type="button" class="rounded px-2 py-1 text-[11px] font-medium text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" :title="t('intelligence.graph.toolFit')" @click="emit('fit-view')">
            {{ t('intelligence.graph.toolFit') }}
        </button>
    </div>
</template>
