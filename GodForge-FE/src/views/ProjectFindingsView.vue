<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { collaborationApi, type FindingDetail, type FindingWorkflowItem } from '@/api/collaboration.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { projectsApi } from '@/api/workspace/projects.api';
import type { ProjectMember } from '@/api/workspace/workspace.models';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatLocaleDate, type AppLocale } from '@/i18n';
import { localizeDeterministicFinding } from '@/i18n/findings';
import { formatRoleLabel, formatSeverityLabel, formatStatusLabel } from '@/i18n/labels';
import { isTextSourcePath, normalizeRepoPath } from '@/utils/codeTokenizer';
import ResourceState from '@/components/workspace/ResourceState.vue';
import StudioCodeViewer from '@/components/studio/StudioCodeViewer.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const { t, locale } = useI18n();
const { org, project, selectedCommit, loading, error, loadContext } = useProjectIntelligenceContext();

const findings = ref<FindingWorkflowItem[]>([]);
const members = ref<ProjectMember[]>([]);
const selectedKey = ref('');
const detail = ref<FindingDetail | null>(null);
const statusFilter = ref('');
const severityFilter = ref('');
const search = ref('');
const commentDraft = ref('');
const statusDraft = ref('in_progress');
const statusReason = ref('');
const resolutionCommit = ref('');
const assigneeDraft = ref('');
const priorityDraft = ref('medium');
const feedback = ref('');

// Optional source preview for finding filePath
const sourceExpanded = ref(false);
let selection = 0;
let listGeneration = 0;
const evidenceCommit = computed(() => detail.value?.finding.lastSeenCommitSha || selectedCommit.value);
const showSource = ref(false);
const sourceContent = ref<string | null>(null);
const sourceSize = ref<number | undefined>(undefined);
const sourceLoading = ref(false);
const sourceError = ref<string | null>(null);
let sourceGen = 0;

async function toggleSourcePreview() {
    if (showSource.value) {
        showSource.value = false;
        return;
    }
    const rawPath = detail.value?.finding.filePath;
    if (!project.value || !evidenceCommit.value || !rawPath) return;
    const normalized = normalizeRepoPath(rawPath);
    if (!isTextSourcePath(normalized)) return;

    showSource.value = true;
    sourceContent.value = null;
    sourceError.value = null;
    sourceLoading.value = true;
    const gen = ++sourceGen;
    try {
        const res = (await repositoryApi.blob(project.value.id, evidenceCommit.value, normalized)).data;
        if (gen !== sourceGen) return;
        sourceContent.value = res.content;
        sourceSize.value = res.size;
    } catch {
        if (gen !== sourceGen) return;
        sourceError.value = t('intelligence.codeViewer.errorLoad');
    } finally {
        if (gen === sourceGen) sourceLoading.value = false;
    }
}

async function loadFindings() {
    if (!project.value) return;
    const gen = ++listGeneration;
    const res = await collaborationApi.listFindings(project.value.id, {
        status: statusFilter.value || undefined,
        severity: severityFilter.value || undefined,
        search: search.value.trim() || undefined,
        page: 1,
        pageSize: 50,
    });
    if (gen !== listGeneration) return;
    findings.value = res.data ?? [];
    if (findings.value.length > 0 && (!selectedKey.value || !findings.value.some(f => f.stableFindingKey === selectedKey.value))) {
        await selectFinding(findings.value[0]!.stableFindingKey);
    } else if (findings.value.length === 0) {
        detail.value = null;
    }
}

async function selectFinding(key: string) {
    if (!project.value) return;
    const gen = ++selection; sourceGen++; sourceExpanded.value = false; detail.value = null;
    selectedKey.value = key;
    feedback.value = '';
    showSource.value = false;
    try {
        const result = (await collaborationApi.getFinding(project.value.id, key)).data;
        if (selection !== gen) return;
        detail.value = result;
        statusDraft.value = result.finding.status;
        assigneeDraft.value = detail.value.finding.assigneeUserId ?? '';
        priorityDraft.value = detail.value.finding.priority;
    } catch {
        if (gen === selection) detail.value = null;
    }
}

async function saveAssignment() {
    if (!project.value || !detail.value) return;
    try {
        await collaborationApi.assignFinding(project.value.id, detail.value.finding.stableFindingKey, {
            assigneeUserId: assigneeDraft.value || null,
            priority: priorityDraft.value,
        });
        feedback.value = messageCatalog.global.t('feedback.assignmentUpdated');
        await Promise.all([loadFindings(), selectFinding(detail.value.finding.stableFindingKey)]);
    } catch {
        feedback.value = messageCatalog.global.t('feedback.couldNotUpdateAssignment');
    }
}

async function updateStatus() {
    if (!project.value || !detail.value) return;
    try {
        await collaborationApi.updateFindingStatus(project.value.id, detail.value.finding.stableFindingKey, {
            status: statusDraft.value,
            reason: statusReason.value.trim() || null,
            resolutionCommitSha: resolutionCommit.value.trim() || null,
            expectedVersion: detail.value.finding.version,
        });
        statusReason.value = '';
        resolutionCommit.value = '';
        feedback.value = messageCatalog.global.t('feedback.findingStatusUpdated');
        await Promise.all([loadFindings(), selectFinding(detail.value.finding.stableFindingKey)]);
    } catch {
        feedback.value = messageCatalog.global.t('feedback.statusUpdateFailedReasonIsRequiredFor');
    }
}

async function addComment() {
    if (!project.value || !detail.value || !commentDraft.value.trim()) return;
    try {
        await collaborationApi.addFindingComment(project.value.id, detail.value.finding.stableFindingKey, commentDraft.value.trim());
        commentDraft.value = '';
        await selectFinding(detail.value.finding.stableFindingKey);
    } catch {
        feedback.value = messageCatalog.global.t('feedback.couldNotPostComment');
    }
}

async function init() {
    const ctx = await loadContext();
    if (!ctx) return;
    const [mRes] = await Promise.all([
        projectsApi.listMembers(ctx.project.id, { page: 1, pageSize: 50 }).catch(() => ({ data: [] as ProjectMember[] })),
        loadFindings(),
    ]);
    members.value = mRes.data ?? [];
}

watch([statusFilter, severityFilter], () => { void loadFindings(); });
onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('intelligence.findings.title') }}</h1>
            <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.findings.subtitle') }}</p>

            <div class="mb-4 flex flex-wrap items-center gap-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                <select v-model="statusFilter" :aria-label="$t('ui.status')" class="workspace-input mt-0 h-8 w-40 py-1 text-xs">
                    <option value="">{{ t('intelligence.findings.allStatuses') }}</option>
                    <option value="open">{{ $t('ui.open') }}</option>
                    <option value="in_progress">{{ $t('ui.inProgress') }}</option>
                    <option value="resolved">{{ $t('ui.resolved') }}</option>
                    <option value="reopened">{{ $t('ui.reopened') }}</option>
                    <option value="ignored">{{ $t('ui.ignored') }}</option>
                    <option value="false_positive">{{ $t('ui.falsePositive') }}</option>
                </select>
                <select v-model="severityFilter" :aria-label="$t('ui.severity')" class="workspace-input mt-0 h-8 w-36 py-1 text-xs">
                    <option value="">{{ t('intelligence.findings.allSeverities') }}</option>
                    <option value="critical">{{ $t('ui.critical') }}</option>
                    <option value="warning">{{ $t('ui.warning') }}</option>
                    <option value="info">{{ $t('ui.info') }}</option>
                </select>
                <input v-model="search" type="search" :placeholder="t('intelligence.findings.searchPlaceholder')" class="workspace-input mt-0 h-8 w-56 py-1 text-xs" @keyup.enter="loadFindings" />
            </div>

            <GfEmptyState v-if="findings.length === 0" :title="t('intelligence.findings.emptyTitle')" :description="t('intelligence.findings.emptyDesc')" icon="bi-bug" />

            <div v-else class="grid gap-5 lg:grid-cols-12">
                <!-- Findings List -->
                <aside class="workspace-panel min-w-0 p-2.5 lg:col-span-5">
                    <ul class="space-y-2">
                        <li v-for="f in findings" :key="f.stableFindingKey">
                            <button
                                type="button"
                                class="w-full rounded-lg border p-3 text-left transition hover:bg-[var(--gf-canvas)]"
                                :class="selectedKey === f.stableFindingKey ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)]/35' : 'border-[var(--gf-border)]'"
                                @click="selectFinding(f.stableFindingKey)"
                            >
                                <div class="flex items-center justify-between gap-2">
                                    <span class="font-mono text-xs font-semibold text-[var(--gf-text)]">{{ f.ruleCode }}</span>
                                    <div class="flex gap-1">
                                        <GfBadge :tone="f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'neutral'">{{ formatSeverityLabel(f.severity) }}</GfBadge>
                                        <GfBadge tone="brand">{{ formatStatusLabel(f.status) }}</GfBadge>
                                    </div>
                                </div>
                                <p class="mt-1 text-xs font-medium text-[var(--gf-text)]">{{ localizeDeterministicFinding(f, locale as AppLocale).ruleName }}</p>
                                <p class="mt-0.5 line-clamp-2 text-xs text-[var(--gf-text-secondary)]">{{ localizeDeterministicFinding(f, locale as AppLocale).message }}</p>
                                <div class="mt-2 flex items-center justify-between text-[11px] text-[var(--gf-text-muted)]">
                                    <span class="truncate font-mono">{{ f.filePath || $t('ui.project') }}</span>
                                    <span>{{ f.assigneeDisplayName || t('intelligence.findings.unassigned') }} · {{ f.commentCount }}</span>
                                </div>
                            </button>
                        </li>
                    </ul>
                </aside>

                <!-- Detail & Workflow Panel -->
                <section v-if="detail" class="workspace-panel space-y-5 lg:col-span-7">
                    <div class="border-b border-[var(--gf-border)] pb-4">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                            <div class="flex flex-wrap items-center gap-2">
                                <GfBadge :tone="detail.finding.severity === 'critical' ? 'danger' : detail.finding.severity === 'warning' ? 'warning' : 'brand'">{{ formatSeverityLabel(detail.finding.severity) }}</GfBadge>
                                <GfBadge tone="brand">{{ formatStatusLabel(detail.finding.status) }}</GfBadge>
                                <span class="font-mono text-xs text-[var(--gf-text-muted)]">{{ detail.finding.ruleCode }} · v{{ detail.finding.version }}</span>
                            </div>
                            <button
                                v-if="detail.finding.filePath && selectedCommit && isTextSourcePath(normalizeRepoPath(detail.finding.filePath))"
                                type="button"
                                class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                                @click="toggleSourcePreview"
                            >
                                <i class="bi bi-file-earmark-code text-[var(--gf-brand)]" aria-hidden="true" />
                                {{ showSource ? t('common.actions.close') : t('intelligence.health.openSource') }}
                            </button>
                        </div>
                        <h2 class="mt-2 text-base font-semibold text-[var(--gf-text)]">{{ localizeDeterministicFinding(detail.finding, locale as AppLocale).ruleName }}</h2>
                        <p class="mt-1 text-xs leading-5 text-[var(--gf-text-secondary)]">{{ localizeDeterministicFinding(detail.finding, locale as AppLocale).message }}</p>
                        <p v-if="localizeDeterministicFinding(detail.finding, locale as AppLocale).recommendation" class="mt-1.5 rounded-lg bg-[var(--gf-canvas)] px-3 py-2 text-xs text-[var(--gf-text)]">
                            {{ localizeDeterministicFinding(detail.finding, locale as AppLocale).recommendation }}
                        </p>
                        <p v-if="detail.finding.filePath" class="mt-1.5 font-mono text-xs text-[var(--gf-text-secondary)]">{{ detail.finding.filePath }}</p>
                    </div>

                    <!-- Inline Read-Only Source Context -->
                    <div v-if="showSource && detail.finding.filePath" class="finding-source" :class="{expanded:sourceExpanded}">
                        <StudioCodeViewer
                            :expanded="sourceExpanded" @toggle-expand="sourceExpanded = !sourceExpanded"
                            :file-path="normalizeRepoPath(detail.finding.filePath)"
                            :content="sourceContent"
                            :commit-sha="evidenceCommit"
                            :size-bytes="sourceSize"
                            :loading="sourceLoading"
                            :error="sourceError"
                        />
                    </div>

                    <p v-if="feedback" role="status" class="rounded-lg bg-[var(--gf-brand-soft)] px-3 py-2 text-xs text-[var(--gf-text)]">{{ feedback }}</p>

                    <!-- Assignment + Status Controls -->
                    <div class="grid gap-4 sm:grid-cols-2">
                        <div class="gf-card-elevated space-y-2.5 p-3.5">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.findings.assignmentHeading') }}</h3>
                            <select v-model="assigneeDraft" class="workspace-input mt-0 text-xs">
                                <option value="">{{ t('intelligence.findings.unassigned') }}</option>
                                <option v-for="m in members" :key="m.userId" :value="m.userId">{{ m.displayName }} ({{ formatRoleLabel(m.role) }})</option>
                            </select>
                            <select v-model="priorityDraft" class="workspace-input mt-0 text-xs">
                                <option value="low">{{ $t('ui.lowPriority') }}</option>
                                <option value="medium">{{ $t('ui.mediumPriority') }}</option>
                                <option value="high">{{ $t('ui.highPriority') }}</option>
                                <option value="critical">{{ $t('ui.criticalPriority') }}</option>
                            </select>
                            <button type="button" class="workspace-button w-full text-xs" @click="saveAssignment">{{ t('intelligence.findings.saveAssignment') }}</button>
                        </div>

                        <div class="gf-card-elevated space-y-2.5 p-3.5">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.findings.transitionHeading') }}</h3>
                            <select v-model="statusDraft" class="workspace-input mt-0 text-xs">
                                <option value="open">{{ $t('ui.open') }}</option>
                                <option value="in_progress">{{ $t('ui.inProgress') }}</option>
                                <option value="resolved">{{ $t('ui.resolved') }}</option>
                                <option value="ignored">{{ $t('ui.ignoredReasonRequired') }}</option>
                                <option value="false_positive">{{ $t('ui.falsePositiveReasonRequired') }}</option>
                                <option value="reopened">{{ $t('ui.reopened') }}</option>
                            </select>
                            <input v-model="statusReason" type="text" :placeholder="t('intelligence.findings.reasonPlaceholder')" class="workspace-input mt-0 text-xs" />
                            <input v-model="resolutionCommit" type="text" :placeholder="t('intelligence.findings.commitPlaceholder')" class="workspace-input mt-0 font-mono text-xs" />
                            <button type="button" class="gf-btn-primary w-full text-xs" @click="updateStatus">{{ t('intelligence.findings.updateStatus') }}</button>
                        </div>
                    </div>

                    <!-- Comments -->
                    <div>
                        <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.findings.discussionHeading', { count: detail.comments.length }) }}</h3>
                        <div class="mt-2.5 space-y-2">
                            <div v-for="c in detail.comments" :key="c.id" class="gf-card-elevated p-3 text-xs">
                                <div class="flex justify-between text-[11px] text-[var(--gf-text-muted)]">
                                    <span class="font-semibold text-[var(--gf-text)]">{{ c.authorDisplayName }}</span>
                                    <span>{{ formatLocaleDate(c.createdAt, true) }}</span>
                                </div>
                                <p class="mt-1 whitespace-pre-wrap text-[var(--gf-text-secondary)]">{{ c.content }}</p>
                            </div>
                        </div>
                        <form class="mt-3 flex gap-2" @submit.prevent="addComment">
                            <input v-model="commentDraft" type="text" :placeholder="t('intelligence.findings.commentPlaceholder')" class="workspace-input mt-0 flex-1 text-xs" />
                            <button type="submit" class="gf-btn-primary text-xs" :disabled="!commentDraft.trim()">{{ t('intelligence.findings.commentBtn') }}</button>
                        </form>
                    </div>

                    <div v-if="detail.history?.length" class="border-t border-[var(--gf-border)] pt-4">
                        <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.findings.auditHistory', { count: detail.history.length }) }}</h3>
                        <ol class="mt-2 space-y-1.5 border-l border-[var(--gf-border-strong)] pl-3 text-xs">
                            <li v-for="h in detail.history" :key="h.id">
                                <span class="font-mono text-[var(--gf-brand)]">{{ formatStatusLabel(h.fromStatus) }} → {{ formatStatusLabel(h.toStatus) }}</span>
                                <span v-if="h.reason" class="text-[var(--gf-text-secondary)]"> · {{ h.reason }}</span>
                                <span class="block text-[10px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(h.createdAt, true) }}</span>
                            </li>
                        </ol>
                    </div>
                </section>
            </div>
        </template>
    </ResourceState>
</template>
