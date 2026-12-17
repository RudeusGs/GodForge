<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type Milestone,
    type ProgressSnapshotPoint,
    type ProjectPlan,
    type ProjectPlanVersion,
    type ProjectProgress,
    type Sprint,
    type WorkItemSummary,
} from '@/api/delivery.api';
import { useWorkspaceContext } from '@/features/workspace/context';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { workspaceError } from '@/features/workspace/workspaceState';
import { formatLocaleDate } from '@/i18n';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import TaskDependencyGraphPanel from '@/components/delivery/TaskDependencyGraphPanel.vue';

const route = useRoute();
const router = useRouter();
const { t } = useI18n();
const context = useWorkspaceContext();

const orgId = computed(() => String(route.params.organizationId ?? ''));
const projectId = computed(() => String(route.params.projectId ?? ''));

const loading = ref(true);
const error = ref('');
const projectName = ref('');
const projectRole = ref('');
const projectActive = ref(true);

const perms = useProjectPermissions({
    role: () => projectRole.value,
    mutable: () => projectActive.value,
});

const plan = ref<ProjectPlan | null>(null);
const versions = ref<ProjectPlanVersion[]>([]);
const milestones = ref<Milestone[]>([]);
const sprints = ref<Sprint[]>([]);
const progress = ref<ProjectProgress | null>(null);
const history = ref<ProgressSnapshotPoint[]>([]);
const workItems = ref<WorkItemSummary[]>([]);

const activeTab = ref<'roadmap' | 'plan' | 'progress' | 'cpm'>('roadmap');
const collapsedMilestones = ref<Record<string, boolean>>({});

const busy = ref(false);
const actionError = ref('');
const actionSuccess = ref('');

// Plan editor form
const planForm = ref({
    title: '',
    objectives: '',
    plannedStartDate: '',
    plannedEndDate: '',
    projectTimezone: 'UTC',
    assumptions: '',
    changeSummary: '',
    changeReason: '',
});
const baselineReason = ref('');

// New milestone form
const showNewMilestone = ref(false);
const msForm = ref({
    title: '',
    description: '',
    startDate: '',
    targetDate: '',
    plannedWeight: '' as string | number,
    deliveryCriteriaText: '',
});

// Optional sprint form
const showNewSprint = ref(false);
const sprintForm = ref({
    name: '',
    goal: '',
    milestoneId: '',
    startDate: '',
    endDate: '',
    capacityEffort: '' as string | number,
});

// Timeline range bounds computed from plan/milestones/work items
const timelineBounds = computed(() => {
    const dates: number[] = [];
    const push = (d?: string | null) => {
        if (!d) return;
        const ms = Date.parse(d);
        if (Number.isFinite(ms)) dates.push(ms);
    };
    push(plan.value?.plannedStartDate);
    push(plan.value?.plannedEndDate);
    for (const m of milestones.value) { push(m.startDate); push(m.targetDate); }
    for (const w of workItems.value) { push(w.startDate); push(w.dueDate); }
    if (dates.length < 2) {
        const now = Date.now();
        return { min: now, max: now + 30 * 86400_000 };
    }
    const min = Math.min(...dates);
    const max = Math.max(...dates);
    return { min, max: max > min ? max : min + 7 * 86400_000 };
});

function ganttBarStyle(start?: string | null, end?: string | null) {
    if (!start && !end) return { left: '0%', width: '0%' };
    const { min, max } = timelineBounds.value;
    const span = Math.max(1, max - min);
    const parsedStart = start ? Date.parse(start) : NaN;
    const parsedEnd = end ? Date.parse(end) : NaN;
    if (Number.isNaN(parsedStart) && Number.isNaN(parsedEnd)) return { left: '0%', width: '0%' };
    const s = !Number.isNaN(parsedStart) ? parsedStart : parsedEnd - 3 * 86400_000;
    const e = !Number.isNaN(parsedEnd) ? parsedEnd : s + 3 * 86400_000;
    const leftPct = Math.max(0, Math.min(96, ((s - min) / span) * 100));
    const widthPct = Math.max(3, Math.min(100 - leftPct, ((Math.max(e, s + 86400_000) - s) / span) * 100));
    return { left: `${leftPct.toFixed(1)}%`, width: `${widthPct.toFixed(1)}%` };
}

// Burnup SVG chart coordinates over genuine persisted snapshots
const burnupPoints = computed(() => {
    const pts = history.value;
    if (pts.length === 0) return { planned: '', accepted: '', baseline: '' };
    const maxVal = Math.max(1, ...pts.map(p => Math.max(p.totalPlannedEffort, p.baselinePlannedEffort, p.acceptedEffort)));
    const xAt = (i: number) => pts.length === 1 ? 150 : 12 + (i / (pts.length - 1)) * 276;
    const yAt = (v: number) => 92 - (v / maxVal) * 78;
    return {
        planned: pts.map((p, i) => `${xAt(i).toFixed(1)},${yAt(p.totalPlannedEffort).toFixed(1)}`).join(' '),
        accepted: pts.map((p, i) => `${xAt(i).toFixed(1)},${yAt(p.acceptedEffort).toFixed(1)}`).join(' '),
        baseline: pts.map((p, i) => `${xAt(i).toFixed(1)},${yAt(p.baselinePlannedEffort).toFixed(1)}`).join(' '),
    };
});

function itemsForMilestone(msId: string) {
    return workItems.value.filter(w => w.milestoneId === msId);
}

async function init() {
    loading.value = true;
    error.value = '';
    try {
        const resolved = await context.resolve(orgId.value, projectId.value);
        projectName.value = resolved.project.name;
        projectRole.value = resolved.project.currentUserRole;
        projectActive.value = resolved.project.status === 'active' && resolved.org.status === 'active';
        await reloadAll();
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function reloadAll() {
    const [planRes, verRes, msRes, spRes, progRes, histRes, wiRes] = await Promise.all([
        deliveryApi.getPlan(projectId.value).catch(() => ({ data: null })),
        deliveryApi.listPlanVersions(projectId.value).catch(() => ({ data: [] })),
        deliveryApi.listMilestones(projectId.value).catch(() => ({ data: [] })),
        deliveryApi.listSprints(projectId.value).catch(() => ({ data: [] })),
        deliveryApi.getProgress(projectId.value).catch(() => ({ data: null })),
        deliveryApi.getProgressHistory(projectId.value, 90).catch(() => ({ data: [] })),
        deliveryApi.listWorkItems(projectId.value, { page: 1, pageSize: 100 }).catch(() => ({ data: [] })),
    ]);

    plan.value = planRes.data;
    versions.value = verRes.data ?? [];
    milestones.value = msRes.data ?? [];
    sprints.value = spRes.data ?? [];
    progress.value = progRes.data;
    history.value = histRes.data ?? [];
    workItems.value = wiRes.data ?? [];

    if (plan.value) {
        planForm.value = {
            title: plan.value.title,
            objectives: plan.value.objectives,
            plannedStartDate: plan.value.plannedStartDate ?? '',
            plannedEndDate: plan.value.plannedEndDate ?? '',
            projectTimezone: plan.value.projectTimezone,
            assumptions: plan.value.assumptions,
            changeSummary: '',
            changeReason: '',
        };
    }
}

async function savePlan() {
    if (!plan.value || busy.value) return;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        await deliveryApi.upsertPlan(projectId.value, {
            title: planForm.value.title,
            objectives: planForm.value.objectives,
            plannedStartDate: planForm.value.plannedStartDate || null,
            plannedEndDate: planForm.value.plannedEndDate || null,
            projectTimezone: planForm.value.projectTimezone || 'UTC',
            phases: plan.value.phases,
            deliveryCriteria: plan.value.deliveryCriteria,
            acceptanceCriteria: plan.value.acceptanceCriteria,
            assumptions: planForm.value.assumptions,
            changeSummary: planForm.value.changeSummary.trim() || undefined,
            changeReason: planForm.value.changeReason.trim() || undefined,
            expectedVersion: plan.value.version,
        });
        actionSuccess.value = t('delivery.planning.planSaved');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function approveBaseline() {
    if (busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.approveBaseline(projectId.value, {
            changeSummary: `Approved Baseline`,
            changeReason: baselineReason.value.trim() || 'Owner approved delivery baseline',
        });
        baselineReason.value = '';
        actionSuccess.value = t('delivery.planning.baselineApproved');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function createMilestone() {
    if (!msForm.value.title.trim() || busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.createMilestone(projectId.value, {
            title: msForm.value.title.trim(),
            description: msForm.value.description.trim(),
            startDate: msForm.value.startDate || null,
            targetDate: msForm.value.targetDate || null,
            plannedWeight: msForm.value.plannedWeight !== '' ? Number(msForm.value.plannedWeight) : null,
            deliveryCriteria: msForm.value.deliveryCriteriaText.split('\n').map(s => s.trim()).filter(Boolean),
        });
        showNewMilestone.value = false;
        msForm.value = { title: '', description: '', startDate: '', targetDate: '', plannedWeight: '', deliveryCriteriaText: '' };
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function acceptMilestone(id: string) {
    if (busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.acceptMilestone(projectId.value, id, 'Accepted via planning workspace');
        actionSuccess.value = t('delivery.planning.milestoneAccepted');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function cancelMilestone(id: string) {
    if (busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.cancelMilestone(projectId.value, id, 'Cancelled by project manager');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function createSprint() {
    if (!sprintForm.value.name.trim() || busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.createSprint(projectId.value, {
            name: sprintForm.value.name.trim(),
            goal: sprintForm.value.goal.trim(),
            milestoneId: sprintForm.value.milestoneId || null,
            startDate: sprintForm.value.startDate || null,
            endDate: sprintForm.value.endDate || null,
            capacityEffort: sprintForm.value.capacityEffort !== '' ? Number(sprintForm.value.capacityEffort) : null,
        });
        showNewSprint.value = false;
        sprintForm.value = { name: '', goal: '', milestoneId: '', startDate: '', endDate: '', capacityEffort: '' };
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function captureSnapshot() {
    if (busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.captureProgressSnapshot(projectId.value);
        actionSuccess.value = t('delivery.planning.snapshotCaptured');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

watch(
    () => [route.query.tab, route.query.milestone],
    ([tabQ]) => {
        if (typeof tabQ === 'string' && ['roadmap', 'plan', 'progress', 'cpm'].includes(tabQ)) {
            activeTab.value = tabQ as typeof activeTab.value;
        } else if (tabQ === 'milestones' || tabQ === 'sprints') {
            activeTab.value = 'roadmap';
        }
    },
    { immediate: true },
);

onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div class="space-y-5">
            <div class="flex flex-wrap items-center justify-between gap-3">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">
                        {{ projectName }} · {{ t('delivery.planning.title') }}
                    </h1>
                    <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.planning.subtitle') }}</p>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                    <div class="inline-flex rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5 text-xs">
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'roadmap' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'roadmap'">{{ t('delivery.planning.tabRoadmap') }}</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'plan' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'plan'">{{ t('delivery.planning.tabPlan') }}</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'progress' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'progress'">{{ t('delivery.planning.tabProgress') }}</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'cpm' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'cpm'">{{ t('delivery.cpm.tabLabel') }}</button>
                    </div>
                    <button v-if="perms.canManageMilestones.value" type="button" class="gf-btn-primary text-xs" @click="showNewMilestone = !showNewMilestone">
                        + {{ t('delivery.planning.newMilestone') }}
                    </button>
                </div>
            </div>

            <p v-if="actionError" role="alert" class="rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3.5 py-2 text-xs text-[var(--gf-danger)]">{{ actionError }}</p>
            <p v-if="actionSuccess" role="status" class="rounded-md border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-3.5 py-2 text-xs text-[var(--gf-success)]">{{ actionSuccess }}</p>

            <!-- CPM & Schedule Impact Preview Tab -->
            <section v-if="activeTab === 'cpm'" class="workspace-panel">
                <TaskDependencyGraphPanel
                    :project-id="projectId"
                    @select-item="(k) => router.push({ name: 'projectWorkItems', params: { organizationId: orgId, projectId }, query: { item: k } })"
                />
            </section>

            <!-- Explainable Progress Strip -->
            <section v-if="progress" class="workspace-panel space-y-3">
                <div class="flex flex-wrap items-center justify-between gap-2">
                    <div class="flex flex-wrap items-center gap-2">
                        <h2 class="text-sm font-semibold">{{ t('delivery.planning.officialProgress') }}</h2>
                        <GfBadge :tone="progress.progressState === 'not_planned' ? 'neutral' : 'brand'">
                            {{ progress.progressState === 'not_planned' ? t('delivery.planning.notPlanned') : `${progress.officialProgressPercent}%` }}
                        </GfBadge>
                        <GfBadge v-if="progress.plannedProgressPercent != null" tone="neutral">
                            {{ t('delivery.planning.planned') }}: {{ progress.plannedProgressPercent }}%
                        </GfBadge>
                        <GfBadge v-if="progress.scheduleVariancePercent != null" :tone="progress.scheduleVariancePercent >= 0 ? 'success' : 'warning'">
                            {{ t('delivery.planning.variance') }}: {{ progress.scheduleVariancePercent >= 0 ? '+' : '' }}{{ progress.scheduleVariancePercent }}%
                        </GfBadge>
                    </div>
                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ progress.projectTimezone }} · {{ progress.asOfDate }}</span>
                </div>

                <div class="grid gap-3 text-xs sm:grid-cols-3 lg:grid-cols-6">
                    <div class="gf-card-elevated p-2.5"><div class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.acceptedEffort') }}</div><div class="mt-0.5 font-mono font-bold">{{ progress.acceptedPlannedEffort }} / {{ progress.totalCurrentPlannedEffort }}</div></div>
                    <div class="gf-card-elevated p-2.5"><div class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.wipEffort') }}</div><div class="mt-0.5 font-mono font-bold">{{ progress.inProgressEffort }}</div></div>
                    <div class="gf-card-elevated p-2.5"><div class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.reviewPending') }}</div><div class="mt-0.5 font-mono font-bold">{{ progress.reviewPendingEffort }}</div></div>
                    <div class="gf-card-elevated p-2.5"><div class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.awaitingAcceptance') }}</div><div class="mt-0.5 font-mono font-bold">{{ progress.awaitingAcceptanceEffort }}</div></div>
                    <div class="gf-card-elevated p-2.5"><div class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.blockedEffort') }}</div><div class="mt-0.5 font-mono font-bold text-[var(--gf-danger)]">{{ progress.blockedEffort }}</div></div>
                    <div class="gf-card-elevated p-2.5"><div class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.scopeGrowth') }}</div><div class="mt-0.5 font-mono font-bold">+{{ progress.addedScopeEffort }} / -{{ progress.removedScopeEffort }}</div></div>
                </div>
                <p class="text-[11px] text-[var(--gf-text-muted)]">{{ progress.estimationDisclosure }}</p>
            </section>

            <!-- Create Milestone Form -->
            <section v-if="showNewMilestone" class="workspace-panel space-y-3 text-xs">
                <h2 class="text-sm font-semibold">{{ t('delivery.planning.newMilestone') }}</h2>
                <div class="grid gap-3 md:grid-cols-4">
                    <label class="md:col-span-2">{{ t('delivery.work.fieldTitle') }}<input v-model="msForm.title" type="text" class="workspace-input mt-1 text-xs" /></label>
                    <label>{{ t('delivery.planning.startDate') }}<input v-model="msForm.startDate" type="date" class="workspace-input mt-1 text-xs" /></label>
                    <label>{{ t('delivery.planning.targetDate') }}<input v-model="msForm.targetDate" type="date" class="workspace-input mt-1 text-xs" /></label>
                </div>
                <textarea v-model="msForm.description" rows="2" class="workspace-input text-xs" :placeholder="t('delivery.work.fieldDescription')" />
                <div class="flex justify-end gap-2">
                    <button type="button" class="workspace-button text-xs" @click="showNewMilestone = false">{{ t('common.actions.cancel') }}</button>
                    <button type="button" class="gf-btn-primary text-xs" :disabled="busy || !msForm.title.trim()" @click="createMilestone">{{ t('common.actions.save') }}</button>
                </div>
            </section>

            <!-- ROADMAP & GANTT TIMELINE TAB -->
            <div v-if="activeTab === 'roadmap'" class="space-y-4">
                <section class="workspace-panel space-y-3">
                    <div class="flex items-center justify-between">
                        <h2 class="text-sm font-semibold">{{ t('delivery.planning.milestonesTimeline') }}</h2>
                        <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                            {{ new Date(timelineBounds.min).toISOString().slice(0, 10) }} → {{ new Date(timelineBounds.max).toISOString().slice(0, 10) }}
                        </span>
                    </div>

                    <p v-if="milestones.length === 0" class="py-6 text-center text-xs text-[var(--gf-text-muted)]">{{ t('delivery.planning.noMilestones') }}</p>

                    <div v-else class="space-y-3">
                        <article v-for="ms in milestones" :key="ms.id" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs">
                            <div class="flex flex-wrap items-center justify-between gap-2">
                                <button type="button" class="flex items-center gap-2 text-left" @click="collapsedMilestones[ms.id] = !collapsedMilestones[ms.id]">
                                    <i :class="collapsedMilestones[ms.id] ? 'bi bi-chevron-right' : 'bi bi-chevron-down'" />
                                    <span class="font-semibold text-[var(--gf-text)]">{{ ms.title }}</span>
                                    <GfBadge :tone="ms.status === 'accepted' ? 'success' : ms.status === 'cancelled' ? 'neutral' : 'brand'">{{ ms.status }}</GfBadge>
                                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                                        {{ ms.progressPercent != null ? `${ms.progressPercent}%` : t('delivery.planning.notPlanned') }} ({{ ms.acceptedItems }}/{{ ms.totalItems }})
                                    </span>
                                </button>
                                <div class="flex items-center gap-1.5">
                                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ ms.startDate || '—' }} → {{ ms.targetDate || '—' }}</span>
                                    <button v-if="perms.canAcceptWorkItems.value && ms.status !== 'accepted' && ms.status !== 'cancelled'" type="button" class="workspace-button !py-0.5 text-[11px]" :disabled="busy" @click="acceptMilestone(ms.id)">
                                        {{ t('delivery.planning.acceptMilestone') }}
                                    </button>
                                    <button v-if="perms.canManageMilestones.value && ms.status !== 'cancelled'" type="button" class="workspace-button !py-0.5 text-[11px] text-[var(--gf-danger)]" :disabled="busy" @click="cancelMilestone(ms.id)">
                                        {{ t('common.actions.cancel') }}
                                    </button>
                                </div>
                            </div>

                            <!-- Milestone Gantt Track -->
                            <div class="relative mt-2 h-4 w-full overflow-hidden rounded bg-[var(--gf-surface-secondary)]">
                                <div
                                    class="absolute top-0.5 h-3 rounded bg-[var(--gf-brand)]/75"
                                    :style="ganttBarStyle(ms.startDate, ms.targetDate)"
                                />
                            </div>

                            <!-- Child Work Items Timeline -->
                            <div v-if="!collapsedMilestones[ms.id] && itemsForMilestone(ms.id).length" class="mt-2.5 space-y-1.5 border-t border-[var(--gf-border)] pt-2">
                                <div v-for="wi in itemsForMilestone(ms.id)" :key="wi.id" class="grid grid-cols-12 items-center gap-2 text-[11px]">
                                    <router-link class="col-span-5 truncate font-mono text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: orgId, projectId }, query: { item: wi.key } }">
                                        {{ wi.key }} · {{ wi.title }}
                                    </router-link>
                                    <div class="relative col-span-5 h-3 rounded bg-[var(--gf-surface)]">
                                        <div
                                            class="absolute top-0.5 h-2 rounded"
                                            :class="wi.status === 'done' ? 'bg-[var(--gf-success)]' : wi.isBlocked ? 'bg-[var(--gf-danger)]' : 'bg-[var(--gf-info)]'"
                                            :style="ganttBarStyle(wi.startDate || ms.startDate, wi.dueDate || ms.targetDate)"
                                        />
                                    </div>
                                    <span class="col-span-2 text-right font-mono text-[var(--gf-text-muted)]">{{ wi.dueDate || '—' }}</span>
                                </div>
                            </div>
                        </article>
                    </div>
                </section>

                <!-- Optional Sprints Section -->
                <section class="workspace-panel space-y-3 text-xs">
                    <div class="flex items-center justify-between">
                        <h2 class="text-sm font-semibold">{{ t('delivery.planning.optionalSprints') }}</h2>
                        <button v-if="perms.canManageMilestones.value" type="button" class="workspace-button !py-1 text-xs" @click="showNewSprint = !showNewSprint">+ {{ t('delivery.planning.newSprint') }}</button>
                    </div>
                    <div v-if="showNewSprint" class="grid gap-2 rounded bg-[var(--gf-canvas)] p-3 md:grid-cols-4">
                        <input v-model="sprintForm.name" type="text" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.planning.sprintName')" />
                        <input v-model="sprintForm.startDate" type="date" class="workspace-input !mt-0 text-xs" />
                        <input v-model="sprintForm.endDate" type="date" class="workspace-input !mt-0 text-xs" />
                        <button type="button" class="gf-btn-primary text-xs" :disabled="busy || !sprintForm.name.trim()" @click="createSprint">{{ t('common.actions.save') }}</button>
                    </div>
                    <div v-if="sprints.length" class="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
                        <div v-for="sp in sprints" :key="sp.id" class="gf-card-elevated p-3">
                            <div class="flex items-center justify-between"><span class="font-semibold">{{ sp.name }}</span><GfBadge tone="neutral">{{ sp.status }}</GfBadge></div>
                            <p class="mt-1 font-mono text-[11px] text-[var(--gf-text-muted)]">{{ sp.startDate || '—' }} → {{ sp.endDate || '—' }} · {{ sp.acceptedEffort }}/{{ sp.plannedEffort }}</p>
                        </div>
                    </div>
                    <p v-else class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.sprintsOptionalHint') }}</p>
                </section>
            </div>

            <!-- PROJECT PLAN & BASELINE TAB -->
            <div v-else-if="activeTab === 'plan'" class="grid gap-4 lg:grid-cols-3 text-xs">
                <section class="workspace-panel space-y-3 lg:col-span-2">
                    <div class="flex items-center justify-between">
                        <h2 class="text-sm font-semibold">{{ t('delivery.planning.planDetails') }}</h2>
                        <GfBadge v-if="plan?.approvedBaselineVersionNumber" tone="success">
                            Baseline v{{ plan.approvedBaselineVersionNumber }}
                        </GfBadge>
                    </div>
                    <div class="grid gap-3 sm:grid-cols-2">
                        <label>{{ t('delivery.work.fieldTitle') }}<input v-model="planForm.title" type="text" class="workspace-input mt-1 text-xs" :disabled="!perms.canManagePlans.value" /></label>
                        <label>{{ t('delivery.planning.timezone') }}<input v-model="planForm.projectTimezone" type="text" class="workspace-input mt-1 font-mono text-xs" :disabled="!perms.canManagePlans.value" /></label>
                        <label>{{ t('delivery.planning.startDate') }}<input v-model="planForm.plannedStartDate" type="date" class="workspace-input mt-1 text-xs" :disabled="!perms.canManagePlans.value" /></label>
                        <label>{{ t('delivery.planning.targetDate') }}<input v-model="planForm.plannedEndDate" type="date" class="workspace-input mt-1 text-xs" :disabled="!perms.canManagePlans.value" /></label>
                    </div>
                    <label class="block">{{ t('delivery.planning.objectives') }}<textarea v-model="planForm.objectives" rows="3" class="workspace-input mt-1 text-xs" :disabled="!perms.canManagePlans.value" /></label>
                    <label class="block">{{ t('delivery.planning.assumptions') }}<textarea v-model="planForm.assumptions" rows="2" class="workspace-input mt-1 text-xs" :disabled="!perms.canManagePlans.value" /></label>

                    <div v-if="perms.canManagePlans.value" class="grid gap-2 border-t border-[var(--gf-border)] pt-3 sm:grid-cols-2">
                        <input v-model="planForm.changeSummary" type="text" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.planning.changeSummaryPlaceholder')" />
                        <input v-model="planForm.changeReason" type="text" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.planning.changeReasonPlaceholder')" />
                        <div class="flex gap-2 sm:col-span-2">
                            <button type="button" class="gf-btn-primary text-xs" :disabled="busy" @click="savePlan">{{ t('delivery.planning.savePlanBtn') }}</button>
                            <input v-model="baselineReason" type="text" class="workspace-input !mt-0 flex-1 text-xs" :placeholder="t('delivery.planning.baselineReasonPlaceholder')" />
                            <button type="button" class="workspace-button text-xs" :disabled="busy" @click="approveBaseline">{{ t('delivery.planning.approveBaselineBtn') }}</button>
                        </div>
                    </div>
                </section>

                <section class="workspace-panel space-y-2">
                    <h2 class="text-sm font-semibold">{{ t('delivery.planning.versionHistory') }}</h2>
                    <ul class="space-y-2">
                        <li v-for="v in versions" :key="v.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <div class="flex items-center justify-between">
                                <span class="font-mono font-semibold">v{{ v.versionNumber }}</span>
                                <GfBadge v-if="v.isApprovedBaseline" tone="success">Baseline</GfBadge>
                            </div>
                            <p class="mt-0.5 font-medium text-[var(--gf-text)]">{{ v.changeSummary }}</p>
                            <p class="text-[11px] text-[var(--gf-text-secondary)]">{{ v.changeReason }}</p>
                            <p class="mt-1 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                {{ v.createdByDisplayName }} · {{ formatLocaleDate(v.createdAt) }} · {{ v.totalPlannedEffort }} effort ({{ v.workItemCount }} items)
                            </p>
                        </li>
                    </ul>
                </section>
            </div>

            <!-- HISTORICAL PROGRESS & BURNUP TAB -->
            <section v-else-if="activeTab === 'progress'" class="workspace-panel space-y-4 text-xs">
                <div class="flex items-center justify-between">
                    <div>
                        <h2 class="text-sm font-semibold">{{ t('delivery.planning.burnupHeading') }}</h2>
                        <p class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.planning.burnupSubtitle') }}</p>
                    </div>
                    <button v-if="perms.canManagePlans.value" type="button" class="workspace-button text-xs" :disabled="busy" @click="captureSnapshot">
                        {{ t('delivery.planning.captureSnapshotBtn') }}
                    </button>
                </div>

                <div v-if="history.length > 0" class="rounded-lg bg-[var(--gf-canvas)] p-4">
                    <svg viewBox="0 0 300 105" class="h-44 w-full" role="img" :aria-label="t('delivery.planning.burnupHeading')">
                        <line x1="12" y1="92" x2="288" y2="92" stroke="var(--gf-border)" stroke-width="1" />
                        <polyline fill="none" stroke="var(--gf-text-muted)" stroke-dasharray="4 3" stroke-width="1.2" :points="burnupPoints.baseline" />
                        <polyline fill="none" stroke="var(--gf-brand)" stroke-width="2" :points="burnupPoints.planned" />
                        <polyline fill="none" stroke="var(--gf-success)" stroke-width="2.5" :points="burnupPoints.accepted" />
                    </svg>
                    <div class="mt-2 flex flex-wrap gap-4 text-[11px]">
                        <span class="text-[var(--gf-brand)]">━ {{ t('delivery.planning.currentScope') }}</span>
                        <span class="text-[var(--gf-success)]">━ {{ t('delivery.planning.acceptedEffort') }}</span>
                        <span class="text-[var(--gf-text-muted)]">┄ {{ t('delivery.planning.baselineScope') }}</span>
                    </div>
                </div>
                <p v-else class="rounded-lg border border-dashed border-[var(--gf-border)] p-6 text-center text-[var(--gf-text-muted)]">
                    {{ t('delivery.planning.noHistoryYet') }}
                </p>
            </section>
        </div>
    </ResourceState>
</template>
