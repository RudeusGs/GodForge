<script setup lang="ts">
import { useWorkspaceContext } from '@/features/workspace/context';
import { computed, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { collaborationApi, type ProjectDashboardData } from '@/api/collaboration.api';
import type { ProjectRiskItem } from '@/api/delivery.api';
import { resolveTargetRoute } from '@/features/workspace/deepLinks';
import { jobsOpsApi } from '@/api/jobs.api';
import { useJobMonitor } from '@/features/intelligence/useJobMonitor';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { useResource } from '@/features/workspace/workspaceState';
import { hasProjectRole } from '@/features/workspace/projectWorkspace';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { formatLocaleDate } from '@/i18n';
import { formatRoleLabel, formatStatusLabel, formatVisibilityLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfStatCard from '@/components/ui/GfStatCard.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

const route = useRoute();
const router = useRouter();
const { t, te } = useI18n();

function openRisk(risk: ProjectRiskItem) {
    if (!data.value) return;
    const loc = resolveTargetRoute(risk.target, data.value.org.id, data.value.project.id);
    if (loc) void router.push(loc);
}

function riskText(key: string, params: Record<string, string>) {
    return te(key) ? t(key, params) : key;
}
const dashboard = ref<ProjectDashboardData | null>(null);
const triggering = ref(false);
const actionNotice = ref('');
const analysisMonitor = useJobMonitor();

let dashboardGen = 0;

const context = useWorkspaceContext();
const { data, loading, error, load } = useResource(() => context.resolve(String(route.params.organizationId), String(route.params.projectId)));

const permissions = useProjectPermissions({
    role: () => data.value?.project.currentUserRole,
    mutable: () => data.value?.project.status === 'active' && data.value?.org.status === 'active',
});

async function loadDashboard(projectId: string, clearBefore = false) {
    const gen = ++dashboardGen;
    if (clearBefore) dashboard.value = null;
    try {
        const dashRes = await collaborationApi.getDashboard(projectId);
        if (gen === dashboardGen) dashboard.value = dashRes.data ?? null;
    } catch {
        if (gen === dashboardGen && clearBefore) dashboard.value = null;
    }
}

watch(() => route.path, load, { immediate: true });

watch(
    () => data.value?.project,
    (proj) => {
        if (!proj || !hasProjectRole(proj.currentUserRole)) {
            dashboardGen++;
            dashboard.value = null;
            return;
        }
        void loadDashboard(proj.id, true);
    },
    { immediate: true },
);

useRealtimeSubscription({
    projectId: () => data.value?.project.id,
    eventTypes: ['analysis.completed', 'repository.updated', 'job.updated', 'finding.updated', 'asset.updated', 'work_item.updated', 'pull_request.updated'],
    debounceMs: 250,
    onEvent: () => {
        const proj = data.value?.project;
        if (proj && hasProjectRole(proj.currentUserRole)) {
            void loadDashboard(proj.id, false);
        }
    },
});

const scoreTone = computed<'success' | 'warning' | 'danger' | 'brand'>(() => {
    const score = dashboard.value?.latestHealthScore;
    if (score == null) return 'brand';
    if (score >= 85) return 'success';
    if (score >= 65) return 'warning';
    return 'danger';
});

const trendCoords = computed(() => {
    const pts = dashboard.value?.healthTrend ?? [];
    return pts.map((p, i) => ({
        ...p,
        x: pts.length === 1 ? 120 : (i / (pts.length - 1)) * 212 + 14,
        y: 66 - (Math.max(0, Math.min(100, p.score)) / 100) * 54,
    }));
});

const trendPoints = computed(() => trendCoords.value.map(p => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' '));
const trendArea = computed(() => {
    const coords = trendCoords.value;
    if (coords.length < 2) return '';
    const first = coords[0]!;
    const last = coords[coords.length - 1]!;
    return `${first.x.toFixed(1)},70 ${trendPoints.value} ${last.x.toFixed(1)},70`;
});
const trendDelta = computed(() => {
    const pts = dashboard.value?.healthTrend ?? [];
    if (pts.length < 2) return null;
    return pts[pts.length - 1]!.score - pts[0]!.score;
});

async function triggerAnalysis() {
    if (!data.value || triggering.value || analysisMonitor.jobId.value) return;
    const projectId = data.value.project.id;
    triggering.value = true;
    actionNotice.value = '';
    try {
        const res = await jobsOpsApi.triggerAnalysis(projectId, { includeAi: false });
        actionNotice.value = t('workspace.project.analysisQueued');
        if (res.data?.jobId) {
            analysisMonitor.track(
                projectId,
                res.data.jobId,
                async () => {
                    context.clearProject();
                    await loadDashboard(projectId, false);
                    actionNotice.value = '';
                },
                (message) => {
                    actionNotice.value = message;
                },
            );
        }
    } catch {
        actionNotice.value = t('workspace.project.analysisFailed');
    } finally {
        triggering.value = false;
    }
}
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <nav :aria-label="$t('ui.breadcrumb')" class="mb-3 text-xs text-[var(--gf-text-secondary)]">
                <router-link class="text-[var(--gf-brand)] hover:underline" :to="{ name: 'organizationProjects', params: { organizationId: data.org.id } }">{{ data.org.name }} / {{ t('common.nav.projects') }}</router-link>
                <span> / {{ data.project.name }}</span>
            </nav>

            <div class="flex flex-wrap items-start justify-between gap-4">
                <div>
                    <div class="flex flex-wrap items-center gap-2">
                        <h1 class="text-2xl font-bold tracking-tight sm:text-3xl">{{ data.project.name }}</h1>
                        <GfBadge :tone="data.project.status === 'active' ? 'success' : 'warning'" dot>{{ formatStatusLabel(data.project.status) }}</GfBadge>
                        <GfBadge tone="neutral">{{ formatVisibilityLabel(data.project.visibility) }}</GfBadge>
                        <GfBadge tone="neutral"><span class="inline-block first-letter:uppercase">{{ $i18n.locale === 'vi-VN' ? formatRoleLabel(data.project.currentUserRole) : data.project.currentUserRole }}</span></GfBadge>
                        <GfBadge v-if="dashboard?.godotVersion && dashboard.godotVersion !== 'unknown'" tone="brand">Godot {{ dashboard.godotVersion }}</GfBadge>
                    </div>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ data.project.description }}</p>
                </div>
                <div v-if="hasProjectRole(data.project.currentUserRole)" class="flex flex-wrap items-center gap-2">
                    <router-link class="gf-btn-primary" :to="`/organizations/${data.org.id}/projects/${data.project.id}/graph`">
                        <i class="bi bi-diagram-3" aria-hidden="true" />
                        <span>{{ t('workspace.project.openCanvas') }}</span>
                    </router-link>
                    <button type="button" v-if="permissions.canTriggerAnalysis.value" class="workspace-button" :disabled="triggering || !!analysisMonitor.jobId.value" @click="triggerAnalysis">
                        <i class="bi bi-play-fill" aria-hidden="true" />
                        <span>{{ triggering ? t('workspace.project.queueing') : t('workspace.project.runAnalysis') }}</span>
                    </button>
                    <router-link class="workspace-button" :to="`/organizations/${data.org.id}/projects/${data.project.id}/reports`">
                        <i class="bi bi-file-earmark-pdf" aria-hidden="true" /> {{ t('workspace.project.exportReport') }}
                    </router-link>
                </div>
            </div>

            <p v-if="actionNotice" role="status" class="mt-3 rounded-md border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-3.5 py-2 text-xs text-[var(--gf-text)]">{{ actionNotice }}</p>


            <!-- Project Intelligence Summary -->
            <template v-if="dashboard">
                <section :aria-label="$t('ui.projectIntelligenceSummary')" class="mt-5 grid gap-3.5 sm:grid-cols-2 lg:grid-cols-4">
                    <GfStatCard
                        :label="t('workspace.project.healthScore')"
                        :value="dashboard.latestHealthScore != null ? `${dashboard.latestHealthScore} / 100` : '—'"
                        :hint="dashboard.latestCommitSha ? t('workspace.project.revisionLabel', { sha: dashboard.latestCommitSha.slice(0, 8) }) : t('workspace.project.noRevisionYet')"
                        :tone="scoreTone"
                    />
                    <GfStatCard
                        :label="t('workspace.project.openFindings')"
                        :value="dashboard.openFindings"
                        :hint="t('workspace.project.findingsBreakdown', { critical: dashboard.criticalFindings, warning: dashboard.warningFindings, resolved: dashboard.resolvedFindings })"
                        :tone="dashboard.criticalFindings > 0 ? 'danger' : dashboard.warningFindings > 0 ? 'warning' : 'success'"
                    />
                    <GfStatCard
                        :label="t('workspace.project.godotStructure')"
                        :value="t('workspace.dashboard.scenesCount', { count: dashboard.sceneCount })"
                        :hint="t('workspace.project.structureSummary', { scripts: dashboard.scriptCount, assets: dashboard.assetCount, cycles: dashboard.cycleCount })"
                        tone="brand"
                    />
                    <GfStatCard
                        :label="t('workspace.project.assetVault')"
                        :value="t('workspace.project.protectedCount', { count: dashboard.vaultAssetCount })"
                        :hint="dashboard.repositoryStatus ? t('workspace.dashboard.repoStatus', { status: formatStatusLabel(dashboard.repositoryStatus) }) : '—'"
                    />
                </section>

                <!-- Owner Delivery & Execution Summary (strictly separated from technical static-analysis health) -->
                <section v-if="dashboard.deliverySummary" class="workspace-panel mt-5 space-y-3" :aria-label="t('delivery.ownerDashboard.sectionTitle')">
                    <div class="flex flex-wrap items-center justify-between gap-2">
                        <div>
                            <h2 class="text-base font-semibold">{{ t('delivery.ownerDashboard.sectionTitle') }}</h2>
                            <p class="text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.ownerDashboard.separateNote') }}</p>
                        </div>
                        <div class="flex flex-wrap items-center gap-2 text-xs">
                            <router-link class="workspace-button min-h-7 px-2.5 py-1 text-xs" :to="{ name: 'projectPlanning', params: { organizationId: data.org.id, projectId: data.project.id } }">
                                {{ t('delivery.ownerDashboard.viewPlan') }}
                            </router-link>
                            <router-link class="workspace-button min-h-7 px-2.5 py-1 text-xs" :to="{ name: 'projectPullRequests', params: { organizationId: data.org.id, projectId: data.project.id } }">
                                {{ t('delivery.ownerDashboard.viewPrs') }}
                            </router-link>
                            <router-link class="workspace-button min-h-7 px-2.5 py-1 text-xs" :to="{ name: 'projectWorkItems', params: { organizationId: data.org.id, projectId: data.project.id } }">
                                {{ t('delivery.ownerDashboard.viewWork') }}
                            </router-link>
                            <router-link class="workspace-button min-h-7 px-2.5 py-1 text-xs" :to="{ name: 'projectWorkload', params: { organizationId: data.org.id, projectId: data.project.id } }">
                                {{ t('delivery.ownerDashboard.viewWorkload') }}
                            </router-link>
                        </div>
                    </div>
                    <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
                        <router-link class="gf-card-elevated block p-3 transition hover:border-[var(--gf-brand)]/50" :to="{ name: 'projectPlanning', params: { organizationId: data.org.id, projectId: data.project.id } }">
                            <span class="text-[11px] font-medium text-[var(--gf-text-muted)]">{{ t('delivery.ownerDashboard.currentMilestone') }}</span>
                            <p class="mt-1 truncate text-sm font-semibold text-[var(--gf-text)]">
                                {{ dashboard.deliverySummary.currentMilestoneTitle || t('delivery.ownerDashboard.noActiveMilestone') }}
                            </p>
                            <p class="mt-0.5 font-mono text-[11px] text-[var(--gf-text-secondary)]">
                                {{ dashboard.deliverySummary.currentMilestoneTargetDate || '—' }}
                                <span v-if="dashboard.deliverySummary.upcomingDeadlineCount > 0" class="ml-1.5 text-[var(--gf-warning)]">
                                    · {{ t('delivery.ownerDashboard.upcomingDeadlines', { count: dashboard.deliverySummary.upcomingDeadlineCount }) }}
                                </span>
                            </p>
                        </router-link>
                        <router-link class="gf-card-elevated block p-3 transition hover:border-[var(--gf-brand)]/50" :to="{ name: 'projectPlanning', params: { organizationId: data.org.id, projectId: data.project.id } }">
                            <span class="text-[11px] font-medium text-[var(--gf-text-muted)]">{{ t('delivery.ownerDashboard.officialProgress') }}</span>
                            <p class="mt-1 font-mono text-lg font-bold text-[var(--gf-text)]">
                                {{ dashboard.deliverySummary.officialProgressPercent != null ? `${dashboard.deliverySummary.officialProgressPercent.toFixed(1)}%` : t('delivery.planning.notPlanned') }}
                            </p>
                            <p class="mt-0.5 font-mono text-[11px] text-[var(--gf-text-secondary)]">
                                {{ t('delivery.planning.planned') }}:
                                {{ dashboard.deliverySummary.plannedProgressPercent != null ? `${dashboard.deliverySummary.plannedProgressPercent.toFixed(1)}%` : '—' }}
                                <span v-if="dashboard.deliverySummary.scheduleVariancePercent != null" :class="dashboard.deliverySummary.scheduleVariancePercent < 0 ? 'text-[var(--gf-danger)]' : 'text-[var(--gf-success)]'">
                                    ({{ dashboard.deliverySummary.scheduleVariancePercent >= 0 ? '+' : '' }}{{ dashboard.deliverySummary.scheduleVariancePercent.toFixed(1) }}%)
                                </span>
                            </p>
                            <p v-if="dashboard.deliverySummary.currentPlannedEffort != null" class="mt-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                {{ t('delivery.ownerDashboard.baselineVsCurrent', {
                                    accepted: dashboard.deliverySummary.acceptedEffort ?? 0,
                                    current: dashboard.deliverySummary.currentPlannedEffort ?? 0,
                                    baseline: dashboard.deliverySummary.baselinePlannedEffort ?? 0,
                                }) }}
                            </p>
                        </router-link>
                        <router-link class="gf-card-elevated block p-3 transition hover:border-[var(--gf-brand)]/50" :to="{ name: 'projectPullRequests', params: { organizationId: data.org.id, projectId: data.project.id } }">
                            <span class="text-[11px] font-medium text-[var(--gf-text-muted)]">{{ t('delivery.ownerDashboard.openPrs') }}</span>
                            <p class="mt-1 font-mono text-lg font-bold text-[var(--gf-text)]">
                                {{ dashboard.deliverySummary.openPullRequestCount }}
                                <span v-if="(dashboard.deliverySummary.recentlyMergedPrCount ?? 0) > 0" class="ml-1 text-xs font-normal text-[var(--gf-success)]">
                                    · {{ t('delivery.ownerDashboard.recentlyMergedPrs', { count: dashboard.deliverySummary.recentlyMergedPrCount }) }}
                                </span>
                            </p>
                            <p class="mt-0.5 text-[11px] text-[var(--gf-text-secondary)]">
                                {{ t('delivery.ownerDashboard.reviewAcceptance', { review: dashboard.deliverySummary.awaitingReviewCount, accept: dashboard.deliverySummary.awaitingAcceptanceCount }) }}
                            </p>
                        </router-link>
                        <div class="gf-card-elevated p-3">
                            <span class="text-[11px] font-medium text-[var(--gf-text-muted)]">{{ t('delivery.ownerDashboard.attentionNeeded') }}</span>
                            <p class="mt-1 text-xs font-semibold text-[var(--gf-text)]">
                                {{ t('delivery.ownerDashboard.overdueBlocked', { overdue: dashboard.deliverySummary.overdueWorkItemCount, blocked: dashboard.deliverySummary.blockedWorkItemCount }) }}
                            </p>
                            <div class="mt-1.5 flex flex-wrap gap-1.5">
                                <router-link
                                    v-if="dashboard.deliverySummary.blockedWorkItemCount > 0"
                                    :to="{ name: 'projectWorkItems', params: { organizationId: data.org.id, projectId: data.project.id }, query: { blocked: 'true' } }"
                                >
                                    <GfBadge tone="danger">{{ t('delivery.work.blocked') }} ({{ dashboard.deliverySummary.blockedWorkItemCount }})</GfBadge>
                                </router-link>
                                <router-link
                                    v-if="dashboard.deliverySummary.needsReassignmentCount > 0"
                                    :to="{ name: 'projectWorkItems', params: { organizationId: data.org.id, projectId: data.project.id }, query: { needsReassignment: 'true' } }"
                                >
                                    <GfBadge tone="warning">{{ t('delivery.ownerDashboard.needsReassignmentCount', { count: dashboard.deliverySummary.needsReassignmentCount }) }}</GfBadge>
                                </router-link>
                                <router-link
                                    v-if="(dashboard.deliverySummary.unapprovedBacklogCount ?? 0) > 0"
                                    :to="{ name: 'projectWorkItems', params: { organizationId: data.org.id, projectId: data.project.id } }"
                                >
                                    <GfBadge tone="neutral">{{ t('delivery.ownerDashboard.unapprovedBacklog', { count: dashboard.deliverySummary.unapprovedBacklogCount }) }}</GfBadge>
                                </router-link>
                                <router-link
                                    v-if="(dashboard.deliverySummary.branchUnresolvedFindingCount ?? 0) > 0"
                                    :to="{ name: 'projectFindings', params: { organizationId: data.org.id, projectId: data.project.id } }"
                                >
                                    <GfBadge tone="warning">{{ t('delivery.ownerDashboard.branchFindings', { count: dashboard.deliverySummary.branchUnresolvedFindingCount }) }}</GfBadge>
                                </router-link>
                            </div>
                        </div>
                    </div>

                    <!-- Execution Progress Breakdown (strictly distinct from Official Progress & Technical Health) -->
                    <div v-if="dashboard.deliverySummary.executionBreakdown" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                            <span class="font-semibold text-[var(--gf-text)]">{{ t('delivery.ownerDashboard.executionBreakdownTitle') }}</span>
                            <span v-if="dashboard.deliverySummary.activeSprintName" class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                                {{ dashboard.deliverySummary.activeSprintName }}
                                <template v-if="dashboard.deliverySummary.activeSprintProgressPercent != null">({{ dashboard.deliverySummary.activeSprintProgressPercent }}%)</template>
                            </span>
                        </div>
                        <div class="mt-2 grid gap-2 sm:grid-cols-3 lg:grid-cols-6 font-mono text-[11px]">
                            <div><span class="text-[var(--gf-text-muted)]">{{ t('delivery.work.status.in_progress') }}:</span> {{ dashboard.deliverySummary.executionBreakdown.inProgressCount }} ({{ dashboard.deliverySummary.executionBreakdown.inProgressEffort }})</div>
                            <div><span class="text-[var(--gf-text-muted)]">{{ t('delivery.work.status.in_review') }}:</span> {{ dashboard.deliverySummary.executionBreakdown.pendingReviewCount }} ({{ dashboard.deliverySummary.executionBreakdown.pendingReviewEffort }})</div>
                            <div><span class="text-[var(--gf-text-muted)]">{{ t('delivery.work.status.awaiting_acceptance') }}:</span> {{ dashboard.deliverySummary.executionBreakdown.pendingAcceptanceCount }} ({{ dashboard.deliverySummary.executionBreakdown.pendingAcceptanceEffort }})</div>
                            <div><span class="text-[var(--gf-text-muted)]">{{ t('delivery.work.status.done') }}:</span> {{ dashboard.deliverySummary.executionBreakdown.acceptedCount }} ({{ dashboard.deliverySummary.executionBreakdown.acceptedEffort }})</div>
                            <div><span class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.remaining') }}:</span> {{ dashboard.deliverySummary.remainingEffort ?? 0 }}</div>
                            <div><span class="text-[var(--gf-text-muted)]">{{ t('delivery.planning.scopeGrowth') }}:</span> +{{ dashboard.deliverySummary.addedScopeEffort ?? 0 }} / -{{ dashboard.deliverySummary.removedScopeEffort ?? 0 }}</div>
                        </div>
                    </div>

                    <!-- Prioritized Project Risks (Clickable to Exact Resource) -->
                    <div v-if="(dashboard.deliverySummary.risks?.length ?? 0) > 0" class="space-y-2 pt-1">
                        <h3 class="text-xs font-semibold uppercase tracking-wide text-[var(--gf-text-muted)]">
                            {{ t('delivery.ownerDashboard.risksTitle') }} ({{ dashboard.deliverySummary.risks?.length }})
                        </h3>
                        <ul class="divide-y divide-[var(--gf-border)] rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] text-xs">
                            <li
                                v-for="risk in (dashboard.deliverySummary.risks ?? []).slice(0, 8)"
                                :key="risk.riskId"
                                class="flex flex-wrap items-center justify-between gap-2 px-3 py-2"
                            >
                                <div class="min-w-0 flex-1 space-y-0.5">
                                    <div class="flex flex-wrap items-center gap-1.5">
                                        <GfBadge :tone="risk.severity === 'critical' ? 'danger' : risk.severity === 'warning' ? 'warning' : 'neutral'">#{{ risk.priorityRank }}</GfBadge>
                                        <span class="font-semibold text-[var(--gf-text)]">{{ riskText(risk.whatKey, risk.params) }}</span>
                                        <span v-if="risk.ownerDisplayName" class="text-[11px] text-[var(--gf-text-muted)]">· {{ risk.ownerDisplayName }}</span>
                                    </div>
                                    <p class="text-[11px] text-[var(--gf-text-secondary)]">
                                        {{ riskText(risk.whyKey, risk.params) }} — {{ riskText(risk.impactKey, risk.params) }}
                                    </p>
                                </div>
                                <button type="button" class="workspace-button !px-2.5 !py-1 text-[11px]" @click="openRisk(risk)">
                                    {{ riskText(risk.actionKey, risk.params) }}
                                </button>
                            </li>
                        </ul>
                    </div>
                </section>


                <div class="mt-5 grid gap-5 lg:grid-cols-3">
                    <section class="workspace-panel lg:col-span-2">
                        <div class="flex items-center justify-between">
                            <h2 class="text-base font-semibold">{{ t('workspace.project.healthBreakdown') }}</h2>
                            <router-link class="text-xs font-medium text-[var(--gf-brand)] hover:underline" :to="`/organizations/${data.org.id}/projects/${data.project.id}/health`">
                                {{ t('workspace.project.inspectAllFindings') }}
                            </router-link>
                        </div>
                        <div class="mt-4 grid gap-3 sm:grid-cols-2">
                            <div v-for="cat in [
                                { name: t('workspace.project.catStructure'), score: dashboard.structureScore },
                                { name: t('workspace.project.catDependency'), score: dashboard.dependencyScore },
                                { name: t('workspace.project.catAssetHygiene'), score: dashboard.assetScore },
                                { name: t('workspace.project.catSecurity'), score: dashboard.securityScore },
                                { name: t('workspace.project.catMaintainability'), score: dashboard.maintainabilityScore },
                            ]" :key="cat.name" class="gf-card-elevated p-3">
                                <div class="flex items-center justify-between text-xs">
                                    <span class="font-medium text-[var(--gf-text-secondary)]">{{ cat.name }}</span>
                                    <span class="font-mono font-semibold">{{ cat.score }}/100</span>
                                </div>
                                <div class="mt-2 h-1.5 w-full overflow-hidden rounded-full bg-[var(--gf-border)]">
                                    <div class="h-full rounded-full transition-all" :style="{ width: `${cat.score}%`, backgroundColor: cat.score >= 85 ? 'var(--gf-success)' : cat.score >= 65 ? 'var(--gf-warning)' : 'var(--gf-danger)' }" />
                                </div>
                            </div>
                        </div>
                    </section>

                    <section class="workspace-panel flex flex-col justify-between">
                        <div class="flex items-start justify-between gap-2">
                            <div>
                                <h2 class="text-base font-semibold">{{ t('workspace.project.healthTrend') }}</h2>
                                <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.project.trendSubtitle', { count: dashboard.healthTrend?.length ?? 0 }) }}</p>
                            </div>
                            <GfBadge v-if="trendDelta !== null" :tone="trendDelta > 0 ? 'success' : trendDelta < 0 ? 'danger' : 'neutral'">
                                {{ trendDelta >= 0 ? `+${trendDelta}` : trendDelta }} {{ $t('ui.pts') }}
                            </GfBadge>
                        </div>
                        <div v-if="(dashboard.healthTrend?.length ?? 0) > 0" class="mt-4">
                            <svg viewBox="0 0 240 82" class="h-24 w-full" role="img" :aria-label="$t('ui.healthScoreTrendChart')">
                                <defs>
                                    <linearGradient id="gfTrendFill" x1="0" y1="0" x2="0" y2="1">
                                        <stop offset="0%" stop-color="var(--gf-brand)" stop-opacity="0.24" />
                                        <stop offset="100%" stop-color="var(--gf-brand)" stop-opacity="0.02" />
                                    </linearGradient>
                                </defs>
                                <line x1="10" y1="16" x2="230" y2="16" stroke="var(--gf-border)" stroke-dasharray="3 3" stroke-width="0.75" />
                                <line x1="10" y1="43" x2="230" y2="43" stroke="var(--gf-border)" stroke-dasharray="3 3" stroke-width="0.75" />
                                <line x1="10" y1="70" x2="230" y2="70" stroke="var(--gf-border)" stroke-width="0.75" />
                                <polygon v-if="trendArea" :points="trendArea" fill="url(#gfTrendFill)" />
                                <polyline fill="none" stroke="var(--gf-brand)" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" :points="trendPoints" />
                                <circle v-for="(pt, idx) in trendCoords" :key="idx" :cx="pt.x" :cy="pt.y" r="3" fill="var(--gf-surface)" stroke="var(--gf-brand)" stroke-width="1.8">
                                    <title>{{ pt.shortSha }}: {{ pt.score }}/100</title>
                                </circle>
                            </svg>
                            <div class="mt-1 flex justify-between font-mono text-[10px] text-[var(--gf-text-muted)]">
                                <span>{{ dashboard.healthTrend?.[0]?.shortSha }} ({{ dashboard.healthTrend?.[0]?.score }})</span>
                                <span>{{ dashboard.healthTrend?.[dashboard.healthTrend.length - 1]?.shortSha }} ({{ dashboard.healthTrend?.[dashboard.healthTrend.length - 1]?.score }})</span>
                            </div>
                        </div>
                        <p v-else class="mt-4 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.project.trendEmpty') }}</p>
                    </section>
                </div>

                <!-- Recent Jobs & Activity -->
                <div class="mt-5 grid gap-5 lg:grid-cols-[3fr_2fr]">
                    <section class="workspace-panel">
                        <div class="flex items-center justify-between">
                            <h2 class="text-base font-semibold">{{ t('workspace.project.recentJobs') }}</h2>
                            <router-link class="text-xs font-medium text-[var(--gf-brand)] hover:underline" :to="`/organizations/${data.org.id}/projects/${data.project.id}/jobs`">{{ t('common.actions.viewAll') }} →</router-link>
                        </div>
                        <ul v-if="(dashboard.recentJobs?.length ?? 0) > 0" class="mt-3 divide-y divide-[var(--gf-border)] text-xs">
                            <li v-for="j in (dashboard.recentJobs ?? []).slice(0, 5)" :key="j.id" class="flex items-center justify-between gap-2 py-2.5">
                                <span class="font-mono font-medium">{{ j.type }}</span>
                                <div class="flex items-center gap-2">
                                    <GfBadge :tone="j.status === 'Completed' ? 'success' : j.status === 'Failed' || j.status === 'DeadLettered' ? 'danger' : 'brand'">{{ formatStatusLabel(j.status) }}</GfBadge>
                                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ j.progress }}%</span>
                                </div>
                            </li>
                        </ul>
                        <p v-else class="mt-3 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.project.noJobsYet') }}</p>
                    </section>

                    <section class="workspace-panel">
                        <h2 class="text-base font-semibold">{{ t('workspace.project.recentActivity') }}</h2>
                        <ul v-if="((dashboard.recentActivities ?? dashboard.recentActivity)?.length ?? 0) > 0" class="mt-3 divide-y divide-[var(--gf-border)] text-xs">
                            <li v-for="a in (dashboard.recentActivities ?? dashboard.recentActivity ?? []).slice(0, 5)" :key="a.id" class="flex items-center justify-between gap-2 py-2.5">
                                <span class="truncate font-mono text-[var(--gf-text)]">{{ a.action }}</span>
                                <span class="shrink-0 text-[11px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(a.createdAt, true) }}</span>
                            </li>
                        </ul>
                        <p v-else class="mt-3 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.project.noActivityYet') }}</p>
                    </section>
                </div>
            </template>

            <!-- Project Metadata Footer Card -->
            <details class="work-disclosure mt-6">
                <summary>
                    <i class="bi bi-info-circle" aria-hidden="true" />
                    <span>{{ t('workspace.project.overviewTitle') }}</span>
                </summary>
                <dl class="grid gap-4 text-xs sm:grid-cols-3">
                    <div>
                        <dt class="text-[var(--gf-text-muted)]">{{ $t('ui.createdLabel') }}</dt>
                        <dd class="mt-0.5 font-mono">{{ formatLocaleDate(data.project.createdAt) }}</dd>
                    </div>
                    <div>
                        <dt class="text-[var(--gf-text-muted)]">{{ $t('ui.metadataVersion') }}</dt>
                        <dd class="mt-0.5 font-mono">v{{ data.project.version }}</dd>
                    </div>
                    <div>
                        <dt class="text-[var(--gf-text-muted)]">{{ $t('ui.role') }}</dt>
                        <dd class="mt-0.5 font-medium">{{ formatRoleLabel(data.project.currentUserRole) }}</dd>
                    </div>
                </dl>
            </details>
        </template>
    </ResourceState>
</template>
