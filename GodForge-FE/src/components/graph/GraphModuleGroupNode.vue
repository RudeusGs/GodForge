<script setup lang="ts">
import { computed } from 'vue';
import { Handle, Position } from '@vue-flow/core';
import { useI18n } from 'vue-i18n';
import { MODULE_GROUP_HEIGHT, MODULE_GROUP_WIDTH } from '@/features/graph/graphLayout';
import { healthSeverityColorVar } from '@/features/graph/nodeVisuals';
import type { GraphModuleNodeData } from '@/features/graph/graphTypes';

export type ModuleGroupNodeData = GraphModuleNodeData;

const props = defineProps<{
    id: string;
    data: GraphModuleNodeData;
}>();

const emit = defineEmits<{
    (e: 'expand', moduleKey: string): void;
    (e: 'focus-module', moduleKey: string): void;
}>();

const { t } = useI18n();

const isLowZoom = computed(() => props.data.zoomTier === 'low');
const isHighZoom = computed(() => props.data.zoomTier === 'high');
const healthColor = computed(() =>
    props.data.worstSeverity && props.data.worstSeverity !== 'none'
        ? healthSeverityColorVar(props.data.worstSeverity)
        : null,
);

const compositionParts = computed(() => {
    const parts: string[] = [];
    if (props.data.sceneCount > 0) parts.push(t('intelligence.graph.moduleSceneCount', { count: props.data.sceneCount }));
    if (props.data.scriptCount > 0) parts.push(t('intelligence.graph.moduleScriptCount', { count: props.data.scriptCount }));
    if (props.data.assetCount > 0) parts.push(t('intelligence.graph.moduleAssetCount', { count: props.data.assetCount }));
    return parts.join(' · ');
});
</script>

<template>
    <div
        class="module-group-node group relative flex select-none flex-col justify-between overflow-hidden rounded-lg border transition-[box-shadow,border-color,opacity] duration-150"
        :class="[
            data.isExternal
                ? 'border-dashed bg-[var(--gf-surface-secondary)]'
                : 'bg-[var(--gf-surface)]',
            data.selected
                ? 'border-[var(--gf-selection)] shadow-[0_0_0_2px_var(--gf-brand-soft),var(--gf-shadow-md)]'
                : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]',
            data.dimmed ? 'opacity-25' : 'opacity-100',
        ]"
        :style="{ width: `${MODULE_GROUP_WIDTH}px`, minHeight: `${MODULE_GROUP_HEIGHT}px` }"
        :title="data.moduleKey"
        :data-module-node="data.moduleKey"
        :data-module-external="data.isExternal ? 'true' : 'false'"
        :data-zoom-tier="data.zoomTier"
    >
        <Handle type="target" :position="Position.Left" :connectable="false" class="module-handle" />
        <Handle type="source" :position="Position.Right" :connectable="false" class="module-handle" />

        <!-- Top semantic accent hairline -->
        <div
            class="h-0.5 w-full shrink-0"
            :style="{ backgroundColor: data.isExternal ? 'var(--gf-text-muted)' : data.inCycle ? 'var(--gf-warning)' : 'var(--gf-brand)' }"
            aria-hidden="true"
        />

        <div class="flex flex-1 flex-col justify-between px-3 py-2">
            <!-- Header row -->
            <div class="flex items-center gap-2">
                <span
                    class="flex h-6 w-6 shrink-0 items-center justify-center rounded-md"
                    :class="data.isExternal
                        ? 'bg-[var(--gf-surface)] text-[var(--gf-text-secondary)]'
                        : 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'"
                    aria-hidden="true"
                >
                    <i class="bi text-xs" :class="data.isExternal ? 'bi-box-arrow-up-right' : 'bi-folder2'" />
                </span>

                <div class="min-w-0 flex-1">
                    <p
                        class="truncate font-mono font-semibold text-[var(--gf-text)]"
                        :class="isLowZoom ? 'text-lg leading-tight font-bold' : 'text-xs'"
                    >
                        {{ data.moduleLabel }}
                    </p>
                    <p v-if="!isLowZoom && data.moduleKey !== data.moduleLabel" class="truncate font-mono text-[10px] text-[var(--gf-text-muted)]">
                        {{ data.moduleKey }}
                    </p>
                </div>

                <span
                    class="shrink-0 rounded bg-[var(--gf-surface-secondary)] px-1.5 py-0.5 font-mono font-semibold text-[var(--gf-text-secondary)]"
                    :class="isLowZoom ? 'text-sm' : 'text-[10px]'"
                >
                    {{ data.nodeCount }}
                </span>

                <span
                    v-if="data.inCycle"
                    class="flex h-4 w-4 shrink-0 items-center justify-center rounded bg-[var(--gf-warning-soft)] text-[var(--gf-warning)]"
                    :title="$t('ui.circularDependency')"
                >
                    <i class="bi bi-arrow-repeat text-[10px]" aria-hidden="true" />
                </span>

                <span
                    v-if="healthColor && data.findingCount > 0"
                    class="flex h-4 min-w-4 shrink-0 items-center justify-center rounded px-1 font-mono text-[9px] font-semibold"
                    :style="{ backgroundColor: `color-mix(in srgb, ${healthColor} 16%, transparent)`, color: healthColor }"
                    :title="t('intelligence.graph.healthMode.findingCount', { count: data.findingCount })"
                >
                    {{ data.findingCount }}
                </span>
            </div>

            <!-- Footer row (medium & high zoom) -->
            <div v-if="!isLowZoom" class="mt-1.5 flex items-center justify-between gap-2 border-t border-[var(--gf-border)] pt-1.5 text-[10px] text-[var(--gf-text-muted)]">
                <span class="truncate">
                    <template v-if="data.isExternal && data.linkCount">
                        {{ t('intelligence.graph.externalLinksCount', { count: data.linkCount }) }}
                    </template>
                    <template v-else-if="isHighZoom && compositionParts">
                        {{ compositionParts }}
                    </template>
                    <template v-else>
                        {{ t('intelligence.graph.moduleFilesCount', { count: data.nodeCount }) }}
                        <template v-if="data.inModuleCount || data.outModuleCount">
                            · {{ data.inModuleCount }}↙ {{ data.outModuleCount }}↗
                        </template>
                    </template>
                </span>

                <button
                    type="button"
                    class="inline-flex shrink-0 items-center gap-0.5 rounded px-1.5 py-0.5 text-[10px] font-medium text-[var(--gf-brand)] transition hover:bg-[var(--gf-brand-soft)]"
                    :title="data.isExternal ? t('intelligence.graph.expandExternalModule') : t('intelligence.graph.exploreModule')"
                    @click.stop="data.isExternal ? emit('expand', data.moduleKey) : emit('focus-module', data.moduleKey)"
                >
                    <i class="bi" :class="data.isExternal ? 'bi-plus-lg' : 'bi-arrow-right-short'" aria-hidden="true" />
                    <span>{{ data.isExternal ? t('intelligence.graph.expandShort') : t('intelligence.graph.exploreShort') }}</span>
                </button>
            </div>
        </div>
    </div>
</template>

<style scoped>
.module-handle {
    width: 6px !important;
    height: 6px !important;
    background: var(--gf-brand) !important;
    border: 1.5px solid var(--gf-surface) !important;
    pointer-events: none;
}
</style>
