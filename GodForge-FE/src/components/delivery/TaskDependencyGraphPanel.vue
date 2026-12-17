<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type ScheduleImpactPreview,
    type TaskDependencyGraph,
    type TaskDependencyGraphNode,
} from '@/api/delivery.api';
import { workspaceError } from '@/features/workspace/workspaceState';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    projectId: string;
}>();

const emit = defineEmits<{
    (e: 'select-item', key: string): void;
}>();

const { t } = useI18n();
const loading = ref(false);
const error = ref('');
const graph = ref<TaskDependencyGraph | null>(null);

// Schedule impact what-if simulator (read-only preview)
const simKey = ref('');
const simDelayDays = ref<number>(3);
const simLoading = ref(false);
const simResult = ref<ScheduleImpactPreview | null>(null);
const simError = ref('');

async function load() {
    if (!props.projectId) return;
    loading.value = true;
    error.value = '';
    try {
        const res = await deliveryApi.getWorkItemDependencyGraph(props.projectId);
        graph.value = res.data;
        if (!simKey.value && graph.value.nodes.length > 0) {
            const firstCrit = graph.value.nodes.find(n => n.isCritical) ?? graph.value.nodes[0];
            if (firstCrit) simKey.value = firstCrit.key;
        }
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function runSimulation() {
    if (!simKey.value || simLoading.value) return;
    simLoading.value = true;
    simError.value = '';
    try {
        const res = await deliveryApi.previewScheduleImpact(props.projectId, {
            workItemKey: simKey.value,
            delayDays: Number(simDelayDays.value) || 0,
        });
        simResult.value = res.data;
    } catch (cause) {
        simError.value = workspaceError(cause);
    } finally {
        simLoading.value = false;
    }
}

// Compute clean layered SVG coordinates using topological depth (longest blocking path depth).
const layout = computed(() => {
    const g = graph.value;
    if (!g || g.nodes.length === 0) return { width: 640, height: 220, nodes: [] as Array<TaskDependencyGraphNode & { x: number; y: number }>, edges: [] as Array<{ id: string; x1: number; y1: number; x2: number; y2: number; isBlocking: boolean; isCritical: boolean; relationType: string }> };

    const depth = new Map<string, number>();
    const incoming = new Map<string, string[]>();
    for (const n of g.nodes) incoming.set(n.workItemId, []);
    for (const e of g.edges) {
        if (e.isBlocking && incoming.has(e.targetWorkItemId)) {
            incoming.get(e.targetWorkItemId)!.push(e.sourceWorkItemId);
        }
    }
    const visiting = new Set<string>();
    function calcDepth(id: string): number {
        if (depth.has(id)) return depth.get(id)!;
        if (visiting.has(id)) return 0;
        visiting.add(id);
        const preds = incoming.get(id) ?? [];
        const d = preds.length === 0 ? 0 : Math.max(...preds.map(p => calcDepth(p) + 1));
        visiting.delete(id);
        depth.set(id, d);
        return d;
    }
    for (const n of g.nodes) calcDepth(n.workItemId);

    const byLayer = new Map<number, TaskDependencyGraphNode[]>();
    for (const n of g.nodes) {
        const l = depth.get(n.workItemId) ?? 0;
        const bucket = byLayer.get(l) ?? [];
        bucket.push(n);
        byLayer.set(l, bucket);
    }

    const colWidth = 230;
    const rowHeight = 86;
    const padX = 20;
    const padY = 20;
    const nodeW = 196;
    const nodeH = 66;
    const positioned = new Map<string, TaskDependencyGraphNode & { x: number; y: number }>();

    let maxCols = 1;
    let maxRows = 1;
    for (const [layer, list] of byLayer.entries()) {
        maxCols = Math.max(maxCols, layer + 1);
        maxRows = Math.max(maxRows, list.length);
        list.forEach((n, idx) => {
            positioned.set(n.workItemId, {
                ...n,
                x: padX + layer * colWidth,
                y: padY + idx * rowHeight,
            });
        });
    }

    const edges = g.edges
        .map(e => {
            const s = positioned.get(e.sourceWorkItemId);
            const target = positioned.get(e.targetWorkItemId);
            if (!s || !target) return null;
            return {
                id: e.dependencyId,
                x1: s.x + nodeW,
                y1: s.y + nodeH / 2,
                x2: target.x,
                y2: target.y + nodeH / 2,
                isBlocking: e.isBlocking,
                isCritical: e.isCriticalEdge,
                relationType: e.relationType,
            };
        })
        .filter((e): e is NonNullable<typeof e> => e !== null);

    return {
        width: Math.max(680, padX * 2 + maxCols * colWidth),
        height: Math.max(220, padY * 2 + maxRows * rowHeight),
        nodes: Array.from(positioned.values()),
        edges,
    };
});

watch(() => props.projectId, () => { void load(); });
onMounted(() => { void load(); });
</script>

<template>
    <div class="space-y-4">
        <div class="flex flex-wrap items-center justify-between gap-2">
            <div>
                <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('delivery.cpm.title') }}</h2>
                <p class="mt-0.5 text-xs text-[var(--gf-text-muted)]">{{ t('delivery.cpm.disclosure') }}</p>
            </div>
            <button type="button" class="workspace-button text-xs" :disabled="loading" @click="load">
                <i class="bi bi-arrow-clockwise" aria-hidden="true" /> {{ t('common.actions.retry') }}
            </button>
        </div>

        <p v-if="error" role="alert" class="rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]">{{ error }}</p>
        <p v-else-if="loading && !graph" class="text-xs text-[var(--gf-text-muted)]">{{ t('common.status.loading') }}</p>

        <template v-else-if="graph">
            <!-- CPM Summary Metrics -->
            <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4 text-xs">
                <div class="workspace-panel !p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.cpm.status') }}</div>
                    <div class="mt-1 flex items-center gap-1.5">
                        <GfBadge :tone="graph.isCpmReliable ? 'success' : graph.hasCycle ? 'danger' : 'warning'">
                            {{ graph.cpmStatus }}
                        </GfBadge>
                    </div>
                </div>
                <div class="workspace-panel !p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.cpm.minDuration') }}</div>
                    <div class="mt-1 font-mono text-base font-bold">
                        {{ graph.projectMinimumDurationDays != null ? `${graph.projectMinimumDurationDays}d` : '—' }}
                    </div>
                    <div v-if="graph.projectedProjectFinishDate" class="text-[10px] text-[var(--gf-text-muted)]">
                        {{ graph.scheduleAnchorDate }} → {{ graph.projectedProjectFinishDate }}
                    </div>
                </div>
                <div class="workspace-panel !p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.cpm.durationCoverage') }}</div>
                    <div class="mt-1 font-mono text-base font-bold">{{ graph.nodesWithDuration }} / {{ graph.totalActiveNodes }}</div>
                    <div v-if="graph.nodesMissingDuration > 0" class="text-[10px] text-[var(--gf-warning)]">
                        {{ t('delivery.cpm.missingDurationNote', { count: graph.nodesMissingDuration }) }}
                    </div>
                </div>
                <div class="workspace-panel !p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.cpm.criticalPaths') }}</div>
                    <div class="mt-1 space-y-1">
                        <div v-for="(cp, idx) in graph.criticalPaths.slice(0, 2)" :key="idx" class="truncate font-mono text-[11px] text-[var(--gf-danger)]">
                            {{ cp.join(' → ') }}
                        </div>
                        <span v-if="graph.criticalPaths.length === 0" class="text-[var(--gf-text-muted)]">—</span>
                    </div>
                </div>
            </div>

            <!-- Interactive SVG Task Dependency Graph -->
            <div class="workspace-panel overflow-x-auto !p-3">
                <p v-if="graph.nodes.length === 0" class="py-8 text-center text-xs text-[var(--gf-text-muted)]">
                    {{ t('delivery.cpm.empty') }}
                </p>
                <svg v-else :width="layout.width" :height="layout.height" class="block">
                    <defs>
                        <marker id="cpm-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
                            <path d="M 0 0 L 10 5 L 0 10 z" fill="currentColor" />
                        </marker>
                    </defs>
                    <!-- Edges -->
                    <g>
                        <path
                            v-for="e in layout.edges"
                            :key="e.id"
                            :d="`M ${e.x1} ${e.y1} C ${(e.x1 + e.x2) / 2} ${e.y1}, ${(e.x1 + e.x2) / 2} ${e.y2}, ${e.x2} ${e.y2}`"
                            fill="none"
                            :stroke="e.isCritical ? 'var(--gf-danger)' : e.isBlocking ? 'var(--gf-brand)' : 'var(--gf-border-strong)'"
                            :stroke-width="e.isCritical ? 2.5 : 1.5"
                            :stroke-dasharray="e.isBlocking ? undefined : '4 3'"
                            :class="e.isCritical ? 'text-[var(--gf-danger)]' : 'text-[var(--gf-brand)]'"
                            marker-end="url(#cpm-arrow)"
                        />
                    </g>
                    <!-- Nodes -->
                    <g
                        v-for="n in layout.nodes"
                        :key="n.workItemId"
                        class="cursor-pointer"
                        @click="emit('select-item', n.key)"
                    >
                        <rect
                            :x="n.x"
                            :y="n.y"
                            width="196"
                            height="66"
                            rx="8"
                            fill="var(--gf-surface)"
                            :stroke="n.isCritical ? 'var(--gf-danger)' : n.isBlocked ? 'var(--gf-warning)' : 'var(--gf-border-strong)'"
                            :stroke-width="n.isCritical ? 2 : 1"
                        />
                        <text :x="n.x + 10" :y="n.y + 18" font-size="11" font-weight="700" fill="var(--gf-brand)" style="font-family: var(--gf-font-mono)">
                            {{ n.key }} {{ n.isCritical ? '★' : '' }}
                        </text>
                        <text :x="n.x + 186" :y="n.y + 18" text-anchor="end" font-size="10" fill="var(--gf-text-muted)" style="font-family: var(--gf-font-mono)">
                            {{ n.hasDuration ? `${n.durationDays}d` : '—' }}
                        </text>
                        <text :x="n.x + 10" :y="n.y + 36" font-size="11" fill="var(--gf-text)" style="font-family: var(--gf-font-sans)">
                            {{ n.title.length > 24 ? n.title.slice(0, 23) + '…' : n.title }}
                        </text>
                        <text :x="n.x + 10" :y="n.y + 54" font-size="10" fill="var(--gf-text-muted)" style="font-family: var(--gf-font-mono)">
                            <template v-if="n.hasDuration && n.earliestStartDay != null">
                                ES:{{ n.earliestStartDay }} EF:{{ n.earliestFinishDay }} F:{{ n.totalFloatDays }}
                            </template>
                            <template v-else>{{ n.status }}</template>
                        </text>
                    </g>
                </svg>
            </div>

            <!-- Schedule Impact Preview (What-If Simulation) -->
            <section v-if="graph.nodes.length > 0" class="workspace-panel space-y-3 text-xs">
                <div>
                    <h3 class="text-sm font-semibold">{{ t('delivery.cpm.whatIfTitle') }}</h3>
                    <p class="mt-0.5 text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.cpm.whatIfDesc') }}</p>
                </div>
                <div class="flex flex-wrap items-end gap-2">
                    <label class="text-[11px]">
                        {{ t('delivery.cpm.selectTask') }}
                        <select v-model="simKey" class="workspace-input mt-1 w-56 text-xs">
                            <option v-for="n in graph.nodes" :key="n.workItemId" :value="n.key">
                                {{ n.key }} · {{ n.title }}
                            </option>
                        </select>
                    </label>
                    <label class="text-[11px]">
                        {{ t('delivery.cpm.delayDays') }}
                        <input v-model.number="simDelayDays" type="number" min="0" max="120" step="1" class="workspace-input mt-1 w-24 font-mono text-xs" />
                    </label>
                    <button type="button" class="gf-btn-primary text-xs" :disabled="simLoading || !simKey" @click="runSimulation">
                        {{ t('delivery.cpm.previewImpact') }}
                    </button>
                </div>
                <p v-if="simError" class="text-[var(--gf-danger)]">{{ simError }}</p>
                <div v-if="simResult" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 space-y-2">
                    <div class="flex flex-wrap items-center gap-3 font-mono">
                        <span>{{ simResult.workItemKey }}: {{ simResult.baselineDurationDays }}d → {{ simResult.simulatedDurationDays }}d (+{{ simResult.delayDays }}d)</span>
                        <GfBadge :tone="simResult.projectDurationDeltaDays > 0 ? 'danger' : 'success'">
                            {{ t('delivery.cpm.projectDelta', { days: simResult.projectDurationDeltaDays }) }}
                        </GfBadge>
                        <GfBadge v-if="simResult.becomesCritical" tone="warning">{{ t('delivery.cpm.criticalBadge') }}</GfBadge>
                    </div>
                    <div v-if="simResult.affectedDownstreamKeys.length > 0" class="text-[11px] text-[var(--gf-text-secondary)]">
                        {{ t('delivery.cpm.affectedDownstream') }}: <span class="font-mono">{{ simResult.affectedDownstreamKeys.join(', ') }}</span>
                    </div>
                    <div v-if="simResult.impactedMilestones.length > 0" class="space-y-1">
                        <div v-for="ms in simResult.impactedMilestones" :key="ms.milestoneId" class="flex flex-wrap items-center gap-2 text-[11px]">
                            <GfBadge :tone="ms.breachesTargetDate ? 'danger' : 'warning'">{{ ms.title }}</GfBadge>
                            <span class="font-mono">{{ ms.baselineProjectedFinishDate || '—' }} → {{ ms.simulatedProjectedFinishDate || '—' }}</span>
                            <span v-if="ms.targetDate" class="text-[var(--gf-text-muted)]">(target {{ ms.targetDate }})</span>
                        </div>
                    </div>
                </div>
            </section>
        </template>
    </div>
</template>
