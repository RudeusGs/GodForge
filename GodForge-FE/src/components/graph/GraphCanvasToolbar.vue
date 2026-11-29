<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphLayoutMode } from '@/features/graph/graphLayout';
import { relationLegendEntries } from '@/features/graph/relationLabels';
import type { GraphMode, ZoomTier } from '@/features/graph/graphTypes';
import GraphModeSelector from '@/components/graph/GraphModeSelector.vue';

const props = defineProps<{
    navigatorOpen: boolean;
    inspectorOpen: boolean;
    activeTool: 'select' | 'pan';
    layoutMode: GraphLayoutMode;
    showGrid: boolean;
    snapToGrid: boolean;
    showLegend: boolean;
    toastMessage: string;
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
    (e: 'change-mode', mode: GraphMode): void;
    (e: 'toggle-health-only'): void;
}>();

const { t } = useI18n();

/**
 * The toolbar is ONE control surface.
 *
 * The previous implementation rendered the mode selector and the tool cluster as
 * two independent absolutely-positioned/floating bars that could occupy the same
 * region of the canvas at narrow widths, and the zoom cluster in the bottom-right
 * collided with the minimap. Now everything lives in a single flex row that wraps
 * deterministically, and the rarely-used display actions collapse into a "More"
 * menu below the large breakpoint so nothing is ever hidden without a path back.
 */
const moreOpen = ref(false);
const moreRef = ref<HTMLElement>();

const LAYOUTS: { mode: GraphLayoutMode; icon: string; label: string }[] = [
    { mode: 'LR', icon: 'bi-diagram-3', label: 'intelligence.graph.toolLayoutLR' },
    { mode: 'TB', icon: 'bi-diagram-2', label: 'intelligence.graph.toolLayoutTB' },
    { mode: 'radial', icon: 'bi-record-circle', label: 'intelligence.graph.toolLayoutRadial' },
];

const layoutLabel = computed(() => {
    const found = LAYOUTS.find(entry => entry.mode === props.layoutMode);
    return found ? t(found.label) : t('intelligence.graph.toolAutoLayout');
});

function onDocumentClick(event: MouseEvent) {
    if (!moreOpen.value) return;
    if (event.target instanceof Node && !moreRef.value?.contains(event.target)) moreOpen.value = false;
}

function onEscape(event: KeyboardEvent) {
    if (event.key === 'Escape' && moreOpen.value) moreOpen.value = false;
}
</script>

<template>
    <div class="graph-toolbar-layer" @click="onDocumentClick" @keydown="onEscape">
        <!-- Unified control bar: mode selector and tool clusters share one wrapping row. -->
        <div
            role="toolbar"
            :aria-label="$t('ui.canvasTools')"
            class="graph-toolbar"
        >
            <!-- Group 1: view mode -->
            <div class="graph-tool-group">
                <GraphModeSelector
                    :model-value="graphMode"
                    @update:model-value="emit('change-mode', $event)"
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
            </div>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Group 2: selection mode -->
            <div class="graph-tool-group" role="group" :aria-label="t('intelligence.graph.toolSelectionGroup')">
                <button type="button" class="gf-icon-btn" :aria-pressed="activeTool === 'select'" :aria-label="t('intelligence.graph.toolSelect')" :title="t('intelligence.graph.toolSelect')" @click="emit('set-tool', 'select')">
                    <i class="bi bi-cursor text-xs" aria-hidden="true" />
                </button>
                <button type="button" class="gf-icon-btn" :aria-pressed="activeTool === 'pan'" :aria-label="t('intelligence.graph.toolPan')" :title="t('intelligence.graph.toolPan')" @click="emit('set-tool', 'pan')">
                    <i class="bi bi-hand-index text-xs" aria-hidden="true" />
                </button>
            </div>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Group 3: layout -->
            <div class="graph-tool-group" role="group" :aria-label="`${t('intelligence.graph.toolAutoLayout')}: ${layoutLabel}`">
                <button
                    v-for="entry in LAYOUTS"
                    :key="entry.mode"
                    type="button"
                    class="gf-icon-btn"
                    :aria-pressed="layoutMode === entry.mode"
                    :aria-label="t(entry.label)"
                    :title="`${t('intelligence.graph.toolAutoLayout')}: ${t(entry.label)}`"
                    @click="emit('auto-layout', entry.mode)"
                >
                    <i class="bi text-xs" :class="entry.icon" aria-hidden="true" />
                </button>
                <button type="button" class="gf-icon-btn" :aria-label="t('intelligence.graph.toolResetLayout')" :title="t('intelligence.graph.toolResetLayout')" @click="emit('reset-layout')">
                    <i class="bi bi-arrow-counterclockwise text-xs" aria-hidden="true" />
                </button>
            </div>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Group 4: fit / navigation -->
            <div class="graph-tool-group" role="group" :aria-label="t('intelligence.graph.toolNavigationGroup')">
                <button type="button" class="gf-icon-btn" :aria-label="t('intelligence.graph.toolFit')" :title="t('intelligence.graph.toolFit')" @click="emit('fit-view')">
                    <i class="bi bi-aspect-ratio text-xs" aria-hidden="true" />
                </button>
                <button type="button" class="gf-icon-btn" :aria-pressed="navigatorOpen" :aria-label="t('intelligence.graph.toolNavigator')" :title="t('intelligence.graph.toolNavigator')" @click="emit('toggle-navigator')">
                    <i class="bi bi-layout-sidebar-inset text-xs" aria-hidden="true" />
                </button>
                <button type="button" class="gf-icon-btn" :aria-pressed="inspectorOpen" :aria-label="t('intelligence.graph.toolInspector')" :title="t('intelligence.graph.toolInspector')" @click="emit('toggle-inspector')">
                    <i class="bi bi-layout-sidebar-inset-reverse text-xs" aria-hidden="true" />
                </button>
            </div>

            <span class="graph-tool-divider graph-tool-divider--optional" aria-hidden="true" />

            <!-- Group 5: display settings (collapsed into "More" on narrow canvases) -->
            <div class="graph-tool-group graph-tool-group--optional" role="group" :aria-label="t('intelligence.graph.toolDisplayGroup')">
                <button type="button" class="gf-icon-btn" :aria-pressed="showGrid" :aria-label="t('intelligence.graph.toolGrid')" :title="t('intelligence.graph.toolGrid')" @click="emit('toggle-grid')">
                    <i class="bi bi-grid-3x3 text-xs" aria-hidden="true" />
                </button>
                <button type="button" class="gf-icon-btn" :aria-pressed="snapToGrid" :aria-label="t('intelligence.graph.toolSnap')" :title="t('intelligence.graph.toolSnap')" @click="emit('toggle-snap')">
                    <i class="bi bi-magnet text-xs" aria-hidden="true" />
                </button>
                <button type="button" class="gf-icon-btn" :aria-pressed="showLegend" :aria-label="t('intelligence.graph.toolLegend')" :title="t('intelligence.graph.toolLegend')" @click="emit('toggle-legend')">
                    <i class="bi bi-palette text-xs" aria-hidden="true" />
                </button>
            </div>

            <!-- More menu: the same actions remain reachable below the large breakpoint. -->
            <div ref="moreRef" class="graph-tool-more">
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-expanded="moreOpen"
                    aria-haspopup="menu"
                    :aria-label="t('common.actions.more')"
                    :title="t('common.actions.more')"
                    @click.stop="moreOpen = !moreOpen"
                >
                    <i class="bi bi-three-dots text-xs" aria-hidden="true" />
                </button>
                <div v-if="moreOpen" role="menu" class="graph-more-menu">
                    <p class="graph-more-heading">{{ t('intelligence.graph.toolDisplayGroup') }}</p>
                    <button role="menuitem" type="button" class="graph-more-item" :aria-pressed="showGrid" @click="emit('toggle-grid'); moreOpen = false">
                        <i class="bi bi-grid-3x3" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.toolGrid') }}</span>
                        <i v-if="showGrid" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
                    <button role="menuitem" type="button" class="graph-more-item" :aria-pressed="snapToGrid" @click="emit('toggle-snap'); moreOpen = false">
                        <i class="bi bi-magnet" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.toolSnap') }}</span>
                        <i v-if="snapToGrid" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
                    <button role="menuitem" type="button" class="graph-more-item" :aria-pressed="showLegend" @click="emit('toggle-legend'); moreOpen = false">
                        <i class="bi bi-palette" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.toolLegend') }}</span>
                        <i v-if="showLegend" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
                    <p class="graph-more-heading">{{ t('intelligence.graph.toolAutoLayout') }}</p>
                    <button v-for="entry in LAYOUTS" :key="entry.mode" role="menuitem" type="button" class="graph-more-item" :aria-pressed="layoutMode === entry.mode" @click="emit('auto-layout', entry.mode); moreOpen = false">
                        <i class="bi" :class="entry.icon" aria-hidden="true" />
                        <span>{{ t(entry.label) }}</span>
                        <i v-if="layoutMode === entry.mode" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
                </div>
            </div>
        </div>

        <!-- Zoom tier indicator: informational, never interactive, never overlapping. -->
        <span
            v-if="zoomTier"
            class="graph-zoom-tier"
            :title="t(`intelligence.graph.zoomTier${zoomTier.charAt(0).toUpperCase()}${zoomTier.slice(1)}Desc`)"
        >
            <i class="bi bi-layers" aria-hidden="true" />
            {{ t(`intelligence.graph.zoomTier${zoomTier.charAt(0).toUpperCase()}${zoomTier.slice(1)}`) }}
        </span>
        <!-- Legend popover -->
        <div v-if="showLegend" class="graph-legend">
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

        <!-- Transient canvas status -->
        <div v-if="toastMessage" class="graph-toast" role="status">
            {{ toastMessage }}
        </div>
    </div>
</template>

<style scoped>
/* One layer owns every floating canvas control so nothing can overlap anything else. */
.graph-toolbar-layer {
    position: absolute;
    inset: 12px 12px auto 12px;
    z-index: 20;
    display: flex;
    flex-direction: column;
    align-items: flex-start;
    gap: 8px;
    max-width: calc(100% - 24px);
    pointer-events: none;
}

.graph-toolbar {
    pointer-events: auto;
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 4px;
    min-width: 0;
    max-width: 100%;
    padding: 4px;
    border-radius: var(--gf-radius-md);
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-surface);
    box-shadow: var(--gf-shadow-float);
}

.graph-tool-group {
    display: flex;
    align-items: center;
    gap: 2px;
    min-width: 0;
}

.graph-tool-divider {
    width: 1px;
    height: 16px;
    background: var(--gf-border);
    flex: none;
}

.graph-tool-more {
    position: relative;
    pointer-events: auto;
}

.graph-more-menu {
    position: absolute;
    top: calc(100% + 6px);
    right: 0;
    z-index: 30;
    min-width: 208px;
    padding: 6px;
    border-radius: var(--gf-radius-md);
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-surface);
    box-shadow: var(--gf-shadow-float);
}

.graph-more-heading {
    margin: 4px 6px 2px;
    font-size: 10px;
    font-weight: 650;
    letter-spacing: 0.07em;
    text-transform: uppercase;
    color: var(--gf-text-muted);
}

.graph-more-item {
    display: flex;
    align-items: center;
    gap: 8px;
    width: 100%;
    padding: 6px 8px;
    border-radius: var(--gf-radius-sm);
    font-size: 12px;
    color: var(--gf-text-secondary);
    text-align: left;
    transition: background-color 0.14s ease, color 0.14s ease;
}

.graph-more-item:hover {
    background: var(--gf-canvas);
    color: var(--gf-text);
}

.graph-more-item[aria-pressed='true'] {
    color: var(--gf-brand);
    font-weight: 600;
}

.graph-zoom-tier {
    pointer-events: auto;
    display: inline-flex;
    align-items: center;
    gap: 4px;
    padding: 2px 8px;
    border-radius: var(--gf-radius-sm);
    border: 1px solid var(--gf-border);
    background: var(--gf-surface);
    font-size: 10px;
    color: var(--gf-text-muted);
}

.graph-legend {
    pointer-events: auto;
    width: 256px;
    max-width: 100%;
    max-height: min(50vh, 380px);
    overflow-y: auto;
    overscroll-behavior: contain;
    padding: 12px;
    border-radius: var(--gf-radius-md);
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-surface);
    box-shadow: var(--gf-shadow-float);
}

.graph-toast {
    pointer-events: none;
    max-width: 100%;
    padding: 4px 10px;
    border-radius: var(--gf-radius-sm);
    border: 1px solid color-mix(in srgb, var(--gf-brand) 40%, transparent);
    background: var(--gf-surface);
    font-size: 12px;
    font-weight: 500;
    color: var(--gf-brand);
    box-shadow: var(--gf-shadow-sm);
}

/* Below the large breakpoint the display actions move into the "More" menu so the
   bar never grows past the canvas width. */
@media (max-width: 1279px) {
    .graph-tool-group--optional,
    .graph-tool-divider--optional {
        display: none;
    }
}
</style>
