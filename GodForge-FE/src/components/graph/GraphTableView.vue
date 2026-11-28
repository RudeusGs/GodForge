<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphEdgeItem, GraphNodeItem } from '@/api/intelligence.api';
import { normalizeRelationKind, relationColorVar } from '@/features/graph/relationLabels';
import { normalizeSeverity } from '@/features/graph/nodeVisuals';
import type { GraphMode, GraphNodeHealth } from '@/features/graph/graphTypes';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    nodes: GraphNodeItem[];
    edges: GraphEdgeItem[];
    isEdgeMissing: (edge: GraphEdgeItem) => boolean;
    isEdgeCycle: (edge: GraphEdgeItem) => boolean;
    graphMode: GraphMode;
    nodeHealthMap: Map<string, GraphNodeHealth>;
}>();

const emit = defineEmits<{
    (e: 'select-node', node: GraphNodeItem): void;
}>();

const { t } = useI18n();

const showHealthColumn = computed(() => props.graphMode === 'health');

function pickNode(nodeKey: string) {
    const found = props.nodes.find(x => x.nodeKey === nodeKey);
    if (found) emit('select-node', found);
}

function severityFor(nodeKey: string): string {
    return normalizeSeverity(props.nodeHealthMap.get(nodeKey)?.severity);
}

function severityLabel(severity: string): string {
    return t(`intelligence.graph.healthMode.severity${severity.charAt(0).toUpperCase()}${severity.slice(1)}`);
}

function severityTone(severity: string): 'danger' | 'warning' | 'brand' | 'neutral' {
    if (severity === 'critical') return 'danger';
    if (severity === 'warning') return 'warning';
    if (severity === 'info') return 'brand';
    return 'neutral';
}
</script>

<template>
    <div class="flex-1 overflow-auto p-5">
        <section class="workspace-panel mx-auto max-w-6xl overflow-x-auto">
            <table class="w-full text-left text-xs">
                <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                    <tr>
                        <th class="pb-2 pr-3">{{ t('intelligence.graph.tableSource') }}</th>
                        <th class="pb-2 pr-3">{{ t('intelligence.graph.tableRelation') }}</th>
                        <th class="pb-2 pr-3">{{ t('intelligence.graph.tableTarget') }}</th>
                        <th class="pb-2" :class="showHealthColumn ? 'pr-3' : ''">{{ t('intelligence.graph.tableFlags') }}</th>
                        <th v-if="showHealthColumn" class="pb-2">{{ t('intelligence.graph.tableSeverity') }}</th>
                    </tr>
                </thead>
                <tbody class="divide-y divide-[var(--gf-border)] font-mono">
                    <tr v-for="(edge, idx) in edges" :key="idx" class="hover:bg-[var(--gf-canvas)]">
                        <td class="py-2.5 pr-3">
                            <button type="button" class="text-left text-[var(--gf-brand)] hover:underline" @click="pickNode(edge.sourceNodeKey)">
                                {{ edge.sourceNodeKey }}
                            </button>
                        </td>
                        <td class="py-2.5 pr-3">
                            <GfBadge tone="neutral">
                                <span class="inline-flex items-center gap-1">
                                    <span
                                        class="h-1.5 w-1.5 rounded-full"
                                        :style="{ backgroundColor: relationColorVar(normalizeRelationKind(edge.relation)) }"
                                        aria-hidden="true"
                                    />
                                    {{ t(`intelligence.graph.relations.${normalizeRelationKind(edge.relation)}`) }}
                                </span>
                            </GfBadge>
                        </td>
                        <td class="py-2.5 pr-3">
                            <button type="button" class="text-left text-[var(--gf-text)] hover:text-[var(--gf-brand)] hover:underline" @click="pickNode(edge.targetNodeKey)">
                                {{ edge.targetNodeKey }}
                            </button>
                        </td>
                        <td class="py-2.5" :class="showHealthColumn ? 'pr-3' : ''">
                            <GfBadge v-if="isEdgeMissing(edge)" tone="danger">{{ t('intelligence.graph.missingBadge') }}</GfBadge>
                            <GfBadge v-else-if="isEdgeCycle(edge)" tone="warning">{{ t('intelligence.graph.inCycleBadge') }}</GfBadge>
                            <GfBadge v-else tone="success">{{ t('common.status.valid') }}</GfBadge>
                        </td>
                        <td v-if="showHealthColumn" class="py-2.5">
                            <GfBadge :tone="severityTone(severityFor(edge.targetNodeKey))">
                                {{ severityLabel(severityFor(edge.targetNodeKey)) }}
                            </GfBadge>
                        </td>
                    </tr>
                </tbody>
            </table>
        </section>
    </div>
</template>
