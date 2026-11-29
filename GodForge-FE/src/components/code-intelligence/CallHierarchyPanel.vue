<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { CallHierarchy, CallHierarchyNode } from '@/api/codeIntelligence.api';
import GfBadge from '@/components/ui/GfBadge.vue';

/**
 * The Call Hierarchy panel.
 *
 * <para>
 * The panel shows the <em>static</em> call graph around one function. It
 * never implies that an outgoing call always executes, and it never implies
 * an execution order from the layout: it is a bounded relation view.
 * </para>
 */

const props = defineProps<{
    hierarchy: CallHierarchy | null;
    loading?: boolean;
    depth: number;
}>();

const emit = defineEmits<{
    (e: 'open-symbol', node: CallHierarchyNode): void;
    (e: 'update:depth', depth: number): void;
}>();

const { t } = useI18n();

const callers = computed(() => props.hierarchy?.callers ?? []);
const callees = computed(() => props.hierarchy?.callees ?? []);

function resolutionTone(status: string): 'success' | 'warning' | 'danger' | 'neutral' {
    switch (status) {
        case 'resolved': return 'success';
        case 'inferred':
        case 'multiple_candidates':
        case 'dynamic': return 'warning';
        case 'unresolved': return 'danger';
        default: return 'neutral';
    }
}
</script>

<template>
    <div class="space-y-3">
        <div class="flex items-center justify-between gap-2">
            <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('intelligence.codeIntelligence.callHierarchy.title') }}
            </h3>
            <div class="flex items-center gap-1" role="group" :aria-label="t('intelligence.codeIntelligence.callHierarchy.depth')">
                <button
                    v-for="option in [1, 2, 3, 4]"
                    :key="option"
                    type="button"
                    class="workspace-button min-h-6 px-1.5 py-0.5 font-mono text-[10px]"
                    :aria-pressed="depth === option"
                    @click="emit('update:depth', option)"
                >
                    {{ option }}
                </button>
            </div>
        </div>

        <div v-if="loading" class="space-y-2" role="status">
            <div class="h-3.5 w-3/4 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            <div class="h-3.5 w-1/2 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
        </div>

        <div v-else-if="!hierarchy" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-muted)]">
            {{ t('intelligence.codeIntelligence.callHierarchy.empty') }}
        </div>

        <template v-else>
            <!-- The selected function stays visually central. -->
            <div class="rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] p-2.5">
                <p class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ hierarchy.qualifiedName }}</p>
                <p class="mt-0.5 truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ hierarchy.filePath }}</p>
            </div>

            <p v-if="hierarchy.isTruncated" class="rounded-md border border-[var(--gf-warning)]/35 bg-[var(--gf-warning-soft)] px-2.5 py-1.5 text-[11px] text-[var(--gf-warning)]">
                {{ t('intelligence.codeIntelligence.callHierarchy.truncated') }}
            </p>

            <div>
                <h4 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.callHierarchy.callers', { count: callers.length }) }}
                </h4>
                <ul v-if="callers.length" class="mt-1.5 space-y-1">
                    <li v-for="node in callers" :key="node.symbolId">
                        <button
                            type="button"
                            class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                            @click="emit('open-symbol', node)"
                        >
                            <span class="flex min-w-0 items-center gap-1.5">
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ node.depth }}</span>
                                <span class="truncate font-mono text-[11px] text-[var(--gf-text)]">{{ node.qualifiedName }}</span>
                            </span>
                            <GfBadge :tone="resolutionTone(node.resolutionStatus)">
                                {{ t(`intelligence.codeIntelligence.resolution.${node.resolutionStatus}`) }}
                            </GfBadge>
                        </button>
                    </li>
                </ul>
                <p v-else class="mt-1 text-[11px] text-[var(--gf-text-muted)]">—</p>
            </div>

            <div>
                <h4 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.callHierarchy.callees', { count: callees.length }) }}
                </h4>
                <ul v-if="callees.length" class="mt-1.5 space-y-1">
                    <li v-for="node in callees" :key="node.symbolId">
                        <button
                            type="button"
                            class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                            @click="emit('open-symbol', node)"
                        >
                            <span class="flex min-w-0 items-center gap-1.5">
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ node.depth }}</span>
                                <span class="truncate font-mono text-[11px] text-[var(--gf-text)]">{{ node.qualifiedName }}</span>
                            </span>
                            <GfBadge :tone="resolutionTone(node.resolutionStatus)">
                                {{ t(`intelligence.codeIntelligence.resolution.${node.resolutionStatus}`) }}
                            </GfBadge>
                        </button>
                    </li>
                </ul>
                <p v-else class="mt-1 text-[11px] text-[var(--gf-text-muted)]">—</p>
            </div>

            <p class="text-[10px] leading-relaxed text-[var(--gf-text-muted)]">
                {{ t('intelligence.codeIntelligence.callHierarchy.disclaimer') }}
            </p>
        </template>
    </div>
</template>
