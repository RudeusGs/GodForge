<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type PullRequestDetail,
    type PullRequestSummary,
} from '@/api/delivery.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { projectsApi } from '@/api/workspace/projects.api';
import type { ProjectMember } from '@/api/workspace/workspace.models';
import type { RepositoryBranch, RepositoryDto } from '@/api/repository/repository.models';
import { useWorkspaceContext } from '@/features/workspace/context';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { useAuthStore } from '@/stores/auth.store';
import { workspaceError } from '@/features/workspace/workspaceState';
import { localizeGateName, localizeGateReason } from '@/features/delivery/gateLocalization';
import { formatLocaleDate } from '@/i18n';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import DiffViewer from '@/components/delivery/DiffViewer.vue';
import DiscussionThreadPanel from '@/components/delivery/DiscussionThreadPanel.vue';

const route = useRoute();
const { t, te, locale } = useI18n();
const authStore = useAuthStore();
const context = useWorkspaceContext();

const orgId = computed(() => String(route.params.organizationId ?? ''));
const projectId = computed(() => String(route.params.projectId ?? ''));

const loading = ref(true);
const error = ref('');
const projectName = ref('');
const projectRole = ref('');
const projectActive = ref(true);
const repository = ref<RepositoryDto | null>(null);

const perms = useProjectPermissions({
    role: () => projectRole.value,
    mutable: () => projectActive.value,
});

const stateFilter = ref<'open' | 'closed' | 'merged' | ''>('open');
const PR_PAGE_SIZE = 50;
const page = ref(1);
const totalCount = ref(0);
const listError = ref('');
const syncIncompleteNote = ref('');
const totalPages = computed(() => Math.max(1, Math.ceil(totalCount.value / PR_PAGE_SIZE)));
const prs = ref<PullRequestSummary[]>([]);
const branches = ref<RepositoryBranch[]>([]);
const members = ref<ProjectMember[]>([]);
const selectedPrId = ref<string | null>(null);
const detail = ref<PullRequestDetail | null>(null);
const activeTab = ref<'overview' | 'diff' | 'commits' | 'analysis' | 'discussions'>('overview');

const showCreate = ref(false);
const createForm = ref({
    title: '',
    description: '',
    sourceBranch: '',
    targetBranch: 'main',
    isDraft: false,
    reviewerUserIds: [] as string[],
    workItemKeysText: '',
});

interface PrHeadDraft {
    reviewDecision: 'comment' | 'approve' | 'request_changes';
    reviewBody: string;
    mergeMethod: string;
    deleteSourceBranch: boolean;
    selectedReviewerToAdd: string;
}

function defaultPrHeadDraft(): PrHeadDraft {
    return {
        reviewDecision: 'comment',
        reviewBody: '',
        mergeMethod: 'merge',
        deleteSourceBranch: false,
        selectedReviewerToAdd: '',
    };
}

const draftsByPrHead = ref<Record<string, PrHeadDraft>>({});
const activePrDraftKey = computed(() => {
    if (!detail.value || !selectedPrId.value || detail.value.pullRequest.id !== selectedPrId.value) return '';
    return `${detail.value.pullRequest.id}:${detail.value.pullRequest.headCommitSha}`;
});

function getOrCreatePrDraft(draftKey: string): PrHeadDraft {
    if (!draftsByPrHead.value[draftKey]) {
        draftsByPrHead.value[draftKey] = defaultPrHeadDraft();
    }
    return draftsByPrHead.value[draftKey]!;
}

const reviewDecision = computed<'comment' | 'approve' | 'request_changes'>({
    get: () => (activePrDraftKey.value ? (draftsByPrHead.value[activePrDraftKey.value]?.reviewDecision ?? 'comment') : 'comment'),
    set: (val) => {
        if (!activePrDraftKey.value) return;
        getOrCreatePrDraft(activePrDraftKey.value).reviewDecision = val;
    },
});
const reviewBody = computed<string>({
    get: () => (activePrDraftKey.value ? (draftsByPrHead.value[activePrDraftKey.value]?.reviewBody ?? '') : ''),
    set: (val) => {
        if (!activePrDraftKey.value) return;
        getOrCreatePrDraft(activePrDraftKey.value).reviewBody = val;
    },
});
const mergeMethod = computed<string>({
    get: () => (activePrDraftKey.value ? (draftsByPrHead.value[activePrDraftKey.value]?.mergeMethod ?? 'merge') : 'merge'),
    set: (val) => {
        if (!activePrDraftKey.value) return;
        getOrCreatePrDraft(activePrDraftKey.value).mergeMethod = val;
    },
});
const deleteSourceBranch = computed<boolean>({
    get: () => (activePrDraftKey.value ? (draftsByPrHead.value[activePrDraftKey.value]?.deleteSourceBranch ?? false) : false),
    set: (val) => {
        if (!activePrDraftKey.value) return;
        getOrCreatePrDraft(activePrDraftKey.value).deleteSourceBranch = val;
    },
});
const selectedReviewerToAdd = computed<string>({
    get: () => (activePrDraftKey.value ? (draftsByPrHead.value[activePrDraftKey.value]?.selectedReviewerToAdd ?? '') : ''),
    set: (val) => {
        if (!activePrDraftKey.value) return;
        getOrCreatePrDraft(activePrDraftKey.value).selectedReviewerToAdd = val;
    },
});

const busy = ref(false);
const actionError = ref('');
const actionSuccess = ref('');

const isHostedWritable = computed(() => repository.value?.mode === 'InternalHosted' && repository.value?.status === 'Ready');

async function init() {
    loading.value = true;
    error.value = '';
    try {
        const resolved = await context.resolve(orgId.value, projectId.value);
        projectName.value = resolved.project.name;
        projectRole.value = resolved.project.currentUserRole;
        projectActive.value = resolved.project.status === 'active' && resolved.org.status === 'active';

        const [repoRes, memRes] = await Promise.all([
            repositoryApi.get(projectId.value).catch(() => ({ data: null })),
            projectsApi.listMembers(projectId.value, { page: 1, pageSize: 100 }).catch(() => ({ data: [] })),
        ]);
        repository.value = repoRes.data;
        members.value = memRes.data ?? [];

        if (repository.value) {
            try {
                const brRes = await repositoryApi.branches(projectId.value, 1);
                branches.value = brRes.data ?? [];
                const def = branches.value.find(b => b.isDefault);
                if (def) createForm.value.targetBranch = def.name;
                const nonDef = branches.value.find(b => !b.isDefault);
                if (nonDef) createForm.value.sourceBranch = nonDef.name;
            } catch { branches.value = []; }
        }

        await loadPullRequests();
        if (typeof route.query.pr === 'string' && route.query.pr) {
            await openPr(route.query.pr);
        } else if (prs.value.length > 0) {
            await openPr(prs.value[0]!.id);
        }
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

let prListGen = 0;

async function loadPullRequests(targetPage = page.value) {
    const requestedPage = Math.max(1, targetPage);
    const gen = ++prListGen;
    listError.value = '';
    try {
        const res = await deliveryApi.listPullRequests(projectId.value, {
            state: stateFilter.value || undefined,
            page: requestedPage,
            pageSize: PR_PAGE_SIZE,
        });
        if (gen !== prListGen) return;
        prs.value = res.data ?? [];
        page.value = requestedPage;
        totalCount.value = typeof res.meta?.totalCount === 'number' ? res.meta.totalCount : prs.value.length;
    } catch (cause) {
        if (gen === prListGen) {
            listError.value = workspaceError(cause);
            actionError.value = listError.value;
        }
    }
}

async function syncFromForgejo() {
    if (busy.value) return;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    syncIncompleteNote.value = '';
    try {
        const res = await deliveryApi.syncPullRequests(projectId.value);
        if (res.meta?.isComplete === false) {
            syncIncompleteNote.value = res.meta.completenessNote || t('delivery.pr.syncedIncomplete');
        } else {
            actionSuccess.value = t('delivery.pr.syncedSuccess');
        }
        await loadPullRequests(1);
        if (selectedPrId.value) await openPr(selectedPrId.value);
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

let openPrGen = 0;

function closePr() {
    openPrGen++;
    selectedPrId.value = null;
    detail.value = null;
    actionError.value = '';
    actionSuccess.value = '';
}

async function openPr(prId: string) {
    const gen = ++openPrGen;
    const switchingPr = selectedPrId.value !== prId;
    selectedPrId.value = prId;
    if (switchingPr) {
        detail.value = null;
        actionError.value = '';
        actionSuccess.value = '';
    }
    try {
        const res = await deliveryApi.getPullRequest(projectId.value, prId);
        if (gen !== openPrGen || selectedPrId.value !== prId) return;
        detail.value = res.data;
    } catch (cause) {
        if (gen === openPrGen) {
            detail.value = null;
            actionError.value = workspaceError(cause);
        }
    }
}

async function submitCreatePr() {
    if (!createForm.value.title.trim() || !createForm.value.sourceBranch || !createForm.value.targetBranch || busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        const workItemKeys = createForm.value.workItemKeysText
            .split(/[,\s]+/)
            .map(s => s.trim())
            .filter(Boolean);
        const res = await deliveryApi.createPullRequest(projectId.value, {
            title: createForm.value.title.trim(),
            description: createForm.value.description.trim(),
            sourceBranch: createForm.value.sourceBranch,
            targetBranch: createForm.value.targetBranch,
            isDraft: createForm.value.isDraft,
            reviewerUserIds: createForm.value.reviewerUserIds,
            workItemKeys,
        });
        showCreate.value = false;
        createForm.value.title = '';
        createForm.value.description = '';
        createForm.value.workItemKeysText = '';
        actionSuccess.value = t('delivery.pr.createdSuccess', { number: res.data.pullRequest.number });
        await loadPullRequests();
        openPrGen++;
        selectedPrId.value = res.data.pullRequest.id;
        detail.value = res.data;
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function addReviewer() {
    if (!detail.value || detail.value.pullRequest.id !== selectedPrId.value || !selectedReviewerToAdd.value || busy.value) return;
    const targetPrId = detail.value.pullRequest.id;
    const targetHeadSha = detail.value.pullRequest.headCommitSha;
    const draftKey = `${targetPrId}:${targetHeadSha}`;
    const reviewerId = selectedReviewerToAdd.value;
    const gen = openPrGen;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.assignPullRequestReviewers(projectId.value, targetPrId, [reviewerId]);
        if (draftsByPrHead.value[draftKey]) {
            draftsByPrHead.value[draftKey]!.selectedReviewerToAdd = '';
        }
        if (gen === openPrGen && selectedPrId.value === targetPrId) {
            detail.value = res.data;
        }
    } catch (cause) {
        if (gen === openPrGen && selectedPrId.value === targetPrId) {
            actionError.value = workspaceError(cause);
        }
    } finally {
        busy.value = false;
    }
}

async function submitReview() {
    if (!detail.value || detail.value.pullRequest.id !== selectedPrId.value || busy.value) return;
    const targetPrId = detail.value.pullRequest.id;
    const targetHeadSha = detail.value.pullRequest.headCommitSha;
    const draftKey = `${targetPrId}:${targetHeadSha}`;
    const decision = reviewDecision.value;
    const body = reviewBody.value.trim() || undefined;
    const gen = openPrGen;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        const res = await deliveryApi.submitPullRequestReview(projectId.value, targetPrId, {
            decision,
            body,
            expectedHeadCommitSha: targetHeadSha,
        });
        if (draftsByPrHead.value[draftKey]) {
            draftsByPrHead.value[draftKey]!.reviewBody = '';
            draftsByPrHead.value[draftKey]!.reviewDecision = 'comment';
        }
        if (gen === openPrGen && selectedPrId.value === targetPrId) {
            detail.value = res.data;
            actionSuccess.value = t('delivery.pr.reviewSubmitted');
        }
        await loadPullRequests();
    } catch (cause) {
        if (gen === openPrGen && selectedPrId.value === targetPrId) {
            actionError.value = workspaceError(cause);
        }
    } finally {
        busy.value = false;
    }
}

async function executeMerge() {
    if (!detail.value || detail.value.pullRequest.id !== selectedPrId.value || busy.value) return;
    const targetPrId = detail.value.pullRequest.id;
    const targetHeadSha = detail.value.pullRequest.headCommitSha;
    const draftKey = `${targetPrId}:${targetHeadSha}`;
    const method = mergeMethod.value;
    const deleteBranch = deleteSourceBranch.value;
    const gen = openPrGen;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        const res = await deliveryApi.mergePullRequest(projectId.value, targetPrId, {
            mergeMethod: method,
            deleteSourceBranch: deleteBranch,
            expectedHeadCommitSha: targetHeadSha,
        });
        if (draftsByPrHead.value[draftKey]) {
            draftsByPrHead.value[draftKey]!.deleteSourceBranch = false;
        }
        if (gen === openPrGen && selectedPrId.value === targetPrId) {
            detail.value = res.data;
            actionSuccess.value = t('delivery.pr.mergedSuccess', { number: res.data.pullRequest.number });
        }
        await loadPullRequests();
    } catch (cause) {
        if (gen === openPrGen && selectedPrId.value === targetPrId) {
            actionError.value = workspaceError(cause);
        }
    } finally {
        busy.value = false;
    }
}

useRealtimeSubscription({
    projectId: () => projectId.value,
    eventTypes: ['pull_request.updated', 'discussion.updated', 'analysis.completed'],
    debounceMs: 300,
    onEvent: () => {
        void loadPullRequests();
        if (selectedPrId.value) void openPr(selectedPrId.value);
    },
});

watch(
    () => [route.query.pr, route.query.thread],
    ([nextPr, nextThread]) => {
        if (typeof nextPr === 'string' && nextPr && nextPr !== selectedPrId.value && !loading.value) {
            void openPr(nextPr);
        } else if (!nextPr && route.query.pr === undefined && selectedPrId.value && !prs.value.some(p => p.id === selectedPrId.value)) {
            closePr();
        }
        if (typeof nextThread === 'string' && nextThread) {
            activeTab.value = 'discussions';
        }
    },
    { immediate: true },
);
watch(stateFilter, () => { void loadPullRequests(1); });
onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div class="space-y-4">
            <div class="flex flex-wrap items-center justify-between gap-3">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">
                        {{ projectName }} · {{ t('delivery.pr.title') }}
                    </h1>
                    <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.pr.subtitle') }}</p>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                    <button v-if="isHostedWritable && perms.canSync.value" type="button" class="workspace-button text-xs" :disabled="busy" @click="syncFromForgejo">
                        <i class="bi bi-arrow-repeat" aria-hidden="true" /> {{ t('delivery.pr.syncBtn') }}
                    </button>
                    <button v-if="isHostedWritable && perms.canCreatePullRequests.value" type="button" class="gf-btn-primary text-xs" @click="showCreate = !showCreate">
                        <i class="bi bi-git" aria-hidden="true" /> {{ t('delivery.pr.newPrBtn') }}
                    </button>
                </div>
            </div>

            <!-- Truthful read-only notice for external linked repositories -->
            <div v-if="repository && !isHostedWritable" class="rounded-md border border-[var(--gf-info)]/40 bg-[var(--gf-info-soft)] px-3.5 py-2 text-xs text-[var(--gf-text)]">
                {{ t('delivery.pr.linkedReadOnlyNotice') }}
            </div>

            <p v-if="actionError" role="alert" class="rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3.5 py-2 text-xs text-[var(--gf-danger)]">{{ actionError }}</p>
            <p v-if="syncIncompleteNote" role="alert" class="rounded-md border border-amber-500/40 bg-amber-500/10 px-3.5 py-2 text-xs text-amber-800 dark:text-amber-200">{{ syncIncompleteNote }}</p>
            <p v-if="actionSuccess" role="status" class="rounded-md border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-3.5 py-2 text-xs text-[var(--gf-success)]">{{ actionSuccess }}</p>

            <!-- Create PR Form -->
            <section v-if="showCreate && isHostedWritable" class="workspace-panel space-y-3">
                <h2 class="text-sm font-semibold">{{ t('delivery.pr.createHeading') }}</h2>
                <div class="grid gap-3 md:grid-cols-2">
                    <label class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.pr.sourceBranch') }}
                        <select v-model="createForm.sourceBranch" class="workspace-input mt-1 font-mono text-xs">
                            <option v-for="b in branches" :key="b.name" :value="b.name">{{ b.name }}</option>
                        </select>
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.pr.targetBranch') }}
                        <select v-model="createForm.targetBranch" class="workspace-input mt-1 font-mono text-xs">
                            <option v-for="b in branches" :key="b.name" :value="b.name">{{ b.name }}</option>
                        </select>
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)] md:col-span-2">
                        {{ t('delivery.work.fieldTitle') }}
                        <input v-model="createForm.title" type="text" class="workspace-input mt-1 text-xs" placeholder="feat(combat): fix circular dependency [GF-001]" />
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)] md:col-span-2">
                        {{ t('delivery.work.fieldDescription') }}
                        <textarea v-model="createForm.description" rows="3" class="workspace-input mt-1 text-xs" />
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.pr.linkWorkItems') }}
                        <input v-model="createForm.workItemKeysText" type="text" class="workspace-input mt-1 font-mono text-xs" placeholder="GF-001, GF-002" />
                    </label>
                    <label class="mt-5 inline-flex items-center gap-2 text-xs text-[var(--gf-text-secondary)]">
                        <input v-model="createForm.isDraft" type="checkbox" /> {{ t('delivery.pr.markDraft') }}
                    </label>
                </div>
                <div class="flex justify-end gap-2">
                    <button type="button" class="workspace-button text-xs" @click="showCreate = false">{{ t('common.actions.cancel') }}</button>
                    <button type="button" class="gf-btn-primary text-xs" :disabled="busy || !createForm.title.trim() || !createForm.sourceBranch || !createForm.targetBranch || createForm.sourceBranch === createForm.targetBranch" @click="submitCreatePr">{{ t('delivery.pr.createBtn') }}</button>
                </div>
            </section>

            <!-- Master-Detail Layout -->
            <div class="grid gap-4 lg:grid-cols-12">
                <!-- PR List -->
                <section class="workspace-panel space-y-3 lg:col-span-4">
                    <div class="flex items-center gap-1.5 text-xs">
                        <button v-for="st in (['open', 'merged', 'closed', ''] as const)" :key="st || 'all'" type="button" class="rounded px-2 py-1" :class="stateFilter === st ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="stateFilter = st">
                            {{ st ? t(`delivery.pr.state.${st}`) : t('delivery.discussions.filterAll') }}
                        </button>
                    </div>
                    <div v-if="listError" role="alert" class="space-y-2 rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]">
                        <p>{{ listError || t('delivery.pr.loadFailed') }}</p>
                        <button type="button" class="workspace-button !py-1 text-xs" @click="loadPullRequests(page)">{{ t('common.actions.retry') }}</button>
                    </div>
                    <p v-else-if="prs.length === 0" class="py-6 text-center text-xs text-[var(--gf-text-muted)]">{{ t('delivery.pr.empty') }}</p>
                    <ul v-else class="space-y-2">
                        <li
                            v-for="pr in prs"
                            :key="pr.id"
                            role="button"
                            tabindex="0"
                            class="cursor-pointer rounded-lg border p-2.5 text-xs transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]"
                            :class="selectedPrId === pr.id ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)]/30' : 'border-[var(--gf-border)] bg-[var(--gf-canvas)] hover:border-[var(--gf-brand)]/50'"
                            @click="openPr(pr.id)"
                            @keydown.enter.prevent="openPr(pr.id)"
                            @keydown.space.prevent="openPr(pr.id)"
                        >
                            <div class="flex items-center justify-between gap-2">
                                <span class="font-mono font-bold text-[var(--gf-brand)]">#{{ pr.number }}</span>
                                <div class="flex gap-1">
                                    <GfBadge v-if="pr.isDraft" tone="neutral">{{ t('delivery.pr.markDraft') }}</GfBadge>
                                    <GfBadge :tone="pr.state === 'merged' ? 'brand' : pr.state === 'open' ? 'success' : 'neutral'">{{ t(`delivery.pr.state.${pr.state}`) }}</GfBadge>
                                </div>
                            </div>
                            <p class="mt-1 font-medium text-[var(--gf-text)]">{{ pr.title }}</p>
                            <div class="mt-1.5 flex flex-wrap items-center justify-between gap-1 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                <span>{{ pr.sourceBranch }} → {{ pr.targetBranch }}</span>
                                <span>✓{{ pr.approvalCount }} · 💬{{ pr.unresolvedThreadCount }}</span>
                            </div>
                        </li>
                    </ul>
                    <div v-if="totalCount > PR_PAGE_SIZE" class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--gf-border)] pt-2 text-[11px]">
                        <span class="text-[var(--gf-text-muted)]">
                            {{ t('delivery.pr.paginationSummary', { page, totalPages, total: totalCount }) }}
                        </span>
                        <div class="flex items-center gap-1.5">
                            <button type="button" class="workspace-button !px-2 !py-0.5 text-[11px]" :disabled="page <= 1" @click="loadPullRequests(page - 1)">
                                {{ t('common.actions.previous') }}
                            </button>
                            <button type="button" class="workspace-button !px-2 !py-0.5 text-[11px]" :disabled="page >= totalPages" @click="loadPullRequests(page + 1)">
                                {{ t('common.actions.next') }}
                            </button>
                        </div>
                    </div>
                </section>

                <!-- PR Detail -->
                <section v-if="detail" class="workspace-panel space-y-4 lg:col-span-8">
                    <header class="border-b border-[var(--gf-border)] pb-3">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                            <div class="flex flex-wrap items-center gap-2">
                                <span class="font-mono text-sm font-bold text-[var(--gf-brand)]">#{{ detail.pullRequest.number }}</span>
                                <GfBadge :tone="detail.pullRequest.state === 'merged' ? 'brand' : detail.pullRequest.state === 'open' ? 'success' : 'neutral'">{{ t(`delivery.pr.state.${detail.pullRequest.state}`) }}</GfBadge>
                                <GfBadge v-if="detail.pullRequest.isDraft" tone="neutral">{{ t('delivery.pr.markDraft') }}</GfBadge>
                                <GfBadge tone="neutral">{{ detail.pullRequest.syncState }}</GfBadge>
                            </div>
                            <div class="flex items-center gap-2">
                                <a v-if="detail.pullRequest.providerUrl" :href="detail.pullRequest.providerUrl" target="_blank" rel="noopener noreferrer" class="text-xs text-[var(--gf-brand)] hover:underline">
                                    Forgejo ↗
                                </a>
                                <button type="button" class="workspace-button !px-2 !py-0.5 text-xs" @click="closePr">
                                    {{ t('common.actions.close') }}
                                </button>
                            </div>
                        </div>
                        <h2 class="mt-1 text-lg font-bold text-[var(--gf-text)]">{{ detail.pullRequest.title }}</h2>
                        <p class="mt-1 font-mono text-xs text-[var(--gf-text-muted)]">
                            {{ detail.pullRequest.sourceBranch }} ({{ detail.pullRequest.headCommitSha.slice(0, 8) }}) → {{ detail.pullRequest.targetBranch }} ({{ detail.pullRequest.baseCommitSha.slice(0, 8) }})
                        </p>
                    </header>

                    <!-- Explicit pagination / retrieval completeness warning (never present a capped result as complete) -->
                    <div
                        v-if="detail.filesComplete === false || detail.commitsComplete === false"
                        role="alert"
                        class="rounded-lg border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-800 dark:text-amber-200"
                    >
                        <strong>Partial PR retrieval:</strong>
                        {{ detail.retrievalCompletenessNote || 'Changed files or commit history reached the maximum retrieval cap; view the complete PR in Forgejo.' }}
                    </div>

                    <!-- Tabs -->
                    <div class="flex flex-wrap gap-2 border-b border-[var(--gf-border)] pb-2 text-xs">
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'overview' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'overview'">{{ t('delivery.pr.tabOverview') }}</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'diff' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'diff'">{{ t('delivery.pr.tabDiff') }} ({{ detail.files.length }}{{ detail.filesComplete === false ? '+' : '' }})</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'commits' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'commits'">{{ t('delivery.pr.tabCommits') }} ({{ detail.commits.length }}{{ detail.commitsComplete === false ? '+' : '' }})</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'analysis' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'analysis'">{{ t('delivery.pr.tabAnalysis') }}</button>
                        <button type="button" class="rounded px-2.5 py-1" :class="activeTab === 'discussions' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="activeTab = 'discussions'">{{ t('delivery.discussions.heading') }} ({{ detail.threads.length }})</button>
                    </div>

                    <!-- OVERVIEW + REVIEW + MERGE READINESS -->
                    <div v-if="activeTab === 'overview'" class="space-y-4 text-xs">
                        <p v-if="detail.description" class="whitespace-pre-wrap rounded bg-[var(--gf-canvas)] p-3 text-[var(--gf-text)]">{{ detail.description }}</p>

                        <!-- Linked Work Items -->
                        <div v-if="detail.linkedWorkItems.length" class="flex flex-wrap items-center gap-2">
                            <span class="font-semibold text-[var(--gf-text-muted)]">{{ t('delivery.pr.linkedWorkItems') }}:</span>
                            <router-link
                                v-for="wi in detail.linkedWorkItems"
                                :key="wi.id"
                                class="rounded border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-0.5 font-mono text-[var(--gf-brand)] hover:underline"
                                :to="{ name: 'projectWorkItems', params: { organizationId: orgId, projectId }, query: { item: wi.key } }"
                            >
                                {{ wi.key }} · {{ wi.title }}
                            </router-link>
                        </div>

                        <!-- Merge Readiness Gates -->
                        <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                            <div class="flex items-center justify-between">
                                <h3 class="font-semibold text-[var(--gf-text)]">{{ t('delivery.pr.mergeReadiness') }}</h3>
                                <GfBadge :tone="detail.mergeReadiness.canMerge ? 'success' : 'warning'">
                                    {{ detail.mergeReadiness.canMerge ? t('delivery.pr.readyToMerge') : t('delivery.pr.blocked') }}
                                </GfBadge>
                            </div>
                            <ul class="mt-2 space-y-1.5">
                                <li v-for="g in detail.mergeReadiness.gates" :key="g.gate" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-surface)] px-2.5 py-1.5">
                                    <span><strong>{{ localizeGateName(g.gate, t, te) }}</strong> — {{ localizeGateReason(g.gate, g.reason, g.passed, locale, t) }}</span>
                                    <GfBadge :tone="g.passed ? 'success' : 'danger'">{{ g.passed ? t('delivery.pr.passed') : t('delivery.pr.blocked') }}</GfBadge>
                                </li>
                            </ul>

                            <div v-if="detail.pullRequest.state === 'open' && detail.providerWriteSupported && perms.canMergePullRequests.value" class="mt-3 flex flex-wrap items-center gap-2 border-t border-[var(--gf-border)] pt-3">
                                <select v-model="mergeMethod" class="workspace-input !mt-0 w-36 text-xs">
                                    <option value="merge">{{ t('delivery.pr.mergeMethodMerge') }}</option>
                                    <option value="squash">{{ t('delivery.pr.mergeMethodSquash') }}</option>
                                    <option value="rebase">{{ t('delivery.pr.mergeMethodRebase') }}</option>
                                </select>
                                <label class="inline-flex items-center gap-1.5 text-xs">
                                    <input v-model="deleteSourceBranch" type="checkbox" /> {{ t('delivery.pr.deleteSourceBranch') }}
                                </label>
                                <button type="button" class="gf-btn-primary ml-auto text-xs" :disabled="busy || !detail.mergeReadiness.canMerge" @click="executeMerge">
                                    {{ t('delivery.pr.mergeBtn') }}
                                </button>
                            </div>
                        </div>

                        <!-- Reviewers & Submit Review -->
                        <div class="grid gap-4 md:grid-cols-2">
                            <div class="rounded-lg bg-[var(--gf-canvas)] p-3">
                                <h3 class="font-semibold">{{ t('delivery.pr.reviewers') }}</h3>
                                <ul class="mt-2 space-y-1.5">
                                    <li v-for="r in detail.reviewers" :key="r.userId" class="flex items-center justify-between rounded bg-[var(--gf-surface)] px-2.5 py-1.5">
                                        <span>{{ r.displayName }} <span class="text-[var(--gf-text-muted)]">({{ r.role }})</span></span>
                                        <GfBadge :tone="r.status === 'approved' ? 'success' : r.status === 'changes_requested' || r.status === 'needs_reassignment' ? 'danger' : 'neutral'">{{ r.status }}</GfBadge>
                                    </li>
                                </ul>
                                <div v-if="perms.canSelectReviewer.value && detail.pullRequest.state === 'open'" class="mt-2 flex gap-1.5">
                                    <select v-model="selectedReviewerToAdd" class="workspace-input !mt-0 flex-1 text-xs">
                                        <option value="">{{ t('delivery.pr.selectReviewer') }}</option>
                                        <option v-for="m in members" :key="m.userId" :value="m.userId">{{ m.displayName }}</option>
                                    </select>
                                    <button type="button" class="workspace-button !py-1 text-xs" :disabled="!selectedReviewerToAdd || busy" @click="addReviewer">{{ t('common.actions.add') }}</button>
                                </div>
                            </div>

                            <div v-if="perms.canCreateReviews.value && detail.pullRequest.state === 'open'" class="space-y-2 rounded-lg bg-[var(--gf-canvas)] p-3">
                                <h3 class="font-semibold">{{ t('delivery.pr.submitReviewHeading') }}</h3>
                                <select v-model="reviewDecision" class="workspace-input !mt-0 text-xs">
                                    <option value="comment">{{ t('delivery.pr.decisionComment') }}</option>
                                    <option v-if="perms.canApproveReviews.value" value="approve">{{ t('delivery.pr.decisionApprove') }}</option>
                                    <option value="request_changes">{{ t('delivery.pr.decisionRequestChanges') }}</option>
                                </select>
                                <textarea v-model="reviewBody" rows="2" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.pr.reviewBodyPlaceholder')" />
                                <button type="button" class="gf-btn-primary text-xs" :disabled="busy" @click="submitReview">
                                    {{ t('delivery.pr.submitReviewBtn') }} ({{ detail.pullRequest.headCommitSha.slice(0, 8) }})
                                </button>
                            </div>
                        </div>

                        <!-- Review History with Stale SHA tracking -->
                        <div v-if="detail.reviews.length" class="rounded-lg bg-[var(--gf-canvas)] p-3">
                            <h3 class="font-semibold">{{ t('delivery.pr.reviewHistory') }}</h3>
                            <ul class="mt-2 space-y-1.5">
                                <li v-for="rev in detail.reviews" :key="rev.id" class="rounded bg-[var(--gf-surface)] p-2">
                                    <div class="flex flex-wrap items-center justify-between gap-2">
                                        <span><strong>{{ rev.reviewerDisplayName }}</strong> · <span class="font-mono">{{ rev.reviewedHeadSha.slice(0, 8) }}</span></span>
                                        <div class="flex gap-1">
                                            <GfBadge :tone="rev.decision === 'approve' ? 'success' : rev.decision.includes('request') ? 'danger' : 'neutral'">{{ rev.decision }}</GfBadge>
                                            <GfBadge v-if="rev.isStale" tone="warning">{{ t('delivery.pr.staleReview') }}</GfBadge>
                                        </div>
                                    </div>
                                    <p v-if="rev.body" class="mt-1 text-[var(--gf-text-secondary)]">{{ rev.body }}</p>
                                    <p class="mt-0.5 text-[10px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(rev.createdAt) }}</p>
                                </li>
                            </ul>
                        </div>
                    </div>

                    <!-- DIFF TAB -->
                    <div v-else-if="activeTab === 'diff'">
                        <DiffViewer
                            :project-id="projectId"
                            :organization-id="orgId"
                            :diff="detail.diff ?? null"
                            :pull-request-id="detail.pullRequest.id"
                            :threads="detail.threads"
                            :can-comment="perms.canCreateDiscussions.value"
                            :can-moderate="perms.canModerateDiscussions.value"
                            :current-user-id="authStore.user?.id ?? null"
                            @threads-updated="openPr(detail.pullRequest.id)"
                        />
                    </div>

                    <!-- COMMITS TAB -->
                    <div v-else-if="activeTab === 'commits'" class="space-y-2 text-xs">
                        <div v-for="c in detail.commits" :key="c.sha" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <div class="flex items-center justify-between gap-2">
                                <span class="font-mono font-semibold text-[var(--gf-brand)]">{{ c.shortSha }}</span>
                                <span class="text-[11px] text-[var(--gf-text-muted)]">{{ c.author }} · {{ formatLocaleDate(c.timestamp) }}</span>
                            </div>
                            <p class="mt-1 text-[var(--gf-text)]">{{ c.message }}</p>
                        </div>
                    </div>

                    <!-- STATIC ANALYSIS IMPACT TAB -->
                    <div v-else-if="activeTab === 'analysis'" class="space-y-3 text-xs">
                        <p class="rounded-md bg-[var(--gf-canvas)] p-2.5 text-[var(--gf-text-secondary)]">{{ detail.analysis.coverageNote }}</p>
                        <div class="grid gap-3 sm:grid-cols-4">
                            <div class="gf-card-elevated p-3">
                                <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.pr.healthDelta') }}</div>
                                <div class="mt-1 font-mono text-base font-bold">{{ detail.analysis.headHealthScore ?? '—' }} <span v-if="detail.analysis.healthScoreDelta != null">({{ detail.analysis.healthScoreDelta >= 0 ? '+' : '' }}{{ detail.analysis.healthScoreDelta }})</span></div>
                            </div>
                            <div class="gf-card-elevated p-3">
                                <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.pr.newFindings') }}</div>
                                <div class="mt-1 font-mono text-base font-bold text-[var(--gf-danger)]">{{ detail.analysis.newFindingCount }} ({{ detail.analysis.newCriticalFindingCount }} crit)</div>
                            </div>
                            <div class="gf-card-elevated p-3">
                                <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.pr.resolvedFindings') }}</div>
                                <div class="mt-1 font-mono text-base font-bold text-[var(--gf-success)]">{{ detail.analysis.resolvedFindingCount }}</div>
                            </div>
                            <div class="gf-card-elevated p-3">
                                <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.pr.newCycles') }}</div>
                                <div class="mt-1 font-mono text-base font-bold">{{ detail.analysis.newCycleCount }}</div>
                            </div>
                        </div>
                        <div class="flex flex-wrap items-center gap-2 pt-1">
                            <router-link
                                v-if="detail.pullRequest.baseCommitSha && detail.pullRequest.headCommitSha"
                                class="workspace-button text-xs"
                                :to="{
                                    name: 'projectRevisions',
                                    params: { organizationId: orgId, projectId },
                                    query: { base: detail.pullRequest.baseCommitSha, head: detail.pullRequest.headCommitSha },
                                }"
                            >
                                <i class="bi bi-arrow-left-right" aria-hidden="true" />
                                {{ t('workspace.revisions.compareHeading') }}
                            </router-link>
                            <router-link
                                v-if="detail.pullRequest.headCommitSha"
                                class="workspace-button text-xs"
                                :to="{
                                    name: 'projectFindings',
                                    params: { organizationId: orgId, projectId },
                                    query: { commit: detail.pullRequest.headCommitSha, branch: detail.pullRequest.sourceBranch },
                                }"
                            >
                                <i class="bi bi-bug" aria-hidden="true" />
                                {{ t('common.nav.findings') }}
                            </router-link>
                        </div>
                    </div>

                    <!-- DISCUSSIONS TAB -->
                    <div v-else-if="activeTab === 'discussions'">
                        <DiscussionThreadPanel
                            :project-id="projectId"
                            :organization-id="orgId"
                            :highlight-thread-id="typeof route.query.thread === 'string' ? route.query.thread : null"
                            context-type="pull_request"
                            :target-id="`pr:${detail.pullRequest.number}`"
                            :pull-request-id="detail.pullRequest.id"
                            :branch-name="detail.pullRequest.sourceBranch"
                            :commit-sha="detail.pullRequest.headCommitSha"
                            :can-create="perms.canCreateDiscussions.value"
                            :can-moderate="perms.canModerateDiscussions.value"
                            :current-user-id="authStore.user?.id ?? null"
                        />
                    </div>
                </section>
            </div>
        </div>
    </ResourceState>
</template>
