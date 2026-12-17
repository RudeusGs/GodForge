<script setup lang="ts">
import { computed } from 'vue';
import { Handle, Position } from '@vue-flow/core';
import { useI18n } from 'vue-i18n';
import type { ArchitectureNode } from '@/features/code-intelligence/architectureProjection';

/**
 * The architecture module node.
 *
 * <para>
 * The node shows the derived module with its real counts: how many files,
 * scripts, scenes and symbols it contains, and how many relationships leave
 * and enter it. Every count comes from the persisted module row, so the node
 * never claims a size the analysis did not measure.
 * </para>
 */

const props = defineProps<{
    id: string;
    data: {
        node: ArchitectureNode;
        selected: boolean;
        dimmed: boolean;
        incoming: number;
        outgoing: number;
        incomingReferences: number;
        outgoingReferences: number;
    };
}>();

const { t } = useI18n();

const module = computed(() => props.data.node.module);
</script>

<template>
    <div
        class="arch-node relative flex w-[236px] select-none overflow-hidden rounded-lg border bg-[var(--gf-surface)] transition-[box-shadow,border-color,opacity] duration-150"
        :class="[
            data.selected
                ? 'border-[var(--gf-selection)] shadow-[0_0_0_2px_var(--gf-brand-soft),var(--gf-shadow-md)]'
                : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-brand)]/70 shadow-[var(--gf-shadow-xs)]',
            data.dimmed ? 'opacity-30' : 'opacity-100',
        ]"
        :title="data.node.id"
        :data-module-node="data.node.id"
    >
        <Handle type="target" :position="Position.Left" :connectable="false" class="arch-handle" />
        <Handle type="source" :position="Position.Right" :connectable="false" class="arch-handle" />

        <div class="w-1 shrink-0 bg-[var(--gf-brand)]" aria-hidden="true" />

        <div class="min-w-0 flex-1 px-2.5 py-2">
            <div class="flex items-center gap-2">
                <span class="flex h-6 w-6 shrink-0 items-center justify-center rounded-md bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]" aria-hidden="true">
                    <i class="bi bi-folder2-open text-xs" />
                </span>
                <p class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">
                    {{ data.node.label }}
                </p>
            </div>

            <p class="mt-1 truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ data.node.id }}</p>

            <dl class="mt-1.5 grid grid-cols-4 gap-1 border-t border-[var(--gf-border)] pt-1.5 text-center">
                <div>
                    <dt class="text-[9px] uppercase tracking-wide text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.files') }}</dt>
                    <dd class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ module?.fileCount ?? 0 }}</dd>
                </div>
                <div>
                    <dt class="text-[9px] uppercase tracking-wide text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.scripts') }}</dt>
                    <dd class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ module?.scriptCount ?? 0 }}</dd>
                </div>
                <div>
                    <dt class="text-[9px] uppercase tracking-wide text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.scenes') }}</dt>
                    <dd class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ module?.sceneCount ?? 0 }}</dd>
                </div>
                <div>
                    <dt class="text-[9px] uppercase tracking-wide text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.symbols') }}</dt>
                    <dd class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ module?.symbolCount ?? 0 }}</dd>
                </div>
            </dl>

            <p class="mt-1.5 flex items-center justify-between font-mono text-[10px] text-[var(--gf-text-muted)]">
                <span>{{ t('intelligence.codeIntelligence.architecture.relationships') }}</span>
                <span class="flex items-center gap-1">
                    <i class="bi bi-arrow-down-right" aria-hidden="true" />{{ data.incomingReferences }}
                    <i class="bi bi-arrow-up-right ml-1" aria-hidden="true" />{{ data.outgoingReferences }}
                </span>
            </p>
        </div>
    </div>
</template>

<style scoped>
.arch-handle {
    width: 7px !important;
    height: 7px !important;
    border: 1.5px solid var(--gf-surface) !important;
    pointer-events: none;
}
</style>
