<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useJobMonitor } from '@/features/intelligence/useJobMonitor';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { workspaceError } from '@/features/workspace/workspaceState';
import { collaborationApi, type ReportExportItem } from '@/api/collaboration.api';
import { intelligenceApi } from '@/api/intelligence.api';
import { downloadAuthorizedFile } from '@/utils/fileDownload';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatLocaleDate, type AppLocale } from '@/i18n';
import { localizeOutputLocaleLabel } from '@/i18n/findings';
import { formatStatusLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

type LocalePreference = 'follow' | AppLocale;

const { t, locale } = useI18n();
const { org, project, revisions, loading, error, loadContext, selectedCommit, canAnalyze, canExport } = useProjectIntelligenceContext();
const reports = ref<ReportExportItem[]>([]);
const format = ref<'pdf' | 'json' | 'csv'>('pdf');
const headSha = ref('');
const baseSha = ref('');
const reportLocalePreference = ref<LocalePreference>('follow');
const includeAiAdvisory = ref(true);
const matchingAiAvailable = ref<boolean | null>(null);
const queueingAi = ref(false);
const generating = ref(false);
const notice = ref('');
const errorNotice = ref('');
const aiMonitor = useJobMonitor();
const exportMonitor = useJobMonitor();
const trackedReportId = ref('');
let disposed = false;
let pollTimer: ReturnType<typeof setTimeout> | null = null;
let listGeneration = 0;

const effectiveReportLocale = computed<AppLocale>(() =>
    reportLocalePreference.value === 'follow' ? (locale.value as AppLocale) : reportLocalePreference.value,
);
const currentAppLocaleLabel = computed(() => (locale.value === 'vi-VN' ? 'Tiếng Việt' : 'English'));
const effectiveReportLanguageShort = computed(() =>
    effectiveReportLocale.value === 'vi-VN'
        ? (locale.value === 'vi-VN' ? 'Tiếng Việt' : 'Vietnamese')
        : (locale.value === 'vi-VN' ? 'Tiếng Anh' : 'English'),
);

function stopPolling() {
    if (pollTimer) {
        clearTimeout(pollTimer);
        pollTimer = null;
    }
}

/**
 * Explicit user-triggered refresh. The `announceReady` flag is intentionally NOT set
 * here: a manual refresh while a tracked export is still running must not make a
 * pending job look finished.
 */
function refreshReports() {
    void loadReports();
}

function pending(status: string) {
    return ['Processing', 'Pending', 'Queued', 'Running'].includes(status);
}

async function loadReports(announceReady = false) {
    if (!project.value || disposed) return;
    stopPolling();
    const gen = ++listGeneration;
    const projectId = project.value.id;
    try {
        const result = await collaborationApi.listReports(projectId);
        const id = trackedReportId.value;
        const tracked = id ? (await collaborationApi.getReport(projectId, id)).data : null;
        if (disposed || gen !== listGeneration) return;
        reports.value = tracked ? [tracked, ...result.data.filter(r => r.id !== tracked.id)] : result.data;
        if (tracked && !pending(tracked.status)) {
            trackedReportId.value = '';
            if (tracked.status === 'Failed') {
                errorNotice.value = formatStatusLabel(tracked.status);
                notice.value = '';
            } else if (announceReady && ['Ready', 'Completed'].includes(tracked.status)) {
                // The "generated" confirmation replaces the "queued" message only once
                // the tracking path observed the terminal state. An incidental list
                // refresh right after queueing must not make a running job look finished.
                notice.value = t('feedback.reportGeneratedReady', { format: tracked.format.toUpperCase() });
            }
        }
    } catch (cause) {
        if (!disposed && gen === listGeneration) errorNotice.value = workspaceError(cause);
    }
    if (!disposed && gen === listGeneration && (trackedReportId.value || reports.value.some(r => pending(r.status)))) {
        pollTimer = setTimeout(() => { void loadReports(true); }, 2500);
    }
}

useRealtimeSubscription({
    projectId: () => project.value?.id,
    eventTypes: ['report.updated', 'job.updated', 'analysis.completed'],
    debounceMs: 150,
    onEvent: event => {
        if (!project.value) return;
        if (event.eventType === 'analysis.completed') {
            void probeMatchingAiAdvisory();
        }
        if (event.eventType === 'report.updated' || trackedReportId.value || reports.value.some(r => pending(r.status))) {
            void loadReports(true);
        }
    },
});

let aiProbeGeneration = 0;
async function probeMatchingAiAdvisory() {
    if (!project.value) return;
    const gen = ++aiProbeGeneration;
    matchingAiAvailable.value = null;
    try {
        const res = await intelligenceApi.getAiAdvisory(
            project.value.id,
            headSha.value || 'latest',
            effectiveReportLocale.value,
            true,
        );
        if (gen !== aiProbeGeneration) return;
        matchingAiAvailable.value = Boolean(res.data?.matchedRequestedLocale && res.data?.advisory?.status === 'completed');
    } catch {
        if (gen === aiProbeGeneration) matchingAiAvailable.value = false;
    }
}

async function queueMatchingAiAdvisory() {
    if (!project.value || !canAnalyze.value || aiMonitor.jobId.value || queueingAi.value) return;
    queueingAi.value = true;
    notice.value = '';
    errorNotice.value = '';
    try {
        const res = await intelligenceApi.triggerAiAdvisory(
            project.value.id,
            headSha.value || 'latest',
            { analysisProfile: 'health_overview', outputLocale: effectiveReportLocale.value },
        );
        notice.value = t('feedback.aiJobQueued', { jobId: res.data.jobId.slice(0, 8) });
        aiMonitor.track(project.value.id, res.data.jobId, async () => { notice.value = ''; await probeMatchingAiAdvisory(); }, message => { notice.value = ''; errorNotice.value = message; });
    } catch (cause) {
        errorNotice.value = workspaceError(cause);
    } finally {
        queueingAi.value = false;
    }
}

async function generateReport() {
    // A report for the latest analyzed revision is valid: the backend resolves the
    // current revision when no explicit commit is supplied. Requiring a pre-selected
    // revision here made the primary "Generate report" action unusable on a fresh
    // project.
    if (!project.value || !canExport.value || generating.value || trackedReportId.value) return;
    generating.value = true;
    notice.value = '';
    errorNotice.value = '';
    try {
        const res = await collaborationApi.createReport(project.value.id, {
            format: format.value,
            headCommitSha: headSha.value || null,
            baseCommitSha: baseSha.value || null,
            outputLocale: effectiveReportLocale.value,
            includeAiAdvisory: includeAiAdvisory.value,
        }, crypto.randomUUID());
        const status = res.data.status;
        notice.value = status === 'Ready' || status === 'Completed'
            ? t('feedback.reportGeneratedReady', { format: format.value.toUpperCase() })
            : t('feedback.reportQueuedWorker', { format: format.value.toUpperCase(), id: res.data.id.slice(0, 8) });
        if (pending(status)) {
            trackedReportId.value = res.data.id;
            if (res.data.jobId) exportMonitor.track(project.value.id, res.data.jobId, () => loadReports(true), message => {
                errorNotice.value = message;
                notice.value = '';
                trackedReportId.value = '';
                void loadReports();
            });
        }
        await loadReports();
    } catch (cause) {
        errorNotice.value = workspaceError(cause);
    } finally {
        generating.value = false;
    }
}

async function downloadReport(report: ReportExportItem) {
    if (!project.value) return;
    errorNotice.value = '';
    try {
        const res = await collaborationApi.requestReportDownload(project.value.id, report.id);
        const fileName = res.data.fileName || `godforge-report-${report.id.slice(0, 8)}.${report.format}`;
        await downloadAuthorizedFile({
            downloadUrl: res.data.downloadUrl,
            isExternalSignedUrl: res.data.isExternalSignedUrl,
            fileName,
        });
        notice.value = t('feedback.reportDownloaded', { fileName });
    } catch {
        errorNotice.value = t('workspace.reports.downloadFailed');
    }
}

function parseProvenance(provenanceJson?: string | null): { sha256Checksum?: string; outputLocale?: string } | null {
    if (!provenanceJson) return null;
    try {
        return JSON.parse(provenanceJson) as { sha256Checksum?: string; outputLocale?: string };
    } catch {
        return null;
    }
}

let initialized = false;
async function init() {
    const ctx = await loadContext();
    if (!ctx) return;
    headSha.value = selectedCommit.value;
    initialized = true;
    await Promise.all([loadReports(), probeMatchingAiAdvisory()]);
}

watch([headSha, effectiveReportLocale], () => {
    if (initialized) void probeMatchingAiAdvisory();
});
onMounted(() => { void init(); });
onBeforeUnmount(() => { disposed = true; stopPolling(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('workspace.reports.title') }}</h1>
            <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.reports.subtitle') }}</p>

            <p v-if="notice" role="status" class="mb-4 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-sm text-[var(--gf-text)]">{{ notice }}</p>
            <p v-if="errorNotice" role="alert" class="mb-4 rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-4 py-2.5 text-sm text-[var(--gf-danger)]">{{ errorNotice }}</p>

            <details v-if="canExport" class="work-disclosure" open>
                <summary>{{ t('common.shell.createReport') }}</summary>
                <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.reports.queueHeading') }}</h2>
                <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.reports.queueDesc') }}</p>
                <form class="mt-4 space-y-3" @submit.prevent="generateReport">
                    <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
                        <select v-model="format" :aria-label="$t('ui.reportFormat')" class="workspace-input mt-0 text-xs">
                            <option value="pdf">{{ t('workspace.reports.formatPdf') }}</option>
                            <option value="json">{{ t('workspace.reports.formatJson') }}</option>
                            <option value="csv">{{ t('workspace.reports.formatCsv') }}</option>
                        </select>
                        <select v-model="reportLocalePreference" :aria-label="t('workspace.reports.reportLocaleLabel')" class="workspace-input mt-0 text-xs">
                            <option value="follow">{{ t('workspace.reports.followAppLocale', { locale: currentAppLocaleLabel }) }}</option>
                            <option value="vi-VN">{{ t('intelligence.ai.localeVi') }}</option>
                            <option value="en-US">{{ t('intelligence.ai.localeEn') }}</option>
                        </select>
                        <select v-model="headSha" :aria-label="$t('ui.targetRevision')" class="workspace-input mt-0 font-mono text-xs">
                            <option value="">{{ t('workspace.reports.latestRevision') }}</option>
                            <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                        </select>
                        <select v-model="baseSha" :aria-label="$t('ui.optionalBaseRevision')" class="workspace-input mt-0 font-mono text-xs">
                            <option value="">{{ t('workspace.reports.singleRevision') }}</option>
                            <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ t('workspace.reports.compareVs', { sha: r.shortSha }) }}</option>
                        </select>
                        <button type="submit" class="gf-btn-primary text-xs" :disabled="generating || !!trackedReportId">
                            {{ generating ? t('workspace.reports.queueing') : t('workspace.reports.generateBtn') }}
                        </button>
                    </div>

                    <div class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-2.5 text-xs">
                        <label class="inline-flex cursor-pointer items-center gap-2 text-[var(--gf-text)]">
                            <input v-model="includeAiAdvisory" type="checkbox" />
                            <span>{{ t('workspace.reports.includeAiLabel') }}</span>
                        </label>
                        <div v-if="includeAiAdvisory && matchingAiAvailable === false" class="flex flex-wrap items-center gap-2 text-[var(--gf-warning)]">
                            <span>{{ t('workspace.reports.aiMissingForLocale', { language: effectiveReportLanguageShort }) }}</span>
                            <button type="button" v-if="canAnalyze" class="workspace-button min-h-7 px-2.5 py-1 text-[11px]" :disabled="queueingAi || !!aiMonitor.jobId.value" @click="queueMatchingAiAdvisory">
                                <i class="bi bi-stars" aria-hidden="true" />
                                {{ t('workspace.reports.generateAiFirstBtn', { language: effectiveReportLanguageShort }) }}
                            </button>
                        </div>
                        <span v-else-if="includeAiAdvisory && matchingAiAvailable === true" class="text-[var(--gf-success)]">
                            <i class="bi bi-check-circle mr-1" aria-hidden="true" />
                            {{ t('workspace.reports.aiAvailableForLocale', { language: effectiveReportLanguageShort }) }}
                        </span>
                    </div>
                </form>
            </details>

            <GfEmptyState v-if="reports.length === 0" :title="t('workspace.reports.emptyTitle')" :description="t('workspace.reports.emptyDesc')" icon="bi-file-earmark-bar-graph" />

            <section v-else class="workspace-panel space-y-3">
                <div class="flex items-center justify-between">
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.reports.historyHeading', { count: reports.length }) }}</h2>
                    <button type="button" class="workspace-button text-xs" @click="refreshReports">{{ t('workspace.reports.refreshStatus') }}</button>
                </div>
                <article v-for="r in reports" :key="r.id" class="flex flex-wrap items-center justify-between gap-3 border-t border-[var(--gf-border)] py-3">
                    <div class="min-w-0">
                        <div class="flex flex-wrap items-center gap-2">
                            <GfBadge tone="brand">{{ r.format.toUpperCase() }}</GfBadge>
                            <GfBadge :tone="r.status === 'Ready' || r.status === 'Completed' ? 'success' : r.status === 'Failed' ? 'danger' : 'warning'" dot>{{ formatStatusLabel(r.status) }}</GfBadge>
                            <GfBadge v-if="r.outputLocale || parseProvenance(r.provenanceJson)?.outputLocale" tone="neutral">
                                {{ localizeOutputLocaleLabel(r.outputLocale || parseProvenance(r.provenanceJson)?.outputLocale, locale as AppLocale) }}
                            </GfBadge>
                            <GfBadge v-if="r.includeAiAdvisory === false" tone="neutral">{{ t('workspace.reports.aiExcludedBadge') }}</GfBadge>
                            <span v-if="r.headCommitSha" class="font-mono text-xs text-[var(--gf-text-secondary)]">
                                <template v-if="r.baseCommitSha">{{ r.baseCommitSha.slice(0, 8) }} → </template>{{ r.headCommitSha.slice(0, 8) }}
                            </span>
                        </div>
                        <p class="mt-1 text-xs text-[var(--gf-text-muted)]">
                            {{ formatLocaleDate(r.createdAt, true) }}
                            <template v-if="parseProvenance(r.provenanceJson)?.sha256Checksum"> · SHA-256 {{ parseProvenance(r.provenanceJson)?.sha256Checksum?.slice(0, 12) }}</template>
                            <template v-if="r.expiresAt"> {{ $t('ui.exp') }} {{ formatLocaleDate(r.expiresAt) }}</template>
                        </p>
                    </div>
                    <button
                        type="button"
                        class="gf-btn-primary text-xs"
                        :disabled="r.status !== 'Ready' && r.status !== 'Completed'"
                        @click="downloadReport(r)"
                    >
                        <i class="bi bi-download" aria-hidden="true" />
                        <span>{{ r.status === 'Ready' || r.status === 'Completed' ? t('workspace.reports.downloadFormat', { format: r.format.toUpperCase() }) : formatStatusLabel(r.status) }}</span>
                    </button>
                </article>
            </section>
        </template>
    </ResourceState>
</template>
