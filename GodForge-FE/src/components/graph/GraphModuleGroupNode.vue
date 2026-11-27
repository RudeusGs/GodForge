<script setup lang="ts">
import { computed } from 'vue';
import { Handle, Position } from '@vue-flow/core';
import { MODULE_GROUP_HEIGHT, MODULE_GROUP_WIDTH } from '@/features/graph/graphLayout';

export interface ModuleGroupNodeData {
    moduleKey: string;
    moduleLabel: string;
    nodeCount: number;
    collapsed: boolean;
}

const props = defineProps<{
    id: string;
    data: ModuleGroupNodeData;
}>();

const emit = defineEmits<{
    (e: 'expand', moduleKey: string): void;
}>();

const width = computed(() => (props.data.collapsed ? MODULE_GROUP_WIDTH : MODULE_GROUP_WIDTH));
</script>

<template>
    <div
        class="module-group-node relative flex select-none flex-col overflow-hidden rounded-lg border border-dashed border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)]"
        :style="{ width: `${width}px`, minHeight: `${MODULE_GROUP_HEIGHT}px` }"
        :title="data.moduleKey"
        :data-module-key="data.moduleKey"
        :data-module-collapsed="data.collapsed ? 'true' : 'false'"
    >
        <Handle type="target" :position="Position.Top" :connectable="false" class="module-handle" />
        <Handle type="source" :position="Position.Bottom" :connectable="false" class="module-handle" />

        <button
            type="button"
            class="flex w-full items-center gap-2 px-2.5 py-2 text-left"
            :aria-expanded="!data.collapsed"
            :title="$t('intelligence.graph.moduleExpand')"
            @click.stop="emit('expand', data.moduleKey)"
        >
            <i
                class="bi shrink-0 text-[11px] text-[var(--gf-text-secondary)]"
                :class="data.collapsed ? 'bi-folder2' : 'bi-folder2-open'"
                aria-hidden="true"
            />
            <span class="min-w-0 flex-1 truncate font-mono text-[11px] font-semibold text-[var(--gf-text)]">
                {{ data.moduleLabel }}
            </span>
            <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">
                {{ $t('intelligence.graph.moduleGroupNodeCount', { count: data.nodeCount }) }}
            </span>
        </button>
    </div>
</template>

<style scoped>
.module-handle {
    width: 6px !important;
    height: 6px !important;
    border: 1.5px solid var(--gf-surface) !important;
    pointer-events: none;
}
</style>
