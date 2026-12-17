<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { jobsOpsApi, type JobTimeline, type ProjectJobItem } from '@/api/jobs.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { managesProject } from '@/features/workspace/projectWorkspace';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { useAuthStore } from '@/stores/auth.store';
import { workspaceError } from '@/features/workspace/workspaceState';
import { formatLocaleDate } from '@/i18n';
import { resolveErrorCode } from '@/i18n/errors';
import { formatJobTypeLabel, formatStatusLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const JOBS_PAGE_SIZE = 20;
const SUPPORTED_RETRY_TYPES = new Set([
    'AnalyzeProject',
    'FetchRepository',
    'ReconcileHostedRepository',
    'GenerateReport',
    'BuildAiContext',
]);

const route = useRoute();
const { t } = useI18n();
const authStore = useAuthStore();
const { org, project, loading, error, loadContext } = useProjectIntelligenceContext(false);

const perms = useProjectPermissions({
    role: () => project.value?.currentUserRole,
    mutable: () => project.value?.status === 'active' && org.value?.status === 'active',
});

const jobs = ref<ProjectJobItem[]>([]);
const page = ref(1);
const totalCount = ref(0);
const listError = ref('');
const timeline = ref<JobTimeline | null>(null);
const notice = ref('');
let pollTimer: ReturnType<typeof setTimeout> | null = null;
let disposed = false;
let jobsRequestGen = 0;

const totalPages = computed(() => Math.max(1, Math.ceil(totalCount.value / JOBS_PAGE_SIZE)));

function stopPolling() {
    if (pollTimer) {
        clearTimeout(pollTimer);
        pollTimer = null;
    }
}

function isActiveJob(status: string) {
    return ['Queued', 'Running', 'Retrying', 'Pending'].includes(status);
}

function isRetryableStatus(status: string) {
    return ['Failed', 'DeadLettered', 'Cancelled', 'Timeout', 'TimedOut'].includes(status);
}

function canCancelJob(job: ProjectJobItem): boolean {
    if (!isActiveJob(job.status) || !perms.canCancelJobs.value) return false;
    const role = (project.value?.currentUserRole ?? '').toLowerCase();
    if (role === 'developer') {
        return Boolean(authStore.user?.id && job.triggeredBy && job.triggeredBy === authStore.user.id);
    }
    return true;
}

function canRetryJob(job: ProjectJobItem): boolean {
    if (!isRetryableStatus(job.status) || !SUPPORTED_RETRY_TYPES.has(job.type)) return false;
    switch (job.type) {
        case 'AnalyzeProject':
            return perms.canTriggerAnalysis.value;
        case 'FetchRepository':
            return perms.canSync.value;
        case 'ReconcileHostedRepository':
            return perms.canManageRepository.value;
        case 'GenerateReport':
        case 'BuildAiContext':
            return perms.canExportReports.value;
        default:
            return false;
    }
}

async function loadJobs(targetPage = page.value) {
    if (!project.value || disposed) return;
    stopPolling();
    const projectId = project.value.id;
    const requestedPage = Math.max(1, targetPage);
    const gen = ++jobsRequestGen;
    listError.value = '';
    try {
        const res = await jobsOpsApi.listProjectJobs(projectId, { page: requestedPage, pageSize: JOBS_PAGE_SIZE });
        if (disposed || gen !== jobsRequestGen || project.value?.id !== projectId) return;
        jobs.value = res.data ?? [];
        const meta = res.meta as { totalCount?: number; page?: number } | undefined;
        totalCount.value = typeof meta?.totalCount === 'number' ? meta.totalCount : jobs.value.length;
        page.value = typeof meta?.page === 'number' && meta.page >= 1 ? meta.page : requestedPage;

        if (timeline.value && !disposed && gen === jobsRequestGen) {
            const activeTimelineId = timeline.value.job.id;
            const refreshed = (await jobsOpsApi.getTimeline(projectId, activeTimelineId)).data;
            if (!disposed && gen === jobsRequestGen && project.value?.id === projectId && timeline.value?.job.id === activeTimelineId) {
                timeline.value = refreshed;
            }
        }
    } catch (cause) {
        if (disposed || gen !== jobsRequestGen || project.value?.id !== projectId) return;
        listError.value = workspaceError(cause);
    }

    if (!disposed && gen === jobsRequestGen && project.value?.id === projectId && jobs.value.some(j => isActiveJob(j.status))) {
        stopPolling();
        pollTimer = setTimeout(() => {
            if (!disposed && project.value?.id === projectId) {
                void loadJobs(page.value);
            }
        }, 2500);
    }
}

function goToPage(nextPage: number) {
    if (nextPage < 1 || nextPage > totalPages.value || nextPage === page.value) return;
    page.value = nextPage;
    void loadJobs(nextPage);
}

useRealtimeSubscription({
    projectId: () => project.value?.id,
    eventTypes: ['job.updated', 'analysis.completed', 'repository.updated', 'report.updated'],
    debounceMs: 120,
    onEvent: () => { void loadJobs(page.value); },
});

watch(
    () => route.params.projectId,
    (nextId, prevId) => {
        jobsRequestGen++;
        selection++;
        stopPolling();
        page.value = 1;
        totalCount.value = 0;
        jobs.value = [];
        timeline.value = null;
        listError.value = '';
        if (nextId && nextId !== prevId) {
            void init();
        }
    },
);

onBeforeUnmount(() => {
    disposed = true;
    jobsRequestGen++;
    selection++;
    stopPolling();
});

let selection = 0;
async function inspectJob(jobId: string) {
    if (!project.value) return;
    const projectId = project.value.id;
    const gen = ++selection;
    try {
        const result = (await jobsOpsApi.getTimeline(projectId, jobId)).data;
        if (!disposed && gen === selection && project.value?.id === projectId) timeline.value = result;
    } catch {
        if (!disposed && gen === selection) timeline.value = null;
    }
}

async function cancelJob(jobId: string) {
    if (!project.value) return;
    try {
        await jobsOpsApi.cancel(project.value.id, jobId, 'Cancelled from workspace UI');
        notice.value = t('workspace.jobs.cancelRequested');
        await loadJobs(page.value);
    } catch (cause) {
        notice.value = workspaceError(cause) || t('workspace.jobs.cancelFailed');
    }
}

async function retryJob(jobId: string) {
    if (!project.value) return;
    try {
        await jobsOpsApi.retry(project.value.id, jobId);
        notice.value = t('workspace.jobs.retryQueued');
        await loadJobs(page.value);
    } catch (cause) {
        notice.value = workspaceError(cause) || t('workspace.jobs.retryFailed');
    }
}

async function init() {
    const ctx = await loadContext();
    if (ctx && !disposed) {
        await loadJobs(1);
        const targetJob = typeof route.query.job === 'string' ? route.query.job.trim() : '';
        if (targetJob && !disposed) {
            await inspectJob(targetJob);
        }
    }
}

onMounted(() => { void init(); });

const statusTone = (s: string) =>
    s === 'Completed' || s === 'Succeeded' ? 'success'
    : s === 'Failed' || s === 'DeadLettered' || s === 'Timeout' || s === 'TimedOut' ? 'danger'
    : s === 'Running' || s === 'Queued' || s === 'Retrying' ? 'brand'
    : 'neutral';
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <div class="flex flex-wrap items-center justify-between gap-4">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('workspace.jobs.title') }}</h1>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.jobs.subtitle') }}</p>
                </div>
                <button type="button" class="workspace-button text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" @click="loadJobs(page)">{{ t('common.actions.refresh') }}</button>
            </div>

            <p v-if="notice" role="status" class="mb-4 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-sm text-[var(--gf-text)]">{{ notice }}</p>
            <div v-if="listError" role="alert" class="mb-4 flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-4 py-2.5 text-sm text-[var(--gf-danger)]">
                <span>{{ listError }}</span>
                <button type="button" class="workspace-button text-xs" @click="loadJobs(page)">{{ t('common.actions.retry') }}</button>
            </div>

            <GfEmptyState v-if="!listError && jobs.length === 0" :title="t('workspace.jobs.emptyTitle')" :description="t('workspace.jobs.emptyDesc')" icon="bi-cpu" />

            <div v-else-if="jobs.length > 0" class="grid gap-4" :class="timeline ? 'lg:grid-cols-[minmax(0,1fr)_minmax(300px,32%)]' : ''">
                <section class="workspace-panel space-y-3">
                    <article v-for="j in jobs" :key="j.id" class="gf-card-elevated p-4">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                            <div class="flex items-center gap-2">
                                <span class="text-xs font-semibold text-[var(--gf-text)]">{{ formatJobTypeLabel(j.type) }}</span>
                                <GfBadge :tone="statusTone(j.status)" dot>{{ formatStatusLabel(j.status) }}</GfBadge>
                            </div>
                            <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ j.id.slice(0, 8) }} · {{ formatLocaleDate(j.createdAt, true) }}</span>
                        </div>
                        <div class="mt-3 h-1.5 w-full overflow-hidden rounded-full bg-[var(--gf-surface-secondary)]">
                            <div class="h-full rounded-full bg-[var(--gf-brand)] transition-all" :style="{ width: `${j.progress}%` }" />
                        </div>
                        <div class="mt-3 flex flex-wrap items-center justify-between gap-2 text-xs">
                            <span class="text-[var(--gf-text-secondary)]">
                                {{ j.errorCode ? resolveErrorCode(j.errorCode).title : `${j.progress}%` }}
                            </span>
                            <div class="flex gap-2">
                                <button type="button" class="workspace-button text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" @click="inspectJob(j.id)">{{ t('workspace.jobs.timelineBtn') }}</button>
                                <button v-if="canCancelJob(j)" type="button" class="workspace-button text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" @click="cancelJob(j.id)">{{ t('workspace.jobs.cancelBtn') }}</button>
                                <button v-if="canRetryJob(j)" type="button" class="gf-btn-primary text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" @click="retryJob(j.id)">{{ t('workspace.jobs.retryBtn') }}</button>
                            </div>
                        </div>
                    </article>

                    <nav v-if="totalCount > JOBS_PAGE_SIZE" aria-label="Jobs pagination" class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--gf-border)] pt-3 text-xs">
                        <span class="font-mono text-[var(--gf-text-muted)]">{{ t('delivery.work.paginationSummary', { page, totalPages, total: totalCount }) }}</span>
                        <div class="flex items-center gap-2">
                            <button type="button" class="workspace-button !py-1 text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" :disabled="page <= 1" @click="goToPage(page - 1)">{{ t('common.actions.previous') }}</button>
                            <button type="button" class="workspace-button !py-1 text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" :disabled="page >= totalPages" @click="goToPage(page + 1)">{{ t('common.actions.next') }}</button>
                        </div>
                    </nav>
                </section>

                <aside v-if="timeline" class="workspace-panel">
                    <div class="flex items-center justify-between gap-2">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.jobs.timelineHeading') }}</h2>
                        <button type="button" class="workspace-button min-h-7 px-2.5 text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]" @click="selection++; timeline = null">{{ t('common.actions.close') }}</button>
                    </div>
                    <template v-if="timeline">
                        <p class="mt-1 text-xs font-semibold text-[var(--gf-brand)]">{{ formatJobTypeLabel(timeline.job.type) }} <span class="font-mono text-[var(--gf-text-muted)]">({{ timeline.job.id.slice(0, 8) }})</span></p>
                        <h3 class="mt-4 text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('workspace.jobs.eventsHeading', { count: timeline.events.length }) }}</h3>
                        <ol class="mt-2 space-y-2 border-l border-[var(--gf-border-strong)] pl-3 text-xs">
                            <li v-for="e in timeline.events" :key="e.id">
                                <p class="font-semibold text-[var(--gf-text)]">{{ formatStatusLabel(e.eventType) }}</p>
                                <p v-if="e.message" class="text-[var(--gf-text-secondary)]">{{ /^[A-Z0-9_]{3,}$/.test(e.message) ? resolveErrorCode(e.message).title : e.message }}</p>
                                <p class="font-mono text-[10px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(e.createdAt, true) }}</p>
                            </li>
                        </ol>
                        <details v-if="managesProject(project.currentUserRole)" class="mt-4 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5 text-[11px]">
                            <summary class="cursor-pointer font-semibold text-[var(--gf-text-secondary)]">
                                {{ t('common.nav.operations') }} ({{ timeline.attempts.length }})
                            </summary>
                            <dl class="mt-2 space-y-1 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                <div>{{ t('ui.status') }}: {{ formatStatusLabel(timeline.job.status) }} · {{ timeline.job.attemptCount }}/{{ timeline.job.maxAttempts }}</div>
                                <div v-if="timeline.job.errorCode">{{ resolveErrorCode(timeline.job.errorCode).title }}</div>
                            </dl>
                        </details>
                    </template>
                    <p v-else class="mt-4 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.jobs.timelineEmpty') }}</p>
                </aside>
            </div>
        </template>
    </ResourceState>
</template>
