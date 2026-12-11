<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    codeIntelligenceApi,
    type AiContextExportEstimate,
    type AiContextExportFormat,
    type AiContextExportItem,
    type AiContextExportRequest,
    type AiContextExportScope,
    type FilteredGraphFilterSpec,
} from '@/api/codeIntelligence.api';
import { useJobMonitor } from '@/features/intelligence/useJobMonitor';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { workspaceError } from '@/features/workspace/workspaceState';
import { downloadAuthorizedFile } from '@/utils/fileDownload';
import { formatLocaleDate } from '@/i18n';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    open: boolean;
    projectId: string;
    commitSha: string;
    availableModules?: string[];
    availableRevisions?: { commitSha: string; shortSha: string; branch: string | null }[];
    initialScope?: AiContextExportScope;
    initialModuleKeys?: string[];
    initialFilePaths?: string[];
    initialSymbolIds?: string[];
    initialFocusNodeKey?: string | null;
    initialGraphFilter?: FilteredGraphFilterSpec | null;
}>();

const emit = defineEmits<{
    (e: 'update:open', value: boolean): void;
}>();

const { t, locale } = useI18n();

const scope = ref<AiContextExportScope>('full_project');
const format = ref<AiContextExportFormat>('json');
const preset = ref<'compact' | 'detailed'>('compact');
const outputLocale = ref<'en-US' | 'vi-VN'>('en-US');
const baseCommitSha = ref('');
const selectedModuleKey = ref('');
const filePathInput = ref('');
const traversalDepth = ref(2);
const includeSourceExcerpts = ref(false);
const includeFullSource = ref(false);
const includeAiAdvisory = ref(false);
const includeFindings = ref(true);
const includeSignals = ref(true);
const includeSceneHierarchy = ref(false);
const includeDirectoryTree = ref(false);

const estimate = ref<AiContextExportEstimate | null>(null);
const estimating = ref(false);
const queueing = ref(false);
const exportsList = ref<AiContextExportItem[]>([]);
const notice = ref('');
const errorMsg = ref('');
const downloadingId = ref('');

const jobMonitor = useJobMonitor();
let pollTimer: ReturnType<typeof setTimeout> | null = null;
let estimateTimer: ReturnType<typeof setTimeout> | null = null;
let disposed = false;

function buildRequest(): AiContextExportRequest {
    return {
        commitSha: props.commitSha || undefined,
        baseCommitSha: baseCommitSha.value || undefined,
        format: format.value,
        scope: scope.value,
        preset: preset.value,
        outputLocale: outputLocale.value,
        moduleKeys: scope.value === 'modules' && selectedModuleKey.value ? [selectedModuleKey.value] : (props.initialModuleKeys ?? undefined),
        filePaths: filePathInput.value.trim() ? [filePathInput.value.trim()] : (props.initialFilePaths ?? undefined),
        symbolIds: props.initialSymbolIds?.length ? props.initialSymbolIds : undefined,
        focusNodeKey: props.initialFocusNodeKey ?? (filePathInput.value.trim() || undefined),
        traversalDepth: traversalDepth.value,
        graphFilter: scope.value === 'filtered_graph' ? (props.initialGraphFilter ?? undefined) : undefined,
        includeSourceExcerpts: includeSourceExcerpts.value,
        includeFullSource: includeFullSource.value,
        sections: {
            projectMetadata: true,
            directoryTree: includeDirectoryTree.value,
            modules: true,
            sceneHierarchy: includeSceneHierarchy.value,
            fileDependencyGraph: true,
            moduleDependencyGraph: true,
            symbols: true,
            references: true,
            signals: includeSignals.value,
            sourceEvidence: true,
            healthReport: true,
            findings: includeFindings.value,
            diagnostics: preset.value === 'detailed',
            revisionChanges: Boolean(baseCommitSha.value),
            aiAdvisory: includeAiAdvisory.value,
        },
    };
}

function formatBytes(bytes: number | null | undefined): string {
    if (!bytes || bytes <= 0) return '0 B';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function isPending(status: string): boolean {
    return ['Pending', 'Queued', 'Processing', 'Running'].includes(status);
}

function stopPoll() {
    if (pollTimer) {
        clearTimeout(pollTimer);
        pollTimer = null;
    }
}

async function refreshExports() {
    if (!props.projectId || disposed) return;
    stopPoll();
    try {
        const res = await codeIntelligenceApi.listContextExports(props.projectId, 1, 15);
        if (disposed) return;
        exportsList.value = res.data;
        if (props.open && exportsList.value.some(x => isPending(x.status))) {
            pollTimer = setTimeout(() => { void refreshExports(); }, 2500);
        }
    } catch {
        // Non-fatal while dialog loads
    }
}

async function runEstimate() {
    if (!props.open || !props.projectId) return;
    estimating.value = true;
    try {
        const res = await codeIntelligenceApi.estimateContextExport(props.projectId, buildRequest());
        estimate.value = res.data;
    } catch {
        estimate.value = null;
    } finally {
        estimating.value = false;
    }
}

function scheduleEstimate() {
    if (estimateTimer) clearTimeout(estimateTimer);
    estimateTimer = setTimeout(() => { void runEstimate(); }, 250);
}

watch(() => props.open, (isOpen) => {
    if (!isOpen) {
        stopPoll();
        return;
    }
    outputLocale.value = locale.value.startsWith('vi') ? 'vi-VN' : 'en-US';
    scope.value = props.initialScope ?? 'full_project';
    selectedModuleKey.value = props.initialModuleKeys?.[0] ?? props.availableModules?.[0] ?? '';
    filePathInput.value = props.initialFilePaths?.[0] ?? '';
    notice.value = '';
    errorMsg.value = '';
    void refreshExports();
    void runEstimate();
});

watch(
    [scope, format, preset, selectedModuleKey, filePathInput, traversalDepth, includeSourceExcerpts, includeFullSource, includeFindings, includeSignals, includeSceneHierarchy, includeDirectoryTree, includeAiAdvisory, baseCommitSha],
    () => {
        if (props.open) scheduleEstimate();
    },
);

useRealtimeSubscription({
    projectId: () => props.projectId,
    eventTypes: ['report.updated', 'job.updated'],
    debounceMs: 200,
    onEvent: () => {
        if (props.open) void refreshExports();
    },
});

async function submitExport() {
    if (!props.projectId || queueing.value) return;
    queueing.value = true;
    notice.value = '';
    errorMsg.value = '';
    try {
        const res = await codeIntelligenceApi.createContextExport(props.projectId, buildRequest(), crypto.randomUUID());
        notice.value = t('intelligence.aiExport.queuedNotice', { format: res.data.format.toUpperCase() });
        await refreshExports();
        if (res.data.jobId && isPending(res.data.status)) {
            jobMonitor.track(
                props.projectId,
                res.data.jobId,
                async () => {
                    notice.value = t('intelligence.aiExport.readyNotice', { format: res.data.format.toUpperCase() });
                    await refreshExports();
                },
                (err) => {
                    errorMsg.value = err;
                    notice.value = '';
                    void refreshExports();
                },
            );
        }
    } catch (cause) {
        errorMsg.value = workspaceError(cause);
    } finally {
        queueing.value = false;
    }
}

async function downloadExport(item: AiContextExportItem) {
    if (!props.projectId || downloadingId.value) return;
    downloadingId.value = item.id;
    errorMsg.value = '';
    try {
        const res = await codeIntelligenceApi.requestContextExportDownload(props.projectId, item.id);
        await downloadAuthorizedFile({
            downloadUrl: res.data.downloadUrl,
            fileName: res.data.fileName,
            isExternalSignedUrl: res.data.isExternalSignedUrl,
        });
    } catch (cause) {
        errorMsg.value = workspaceError(cause);
    } finally {
        downloadingId.value = '';
    }
}

const showSourceWarning = computed(() => includeFullSource.value || includeSourceExcerpts.value);

onBeforeUnmount(() => {
    disposed = true;
    stopPoll();
    if (estimateTimer) clearTimeout(estimateTimer);
});
</script>

<template>
    <Teleport to="body">
        <div
            v-if="open"
            class="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4 backdrop-blur-[1px]"
            role="dialog"
            aria-modal="true"
            :aria-label="t('intelligence.aiExport.dialogTitle')"
            data-testid="ai-context-export-dialog"
            @click.self="emit('update:open', false)"
        >
            <div class="flex max-h-[90vh] w-full max-w-3xl flex-col overflow-hidden rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-xl">
                <!-- Header -->
                <div class="flex items-center justify-between border-b border-[var(--gf-border)] px-4 py-3">
                    <div>
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.aiExport.dialogTitle') }}</h2>
                        <p class="text-[11px] text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.dialogSubtitle') }}</p>
                    </div>
                    <button type="button" class="gf-icon-btn h-7 w-7" :aria-label="t('common.actions.close')" @click="emit('update:open', false)">
                        <i class="bi bi-x-lg text-xs" aria-hidden="true" />
                    </button>
                </div>

                <!-- Body -->
                <div class="min-h-0 flex-1 space-y-4 overflow-auto p-4 text-xs">
                    <!-- Scope, Format, Preset, Locale -->
                    <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.aiExport.scopeLabel') }}</span>
                            <select v-model="scope" class="workspace-input mt-0 w-full text-xs" data-testid="export-scope-select">
                                <option value="full_project">{{ t('intelligence.aiExport.scopes.full_project') }}</option>
                                <option value="modules">{{ t('intelligence.aiExport.scopes.modules') }}</option>
                                <option value="file">{{ t('intelligence.aiExport.scopes.file') }}</option>
                                <option value="neighborhood">{{ t('intelligence.aiExport.scopes.neighborhood') }}</option>
                                <option value="filtered_graph" :disabled="!initialGraphFilter">{{ t('intelligence.aiExport.scopes.filtered_graph') }}</option>
                                <option value="change_impact">{{ t('intelligence.aiExport.scopes.change_impact') }}</option>
                                <option value="findings">{{ t('intelligence.aiExport.scopes.findings') }}</option>
                                <option value="revision_comparison">{{ t('intelligence.aiExport.scopes.revision_comparison') }}</option>
                            </select>
                        </label>

                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.aiExport.formatLabel') }}</span>
                            <select v-model="format" class="workspace-input mt-0 w-full text-xs" data-testid="export-format-select">
                                <option value="json">JSON (.json)</option>
                                <option value="xml">XML (.xml)</option>
                                <option value="markdown">Markdown (.md)</option>
                                <option value="zip">Context Pack (.zip)</option>
                            </select>
                        </label>

                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.aiExport.presetLabel') }}</span>
                            <select v-model="preset" class="workspace-input mt-0 w-full text-xs">
                                <option value="compact">{{ t('intelligence.aiExport.presets.compact') }}</option>
                                <option value="detailed">{{ t('intelligence.aiExport.presets.detailed') }}</option>
                            </select>
                        </label>

                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.aiExport.localeLabel') }}</span>
                            <select v-model="outputLocale" class="workspace-input mt-0 w-full text-xs">
                                <option value="en-US">English (en-US)</option>
                                <option value="vi-VN">Tiếng Việt (vi-VN)</option>
                            </select>
                        </label>
                    </div>

                    <!-- Contextual Scope Inputs -->
                    <div v-if="scope === 'modules' && availableModules?.length" class="grid gap-3 sm:grid-cols-2">
                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.aiExport.moduleSelect') }}</span>
                            <select v-model="selectedModuleKey" class="workspace-input mt-0 w-full font-mono text-xs">
                                <option v-for="m in availableModules" :key="m" :value="m">{{ m }}</option>
                            </select>
                        </label>
                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.graph.depthLabel') }}</span>
                            <select v-model.number="traversalDepth" class="workspace-input mt-0 w-full text-xs">
                                <option v-for="d in [1, 2, 3, 4]" :key="d" :value="d">{{ d }}</option>
                            </select>
                        </label>
                    </div>

                    <div v-if="scope === 'file' || scope === 'neighborhood' || scope === 'change_impact'" class="grid gap-3 sm:grid-cols-2">
                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.aiExport.filePathLabel') }}</span>
                            <input v-model="filePathInput" type="text" class="workspace-input mt-0 w-full font-mono text-xs" placeholder="res://scripts/player.gd" />
                        </label>
                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.graph.depthLabel') }}</span>
                            <select v-model.number="traversalDepth" class="workspace-input mt-0 w-full text-xs">
                                <option v-for="d in [1, 2, 3, 4, 5]" :key="d" :value="d">{{ d }}</option>
                            </select>
                        </label>
                    </div>

                    <div v-if="scope === 'revision_comparison' && availableRevisions?.length" class="grid gap-3 sm:grid-cols-2">
                        <label class="block">
                            <span class="mb-1 block font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.advancedFilter.compareBase') }}</span>
                            <select v-model="baseCommitSha" class="workspace-input mt-0 w-full font-mono text-xs">
                                <option value="">—</option>
                                <option v-for="r in availableRevisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                            </select>
                        </label>
                    </div>

                    <!-- Sections & Source Code Opt-In (Default OFF) -->
                    <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                        <p class="mb-2 text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.sectionsTitle') }}</p>
                        <div class="grid gap-2 sm:grid-cols-3">
                            <label class="inline-flex items-center gap-1.5"><input v-model="includeFindings" type="checkbox" /> {{ t('intelligence.aiExport.secFindings') }}</label>
                            <label class="inline-flex items-center gap-1.5"><input v-model="includeSignals" type="checkbox" /> {{ t('intelligence.aiExport.secSignals') }}</label>
                            <label class="inline-flex items-center gap-1.5"><input v-model="includeSceneHierarchy" type="checkbox" /> {{ t('intelligence.aiExport.secScenes') }}</label>
                            <label class="inline-flex items-center gap-1.5"><input v-model="includeDirectoryTree" type="checkbox" /> {{ t('intelligence.aiExport.secDirectoryTree') }}</label>
                            <label class="inline-flex items-center gap-1.5"><input v-model="includeAiAdvisory" type="checkbox" /> {{ t('intelligence.aiExport.secAiAdvisory') }}</label>
                        </div>
                        <div class="mt-2.5 flex flex-wrap gap-4 border-t border-[var(--gf-border)] pt-2.5">
                            <label class="inline-flex items-center gap-1.5 font-medium">
                                <input v-model="includeSourceExcerpts" type="checkbox" data-testid="export-source-excerpts" />
                                {{ t('intelligence.aiExport.includeSourceExcerpts') }}
                            </label>
                            <label class="inline-flex items-center gap-1.5 font-medium">
                                <input v-model="includeFullSource" type="checkbox" data-testid="export-full-source" />
                                {{ t('intelligence.aiExport.includeFullSource') }}
                            </label>
                        </div>
                        <p v-if="showSourceWarning" class="mt-2 rounded bg-[var(--gf-warning)]/15 px-2.5 py-1.5 text-[11px] text-[var(--gf-warning)]">
                            <i class="bi bi-shield-exclamation mr-1" aria-hidden="true" />
                            {{ t('intelligence.aiExport.sourceDisclosureWarning') }}
                        </p>
                    </div>

                    <!-- Live Server-Computed Estimate Strip -->
                    <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] p-3" data-testid="export-estimate-strip">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                            <span class="font-semibold text-[var(--gf-text)]">{{ t('intelligence.aiExport.estimateTitle') }}</span>
                            <GfBadge tone="neutral">{{ t('intelligence.aiExport.estimateLabel') }}</GfBadge>
                        </div>
                        <p v-if="estimating" class="mt-1 text-[11px] text-[var(--gf-text-muted)]">{{ t('common.states.loading') }}</p>
                        <div v-else-if="estimate" class="mt-2 grid grid-cols-2 gap-2 sm:grid-cols-4">
                            <div><span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.codeIntelligence.architecture.files') }}</span><strong class="font-mono">{{ estimate.estimatedFiles }}</strong></div>
                            <div><span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statReferences') }}</span><strong class="font-mono">{{ estimate.estimatedRecords }}</strong></div>
                            <div><span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.estSize') }}</span><strong class="font-mono">~{{ formatBytes(estimate.estimatedBytes) }}</strong></div>
                            <div><span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.estTokens') }}</span><strong class="font-mono">~{{ estimate.estimatedTokens.toLocaleString() }}</strong></div>
                        </div>
                        <ul v-if="estimate?.warnings.length" class="mt-2 list-disc pl-4 text-[11px] text-[var(--gf-warning)]">
                            <li v-for="(w, idx) in estimate.warnings" :key="idx">{{ w }}</li>
                        </ul>
                    </div>

                    <!-- Feedback Banners -->
                    <p v-if="notice" class="rounded border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-3 py-2 text-xs text-[var(--gf-brand)]">{{ notice }}</p>
                    <p v-if="errorMsg" class="rounded border border-[var(--gf-danger)]/40 bg-[var(--gf-danger)]/10 px-3 py-2 text-xs text-[var(--gf-danger)]">{{ errorMsg }}</p>

                    <!-- Recent AI Context Exports History -->
                    <div class="space-y-2">
                        <div class="flex items-center justify-between">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.historyTitle') }}</h3>
                            <button type="button" class="text-[11px] text-[var(--gf-brand)] hover:underline" @click="refreshExports">{{ t('common.actions.refresh') }}</button>
                        </div>
                        <p v-if="!exportsList.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.noExportsYet') }}</p>
                        <div v-else class="max-h-48 overflow-auto rounded border border-[var(--gf-border)]">
                            <table class="w-full border-collapse text-left text-[11px]">
                                <thead class="sticky top-0 bg-[var(--gf-surface-secondary)] text-[10px] uppercase text-[var(--gf-text-muted)]">
                                    <tr>
                                        <th class="px-2.5 py-1.5">{{ t('intelligence.aiExport.colFormatScope') }}</th>
                                        <th class="px-2 py-1.5">{{ t('intelligence.aiExport.colStatus') }}</th>
                                        <th class="px-2 py-1.5">{{ t('intelligence.aiExport.colSize') }}</th>
                                        <th class="px-2 py-1.5">{{ t('intelligence.aiExport.colCreated') }}</th>
                                        <th class="px-2 py-1.5 text-right">{{ t('intelligence.aiExport.colAction') }}</th>
                                    </tr>
                                </thead>
                                <tbody class="divide-y divide-[var(--gf-border)]">
                                    <tr v-for="item in exportsList" :key="item.id">
                                        <td class="px-2.5 py-1.5">
                                            <span class="font-mono font-semibold uppercase">{{ item.format }}</span>
                                            <span class="ml-1.5 text-[var(--gf-text-secondary)]">{{ item.scope }}</span>
                                            <span v-if="item.commitSha" class="ml-1 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ item.commitSha.slice(0, 7) }}</span>
                                        </td>
                                        <td class="px-2 py-1.5">
                                            <GfBadge :tone="item.status === 'Ready' ? 'success' : item.status === 'Failed' ? 'danger' : 'warning'">{{ item.status }}</GfBadge>
                                            <GfBadge v-if="item.completenessStatus && item.completenessStatus !== 'complete'" tone="warning" class="ml-1">{{ item.completenessStatus }}</GfBadge>
                                        </td>
                                        <td class="px-2 py-1.5 font-mono text-[var(--gf-text-secondary)]">{{ item.sizeBytes ? formatBytes(item.sizeBytes) : '—' }}</td>
                                        <td class="px-2 py-1.5 text-[var(--gf-text-muted)]">{{ formatLocaleDate(item.createdAt) }}</td>
                                        <td class="px-2 py-1.5 text-right">
                                            <button
                                                v-if="item.status === 'Ready'"
                                                type="button"
                                                class="workspace-button min-h-6 px-2 text-[11px]"
                                                :disabled="downloadingId === item.id"
                                                :data-download-export="item.id"
                                                @click="downloadExport(item)"
                                            >
                                                <i class="bi bi-download" aria-hidden="true" /> {{ t('common.actions.download') }}
                                            </button>
                                            <span v-else class="text-[10px] text-[var(--gf-text-muted)]">{{ item.status }}</span>
                                        </td>
                                    </tr>
                                </tbody>
                            </table>
                        </div>
                    </div>
                </div>

                <!-- Footer -->
                <div class="flex items-center justify-between border-t border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-4 py-2.5 text-xs">
                    <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('intelligence.aiExport.noLlmNote') }}</span>
                    <div class="flex items-center gap-2">
                        <button type="button" class="workspace-button min-h-8" @click="emit('update:open', false)">{{ t('common.actions.close') }}</button>
                        <button
                            type="button"
                            class="workspace-button-primary min-h-8 gap-1.5 px-4"
                            :disabled="queueing || (scope === 'revision_comparison' && !baseCommitSha)"
                            data-testid="submit-ai-context-export"
                            @click="submitExport"
                        >
                            <i class="bi bi-box-arrow-up-right" aria-hidden="true" />
                            {{ queueing ? t('common.states.loading') : t('intelligence.aiExport.generateButton') }}
                        </button>
                    </div>
                </div>
            </div>
        </div>
    </Teleport>
</template>
