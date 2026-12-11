<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphLayoutMode } from '@/features/graph/graphLayout';
import { relationLegendEntries } from '@/features/graph/relationLabels';
import type { AssetVisualMode, GraphMode } from '@/features/graph/graphTypes';

defineProps<{
    navigatorOpen: boolean;
    inspectorOpen: boolean;
    activeTool: 'select' | 'pan';
    layoutMode: GraphLayoutMode;
    showNodeLabels: boolean;
    showEdgeLabels: boolean;
    showGrid: boolean;
    snapToGrid: boolean;
    showMinimap: boolean;
    showLegend: boolean;
    assetVisualMode: AssetVisualMode;
    toastMessage: string;
    graphMode: GraphMode;
    healthOnly: boolean;
    healthFindingCount: number;
}>();

const emit = defineEmits<{
    (e: 'toggle-navigator'): void;
    (e: 'toggle-inspector'): void;
    (e: 'set-tool', tool: 'select' | 'pan'): void;
    (e: 'auto-layout', mode: GraphLayoutMode): void;
    (e: 'reset-layout'): void;
    (e: 'fit-view'): void;
    (e: 'toggle-node-labels'): void;
    (e: 'toggle-edge-labels'): void;
    (e: 'toggle-grid'): void;
    (e: 'toggle-snap'): void;
    (e: 'toggle-minimap'): void;
    (e: 'toggle-legend'): void;
    (e: 'set-asset-visual-mode', mode: AssetVisualMode): void;
    (e: 'toggle-health-only'): void;
    (e: 'open-path-finder'): void;
}>();

const { t } = useI18n();
const layoutOpen = ref(false);
const moreOpen = ref(false);
const toolbarRef = ref<HTMLElement | null>(null);

const LAYOUTS: { mode: GraphLayoutMode; icon: string; label: string }[] = [
    { mode: 'LR', icon: 'bi-diagram-3', label: 'intelligence.graph.toolLayoutLR' },
    { mode: 'TB', icon: 'bi-diagram-2', label: 'intelligence.graph.toolLayoutTB' },
    { mode: 'radial', icon: 'bi-record-circle', label: 'intelligence.graph.toolLayoutRadial' },
];

const VISUAL_MODES: { mode: AssetVisualMode; label: string }[] = [
    { mode: 'icons', label: 'intelligence.media.visualIcons' },
    { mode: 'hover', label: 'intelligence.media.visualHover' },
    { mode: 'thumbnails', label: 'intelligence.media.visualThumbnails' },
];

function onDocumentClick(e: MouseEvent) {
    if (!layoutOpen.value && !moreOpen.value) return;
    if (e.target instanceof Node && !toolbarRef.value?.contains(e.target)) {
        layoutOpen.value = false;
        moreOpen.value = false;
    }
}

function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Escape') {
        layoutOpen.value = false;
        moreOpen.value = false;
    }
}

onMounted(() => {
    document.addEventListener('click', onDocumentClick);
    window.addEventListener('keydown', onKeyDown);
});

onUnmounted(() => {
    document.removeEventListener('click', onDocumentClick);
    window.removeEventListener('keydown', onKeyDown);
});
</script>

<template>
    <div ref="toolbarRef" class="graph-toolbar-layer">
        <!-- Single compact essential floating control group -->
        <div
            role="toolbar"
            :aria-label="$t('ui.canvasTools')"
            class="graph-toolbar"
        >
            <!-- Navigator toggle -->
            <button
                type="button"
                class="gf-icon-btn !h-7 !w-7"
                :aria-pressed="navigatorOpen"
                :aria-label="t('intelligence.graph.toolNavigator')"
                :title="t('intelligence.graph.toolNavigator')"
                @click="emit('toggle-navigator')"
            >
                <i class="bi bi-layout-sidebar-inset text-xs" aria-hidden="true" />
            </button>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Select / Pan -->
            <button
                type="button"
                class="gf-icon-btn !h-7 !w-7"
                :aria-pressed="activeTool === 'select'"
                :aria-label="t('intelligence.graph.toolSelect')"
                :title="t('intelligence.graph.toolSelect')"
                @click="emit('set-tool', 'select')"
            >
                <i class="bi bi-cursor text-xs" aria-hidden="true" />
            </button>
            <button
                type="button"
                class="gf-icon-btn !h-7 !w-7"
                :aria-pressed="activeTool === 'pan'"
                :aria-label="t('intelligence.graph.toolPan')"
                :title="t('intelligence.graph.toolPan')"
                @click="emit('set-tool', 'pan')"
            >
                <i class="bi bi-hand-index text-xs" aria-hidden="true" />
            </button>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Layout menu -->
            <div class="relative">
                <button
                    type="button"
                    class="gf-icon-btn !h-7 !w-7"
                    :aria-expanded="layoutOpen"
                    aria-haspopup="menu"
                    :aria-label="t('intelligence.graph.toolAutoLayout')"
                    :title="t('intelligence.graph.toolAutoLayout')"
                    @click.stop="layoutOpen = !layoutOpen; moreOpen = false"
                >
                    <i class="bi bi-diagram-3 text-xs" aria-hidden="true" />
                </button>
                <div v-if="layoutOpen" role="menu" class="graph-more-menu !left-0 !right-auto">
                    <p class="graph-more-heading">{{ t('intelligence.graph.toolAutoLayout') }}</p>
                    <button
                        v-for="entry in LAYOUTS"
                        :key="entry.mode"
                        role="menuitem"
                        type="button"
                        class="graph-more-item"
                        :aria-pressed="layoutMode === entry.mode"
                        @click="emit('auto-layout', entry.mode); layoutOpen = false"
                    >
                        <i class="bi" :class="entry.icon" aria-hidden="true" />
                        <span>{{ t(entry.label) }}</span>
                        <i v-if="layoutMode === entry.mode" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
                    <div class="my-1 border-t border-[var(--gf-border)]" />
                    <button
                        role="menuitem"
                        type="button"
                        class="graph-more-item"
                        @click="emit('reset-layout'); layoutOpen = false"
                    >
                        <i class="bi bi-arrow-counterclockwise" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.toolResetLayout') }}</span>
                    </button>
                </div>
            </div>

            <!-- Fit view -->
            <button
                type="button"
                class="gf-icon-btn !h-7 !w-7"
                :aria-label="t('intelligence.graph.toolFit')"
                :title="t('intelligence.graph.toolFit')"
                @click="emit('fit-view')"
            >
                <i class="bi bi-aspect-ratio text-xs" aria-hidden="true" />
            </button>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Toggle node labels / Toggle edge labels -->
            <button
                type="button"
                class="gf-icon-btn !h-7 !w-7"
                :aria-pressed="showNodeLabels"
                :aria-label="t('intelligence.graph.toolNodeLabels')"
                :title="t('intelligence.graph.toolNodeLabels')"
                data-testid="toggle-node-labels-btn"
                @click="emit('toggle-node-labels')"
            >
                <i class="bi bi-card-text text-xs" aria-hidden="true" />
            </button>
            <button
                type="button"
                class="gf-icon-btn !h-7 !w-7"
                :aria-pressed="showEdgeLabels"
                :aria-label="t('intelligence.graph.toolEdgeLabels')"
                :title="t('intelligence.graph.toolEdgeLabels')"
                data-testid="toggle-edge-labels-btn"
                @click="emit('toggle-edge-labels')"
            >
                <i class="bi bi-tag text-xs" aria-hidden="true" />
            </button>

            <span class="graph-tool-divider" aria-hidden="true" />

            <!-- Overflow menu for secondary display actions -->
            <div class="graph-tool-more">
                <button
                    type="button"
                    class="gf-icon-btn !h-7 !w-7"
                    :aria-expanded="moreOpen"
                    aria-haspopup="menu"
                    :aria-label="t('common.actions.more')"
                    :title="t('common.actions.more')"
                    data-testid="canvas-overflow-menu-btn"
                    @click.stop="moreOpen = !moreOpen; layoutOpen = false"
                >
                    <i class="bi bi-three-dots text-xs" aria-hidden="true" />
                </button>
                <div v-if="moreOpen" role="menu" class="graph-more-menu !left-0 !right-auto">
                    <p class="graph-more-heading">{{ t('intelligence.graph.toolDisplayGroup') }}</p>
                    <button role="menuitem" type="button" class="graph-more-item" :aria-pressed="showMinimap" @click="emit('toggle-minimap'); moreOpen = false">
                        <i class="bi bi-map" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.toolMinimap') }}</span>
                        <i v-if="showMinimap" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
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
                    <button
                        v-if="graphMode === 'health'"
                        role="menuitem"
                        type="button"
                        class="graph-more-item"
                        :aria-pressed="healthOnly"
                        @click="emit('toggle-health-only'); moreOpen = false"
                    >
                        <i class="bi bi-heart-pulse" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.healthMode.filterChip') }} ({{ healthFindingCount }})</span>
                        <i v-if="healthOnly" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>

                    <div class="my-1 border-t border-[var(--gf-border)]" />
                    <p class="graph-more-heading">{{ t('intelligence.media.visualModeLabel') }}</p>
                    <button
                        v-for="vm in VISUAL_MODES"
                        :key="vm.mode"
                        role="menuitem"
                        type="button"
                        class="graph-more-item"
                        :aria-pressed="assetVisualMode === vm.mode"
                        @click="emit('set-asset-visual-mode', vm.mode); moreOpen = false"
                    >
                        <i class="bi bi-image" aria-hidden="true" />
                        <span>{{ t(vm.label) }}</span>
                        <i v-if="assetVisualMode === vm.mode" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>

                    <div class="my-1 border-t border-[var(--gf-border)]" />
                    <button role="menuitem" type="button" class="graph-more-item" @click="emit('open-path-finder'); moreOpen = false">
                        <i class="bi bi-signpost-split" aria-hidden="true" />
                        <span>{{ t('intelligence.paths.title') }}</span>
                    </button>
                    <button role="menuitem" type="button" class="graph-more-item" :aria-pressed="inspectorOpen" @click="emit('toggle-inspector'); moreOpen = false">
                        <i class="bi bi-layout-sidebar-inset-reverse" aria-hidden="true" />
                        <span>{{ t('intelligence.graph.toolInspector') }}</span>
                        <i v-if="inspectorOpen" class="bi bi-check-lg ms-auto" aria-hidden="true" />
                    </button>
                </div>
            </div>
        </div>

        <!-- Legend popover (only when explicitly toggled on) -->
        <div v-if="showLegend" class="graph-legend">
            <div class="mb-2 flex items-center justify-between">
                <p class="text-xs font-semibold text-[var(--gf-text)]">{{ t('intelligence.graph.toolLegend') }}</p>
                <button type="button" class="text-[var(--gf-text-muted)] hover:text-[var(--gf-text)]" @click="emit('toggle-legend')">
                    <i class="bi bi-x text-sm" aria-hidden="true" />
                </button>
            </div>
            <ul class="space-y-1 text-[11px] text-[var(--gf-text-secondary)]">
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-scene)]" /> {{ t('intelligence.graph.typeScene') }}</li>
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-script)]" /> {{ t('intelligence.graph.typeScript') }}</li>
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-resource)]" /> {{ t('intelligence.graph.typeResource') }}</li>
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-shader)]" /> {{ t('intelligence.graph.typeShader') }}</li>
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-texture)]" /> {{ t('intelligence.graph.typeTexture') }}</li>
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-audio)]" /> {{ t('intelligence.graph.typeAudio') }}</li>
                <li class="flex items-center gap-2"><span class="h-2.5 w-2.5 rounded-sm bg-[var(--gf-node-missing)]" /> {{ t('intelligence.graph.typeMissing') }}</li>
            </ul>

            <p class="mb-1.5 mt-2.5 border-t border-[var(--gf-border)] pt-2 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('intelligence.graph.tableRelation') }}
            </p>
            <ul class="space-y-1 text-[11px] text-[var(--gf-text-secondary)]">
                <li v-for="entry in relationLegendEntries()" :key="entry.kind" class="flex items-center gap-2">
                    <span class="h-2 w-2 rounded-full" :style="{ backgroundColor: entry.colorVar }" />
                    <span>{{ t(`intelligence.graph.relations.${entry.kind}`) }}</span>
                </li>
            </ul>
            <p class="mt-2 border-t border-[var(--gf-border)] pt-2 text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.graph.layoutSavedHint') }}</p>
        </div>

        <!-- Transient canvas status -->
        <div v-if="toastMessage" class="graph-toast" role="status">
            {{ toastMessage }}
        </div>
    </div>
</template>

<style scoped>
.graph-toolbar-layer {
    position: absolute;
    inset: 10px auto auto 10px;
    z-index: 20;
    display: flex;
    flex-direction: column;
    align-items: flex-start;
    gap: 6px;
    max-width: calc(100% - 20px);
    pointer-events: none;
}

.graph-toolbar {
    pointer-events: auto;
    display: inline-flex;
    align-items: center;
    gap: 2px;
    padding: 3px;
    border-radius: var(--gf-radius-md);
    border: 1px solid var(--gf-border-strong);
    background: color-mix(in srgb, var(--gf-surface) 95%, transparent);
    backdrop-filter: blur(6px);
    box-shadow: var(--gf-shadow-sm);
}

.graph-tool-divider {
    width: 1px;
    height: 14px;
    margin: 0 2px;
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
    min-width: 212px;
    padding: 5px;
    border-radius: var(--gf-radius-md);
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-surface);
    box-shadow: var(--gf-shadow-float);
}

.graph-more-heading {
    margin: 4px 6px 2px;
    font-size: 10px;
    font-weight: 650;
    letter-spacing: 0.06em;
    text-transform: uppercase;
    color: var(--gf-text-muted);
}

.graph-more-item {
    display: flex;
    align-items: center;
    gap: 8px;
    width: 100%;
    padding: 5px 8px;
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

.graph-legend {
    pointer-events: auto;
    width: 244px;
    max-width: 100%;
    max-height: min(50vh, 360px);
    overflow-y: auto;
    overscroll-behavior: contain;
    padding: 10px 12px;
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
    font-size: 11px;
    font-weight: 500;
    color: var(--gf-brand);
    box-shadow: var(--gf-shadow-sm);
}
</style>
