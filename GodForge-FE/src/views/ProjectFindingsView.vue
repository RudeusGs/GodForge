<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onMounted, reactive, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { collaborationApi, type FindingDetail, type FindingWorkflowItem } from '@/api/collaboration.api';
import { deliveryApi, type FindingBranchesSummary, type WorkItemSummary } from '@/api/delivery.api';
import { getActivePinia } from 'pinia';
import { useAuthStore } from '@/stores/auth.store';
import { repositoryApi } from '@/api/repository/repository.api';
import { projectsApi } from '@/api/workspace/projects.api';
import type { ProjectMember } from '@/api/workspace/workspace.models';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { workspaceError } from '@/features/workspace/workspaceState';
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

const route = useRoute();
const currentUserId = computed(() => (getActivePinia() ? useAuthStore().user?.id ?? null : null));
const {
    canAssignFindings,
    canResolveFindings,
    canCommentFindings,
    canCreateWorkItems,
    canCreateDiscussions,
    canModerateDiscussions,
} = useProjectPermissions({ role: () => project.value?.currentUserRole, mutable: () => org.value?.status === 'active' && project.value?.status === 'active' });
const findingBranches = ref<FindingBranchesSummary | null>(null);
const workItemChoices = ref<WorkItemSummary[]>([]);
const selectedWorkItemKeyToLink = ref('');
const detailError = ref('');
const listError = ref('');
const findings = ref<FindingWorkflowItem[]>([]);
const members = ref<ProjectMember[]>([]);
const selectedKey = ref('');
const detail = ref<FindingDetail | null>(null);
const statusFilter = ref('');
const severityFilter = ref('');
const search = ref('');
const appliedSearch = ref('');

// Pagination. The list is paginated end-to-end: the previous implementation fetched a
// single page of 50 and silently hid every finding beyond it.
const page = ref(1);
const pageSize = 20;
const totalFindings = ref(0);
const totalPages = computed(() => Math.max(1, Math.ceil(totalFindings.value / pageSize)));

// Drafts are ISOLATED PER FINDING. Previously a single set of refs was shared across
// every finding, so switching findings carried a half-typed comment, a stale status
// reason and a stale resolution commit onto an unrelated finding.
interface FindingDraft {
    comment: string;
    status: string;
    reason: string;
    resolutionCommit: string;
    assigneeUserId: string;
    priority: string;
}
const drafts = reactive<Record<string, FindingDraft>>({});

function draftFor(key: string): FindingDraft {
    let draft = drafts[key];
    if (!draft) {
        draft = { comment: '', status: 'in_progress', reason: '', resolutionCommit: '', assigneeUserId: '', priority: 'medium' };
        drafts[key] = draft;
    }
    return draft;
}

// Per-action busy state so one in-flight mutation never disables an unrelated action.
const busyAction = ref('');

// Separate success and error channels: a failed action must never be presented as a
// success message (and vice versa).
const feedback = ref('');
const actionError = ref('');

// Member search. The previous implementation fetched only the first 50 members, so a
// team with more than 50 members could not assign a finding to anyone outside that
// window.
const memberSearch = ref('');
const memberSearchOpen = ref(false);
const memberOptions = ref<ProjectMember[]>([]);
const memberOptionsLoading = ref(false);
let memberGen = 0;

async function searchMembers() {
    if (!project.value) return;
    const gen = ++memberGen;
    memberOptionsLoading.value = true;
    try {
        const res = await projectsApi.listMembers(project.value.id, {
            page: 1,
            pageSize: 50,
            search: memberSearch.value.trim() || undefined,
        });
        if (gen !== memberGen) return;
        memberOptions.value = res.data ?? [];
    } catch {
        if (gen === memberGen) memberOptions.value = [];
    } finally {
        if (gen === memberGen) memberOptionsLoading.value = false;
    }
}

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
    listError.value = '';
    try {
    const res = await collaborationApi.listFindings(project.value.id, {
        status: statusFilter.value || undefined,
        severity: severityFilter.value || undefined,
        search: appliedSearch.value || undefined,
        page: page.value,
        pageSize,
    });
    if (gen !== listGeneration) return;
    findings.value = res.data ?? [];
    totalFindings.value = res.meta?.totalCount ?? findings.value.length;
    // A filter change can move the selection off the current page. Clamp to a valid
    // page rather than showing an empty list with no explanation.
    if (page.value > totalPages.value) {
        page.value = totalPages.value;
        await loadFindings();
        return;
    }
    if (findings.value.length > 0 && (!selectedKey.value || !findings.value.some(f => f.stableFindingKey === selectedKey.value))) {
        await selectFinding(findings.value[0]!.stableFindingKey);
    } else if (findings.value.length === 0) {
        detail.value = null;
    }
    } catch (cause) { if (gen === listGeneration) listError.value = workspaceError(cause); }
}

async function selectFinding(key: string) {
    if (!project.value) return;
    const gen = ++selection; sourceGen++; sourceExpanded.value = false; detail.value = null; detailError.value = '';
    // Only clear the action channels when the selection actually CHANGES. A refresh of
    // the currently selected finding (which happens after every successful mutation)
    // must not wipe the success notice the user just triggered.
    if (selectedKey.value !== key) {
        feedback.value = '';
        actionError.value = '';
    }
    selectedKey.value = key;
    showSource.value = false;
    try {
        const result = (await collaborationApi.getFinding(project.value.id, key)).data;
        if (selection !== gen) return;
        detail.value = result;
        // Seed the per-finding draft from the persisted state. The draft is NOT reset
        // when re-selecting a finding the user already edited.
        const draft = draftFor(key);
        draft.status = result.finding.status;
        draft.assigneeUserId = result.finding.assigneeUserId ?? '';
        draft.priority = result.finding.priority;
        findingBranches.value = null;
        void deliveryApi.getFindingBranches(project.value.id, key)
            .then(r => { if (selection === gen) findingBranches.value = r.data ?? null; })
            .catch(() => { /* branch remediation data is progressive */ });
        if (canCreateWorkItems.value && workItemChoices.value.length === 0) {
            void deliveryApi.listWorkItems(project.value.id, { page: 1, pageSize: 50 })
                .then(r => { workItemChoices.value = r.data ?? []; })
                .catch(() => { /* optional */ });
        }
    } catch (cause) {
        if (gen === selection) { detail.value = null; detailError.value = workspaceError(cause); }
    }
}

async function saveAssignment() {
    if (!project.value || !detail.value || busyAction.value || !canAssignFindings.value) return;
    const key = detail.value.finding.stableFindingKey;
    const draft = draftFor(key);
    busyAction.value = `assign:${key}`;
    feedback.value = '';
    actionError.value = '';
    try {
        await collaborationApi.assignFinding(project.value.id, key, {
            assigneeUserId: draft.assigneeUserId || null,
            priority: draft.priority,
        });
        feedback.value = messageCatalog.global.t('feedback.assignmentUpdated');
        await loadFindings();
        if (selectedKey.value === key) await selectFinding(key);
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busyAction.value = '';
    }
}

async function updateStatus() {
    if (!project.value || !detail.value || busyAction.value || !canResolveFindings.value) return;
    const key = detail.value.finding.stableFindingKey;
    const draft = draftFor(key);
    busyAction.value = `status:${key}`;
    feedback.value = '';
    actionError.value = '';
    try {
        await collaborationApi.updateFindingStatus(project.value.id, key, {
            status: draft.status,
            reason: draft.reason.trim() || null,
            resolutionCommitSha: draft.resolutionCommit.trim() || null,
            expectedVersion: detail.value.finding.version,
        });
        // Only clear the fields the server accepted. The reason and the resolution
        // commit are cleared because they were persisted.
        draft.reason = '';
        draft.resolutionCommit = '';
        feedback.value = messageCatalog.global.t('feedback.findingStatusUpdated');
        await loadFindings();
        if (selectedKey.value === key) await selectFinding(key);
    } catch (cause) {
        // The reason IS required for `ignored` and `false_positive`. The previous
        // implementation reported the same generic message for every failure, which
        // was actively misleading for network and authorization failures.
        actionError.value = workspaceError(cause);
    } finally {
        busyAction.value = '';
    }
}

async function convertToWorkItem() {
    if (!project.value || !detail.value || busyAction.value || !canCreateWorkItems.value) return;
    const key = detail.value.finding.stableFindingKey;
    busyAction.value = `convert:${key}`;
    feedback.value = '';
    actionError.value = '';
    try {
        const res = await deliveryApi.convertFindingToWorkItem(project.value.id, key, {
            assigneeUserId: detail.value.finding.assigneeUserId ?? null,
            priority: detail.value.finding.priority,
        });
        const workKey = res.data?.workItem.key ?? '';
        feedback.value = t('delivery.ownerDashboard.convertedToTask', { key: workKey });
        const branchRes = await deliveryApi.getFindingBranches(project.value.id, key).catch(() => null);
        if (branchRes?.data) findingBranches.value = branchRes.data;
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busyAction.value = '';
    }
}

async function linkToExistingWorkItem() {
    if (!project.value || !detail.value || !selectedWorkItemKeyToLink.value || busyAction.value || !canCreateWorkItems.value) return;
    const key = detail.value.finding.stableFindingKey;
    busyAction.value = `link:${key}`;
    feedback.value = '';
    actionError.value = '';
    try {
        await deliveryApi.linkFindingToWorkItem(project.value.id, key, selectedWorkItemKeyToLink.value);
        selectedWorkItemKeyToLink.value = '';
        feedback.value = t('delivery.ownerDashboard.linkedWorkItemSuccess');
        const branchRes = await deliveryApi.getFindingBranches(project.value.id, key).catch(() => null);
        if (branchRes?.data) findingBranches.value = branchRes.data;
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busyAction.value = '';
    }
}

async function addComment() {
    if (!project.value || !detail.value || busyAction.value || !canCommentFindings.value) return;
    const key = detail.value.finding.stableFindingKey;
    const draft = draftFor(key);
    const content = draft.comment.trim();
    if (!content) return;
    busyAction.value = `comment:${key}`;
    feedback.value = '';
    actionError.value = '';
    try {
        await collaborationApi.addFindingComment(project.value.id, key, content);
        draft.comment = '';
        if (selectedKey.value === key) await selectFinding(key);
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busyAction.value = '';
    }
}

async function init() {
    const ctx = await loadContext();
    if (!ctx) return;
    const [mRes] = await Promise.all([
        projectsApi.listMembers(ctx.project.id, { page: 1, pageSize: 50 }).catch(() => ({ data: [] as ProjectMember[], meta: { page: 1, pageSize: 50, totalCount: 0 } })),
        loadFindings(),
    ]);
    members.value = mRes.data ?? [];
    await searchMembers();
    if (typeof route.query.finding === 'string' && route.query.finding) await selectFinding(route.query.finding);
}

function applySearch() {
    appliedSearch.value = search.value.trim();
    page.value = 1;
    void loadFindings();
}

function changePage(next: number) {
    if (next < 1 || next > totalPages.value || next === page.value) return;
    page.value = next;
    void loadFindings();
}

watch([statusFilter, severityFilter], () => {
    page.value = 1;
    void loadFindings();
});
watch(() => route.query.finding, value => { if (typeof value === 'string' && value && project.value) void selectFinding(value); });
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
                <input v-model="search" type="search" :placeholder="t('intelligence.findings.searchPlaceholder')" class="workspace-input mt-0 h-8 w-56 py-1 text-xs" @keyup.enter="applySearch" />
                <button type="button" class="workspace-button min-h-8 px-2.5 py-1 text-xs" @click="applySearch">{{ t('common.actions.search') }}</button>
            </div>

            <p v-if="listError" role="alert" class="mb-3 text-sm text-[var(--gf-danger)]">{{ listError }} <button class="underline" @click="loadFindings">{{ t('common.actions.retry') }}</button></p>
            <GfEmptyState v-if="findings.length === 0 && !detail && !listError" :title="t('intelligence.findings.emptyTitle')" :description="t('intelligence.findings.emptyDesc')" icon="bi-bug" />

            <div v-else-if="findings.length || detail || detailError" class="finding-workspace grid min-w-0 items-start gap-4 lg:grid-cols-12">
                <!-- Findings List -->
                <aside class="finding-list workspace-panel min-w-0 p-2.5 lg:col-span-5">
                    <ul class="finding-list-scroll min-h-0 space-y-2">
                        <li v-for="f in findings" :key="f.stableFindingKey">
                            <button
                                type="button"
                                class="w-full rounded-lg border p-3 text-left transition hover:bg-[var(--gf-canvas)]"
                                :class="selectedKey === f.stableFindingKey ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)]/35' : 'border-[var(--gf-border)]'"
                                :disabled="!!busyAction"
                                :aria-current="selectedKey === f.stableFindingKey ? 'true' : undefined"
                                @click="selectFinding(f.stableFindingKey)"
                            >
                                <div class="flex flex-wrap items-start justify-between gap-2">
                                    <!-- Natural localized issue name leads; the rule code is secondary. -->
                                    <span class="min-w-0 flex-1 text-[13px] font-semibold leading-snug text-[var(--gf-text)]">
                                        {{ localizeDeterministicFinding(f, locale as AppLocale).ruleName }}
                                    </span>
                                    <div class="flex shrink-0 gap-1">
                                        <GfBadge :tone="f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'neutral'">{{ formatSeverityLabel(f.severity) }}</GfBadge>
                                        <GfBadge tone="brand">{{ formatStatusLabel(f.status) }}</GfBadge>
                                    </div>
                                </div>
                                <p class="mt-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ f.ruleCode }}</p>
                                <p class="mt-1 line-clamp-2 text-xs text-[var(--gf-text-secondary)]">{{ localizeDeterministicFinding(f, locale as AppLocale).message }}</p>
                                <div class="mt-2 flex items-center justify-between gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                    <span class="truncate font-mono" :title="f.filePath || undefined">{{ f.filePath || $t('ui.project') }}</span>
                                    <span class="shrink-0">{{ f.assigneeDisplayName || t('intelligence.findings.unassigned') }} · {{ f.commentCount }}</span>
                                </div>
                            </button>
                        </li>
                    </ul>

                    <!-- Pagination: the list is paginated end-to-end, so findings beyond the
                         first page remain reachable. -->
                    <nav v-if="totalPages > 1" class="mt-3 flex items-center justify-between gap-2 border-t border-[var(--gf-border)] pt-3 text-xs" :aria-label="$t('ui.pagination')">
                        <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.findings.pageSummary', { page, pages: totalPages, total: totalFindings }) }}</span>
                        <div class="flex gap-1.5">
                            <button type="button" class="workspace-button min-h-7 px-2 py-1 text-xs" :disabled="page <= 1" @click="changePage(page - 1)">{{ t('ui.previous') }}</button>
                            <button type="button" class="workspace-button min-h-7 px-2 py-1 text-xs" :disabled="page >= totalPages" @click="changePage(page + 1)">{{ t('ui.next') }}</button>
                        </div>
                    </nav>
                </aside>

                <!-- Detail & Workflow Panel -->
                <section v-if="detail" class="finding-detail workspace-panel min-w-0 space-y-5 lg:col-span-7">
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

                    <!-- Inline Source Context with Optional Inline Review -->
                    <div v-if="showSource && detail.finding.filePath" class="finding-source" :class="{expanded:sourceExpanded}">
                        <StudioCodeViewer
                            :expanded="sourceExpanded" @toggle-expand="sourceExpanded = !sourceExpanded"
                            :file-path="normalizeRepoPath(detail.finding.filePath)"
                            :content="sourceContent"
                            :commit-sha="evidenceCommit"
                            :size-bytes="sourceSize"
                            :loading="sourceLoading"
                            :error="sourceError"
                            :review-enabled="true"
                            :review-project-id="project.id"
                            :can-review-comment="canCreateDiscussions"
                            :can-review-moderate="canModerateDiscussions"
                            :current-user-id="currentUserId"
                        />
                    </div>

                    <!-- Branch-Aware Remediation & Work Item Integration -->
                    <div class="gf-card-elevated space-y-3 p-3.5 text-xs">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                {{ t('delivery.ownerDashboard.findingBranches') }}
                            </h3>
                            <div v-if="canCreateWorkItems" class="flex flex-wrap items-center gap-2">
                                <button
                                    type="button"
                                    class="gf-btn-primary min-h-7 px-2.5 py-1 text-xs"
                                    :disabled="busyAction !== ''"
                                    @click="convertToWorkItem"
                                >
                                    <i class="bi bi-kanban" aria-hidden="true" />
                                    {{ t('delivery.ownerDashboard.convertToTask') }}
                                </button>
                                <div v-if="workItemChoices.length" class="flex items-center gap-1.5">
                                    <select v-model="selectedWorkItemKeyToLink" class="workspace-input mt-0 h-7 w-40 py-0.5 text-xs">
                                        <option value="">{{ t('delivery.ownerDashboard.selectWorkItem') }}</option>
                                        <option v-for="wi in workItemChoices" :key="wi.id" :value="wi.key">{{ wi.key }} · {{ wi.title }}</option>
                                    </select>
                                    <button
                                        type="button"
                                        class="workspace-button min-h-7 px-2 py-0.5 text-xs"
                                        :disabled="!selectedWorkItemKeyToLink || busyAction !== ''"
                                        @click="linkToExistingWorkItem"
                                    >
                                        {{ t('delivery.ownerDashboard.linkWorkItemBtn') }}
                                    </button>
                                </div>
                            </div>
                        </div>

                        <div v-if="findingBranches?.linkedWorkItems?.length" class="flex flex-wrap items-center gap-1.5">
                            <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.pr.linkedWorkItems') }}:</span>
                            <router-link
                                v-for="wi in findingBranches.linkedWorkItems"
                                :key="wi.id"
                                :to="{ name: 'projectWorkItems', params: { organizationId: org.id, projectId: project.id }, query: { workItem: wi.key } }"
                                class="rounded border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2 py-0.5 font-mono text-[11px] font-medium text-[var(--gf-brand)] hover:underline"
                            >
                                {{ wi.key }} · {{ wi.title }}
                            </router-link>
                        </div>

                        <div v-if="findingBranches?.branches?.length" class="divide-y divide-[var(--gf-border)] rounded border border-[var(--gf-border)]">
                            <div v-for="br in findingBranches.branches" :key="br.id" class="flex flex-wrap items-center justify-between gap-2 px-3 py-2">
                                <div class="flex items-center gap-2">
                                    <span class="font-mono font-semibold text-[var(--gf-text)]">{{ br.branchName }}</span>
                                    <GfBadge :tone="br.status === 'verified_fixed' ? 'success' : br.status === 'reopened' ? 'danger' : br.status === 'open' ? 'warning' : 'neutral'">
                                        {{ br.status }}
                                    </GfBadge>
                                    <span v-if="br.reappearanceCount > 0" class="text-[10px] text-[var(--gf-danger)]">
                                        ×{{ br.reappearanceCount }}
                                    </span>
                                </div>
                                <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                                    <template v-if="br.verifiedFixedCommitSha">
                                        {{ t('delivery.ownerDashboard.verifiedAt', { sha: br.verifiedFixedCommitSha.slice(0, 8) }) }}
                                    </template>
                                    <template v-else>
                                        {{ br.lastEvaluatedCommitSha.slice(0, 8) }}
                                    </template>
                                </span>
                            </div>
                        </div>
                        <p v-else class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.ownerDashboard.noBranchData') }}</p>
                    </div>

                    <p v-if="feedback" role="status" class="rounded-lg bg-[var(--gf-brand-soft)] px-3 py-2 text-xs text-[var(--gf-text)]">{{ feedback }}</p>
                    <p v-if="actionError" role="alert" class="rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3 py-2 text-xs text-[var(--gf-danger)]">{{ actionError }}</p>

                    <!-- Assignment + Status Controls -->
                    <div v-if="canAssignFindings || canResolveFindings" class="grid gap-4 sm:grid-cols-2">
                        <div v-if="canAssignFindings" class="gf-card-elevated space-y-2.5 p-3.5">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.findings.assignmentHeading') }}</h3>
                            <select v-model="draftFor(detail.finding.stableFindingKey).assigneeUserId" class="workspace-input mt-0 text-xs">
                                <option value="">{{ t('intelligence.findings.unassigned') }}</option>
                                <option v-for="m in memberOptions.length ? memberOptions : members" :key="m.userId" :value="m.userId">{{ m.displayName }} ({{ formatRoleLabel(m.role) }})</option>
                            </select>
                            <div class="flex gap-2">
                                <input
                                    v-model="memberSearch"
                                    type="search"
                                    :placeholder="t('intelligence.findings.memberSearchPlaceholder')"
                                    class="workspace-input mt-0 flex-1 text-xs"
                                    @focus="memberSearchOpen = true"
                                    @keyup.enter="searchMembers"
                                />
                                <button type="button" class="workspace-button min-h-8 px-2 py-1 text-xs" :disabled="memberOptionsLoading" @click="searchMembers">
                                    {{ memberOptionsLoading ? '…' : t('common.actions.search') }}
                                </button>
                            </div>
                            <select v-model="draftFor(detail.finding.stableFindingKey).priority" class="workspace-input mt-0 text-xs">
                                <option value="low">{{ $t('ui.lowPriority') }}</option>
                                <option value="medium">{{ $t('ui.mediumPriority') }}</option>
                                <option value="high">{{ $t('ui.highPriority') }}</option>
                                <option value="critical">{{ $t('ui.criticalPriority') }}</option>
                            </select>
                            <button type="button" class="workspace-button w-full text-xs" :disabled="busyAction !== ''" @click="saveAssignment">
                                {{ busyAction === `assign:${detail.finding.stableFindingKey}` ? t('feedback.savingChanges') : t('intelligence.findings.saveAssignment') }}
                            </button>
                        </div>

                        <div v-if="canResolveFindings" class="gf-card-elevated space-y-2.5 p-3.5">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.findings.transitionHeading') }}</h3>
                            <select v-model="draftFor(detail.finding.stableFindingKey).status" class="workspace-input mt-0 text-xs">
                                <option value="open">{{ $t('ui.open') }}</option>
                                <option value="in_progress">{{ $t('ui.inProgress') }}</option>
                                <option value="resolved">{{ $t('ui.resolved') }}</option>
                                <option value="ignored">{{ $t('ui.ignoredReasonRequired') }}</option>
                                <option value="false_positive">{{ $t('ui.falsePositiveReasonRequired') }}</option>
                                <option value="reopened">{{ $t('ui.reopened') }}</option>
                            </select>
                            <input v-model="draftFor(detail.finding.stableFindingKey).reason" type="text" :placeholder="t('intelligence.findings.reasonPlaceholder')" class="workspace-input mt-0 text-xs" />
                            <input v-model="draftFor(detail.finding.stableFindingKey).resolutionCommit" type="text" :placeholder="t('intelligence.findings.commitPlaceholder')" class="workspace-input mt-0 font-mono text-xs" />
                            <button type="button" class="gf-btn-primary w-full text-xs" :disabled="busyAction !== ''" @click="updateStatus">
                                {{ busyAction === `status:${detail.finding.stableFindingKey}` ? t('feedback.savingChanges') : t('intelligence.findings.updateStatus') }}
                            </button>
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
                        <form v-if="canCommentFindings" class="mt-3 flex gap-2" @submit.prevent="addComment">
                            <input v-model="draftFor(detail.finding.stableFindingKey).comment" type="text" :placeholder="t('intelligence.findings.commentPlaceholder')" class="workspace-input mt-0 flex-1 text-xs" />
                            <button type="submit" class="gf-btn-primary text-xs" :disabled="!draftFor(detail.finding.stableFindingKey).comment.trim() || busyAction !== ''">
                                {{ busyAction === `comment:${detail.finding.stableFindingKey}` ? t('feedback.savingChanges') : t('intelligence.findings.commentBtn') }}
                            </button>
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
                <section v-else-if="detailError" class="workspace-panel lg:col-span-7" role="alert">{{ detailError }} <button class="workspace-button" @click="selectFinding(selectedKey)">{{ t('common.actions.retry') }}</button></section>
            </div>
        </template>
    </ResourceState>
</template>

<style scoped>
.finding-workspace { min-width:0; }
.finding-list, .finding-detail { overflow-wrap:anywhere; }
@media (min-width:1024px) {
.finding-workspace { height: max(340px, calc(100dvh - 245px)); }
.finding-list { height:100%; min-height:0; display:flex; flex-direction:column; }
.finding-list-scroll { flex:1; overflow-y:auto; overscroll-behavior:contain; padding-right:4px; }
.finding-detail { max-height:100%; min-height:0; overflow-y:auto; overscroll-behavior:contain; align-self:start; }
.finding-list nav { flex-shrink:0; }
}
</style>
