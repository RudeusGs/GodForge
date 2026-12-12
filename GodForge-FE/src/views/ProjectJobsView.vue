<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { jobsOpsApi, type JobTimeline, type ProjectJobItem } from '@/api/jobs.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { managesProject } from '@/features/workspace/projectWorkspace';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { formatLocaleDate } from '@/i18n';
import { resolveErrorCode } from '@/i18n/errors';
import { formatJobTypeLabel, formatStatusLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const { t } = useI18n();
const { org, project, loading, error, loadContext, canAnalyze } = useProjectIntelligenceContext(false);
const jobs = ref<ProjectJobItem[]>([]);
const timeline = ref<JobTimeline | null>(null);
const notice = ref('');
let pollTimer: ReturnType<typeof setTimeout> | null = null;
let disposed = false;

function stopPolling() {
    if (pollTimer) {
        clearTimeout(pollTimer);
        pollTimer = null;
    }
}

function isActiveJob(status: string) {
    return ['Queued', 'Running', 'Retrying', 'Pending'].includes(status);
}

async function loadJobs() {
    if (!project.value || disposed) return;
    stopPolling();
    const projectId = project.value.id;
    try {
        jobs.value = (await jobsOpsApi.listProjectJobs(projectId)).data ?? [];
        if (timeline.value && !disposed) {
            const activeTimelineId = timeline.value.job.id;
            const refreshed = (await jobsOpsApi.getTimeline(projectId, activeTimelineId)).data;
            if (!disposed && timeline.value?.job.id === activeTimelineId) {
                timeline.value = refreshed;
            }
        }
    } catch {
        // Keep current list on transient errors rather than blanking the view.
    }
    if (!disposed && jobs.value.some(j => isActiveJob(j.status))) {
        pollTimer = setTimeout(() => { void loadJobs(); }, 2500);
    }
}

useRealtimeSubscription({
    projectId: () => project.value?.id,
    eventTypes: ['job.updated', 'analysis.completed', 'repository.updated', 'report.updated'],
    debounceMs: 120,
    onEvent: () => { void loadJobs(); },
});

onBeforeUnmount(() => {
    disposed = true;
    stopPolling();
});

let selection = 0;
async function inspectJob(jobId: string) {
    if (!project.value) return;
    try {
        const gen = ++selection;
        const result = (await jobsOpsApi.getTimeline(project.value.id, jobId)).data;
        if (gen === selection) timeline.value = result;
    } catch {
        timeline.value = null;
    }
}

async function cancelJob(jobId: string) {
    if (!project.value) return;
    try {
        await jobsOpsApi.cancel(project.value.id, jobId, 'Cancelled from workspace UI');
        notice.value = t('workspace.jobs.cancelRequested');
        await loadJobs();
    } catch {
        notice.value = t('workspace.jobs.cancelFailed');
    }
}

async function retryJob(jobId: string) {
    if (!project.value) return;
    try {
        await jobsOpsApi.retry(project.value.id, jobId);
        notice.value = t('workspace.jobs.retryQueued');
        await loadJobs();
    } catch {
        notice.value = t('workspace.jobs.retryFailed');
    }
}

async function init() {
    const ctx = await loadContext();
    if (ctx) await loadJobs();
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
                <button type="button" class="workspace-button text-xs" @click="loadJobs">{{ t('common.actions.refresh') }}</button>
            </div>

            <p v-if="notice" role="status" class="mb-4 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-sm text-[var(--gf-text)]">{{ notice }}</p>

            <GfEmptyState v-if="jobs.length === 0" :title="t('workspace.jobs.emptyTitle')" :description="t('workspace.jobs.emptyDesc')" icon="bi-cpu" />

            <div v-else class="grid gap-4" :class="timeline ? 'lg:grid-cols-[minmax(0,1fr)_minmax(300px,32%)]' : ''">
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
                                <button type="button" class="workspace-button text-xs" @click="inspectJob(j.id)">{{ t('workspace.jobs.timelineBtn') }}</button>
                                <button v-if="canAnalyze && (j.status === 'Queued' || j.status === 'Running' || j.status === 'Retrying')" type="button" class="workspace-button text-xs" @click="cancelJob(j.id)">{{ t('workspace.jobs.cancelBtn') }}</button>
                                <button v-if="canAnalyze && (j.status === 'Failed' || j.status === 'DeadLettered' || j.status === 'Cancelled' || j.status === 'Timeout' || j.status === 'TimedOut')" type="button" class="gf-btn-primary text-xs" @click="retryJob(j.id)">{{ t('workspace.jobs.retryBtn') }}</button>
                            </div>
                        </div>
                    </article>
                </section>

                <aside v-if="timeline" class="workspace-panel">
                    <div class="flex items-center justify-between gap-2">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.jobs.timelineHeading') }}</h2>
                        <button type="button" class="workspace-button min-h-7 px-2.5 text-xs" @click="selection++; timeline = null">{{ t('common.actions.close') }}</button>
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
                                <div>Status: {{ timeline.job.status }} · Attempts: {{ timeline.job.attemptCount }}/{{ timeline.job.maxAttempts }}</div>
                                <div v-if="timeline.job.errorCode">Error: {{ timeline.job.errorCode }}</div>
                            </dl>
                        </details>
                    </template>
                    <p v-else class="mt-4 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.jobs.timelineEmpty') }}</p>
                </aside>
            </div>
        </template>
    </ResourceState>
</template>
