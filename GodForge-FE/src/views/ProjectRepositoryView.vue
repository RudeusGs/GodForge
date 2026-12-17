<script setup lang="ts">
import RevisionAssets from "@/components/workspace/RevisionAssets.vue";
import ProjectAssetVaultView from "./ProjectAssetVaultView.vue";
import { computed, onScopeDispose, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { formatLocaleBytes, formatLocaleDate, getAppLocale } from '@/i18n';
import { resolveErrorCode, resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import { formatStatusLabel } from '@/i18n/labels';
import { repositoryApi } from '@/api/repository/repository.api';
import type {
    GitCredentialsDto,
    GitIdentityStatusDto,
    GitSshKeyDto,
    RepositoryBlob,
    RepositoryBranch,
    RepositoryCommit,
    RepositoryDto,
    RepositoryTreeEntry,
} from '@/api/repository/repository.models';
import { extractErrorCode, extractStatus } from '@/features/workspace/workspaceState';
import ResourceState from '@/components/workspace/ResourceState.vue';
import StudioCodeViewer from '@/components/studio/StudioCodeViewer.vue';
import DiscussionThreadPanel from '@/components/delivery/DiscussionThreadPanel.vue';
import { deliveryApi } from '@/api/delivery.api';
import { getActivePinia } from 'pinia';
import { useAuthStore } from '@/stores/auth.store';
import AssetPreview from '@/components/media/AssetPreview.vue';
import AssetThumbnail from '@/components/media/AssetThumbnail.vue';
import type { MediaRevisionOption } from '@/components/media/AssetImageViewer.vue';
import { isPreviewableImagePath, isPreviewableMediaPath } from '@/api/media.api';
import MarkdownRenderer from '@/components/ui/MarkdownRenderer.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';
import SplitPane from '@/layouts/SplitPane.vue';
import { useProjectWorkspace } from '@/features/workspace/projectWorkspace';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { useWorkspaceContext } from '@/features/workspace/context';
import { emitLocalWorkspaceEvent, useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { notifyWorkspaceChanged } from '@/features/workspace/workspaceState';

const route = useRoute();
const router = useRouter();
const { t, locale } = useI18n();
const currentUserId = computed(() => (getActivePinia() ? useAuthStore().user?.id ?? null : null));
const currentId = computed(() => String(route.params.projectId ?? ''));
const showCreateBranchModal = ref(false);
const newBranchName = ref('');
const newBranchBase = ref('');
const creatingBranch = ref(false);
const showBranchDiscussions = ref(false);

const repository = ref<RepositoryDto>();
const repositoryLoading = ref(false);
const gitIdentity = ref<GitIdentityStatusDto | null>(null);
const generatedCredentials = ref<GitCredentialsDto | null>(null);
const generatingCredentials = ref(false);
const sshKeys = ref<GitSshKeyDto[]>([]);
const sshKeysLoading = ref(false);
const sshTitle = ref('');
const sshPublicKey = ref('');

const branches = ref<RepositoryBranch[]>([]);
const branchPage = ref(1);
const branch = ref('');
const commits = ref<RepositoryCommit[]>([]);
const commitPage = ref(1);
const entries = ref<RepositoryTreeEntry[]>([]);
const dirReadme = ref<RepositoryBlob | null>(null);
const markdownViewMode = ref<'rendered' | 'source'>('rendered');
const fileFilter = ref('');
const path = ref('');
const revision = ref('');
const blob = ref<RepositoryBlob>();
const activeMediaPath = ref<string | null>(null);
const blobLoading = ref(false);
const blobError = ref<string | null>(null);
const codeFullscreen = ref(false);
const treeOpen = ref(true);
const openTabs = ref<Array<{ id: string; path: string; label: string }>>([]);
const activeTabId = ref<string | null>(null);
const blobCache = new Map<string, RepositoryBlob>();

const mediaRevisions = computed<MediaRevisionOption[]>(() => {
    const map = new Map<string, MediaRevisionOption>();
    if (revision.value) {
        map.set(revision.value, {
            commitSha: revision.value,
            shortSha: revision.value.slice(0, 8),
            branch: branch.value || null,
        });
    }
    for (const c of commits.value) {
        if (!map.has(c.sha)) {
            map.set(c.sha, { commitSha: c.sha, shortSha: c.shortSha, branch: null });
        }
    }
    for (const b of branches.value) {
        if (b.commitSha && !map.has(b.commitSha)) {
            map.set(b.commitSha, { commitSha: b.commitSha, shortSha: b.commitSha.slice(0, 8), branch: b.name });
        }
    }
    return Array.from(map.values());
});

const tab = ref<'files' | 'commits' | 'assets' | 'settings'>('files');
const name = ref('');
const defaultBranch = ref('main');
const hostedAutoAnalyze = ref(true);
const remoteUrl = ref('');
const externalProvider = ref<'GitHub' | 'GitLab' | 'Bitbucket' | 'Generic'>('Generic');
const legacyToken = ref('');

const recoveryPanelMode = ref<'overview' | 'edit' | 'switchExternal'>('overview');
const busy = ref(false);
const actionNotice = ref('');
const actionError = ref<UserFacingError | null>(null);
const lastErrorCause = ref<unknown>(null);
const operationJob = ref('');
const operationStatus = ref('');
const protection = ref<boolean>();

let generation = 0;
let browseGeneration = 0;
let pollTimer: number | undefined;
let identityTimer: number | undefined;
let disposed = false;

onScopeDispose(() => {
    disposed = true;
    generation++;
    browseGeneration++;
    stopPoll();
    stopIdentityPoll();
});

// Keep active error banner reactive to live EN <-> VI language switches.
const reactiveActionError = computed<UserFacingError | null>(() => {
    const locale = getAppLocale();
    if (lastErrorCause.value !== null) {
        return resolveUserFacingError(lastErrorCause.value, locale);
    }
    if (actionError.value?.code) {
        return resolveErrorCode(actionError.value.code, 500, actionError.value.referenceId, locale);
    }
    return actionError.value;
});

const repositoryError = computed<UserFacingError | null>(() => {
    const locale = getAppLocale();
    if (!repository.value?.lastErrorCode) return null;
    return resolveErrorCode(repository.value.lastErrorCode, 500, undefined, locale);
});

const accessPending = computed(() =>
    Boolean(
        repository.value?.mode === 'InternalHosted' &&
        (repository.value.accessErrorCode ||
            (repository.value.accessRequestedAt &&
                (repository.value.accessConfirmedGeneration ?? 0) < (repository.value.accessGeneration ?? 0)))
    )
);

const accessErrorSummary = computed(() => {
    const locale = getAppLocale();
    if (!repository.value?.accessErrorCode) return '';
    return resolveErrorCode(repository.value.accessErrorCode, 503, undefined, locale).description;
});

const providerLink = computed(() => {
    const url = repository.value?.cloneUrl;
    if (!url) return undefined;
    try {
        const parsed = new URL(url.replace(/\.git$/, ''));
        return parsed.protocol === 'https:' || parsed.protocol === 'http:' ? parsed.toString() : undefined;
    } catch {
        return undefined;
    }
});

const filteredEntries = computed(() => {
    const q = fileFilter.value.trim().toLowerCase();
    if (!q) return entries.value;
    return entries.value.filter(entry => entry.name.toLowerCase().includes(q) || entry.path.toLowerCase().includes(q));
});

const breadcrumbs = computed(() =>
    path.value ? path.value.split('/').map((label, i, all) => ({ label, path: all.slice(0, i + 1).join('/') })) : []
);

const isProvisioning = computed(() =>
    repository.value?.status === 'ProvisioningPending' || repository.value?.status === 'Provisioning'
);

const isFailedOrRecovery = computed(() =>
    repository.value?.status === 'ProvisioningFailed' || repository.value?.status === 'RecoveryRequired'
);

// Repository administration (provisioning, branch protection) is gated by the
// `repositories.manage` permission, which the backend grants to maintainers and
// project owners only.
const canManage = computed(() => permissions.canManageRepository.value);

const canSync = computed(() =>
    Boolean(
        repository.value &&
        ['Ready', 'Configured', 'Error'].includes(repository.value.status) &&
        permissions.canSync.value
    )
);

function setError(cause: unknown) {
    lastErrorCause.value = cause;
    actionError.value = resolveUserFacingError(cause);
    actionNotice.value = '';
}

function setErrorFromCode(code: string) {
    lastErrorCause.value = null;
    actionError.value = resolveErrorCode(code, 500);
    actionNotice.value = '';
}

function clearFeedback() {
    lastErrorCause.value = null;
    actionError.value = null;
    actionNotice.value = '';
}

function stopPoll() {
    if (pollTimer !== undefined) {
        window.clearTimeout(pollTimer);
        pollTimer = undefined;
    }
}

function stopIdentityPoll() {
    if (identityTimer !== undefined) {
        window.clearTimeout(identityTimer);
        identityTimer = undefined;
    }
}

function sanitizeRepoSlug(raw: string): string {
    const slug = raw
        .toLowerCase()
        .replace(/[^a-z0-9-]+/g, '-')
        .replace(/-+/g, '-')
        .replace(/^-|-$/g, '')
        .slice(0, 60);
    return slug || 'godot-project';
}

function defaultHostedName(project?: { slug?: string; name?: string }): string {
    return sanitizeRepoSlug(project?.slug || project?.name || 'godot-project');
}

async function submitCreateBranch() {
    if (!currentId.value || !newBranchName.value.trim() || creatingBranch.value) return;
    creatingBranch.value = true;
    clearFeedback();
    try {
        const baseRef = newBranchBase.value.trim() || branch.value || repository.value?.defaultBranch || 'main';
        const res = await deliveryApi.createBranch(currentId.value, {
            name: newBranchName.value.trim(),
            baseRevision: baseRef,
        });
        const createdName = res.data?.name ?? newBranchName.value.trim();
        actionNotice.value = t('delivery.ownerDashboard.branchCreatedNotice', { name: createdName });
        newBranchName.value = '';
        showCreateBranchModal.value = false;
        await loadBranches();
    } catch (cause) {
        setError(cause);
    } finally {
        creatingBranch.value = false;
    }
}

function clearBrowseState() {
    branches.value = [];
    branchPage.value = 1;
    branch.value = '';
    commits.value = [];
    commitPage.value = 1;
    entries.value = [];
    fileFilter.value = '';
    path.value = '';
    revision.value = '';
    blob.value = undefined;
    activeMediaPath.value = null;
    blobLoading.value = false;
    blobError.value = null;
    openTabs.value = [];
    activeTabId.value = null;
    blobCache.clear();
    protection.value = undefined;
}

function clearProjectState() {
    generation++;
    browseGeneration++;
    stopPoll();
    repository.value = undefined;
    repositoryLoading.value = false;
    generatedCredentials.value = null;
    operationJob.value = '';
    operationStatus.value = '';
    recoveryPanelMode.value = 'overview';
    clearFeedback();
    clearBrowseState();
}

const { data, loading, error, load, mutable } = useProjectWorkspace();
const workspaceContext = useWorkspaceContext();

useRealtimeSubscription({
    projectId: currentId,
    eventTypes: ['repository.updated', 'job.updated', 'analysis.completed'],
    debounceMs: 150,
    onEvent: async event => {
        if (disposed || !currentId.value) return;
        if (event.status && ['Completed', 'Failed', 'DeadLettered', 'Cancelled', 'Timeout'].includes(event.status)) {
            if (operationJob.value && (!event.jobId || event.jobId.toLowerCase() === operationJob.value.toLowerCase())) {
                operationJob.value = '';
                operationStatus.value = '';
            }
            if (event.errorCode) setErrorFromCode(event.errorCode);
            workspaceContext.clearProject();
            notifyWorkspaceChanged();
        } else if (event.status && operationJob.value && (!event.jobId || event.jobId.toLowerCase() === operationJob.value.toLowerCase())) {
            operationStatus.value = event.status;
        }
        await refresh(true);
    },
});

useRealtimeSubscription({
    eventTypes: ['git-identity.updated'],
    debounceMs: 150,
    onEvent: async () => {
        if (!disposed) await loadGitIdentity();
    },
});

// Centralized authorization: every role-gated affordance in this view is derived from
// the shared permission table instead of a hand-rolled role list, so the UI can never
// disagree with the server's effective permission set.
const permissions = useProjectPermissions({
    role: () => data.value?.project.currentUserRole,
    mutable: () => mutable.value,
});

watch(
    () => data.value?.project.id,
    projectId => {
        if (!projectId) return;
        if (!name.value && data.value?.project) {
            name.value = defaultHostedName(data.value.project);
        }
        void loadGitIdentity();
        void refresh();
    },
    { immediate: true }
);

watch(
    () => [route.params.organizationId, route.params.projectId],
    () => {
        name.value = '';
        defaultBranch.value = 'main';
        hostedAutoAnalyze.value = true;
        remoteUrl.value = '';
        clearProjectState();
    }
);

watch(tab, value => {
    if (value === 'commits') void loadCommits();
    if (value === 'settings') {
        void loadGitIdentity();
    }
});

watch(
    () => [route.query.commit, route.query.commitSha, route.query.path],
    () => {
        if (branch.value && (revisionQuery(route.query) !== revision.value || route.query.path)) {
            void selectBranch(true);
        }
    }
);

async function loadGitIdentity() {
    stopIdentityPoll();
    try {
        const res = (await repositoryApi.gitIdentity()).data;
        if (disposed) return;
        gitIdentity.value = res;
        if (res.automaticProvisioningEnabled && res.status === 'Ready') {
            void loadSshKeys();
        } else if (res.automaticProvisioningEnabled && (res.status === 'Pending' || res.status === 'Provisioning')) {
            identityTimer = window.setTimeout(() => {
                if (!disposed) void loadGitIdentity();
            }, 2500);
        }
    } catch {
        // Non-blocking: git identity card degrades cleanly without blocking repository workspace.
    }
}

async function loadSshKeys() {
    if (!gitIdentity.value || gitIdentity.value.status !== 'Ready' || !gitIdentity.value.automaticProvisioningEnabled) {
        sshKeys.value = [];
        return;
    }
    sshKeysLoading.value = true;
    try {
        sshKeys.value = (await repositoryApi.listSshKeys()).data;
    } catch {
        // Keep previous keys or empty list gracefully.
    } finally {
        if (!disposed) sshKeysLoading.value = false;
    }
}

async function retryGitIdentity() {
    busy.value = true;
    clearFeedback();
    try {
        const res = (await repositoryApi.provisionGitIdentity()).data;
        if (disposed) return;
        gitIdentity.value = res;
        actionNotice.value = t('workspace.repository.gitIdentityQueued');
        if (res.status === 'Ready') {
            void loadSshKeys();
        } else {
            identityTimer = window.setTimeout(() => {
                if (!disposed) void loadGitIdentity();
            }, 2000);
        }
    } catch (cause) {
        if (!disposed) setError(cause);
    } finally {
        if (!disposed) busy.value = false;
    }
}

async function addSshKey() {
    if (!sshTitle.value.trim() || !sshPublicKey.value.trim()) return;
    busy.value = true;
    clearFeedback();
    try {
        await repositoryApi.addSshKey({ title: sshTitle.value.trim(), publicKey: sshPublicKey.value.trim() });
        if (disposed) return;
        sshTitle.value = '';
        sshPublicKey.value = '';
        actionNotice.value = t('workspace.repository.sshKeyAdded');
        await loadSshKeys();
    } catch (cause) {
        if (!disposed) setError(cause);
    } finally {
        if (!disposed) busy.value = false;
    }
}

async function removeSshKey(keyId: number) {
    busy.value = true;
    clearFeedback();
    try {
        await repositoryApi.deleteSshKey(keyId);
        if (disposed) return;
        actionNotice.value = t('workspace.repository.sshKeyRemoved');
        await loadSshKeys();
    } catch (cause) {
        if (!disposed) setError(cause);
    } finally {
        if (!disposed) busy.value = false;
    }
}

async function generateGitCredentials() {
    generatingCredentials.value = true;
    clearFeedback();
    try {
        const res = (await repositoryApi.generateGitCredentials()).data;
        if (!disposed) generatedCredentials.value = res;
    } catch (cause) {
        if (!disposed) setError(cause);
    } finally {
        if (!disposed) generatingCredentials.value = false;
    }
}

function poll(projectId: string, epoch: number) {
    stopPoll();
    pollTimer = window.setTimeout(async () => {
        if (disposed || epoch !== generation || projectId !== currentId.value) return;
        try {
            if (operationJob.value) {
                const job = (await repositoryApi.operation(projectId, operationJob.value)).data;
                if (disposed || epoch !== generation || projectId !== currentId.value) return;
                operationStatus.value = job.status;
                if (['Completed', 'Failed', 'DeadLettered', 'Cancelled', 'Timeout'].includes(job.status)) {
                    operationJob.value = '';
                    operationStatus.value = '';
                    if (job.errorCode) setErrorFromCode(job.errorCode);
                    workspaceContext.clearProject();
                    notifyWorkspaceChanged();
                    await refresh(true);
                    return;
                }
            }
            const next = (await repositoryApi.get(projectId)).data;
            if (disposed || epoch !== generation || projectId !== currentId.value) return;
            const prevStatus = repository.value?.status;
            repository.value = next;
            if (next.hostedName) name.value = next.hostedName;
            if (next.defaultBranch) defaultBranch.value = next.defaultBranch;
            if (next.status === 'Ready') {
                if (prevStatus !== 'Ready') {
                    operationJob.value = '';
                    operationStatus.value = '';
                    workspaceContext.clearProject();
                    notifyWorkspaceChanged();
                }
                await loadBranches();
                if (!accessPending.value && !operationJob.value) return;
            }
            if (next.status === 'ProvisioningFailed' || next.status === 'RecoveryRequired' || next.status === 'Error') {
                operationJob.value = '';
                operationStatus.value = '';
                return;
            }
        } catch (cause) {
            if (disposed || epoch !== generation || projectId !== currentId.value) return;
            const status = extractStatus(cause);
            if (status === 401 || status === 403 || status === 404) {
                operationJob.value = '';
                operationStatus.value = '';
                setError(cause);
                return;
            }
        }
        poll(projectId, epoch);
    }, 1200);
}

async function refresh(silent = false) {
    const id = currentId.value;
    if (!id) return;
    const epoch = ++generation;
    stopPoll();
    if (!silent || !repository.value) repositoryLoading.value = true;
    try {
        const next = (await repositoryApi.get(id)).data;
        if (disposed || epoch !== generation || id !== currentId.value) return;
        repository.value = next;
        if (next.hostedName) {
            name.value = next.hostedName;
        } else if (!name.value && data.value?.project) {
            name.value = defaultHostedName(data.value.project);
        }
        if (next.defaultBranch) defaultBranch.value = next.defaultBranch;
        if (next.status === 'Ready') {
            recoveryPanelMode.value = 'overview';
            await loadBranches();
        }
        if (
            next.status === 'ProvisioningPending' ||
            next.status === 'Provisioning' ||
            next.status === 'Cloning' ||
            operationJob.value ||
            (next.status === 'Ready' && accessPending.value)
        ) {
            poll(id, epoch);
        }
    } catch (cause) {
        if (disposed || epoch !== generation || id !== currentId.value) return;
        repository.value = undefined;
        clearBrowseState();
        if (extractErrorCode(cause) !== 'REPOSITORY_NOT_CONNECTED') {
            setError(cause);
        }
    } finally {
        if (!disposed && epoch === generation) repositoryLoading.value = false;
    }
}

async function runAction(work: (projectId: string) => Promise<unknown>, shouldRefresh = true) {
    const id = currentId.value;
    if (!id) return false;
    const epoch = generation;
    busy.value = true;
    clearFeedback();
    try {
        await work(id);
        if (!disposed && epoch === generation && id === currentId.value && shouldRefresh) {
            await refresh();
        }
        return true;
    } catch (cause) {
        if (!disposed && epoch === generation && id === currentId.value) {
            setError(cause);
        }
        return false;
    } finally {
        if (!disposed && epoch === generation) busy.value = false;
    }
}

function provisionHosted() {
    return runAction(async id => {
        const result = await repositoryApi.provision(id, {
            name: name.value.trim(),
            defaultBranch: defaultBranch.value.trim() || 'main',
            isPrivate: true,
            autoAnalyzeEnabled: hostedAutoAnalyze.value,
        });
        if (!disposed && id === currentId.value) {
            operationJob.value = result.data.jobId;
            operationStatus.value = 'Queued';
        }
    });
}

function retryFailedHosted() {
    if (!repository.value) return;
    const repo = repository.value;
    const targetName = (repo.hostedName || name.value || defaultHostedName(data.value?.project)).trim();
    const targetBranch = (repo.defaultBranch || defaultBranch.value || 'main').trim();
    name.value = targetName;
    defaultBranch.value = targetBranch;
    return runAction(async id => {
        const result = await repositoryApi.provision(id, {
            name: targetName,
            defaultBranch: targetBranch,
            isPrivate: true,
            autoAnalyzeEnabled: repo.autoAnalyzeEnabled,
        });
        if (!disposed && id === currentId.value) {
            operationJob.value = result.data.jobId;
            operationStatus.value = 'Queued';
        }
    });
}

function saveEditedHostedAndRetry() {
    const autoAnalyze = repository.value?.autoAnalyzeEnabled ?? false;
    return runAction(async id => {
        const result = await repositoryApi.reconfigureHosted(id, {
            name: name.value.trim(),
            defaultBranch: defaultBranch.value.trim() || 'main',
            isPrivate: true,
            autoAnalyzeEnabled: autoAnalyze,
        });
        if (!disposed && id === currentId.value) {
            operationJob.value = result.data.jobId;
            operationStatus.value = 'Queued';
            recoveryPanelMode.value = 'overview';
        }
    });
}

function linkExternalRepository() {
    return runAction(async id => {
        await repositoryApi.link(id, {
            remoteUrl: remoteUrl.value.trim(),
            provider: externalProvider.value,
            defaultBranch: defaultBranch.value.trim() || 'main',
            autoAnalyzeEnabled: false,
        });
        recoveryPanelMode.value = 'overview';
        workspaceContext.clearProject();
        notifyWorkspaceChanged();
        try {
            const syncResult = await repositoryApi.synchronize(id);
            if (!disposed && id === currentId.value) {
                operationJob.value = syncResult.data.jobId;
                operationStatus.value = 'Queued';
                emitLocalWorkspaceEvent({ eventType: 'job.updated', projectId: id, jobId: syncResult.data.jobId, status: 'Queued' });
            }
        } catch {
            // Link succeeded; user can manually click Sync if immediate sync couldn't queue.
        }
    });
}

async function abandonFailedSetup() {
    const ok = await runAction(async id => {
        await repositoryApi.abandonFailedHosted(id);
        operationJob.value = '';
        operationStatus.value = '';
        recoveryPanelMode.value = 'overview';
    });
    if (ok && !disposed) {
        actionNotice.value = t('workspace.repository.abandonDone');
    }
}

async function recoverHostedRepository() {
    let outcome = '';
    const ok = await runAction(async id => {
        const res = (await repositoryApi.recoverHosted(id)).data;
        outcome = res.outcome;
        if (res.jobId && !disposed && id === currentId.value) {
            operationJob.value = res.jobId;
            operationStatus.value = 'Queued';
        }
    });
    if (ok && !disposed && outcome === 'ConfirmedNotCreated') {
        actionNotice.value = t('workspace.repository.recoveryConfirmedAbsent');
    }
}

function synchronize() {
    return runAction(async id => {
        const result = await repositoryApi.synchronize(id);
        if (!disposed && id === currentId.value) {
            operationJob.value = result.data.jobId;
            operationStatus.value = 'Queued';
        }
    });
}

function checkProtection() {
    const epoch = generation;
    const selected = branch.value;
    return runAction(async id => {
        const result = await repositoryApi.protection(id, selected);
        if (!disposed && epoch === generation && id === currentId.value && selected === branch.value) {
            protection.value = result.data.enabled;
        }
    }, false);
}

function bindLegacyForgejoToken() {
    return runAction(async () => {
        await repositoryApi.bindIdentity(legacyToken.value);
        legacyToken.value = '';
        await loadGitIdentity();
    });
}

function revisionQuery(query: Record<string, unknown>): string {
    const value = query.commit ?? query.commitSha;
    return typeof value === 'string' && value.trim() ? value.trim() : '';
}

function normalizeRepoPath(raw: string): string {
    return raw.trim().replace(/^res:\/\//i, '').replace(/^\/+/, '');
}

async function loadBranches() {
    const id = currentId.value;
    const epoch = ++browseGeneration;
    try {
        const result = (await repositoryApi.branches(id, branchPage.value)).data;
        if (disposed || epoch !== browseGeneration || id !== currentId.value) return;
        branches.value = result;
        const selected = result.find((b: RepositoryBranch) => b.name === branch.value) ?? result.find((b: RepositoryBranch) => b.isDefault) ?? result[0];
        branch.value = selected?.name ?? '';
        protection.value = selected?.isProtected;
        if (selected) await selectBranch(true);
    } catch (cause) {
        if (!disposed && epoch === browseGeneration) setError(cause);
    }
}

async function selectBranch(fromLink: boolean) {
    commits.value = [];
    entries.value = [];
    blob.value = undefined;
    activeMediaPath.value = null;
    blobError.value = null;
    openTabs.value = [];
    activeTabId.value = null;
    blobCache.clear();
    path.value = '';
    revision.value = '';
    commitPage.value = 1;
    const selected = branches.value.find(b => b.name === branch.value);
    if (selected) {
        const queryCommit = fromLink ? revisionQuery(route.query) : '';
        const queryPath = fromLink && typeof route.query.path === 'string' && route.query.path.trim()
            ? normalizeRepoPath(route.query.path)
            : '';
        revision.value = queryCommit || selected.commitSha;
        if (!fromLink) void router.push({ path: route.path, query: { commit: revision.value } });
        const parentDir = queryPath.includes('/') ? queryPath.slice(0, queryPath.lastIndexOf('/')) : '';
        await openDirectory(parentDir);
        if (tab.value === 'commits') await loadCommits();
        if (queryPath) await openFileByPath(queryPath);
    }
    protection.value = selected?.isProtected;
}

function browseCommit(commit: string) {
    tab.value = 'files';
    void router.push({ path: route.path, query: { commit } });
}

async function loadCommits() {
    const id = currentId.value;
    const epoch = browseGeneration;
    const selected = branch.value;
    const page = commitPage.value;
    try {
        const result = (await repositoryApi.commits(id, selected, page)).data;
        if (!disposed && epoch === browseGeneration && selected === branch.value && page === commitPage.value) {
            commits.value = result;
        }
    } catch (cause) {
        if (!disposed && epoch === browseGeneration) setError(cause);
    }
}

async function openDirectory(directory: string) {
    const id = currentId.value;
    const epoch = ++browseGeneration;
    const sha = revision.value;
    path.value = directory;
    entries.value = [];
    dirReadme.value = null;
    blob.value = undefined;
    activeMediaPath.value = null;
    blobError.value = null;
    clearFeedback();
    try {
        const result = (await repositoryApi.tree(id, sha, directory)).data;
        if (!disposed && epoch === browseGeneration && id === currentId.value) {
            entries.value = result.entries;
            const readmeEntry = result.entries.find(e => e.type === 'blob' && /^readme\.md$/i.test(e.name));
            if (readmeEntry) {
                void repositoryApi.blob(id, sha, readmeEntry.path).then(res => {
                    if (!disposed && epoch === browseGeneration && id === currentId.value && !blob.value) {
                        dirReadme.value = res.data;
                    }
                }).catch(() => {
                    // Directory README preview is optional; ignore if binary/too large
                });
            }
        }
    } catch (cause) {
        if (!disposed && epoch === browseGeneration) setError(cause);
    }
}

const isBlobMarkdown = computed(() => Boolean(blob.value && /\.(md|markdown)$/i.test(blob.value.path)));

async function openFileByPath(filePath: string) {
    const epoch = ++browseGeneration;
    const id = currentId.value;
    const sha = revision.value;
    if (!id || !sha || !filePath) return;

    const cacheKey = `${id}:${sha}:${filePath}`;
    const label = filePath.split('/').pop() || filePath;
    if (!openTabs.value.some(tItem => tItem.id === cacheKey)) {
        openTabs.value = [...openTabs.value.slice(-7), { id: cacheKey, path: filePath, label }];
    }
    activeTabId.value = cacheKey;

    if (isPreviewableMediaPath(filePath)) {
        blob.value = undefined;
        blobError.value = null;
        blobLoading.value = false;
        activeMediaPath.value = filePath;
        clearFeedback();
        return;
    }

    activeMediaPath.value = null;
    const cached = blobCache.get(cacheKey);
    if (cached) {
        blob.value = cached;
        blobError.value = null;
        blobLoading.value = false;
        return;
    }

    blob.value = undefined;
    blobError.value = null;
    blobLoading.value = true;
    clearFeedback();
    try {
        const result = (await repositoryApi.blob(id, sha, filePath)).data;
        if (!disposed && epoch === browseGeneration && id === currentId.value) {
            if (blobCache.size >= 8) blobCache.delete(blobCache.keys().next().value!);
            blobCache.set(cacheKey, result);
            blob.value = result;
        }
    } catch (cause) {
        if (!disposed && epoch === browseGeneration) {
            const resolved = resolveUserFacingError(cause);
            blobError.value = resolved.description;
            setError(cause);
        }
    } finally {
        if (!disposed && epoch === browseGeneration) blobLoading.value = false;
    }
}

async function openFile(entry: RepositoryTreeEntry) {
    if (entry.type === 'tree') return openDirectory(entry.path);
    if (entry.type !== 'blob') {
        actionNotice.value = t('feedback.symlinksAndSubmodulesCannotBeDisplayed');
        return;
    }
    await openFileByPath(entry.path);
}

function selectCodeTab(tabId: string) {
    const found = openTabs.value.find(tItem => tItem.id === tabId);
    if (!found) return;
    void openFileByPath(found.path);
}

function closeCodeTab(tabId: string) {
    blobCache.delete(tabId);
    openTabs.value = openTabs.value.filter(tItem => tItem.id !== tabId);
    if (activeTabId.value === tabId) {
        const next = openTabs.value[openTabs.value.length - 1];
        if (next) void openFileByPath(next.path);
        else {
            browseGeneration++;
            blobLoading.value = false;
            activeTabId.value = null;
            blob.value = undefined;
            activeMediaPath.value = null;
            blobError.value = null;
        }
    }
}

async function copyText(value: string) {
    if (!value) return;
    try {
        await navigator.clipboard.writeText(value);
        actionNotice.value = t('feedback.cloneUrlCopied');
    } catch {
        actionNotice.value = t('feedback.clipboardUnavailableSelectAndCopyTheClone');
    }
}

function fileIcon(entry: RepositoryTreeEntry): string {
    if (entry.type === 'tree') return 'bi-folder-fill text-[var(--gf-brand)]';
    const n = entry.name.toLowerCase();
    if (n === 'project.godot') return 'bi-controller text-[var(--gf-brand)]';
    if (n.endsWith('.tscn') || n.endsWith('.scn')) return 'bi-boxes text-[var(--gf-node-scene)]';
    if (n.endsWith('.gd') || n.endsWith('.cs')) return 'bi-file-earmark-code text-[var(--gf-node-script)]';
    if (n.endsWith('.tres') || n.endsWith('.res')) return 'bi-sliders text-[var(--gf-node-resource)]';
    if (n.endsWith('.gdshader') || n.endsWith('.shader')) return 'bi-stars text-[var(--gf-node-shader)]';
    if (/\.(png|jpg|jpeg|webp|svg|ico)$/.test(n)) return 'bi-file-earmark-image text-[var(--gf-node-texture)]';
    if (/\.(wav|ogg|mp3)$/.test(n)) return 'bi-file-earmark-music text-[var(--gf-node-audio)]';
    if (n.endsWith('.md')) return 'bi-markdown text-[var(--gf-text-secondary)]';
    return 'bi-file-earmark-text text-[var(--gf-text-muted)]';
}

function openInCanvas() {
    if (!data.value) return;
    void router.push({
        name: 'projectDependencyGraph',
        params: { organizationId: data.value.org.id, projectId: data.value.project.id },
        query: revision.value ? { commit: revision.value } : {},
    });
}
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <div class="editor-toolbar">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('workspace.repository.title') }}</h1>
                </div>
                <button v-if="repository?.status === 'Ready'" type="button" class="workspace-button text-xs" @click="openInCanvas">
                    <i class="bi bi-diagram-3 text-[var(--gf-brand)]" aria-hidden="true" />
                    {{ t('workspace.repository.openInCanvas') }}
                </button>
            </div>

            <div v-if="reactiveActionError" class="my-3 px-4">
                <GfErrorBanner
                    :error="reactiveActionError"
                    :busy="busy"
                    dismissible
                    @retry="refresh()"
                    @dismiss="clearFeedback"
                />
            </div>

            <p v-if="actionNotice" role="status" class="mx-4 my-3 break-words rounded-lg border border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-xs text-[var(--gf-text)]">
                {{ actionNotice }}
            </p>
            <p v-if="repositoryLoading" role="status" class="px-4 py-2 animate-pulse text-sm text-[var(--gf-text-muted)]">
                {{ t('ui.loadingRepository') }}
            </p>

            <!-- 1. Clean Two-Option Repository Onboarding (Unconnected State) -->
            <section v-else-if="!repository" class="pane-scroll p-4 space-y-6">
                <div>
                    <h2 class="text-lg font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.setupTitle') }}</h2>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.repository.setupSubtitle') }}</p>
                </div>

                <!-- Non-blocking automatic Git identity status strip -->
                <div
                    v-if="gitIdentity && gitIdentity.automaticProvisioningEnabled && gitIdentity.status !== 'Ready'"
                    class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] px-4 py-3 text-xs"
                >
                    <div class="flex items-center gap-2.5 text-[var(--gf-text-secondary)]">
                        <i class="bi bi-person-badge text-[var(--gf-brand)]" aria-hidden="true" />
                        <span>
                            {{ gitIdentity.status === 'Failed' || gitIdentity.status === 'Conflict'
                                ? t('workspace.repository.gitIdentityFailedDesc')
                                : t('workspace.repository.gitIdentityPendingDesc') }}
                        </span>
                    </div>
                    <button
                        v-if="gitIdentity.canRetryProvisioning"
                        type="button"
                        class="workspace-button min-h-7 px-3 text-xs"
                        :disabled="busy"
                        @click="retryGitIdentity"
                    >
                        {{ t('workspace.repository.gitIdentityRetryBtn') }}
                    </button>
                </div>

                <template v-if="canManage">
                    <div class="grid gap-6 lg:grid-cols-2">
                        <!-- Option A: Private Hosted Repository (Zero manual token setup) -->
                        <form class="gf-card-elevated grid content-start gap-4 p-5" @submit.prevent="provisionHosted">
                            <div class="flex flex-wrap items-center justify-between gap-2">
                                <div class="flex items-center gap-2">
                                    <i class="bi bi-hdd-network text-[var(--gf-brand)]" aria-hidden="true" />
                                    <h3 class="font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.optionHostedTitle') }}</h3>
                                </div>
                                <GfBadge tone="brand">{{ t('workspace.repository.optionHostedBadge') }}</GfBadge>
                            </div>
                            <p class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.optionHostedDesc') }}
                            </p>
                            <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.nameLabel') }}
                                <input
                                    v-model="name"
                                    class="workspace-input mt-1 w-full font-mono"
                                    required
                                    maxlength="60"
                                    pattern="[a-z0-9]+(-[a-z0-9]+)*"
                                />
                                <span class="mt-1 block text-[11px] font-normal text-[var(--gf-text-muted)]">
                                    {{ t('workspace.repository.nameHint') }}
                                </span>
                            </label>
                            <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.branchLabelField') }}
                                <input v-model="defaultBranch" class="workspace-input mt-1 w-full font-mono" required maxlength="150" />
                            </label>
                            <label class="flex items-start gap-2 text-xs text-[var(--gf-text-secondary)]">
                                <input v-model="hostedAutoAnalyze" type="checkbox" class="mt-0.5" />
                                <span>{{ locale.startsWith('vi') ? 'Tự phân tích nhánh mặc định sau khi push (không gọi AI đám mây)' : 'Analyze the default branch after push (no cloud AI calls)' }}</span>
                            </label>
                            <button class="gf-btn-primary w-fit" :disabled="busy">
                                {{ busy ? t('workspace.repository.creatingBtn') : t('workspace.repository.createHostedBtn') }}
                            </button>
                        </form>

                        <!-- Option B: Link Existing External HTTPS Repository -->
                        <form class="gf-card-elevated grid content-start gap-4 p-5" @submit.prevent="linkExternalRepository">
                            <div class="flex flex-wrap items-center justify-between gap-2">
                                <div class="flex items-center gap-2">
                                    <i class="bi bi-link-45deg text-[var(--gf-accent)]" aria-hidden="true" />
                                    <h3 class="font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.optionLinkedTitle') }}</h3>
                                </div>
                                <GfBadge tone="neutral">{{ t('workspace.repository.optionLinkedBadge') }}</GfBadge>
                            </div>
                            <p class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.optionLinkedDesc') }}
                            </p>
                            <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.providerLabel') }}
                                <select v-model="externalProvider" class="workspace-input mt-1 w-full">
                                    <option value="GitHub">GitHub</option>
                                    <option value="GitLab">GitLab</option>
                                    <option value="Bitbucket">Bitbucket</option>
                                    <option value="Generic">HTTPS Git</option>
                                </select>
                            </label>
                            <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.remoteUrlLabel') }}
                                <input
                                    v-model="remoteUrl"
                                    class="workspace-input mt-1 w-full font-mono"
                                    type="url"
                                    :placeholder="t('workspace.repository.remoteUrlPlaceholder')"
                                    required
                                    maxlength="800"
                                />
                            </label>
                            <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.branchLabelField') }}
                                <input v-model="defaultBranch" class="workspace-input mt-1 w-full font-mono" required maxlength="150" />
                            </label>
                            <button class="workspace-button w-fit" :disabled="busy">
                                {{ t('workspace.repository.linkExternalBtn') }}
                            </button>
                        </form>
                    </div>
                </template>
                <p v-else class="text-sm text-[var(--gf-text-muted)]">{{ t('ui.aProjectOwnerOrMaintainerCanConfigure') }}</p>
            </section>

            <!-- 2. Active Provisioning Workspace (Real stage feedback, zero fabricated progress) -->
            <section v-else-if="isProvisioning" class="pane-scroll p-6">
                <div class="gf-card-elevated mx-auto max-w-2xl space-y-4 p-6">
                    <div class="flex flex-wrap items-center justify-between gap-2">
                        <div class="flex items-center gap-2.5">
                            <span class="h-2.5 w-2.5 animate-pulse rounded-full bg-[var(--gf-brand)]" aria-hidden="true" />
                            <h2 class="text-base font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.provisioningTitle') }}</h2>
                        </div>
                        <GfBadge tone="brand">{{ formatStatusLabel(repository.status) }}</GfBadge>
                    </div>
                    <p class="text-sm text-[var(--gf-text-secondary)]">
                        {{ repository.status === 'Provisioning'
                            ? t('workspace.repository.provisioningStageRunning')
                            : t('workspace.repository.provisioningStageQueued') }}
                    </p>
                    <p class="text-xs text-[var(--gf-text-muted)]">{{ t('workspace.repository.provisioningNote') }}</p>
                    <div class="flex flex-wrap items-center gap-2 pt-2">
                        <button type="button" class="workspace-button text-xs" :disabled="repositoryLoading" @click="refresh()">
                            {{ t('common.actions.refresh') }}
                        </button>
                    </div>
                </div>
            </section>

            <!-- 3. Dedicated Recoverable Failure & Recovery-Required Workspace -->
            <section v-else-if="isFailedOrRecovery" class="pane-scroll p-6">
                <div class="mx-auto max-w-3xl space-y-5">
                    <div class="gf-card-elevated space-y-4 p-6">
                        <div class="flex flex-wrap items-center justify-between gap-3">
                            <div class="flex items-center gap-2.5">
                                <i
                                    class="bi text-lg"
                                    :class="repository.status === 'RecoveryRequired' ? 'bi-shield-exclamation text-[var(--gf-warning)]' : 'bi-exclamation-triangle-fill text-[var(--gf-danger)]'"
                                    aria-hidden="true"
                                />
                                <h2 class="text-base font-semibold text-[var(--gf-text)]">
                                    {{ repository.status === 'RecoveryRequired'
                                        ? t('workspace.repository.recoveryRequiredTitle')
                                        : t('workspace.repository.failedTitle') }}
                                </h2>
                            </div>
                            <GfBadge :tone="repository.status === 'RecoveryRequired' ? 'warning' : 'danger'">
                                {{ formatStatusLabel(repository.status) }}
                            </GfBadge>
                        </div>

                        <p class="text-sm text-[var(--gf-text-secondary)]">
                            {{ repository.status === 'RecoveryRequired'
                                ? t('workspace.repository.recoveryRequiredDesc')
                                : t('workspace.repository.failedSubtitle') }}
                        </p>

                        <GfErrorBanner
                            v-if="repositoryError"
                            :error="repositoryError"
                            :tone="repository.status === 'RecoveryRequired' ? 'warning' : 'danger'"
                            :show-actions="false"
                        >
                            <template #actions />
                        </GfErrorBanner>

                        <template v-if="canManage">
                            <div class="flex flex-wrap gap-2.5 pt-1">
                                <button
                                    v-if="repository.status === 'RecoveryRequired'"
                                    type="button"
                                    class="gf-btn-primary text-xs"
                                    :disabled="busy"
                                    @click="recoverHostedRepository"
                                >
                                    {{ t('workspace.repository.recoverBtn') }}
                                </button>
                                <button
                                    v-else
                                    type="button"
                                    class="gf-btn-primary text-xs"
                                    :disabled="busy"
                                    @click="retryFailedHosted"
                                >
                                    {{ t('workspace.repository.retrySetupBtn') }}
                                </button>
                                <button
                                    type="button"
                                    class="workspace-button text-xs"
                                    :disabled="busy"
                                    @click="recoveryPanelMode = recoveryPanelMode === 'edit' ? 'overview' : 'edit'"
                                >
                                    {{ t('workspace.repository.editConfigBtn') }}
                                </button>
                                <button
                                    type="button"
                                    class="workspace-button text-xs"
                                    :disabled="busy"
                                    @click="recoveryPanelMode = recoveryPanelMode === 'switchExternal' ? 'overview' : 'switchExternal'"
                                >
                                    {{ t('workspace.repository.switchExternalBtn') }}
                                </button>
                                <button
                                    type="button"
                                    class="workspace-button text-xs text-[var(--gf-danger)]"
                                    :disabled="busy"
                                    @click="abandonFailedSetup"
                                >
                                    {{ t('workspace.repository.abandonSetupBtn') }}
                                </button>
                            </div>

                            <!-- Inline Edit Failed Configuration Form -->
                            <form
                                v-if="recoveryPanelMode === 'edit'"
                                class="mt-4 grid gap-4 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-4"
                                @submit.prevent="saveEditedHostedAndRetry"
                            >
                                <h3 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.editConfigBtn') }}</h3>
                                <div class="grid gap-4 sm:grid-cols-2">
                                    <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ t('workspace.repository.nameLabel') }}
                                        <input
                                            v-model="name"
                                            class="workspace-input mt-1 w-full font-mono"
                                            required
                                            maxlength="60"
                                            pattern="[a-z0-9]+(-[a-z0-9]+)*"
                                        />
                                    </label>
                                    <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ t('workspace.repository.branchLabelField') }}
                                        <input v-model="defaultBranch" class="workspace-input mt-1 w-full font-mono" required maxlength="150" />
                                    </label>
                                </div>
                                <div class="flex flex-wrap gap-2">
                                    <button class="gf-btn-primary text-xs" :disabled="busy">
                                        {{ t('workspace.repository.saveAndRetryBtn') }}
                                    </button>
                                    <button type="button" class="workspace-button text-xs" @click="recoveryPanelMode = 'overview'">
                                        {{ t('common.actions.cancel') }}
                                    </button>
                                </div>
                            </form>

                            <!-- Inline Switch to External Repository Form -->
                            <form
                                v-if="recoveryPanelMode === 'switchExternal'"
                                class="mt-4 grid gap-4 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-4"
                                @submit.prevent="linkExternalRepository"
                            >
                                <h3 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.switchExternalBtn') }}</h3>
                                <p class="text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.repository.optionLinkedDesc') }}</p>
                                <div class="grid gap-4 sm:grid-cols-2">
                                    <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ t('workspace.repository.providerLabel') }}
                                        <select v-model="externalProvider" class="workspace-input mt-1 w-full">
                                            <option value="GitHub">GitHub</option>
                                            <option value="GitLab">GitLab</option>
                                            <option value="Bitbucket">Bitbucket</option>
                                            <option value="Generic">HTTPS Git</option>
                                        </select>
                                    </label>
                                    <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ t('workspace.repository.branchLabelField') }}
                                        <input v-model="defaultBranch" class="workspace-input mt-1 w-full font-mono" required maxlength="150" />
                                    </label>
                                </div>
                                <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                    {{ t('workspace.repository.remoteUrlLabel') }}
                                    <input
                                        v-model="remoteUrl"
                                        class="workspace-input mt-1 w-full font-mono"
                                        type="url"
                                        :placeholder="t('workspace.repository.remoteUrlPlaceholder')"
                                        required
                                        maxlength="800"
                                    />
                                </label>
                                <div class="flex flex-wrap gap-2">
                                    <button class="gf-btn-primary text-xs" :disabled="busy">
                                        {{ t('workspace.repository.linkExternalBtn') }}
                                    </button>
                                    <button type="button" class="workspace-button text-xs" @click="recoveryPanelMode = 'overview'">
                                        {{ t('common.actions.cancel') }}
                                    </button>
                                </div>
                            </form>
                        </template>
                    </div>
                </div>
            </section>

            <!-- 4. Connected Repository Workspace -->
            <template v-else>
                <div class="editor-toolbar">
                    <div class="flex min-w-0 flex-wrap items-center gap-2.5">
                        <i class="bi bi-git text-base text-[var(--gf-brand)]" aria-hidden="true" />
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">
                            {{ repository.mode === 'InternalHosted' ? t('workspace.repository.hostedGit') : t('workspace.repository.linkedGit') }}
                        </h2>
                        <GfBadge :tone="repository.status === 'Ready' ? 'success' : repository.status === 'Error' ? 'danger' : 'neutral'" dot>
                            {{ formatStatusLabel(repository.status) }}
                        </GfBadge>
                        <GfBadge v-if="operationStatus" tone="brand">
                            {{ formatStatusLabel(operationStatus) }}
                        </GfBadge>
                        <template v-if="repository.status === 'Ready'">
                            <span class="hidden h-4 w-px bg-[var(--gf-border)] sm:inline-block" aria-hidden="true" />
                            <nav :aria-label="t('ui.repositoryViews')" class="inline-flex rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)] p-0.5 text-xs">
                                <button type="button" class="rounded px-2.5 py-1 font-medium transition" :class="tab === 'files' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)]'" :aria-pressed="tab === 'files'" @click="tab = 'files'">{{ t('workspace.repository.tabFiles') }}</button>
                                <button type="button" class="rounded px-2.5 py-1 font-medium transition" :class="tab === 'commits' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)]'" :aria-pressed="tab === 'commits'" @click="tab = 'commits'">{{ t('workspace.repository.tabCommits') }}</button>
                                <button type="button" class="workspace-button text-xs" :aria-pressed="tab === 'assets'" @click="tab = 'assets'">{{ t('workspace.repository.protectedAssets') }}</button>
                                <button type="button" class="rounded px-2.5 py-1 font-medium transition" :class="tab === 'settings' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)]'" :aria-pressed="tab === 'settings'" @click="tab = 'settings'">{{ t('workspace.repository.tabSettings') }}</button>
                            </nav>
                        </template>
                    </div>
                    <div class="flex flex-wrap items-center gap-2">
                        <div v-if="repository.status === 'Ready' && branches.length" class="flex items-center gap-1.5">
                            <label for="repository-branch-select" class="sr-only">{{ t('workspace.repository.branchLabel') }}</label>
                            <select id="repository-branch-select" v-model="branch" class="workspace-input mt-0 h-8 w-40 py-1 font-mono text-xs" @change="selectBranch(false)">
                                <option v-for="item in branches" :key="item.name" :value="item.name">
                                    {{ item.name }}{{ item.isProtected ? ` (${t('common.status.protected')})` : '' }}
                                </option>
                            </select>
                            <button
                                v-if="repository.mode === 'InternalHosted' && permissions.canCreateBranches.value"
                                type="button"
                                class="workspace-button min-h-8 px-2.5 text-xs"
                                @click="newBranchBase = branch || repository.defaultBranch || 'main'; showCreateBranchModal = !showCreateBranchModal"
                            >
                                <i class="bi bi-git" aria-hidden="true" />
                                {{ t('delivery.ownerDashboard.createBranchBtn') }}
                            </button>
                            <button
                                v-if="branch"
                                type="button"
                                class="workspace-button min-h-8 px-2.5 text-xs"
                                :aria-pressed="showBranchDiscussions"
                                @click="showBranchDiscussions = !showBranchDiscussions"
                            >
                                <i class="bi bi-chat-left-text" aria-hidden="true" />
                                {{ t('delivery.ownerDashboard.branchDiscussions') }}
                            </button>
                        </div>
                        <a v-if="providerLink" :href="providerLink" target="_blank" rel="noopener noreferrer" class="workspace-button min-h-8 px-2.5 text-xs">
                            {{ t('workspace.repository.openInForgejo') }}
                        </a>
                        <button v-if="canSync" type="button" class="gf-btn-primary min-h-8 px-3 text-xs" :disabled="busy || !!operationJob" @click="synchronize">
                            {{ t('workspace.repository.syncNow') }}
                        </button>
                        <button type="button" class="workspace-button min-h-8 px-2.5 text-xs" @click="refresh()">
                            {{ t('common.actions.refresh') }}
                        </button>
                    </div>
                </div>

                <div v-if="showCreateBranchModal && repository.mode === 'InternalHosted'" class="mb-2 flex flex-wrap items-end gap-2 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-surface)] p-3 text-xs">
                    <div class="flex-1 min-w-[160px]">
                        <label class="block text-[11px] font-medium text-[var(--gf-text-secondary)]">{{ t('delivery.ownerDashboard.createBranchTitle') }}</label>
                        <input v-model="newBranchName" type="text" :placeholder="t('delivery.ownerDashboard.newBranchNamePlaceholder')" class="workspace-input mt-1 h-8 py-1 font-mono text-xs" />
                    </div>
                    <div class="w-44">
                        <label class="block text-[11px] font-medium text-[var(--gf-text-secondary)]">{{ t('delivery.ownerDashboard.baseRefLabel') }}</label>
                        <input v-model="newBranchBase" type="text" class="workspace-input mt-1 h-8 py-1 font-mono text-xs" />
                    </div>
                    <button type="button" class="gf-btn-primary h-8 px-3 text-xs" :disabled="creatingBranch || !newBranchName.trim()" @click="submitCreateBranch">
                        {{ creatingBranch ? t('common.actions.saving') : t('common.actions.create') }}
                    </button>
                    <button type="button" class="workspace-button h-8 px-2.5 text-xs" @click="showCreateBranchModal = false">{{ t('common.actions.cancel') }}</button>
                </div>

                <div v-if="showBranchDiscussions && branch && currentId" class="mb-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <DiscussionThreadPanel
                        :project-id="currentId"
                        :organization-id="data?.org.id"
                        context-type="branch"
                        :target-id="branch"
                        :branch-name="branch"
                        :commit-sha="revision || null"
                        :can-create="permissions.canCreateDiscussions.value"
                        :can-moderate="permissions.canModerateDiscussions.value"
                        :current-user-id="currentUserId"
                    />
                </div>

                <details class="repo-details" :open="repository.status !== 'Ready' || !!repositoryError || accessPending">
                    <summary>
                        <i class="bi bi-info-circle text-[var(--gf-brand)]" aria-hidden="true" />
                        <span>{{ t('common.shell.configuration') }}</span>
                        <span v-if="repository.currentCommitHash" class="ml-1 font-mono text-[11px] text-[var(--gf-text-muted)]">· {{ repository.currentCommitHash.slice(0, 8) }}</span>
                    </summary>
                    <div class="repo-details-panel space-y-3">
                        <GfErrorBanner
                            v-if="repositoryError"
                            :error="repositoryError"
                            :show-actions="false"
                        >
                            <template #actions />
                        </GfErrorBanner>

                        <p v-if="accessPending" role="status" class="text-xs text-[var(--gf-warning)]">
                            {{ accessErrorSummary || t('workspace.repository.accessSyncPending') }}
                        </p>

                        <div v-if="repository.cloneUrl" class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-2.5">
                            <div class="min-w-0">
                                <span class="block text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('workspace.repository.httpsCloneLabel') }}</span>
                                <code class="break-all font-mono text-xs text-[var(--gf-text)]">{{ repository.cloneUrl }}</code>
                            </div>
                            <div class="flex shrink-0 flex-wrap items-center gap-2">
                                <button type="button" class="workspace-button text-xs" @click="copyText(repository.cloneUrl)">{{ t('workspace.repository.copyCloneUrl') }}</button>
                                <button
                                    v-if="repository.mode === 'InternalHosted' && gitIdentity?.automaticProvisioningEnabled && gitIdentity.status === 'Ready'"
                                    type="button"
                                    class="gf-btn-primary text-xs"
                                    :disabled="generatingCredentials"
                                    @click="generateGitCredentials"
                                >
                                    {{ generatingCredentials ? t('workspace.repository.gitCredentialsGenerating') : t('workspace.repository.gitCredentialsBtn') }}
                                </button>
                            </div>
                        </div>

                        <div v-if="generatedCredentials" class="space-y-2.5 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] p-3.5 text-xs">
                            <div class="flex flex-wrap items-center justify-between gap-2">
                                <p class="font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.gitCredentialsTitle') }}</p>
                                <button type="button" class="workspace-button min-h-7 px-2.5 text-xs" @click="generatedCredentials = null">
                                    {{ t('workspace.repository.gitCredentialsHide') }}
                                </button>
                            </div>
                            <p class="text-[var(--gf-text-secondary)]">{{ t('workspace.repository.gitCredentialsHint') }}</p>
                            <div class="grid gap-2 sm:grid-cols-2">
                                <div class="flex items-center justify-between gap-2 rounded border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2">
                                    <div class="min-w-0">
                                        <span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('workspace.repository.gitCredentialsUsername') }}</span>
                                        <code class="break-all font-mono text-xs text-[var(--gf-text)]">{{ generatedCredentials.username }}</code>
                                    </div>
                                    <button type="button" class="workspace-button min-h-7 shrink-0 px-2 text-xs" @click="copyText(generatedCredentials.username)">{{ t('common.actions.copy') }}</button>
                                </div>
                                <div class="flex items-center justify-between gap-2 rounded border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2">
                                    <div class="min-w-0">
                                        <span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('workspace.repository.gitCredentialsPassword') }}</span>
                                        <code class="break-all font-mono text-xs text-[var(--gf-text)]">{{ generatedCredentials.password }}</code>
                                    </div>
                                    <button type="button" class="workspace-button min-h-7 shrink-0 px-2 text-xs" @click="copyText(generatedCredentials.password)">{{ t('common.actions.copy') }}</button>
                                </div>
                            </div>
                        </div>

                        <div class="flex flex-wrap gap-4 text-xs text-[var(--gf-text-muted)]">
                            <p v-if="repository.currentCommitHash" class="break-all font-mono">{{ t('workspace.repository.latestRevision') }} <span class="text-[var(--gf-text)]">{{ repository.currentCommitHash }}</span></p>
                            <p v-if="repository.lastSyncedAt">{{ t('workspace.repository.lastSynced') }} {{ formatLocaleDate(repository.lastSyncedAt, true) }}</p>
                        </div>
                    </div>
                </details>

                <!-- Studio 2-Pane Source Browser, Commits & Settings -->
                <section v-if="repository.status === 'Ready'" class="editor-content">
                    <div v-if="branchPage > 1 || branches.length === 100" class="flex gap-3 border-b border-[var(--gf-border)] bg-[var(--gf-surface)] px-3.5 py-1.5">
                        <button v-if="branchPage > 1" type="button" class="workspace-button min-h-7 px-2.5 text-xs" @click="branchPage--; loadBranches()">{{ t('ui.previousBranches') }}</button>
                        <button v-if="branches.length === 100" type="button" class="workspace-button min-h-7 px-2.5 text-xs" @click="branchPage++; loadBranches()">{{ t('ui.moreBranches') }}</button>
                    </div>

                    <div v-if="!branches.length && (tab === 'files' || tab === 'commits')" class="p-6">
                        <div class="gf-card-elevated max-w-2xl space-y-2 p-5 text-xs text-[var(--gf-text-secondary)]">
                            <p class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.gitAccessGuideTitle') }}</p>
                            <p>{{ t('workspace.repository.gitAccessGuideStep1') }}</p>
                            <p>{{ t('workspace.repository.gitAccessGuideStep2') }}</p>
                            <button type="button" class="workspace-button mt-2 text-xs" @click="tab = 'settings'">
                                {{ t('workspace.repository.tabSettings') }}
                            </button>
                        </div>
                    </div>

                    <div v-if="tab === 'assets'" class="pane-scroll flex-1 space-y-4 p-4">
                        <RevisionAssets :key="currentId + revision" :project-id="currentId" :commit-sha="revision" />
                        <details class="work-disclosure">
                            <summary>{{ t('workspace.repository.manageVault') }}</summary>
                            <ProjectAssetVaultView :key="currentId" embedded />
                        </details>
                    </div>

                    <!-- Files Split View -->
                    <template v-if="tab === 'files' && branch">
                        <div class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-1.5">
                            <nav :aria-label="t('ui.repositoryPath')" class="flex flex-wrap items-center gap-1.5 font-mono text-xs">
                                <button type="button" class="text-[var(--gf-brand)] hover:underline" @click="openDirectory('')">{{ t('workspace.repository.rootLabel') }}</button>
                                <button v-for="crumb in breadcrumbs" :key="crumb.path" type="button" class="text-[var(--gf-brand)] hover:underline" @click="openDirectory(crumb.path)">/ {{ crumb.label }}</button>
                            </nav>
                            <span class="break-all font-mono text-[11px] text-[var(--gf-text-muted)]">SHA {{ revision.slice(0, 12) }}</span>
                        </div>

                        <SplitPane v-model:open="treeOpen" :label="t('common.shell.files')" preference="repository-tree">
                            <template #side>
                                <aside class="flex min-h-0 flex-1 flex-col bg-[var(--gf-surface)]">
                                    <div class="border-b border-[var(--gf-border)] p-2">
                                        <input
                                            v-model="fileFilter"
                                            type="search"
                                            :placeholder="t('workspace.repository.filterFiles')"
                                            class="workspace-input mt-0 h-8 py-1 text-xs"
                                        />
                                    </div>
                                    <ul class="pane-scroll flex-1 divide-y divide-[var(--gf-border)] overflow-y-auto">
                                        <li v-for="entry in filteredEntries" :key="entry.path">
                                            <button
                                                type="button"
                                                class="flex w-full items-center justify-between gap-2 px-3 py-2 text-left text-xs transition hover:bg-[var(--gf-surface)] focus-visible:outline"
                                                :class="blob?.path === entry.path || activeMediaPath === entry.path ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : ''"
                                                @click="openFile(entry)"
                                            >
                                                <span class="flex min-w-0 items-center gap-2 font-mono">
                                                    <span
                                                        v-if="entry.type === 'blob' && isPreviewableImagePath(entry.path)"
                                                        class="h-6 w-6 shrink-0 overflow-hidden rounded"
                                                    >
                                                        <AssetThumbnail
                                                            :project-id="currentId"
                                                            :commit-sha="revision"
                                                            :path="entry.path"
                                                            :size="64"
                                                            :alt="entry.name"
                                                            rounded-class="rounded"
                                                        />
                                                    </span>
                                                    <i v-else class="bi shrink-0" :class="fileIcon(entry)" aria-hidden="true" />
                                                    <span class="truncate" :class="entry.type === 'tree' ? 'font-semibold text-[var(--gf-text)]' : 'text-[var(--gf-text-secondary)]'">{{ entry.name }}</span>
                                                </span>
                                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                                    {{ entry.type === 'blob' ? formatLocaleBytes(entry.size) : entry.type }}
                                                </span>
                                            </button>
                                        </li>
                                    </ul>
                                </aside>
                            </template>

                            <div class="flex-1 min-h-0">
                                <div v-if="!blob && !activeMediaPath && !blobLoading && !blobError && dirReadme" class="pane-scroll h-full overflow-y-auto rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-5">
                                    <div class="mb-3 flex items-center justify-between gap-2 border-b border-[var(--gf-border)] pb-2.5">
                                        <span class="flex items-center gap-1.5 font-mono text-xs font-semibold text-[var(--gf-text)]">
                                            <i class="bi bi-file-earmark-richtext text-[var(--gf-brand)]" aria-hidden="true" />
                                            {{ dirReadme.path }}
                                        </span>
                                        <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ dirReadme.commitSha.slice(0, 8) }}</span>
                                    </div>
                                    <MarkdownRenderer :content="dirReadme.content" />
                                </div>
                                <div v-else-if="!blob && !activeMediaPath && !blobLoading && !blobError" class="flex h-full flex-col items-center justify-center rounded-lg border border-dashed border-[var(--gf-border-strong)] bg-[var(--gf-canvas)] p-8 text-center">
                                    <i class="bi bi-file-earmark-code text-2xl text-[var(--gf-brand)]" aria-hidden="true" />
                                    <p class="mt-3 max-w-sm text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.repository.emptyFilePrompt') }}</p>
                                </div>
                                <div v-else-if="activeMediaPath" class="flex h-full flex-col overflow-hidden rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]">
                                    <div v-if="openTabs.length" class="flex shrink-0 items-center gap-1 overflow-x-auto border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1">
                                        <div
                                            v-for="tabItem in openTabs"
                                            :key="tabItem.id"
                                            class="flex items-center gap-1.5 rounded px-2.5 py-1 text-xs"
                                            :class="activeTabId === tabItem.id ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface)]/70'"
                                        >
                                            <button type="button" class="truncate max-w-[160px] font-mono" @click="selectCodeTab(tabItem.id)">{{ tabItem.label }}</button>
                                            <button type="button" class="text-[var(--gf-text-muted)] hover:text-[var(--gf-text)]" :aria-label="t('common.actions.close')" @click="closeCodeTab(tabItem.id)">
                                                <i class="bi bi-x" aria-hidden="true" />
                                            </button>
                                        </div>
                                    </div>
                                    <div class="pane-scroll flex-1 overflow-y-auto p-3">
                                        <div class="mb-2 flex items-center justify-between gap-2 text-xs">
                                            <span class="truncate font-mono font-semibold text-[var(--gf-text)]">{{ activeMediaPath }}</span>
                                            <span class="shrink-0 font-mono text-[11px] text-[var(--gf-text-muted)]">{{ revision.slice(0, 12) }}</span>
                                        </div>
                                        <AssetPreview
                                            :project-id="currentId"
                                            :commit-sha="revision"
                                            :path="activeMediaPath"
                                            :revisions="mediaRevisions"
                                        />
                                    </div>
                                </div>
                                <div v-else class="flex h-full flex-col overflow-hidden rounded-lg border border-[var(--gf-border)]">
                                    <div v-if="isBlobMarkdown && !blobLoading" class="flex shrink-0 items-center justify-between border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-1.5 text-xs">
                                        <span class="font-mono font-medium text-[var(--gf-text)]">{{ blob?.path }}</span>
                                        <div class="flex rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] p-0.5">
                                            <button
                                                type="button"
                                                class="rounded px-2 py-0.5 text-[11px] font-medium"
                                                :class="markdownViewMode === 'rendered' ? 'bg-[var(--gf-brand)] text-white' : 'text-[var(--gf-text-secondary)]'"
                                                @click="markdownViewMode = 'rendered'"
                                            >
                                                {{ t('workspace.profile.readme.renderedTab') }}
                                            </button>
                                            <button
                                                type="button"
                                                class="rounded px-2 py-0.5 text-[11px] font-medium"
                                                :class="markdownViewMode === 'source' ? 'bg-[var(--gf-brand)] text-white' : 'text-[var(--gf-text-secondary)]'"
                                                @click="markdownViewMode = 'source'"
                                            >
                                                {{ t('workspace.profile.readme.sourceTab') }}
                                            </button>
                                        </div>
                                    </div>
                                    <div v-if="isBlobMarkdown && markdownViewMode === 'rendered' && !blobLoading" class="pane-scroll flex-1 overflow-y-auto bg-[var(--gf-surface)] p-5">
                                        <MarkdownRenderer :content="blob?.content" />
                                    </div>
                                    <StudioCodeViewer
                                        v-else
                                        :file-path="blob?.path ?? ''"
                                        :content="blob?.content ?? null"
                                        :commit-sha="blob?.commitSha ?? revision"
                                        :size-bytes="blob?.size"
                                        :loading="blobLoading"
                                        :error="blobError"
                                        :tabs="openTabs"
                                        :active-tab-id="activeTabId"
                                        expandable
                                        :expanded="codeFullscreen"
                                        :review-enabled="Boolean(currentId && blob?.path && (blob?.commitSha || revision))"
                                        :review-project-id="currentId || null"
                                        :organization-id="data?.org.id"
                                        :branch="branch || null"
                                        :can-review-comment="permissions.canCreateDiscussions.value"
                                        :can-review-moderate="permissions.canModerateDiscussions.value"
                                        :current-user-id="currentUserId"
                                        @select-tab="selectCodeTab"
                                        @close-tab="closeCodeTab"
                                        @toggle-expand="codeFullscreen = !codeFullscreen"
                                    />
                                </div>
                            </div>
                        </SplitPane>
                    </template>

                    <!-- Commits Tab -->
                    <div v-if="tab === 'commits' && branch" class="pane-scroll flex-1 p-5">
                        <ol class="workspace-panel divide-y divide-[var(--gf-border)]">
                            <li v-for="commit in commits" :key="commit.sha" class="flex flex-wrap items-start justify-between gap-3 py-3.5 first:pt-0 last:pb-0">
                                <div class="min-w-0 flex-1">
                                    <p class="whitespace-pre-wrap break-words text-sm font-medium text-[var(--gf-text)]">{{ commit.message }}</p>
                                    <div class="mt-1.5 flex flex-wrap items-center gap-2 font-mono text-xs text-[var(--gf-text-muted)]">
                                        <GfBadge tone="brand">{{ commit.shortSha }}</GfBadge>
                                        <router-link
                                            v-if="commit.authorUsername"
                                            :to="{ name: 'userProfile', params: { username: commit.authorUsername } }"
                                            class="font-semibold text-[var(--gf-brand)] hover:underline"
                                        >
                                            {{ commit.author }} (@{{ commit.authorUsername }})
                                        </router-link>
                                        <span v-else>{{ commit.author }}</span>
                                        <span>· {{ formatLocaleDate(commit.timestamp, true) }}</span>
                                    </div>
                                </div>
                                <button type="button" class="workspace-button shrink-0 text-xs" @click="browseCommit(commit.sha)">{{ t('ui.browseRevision') }}</button>
                            </li>
                        </ol>
                        <div class="mt-4 flex gap-3">
                            <button type="button" class="workspace-button text-xs" :disabled="commitPage === 1" @click="commitPage--; loadCommits()">{{ t('common.actions.previous') }}</button>
                            <button type="button" class="workspace-button text-xs" :disabled="commits.length < 20" @click="commitPage++; loadCommits()">{{ t('common.actions.next') }}</button>
                        </div>
                    </div>

                    <!-- Settings Tab: Automatic Git Identity, Personal SSH Keys & Branch Protection -->
                    <div v-if="tab === 'settings'" class="pane-scroll flex-1 space-y-5 p-5">
                        <div v-if="repository.mode === 'InternalHosted'" class="gf-card-elevated max-w-2xl space-y-4 p-5">
                            <div class="flex flex-wrap items-center justify-between gap-2">
                                <h3 class="font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.gitIdentitySectionTitle') }}</h3>
                                <GfBadge
                                    v-if="gitIdentity"
                                    :tone="gitIdentity.status === 'Ready' ? 'success' : gitIdentity.status === 'Failed' || gitIdentity.status === 'Conflict' ? 'danger' : 'brand'"
                                    dot
                                >
                                    {{ formatStatusLabel(gitIdentity.status) }}
                                </GfBadge>
                            </div>

                            <p v-if="gitIdentity?.status === 'Ready'" class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.gitIdentityReadyDesc') }}
                            </p>
                            <p v-else-if="gitIdentity?.automaticProvisioningEnabled && (gitIdentity.status === 'Failed' || gitIdentity.status === 'Conflict')" class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.gitIdentityFailedDesc') }}
                            </p>
                            <p v-else-if="gitIdentity?.automaticProvisioningEnabled" class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.gitIdentityPendingDesc') }}
                            </p>
                            <p v-else class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.gitIdentityDisabledDesc') }}
                            </p>

                            <p v-if="gitIdentity?.username" class="text-xs text-[var(--gf-text-secondary)]">
                                {{ t('workspace.repository.gitIdentityUsername') }}:
                                <code class="ml-1 rounded bg-[var(--gf-canvas)] px-1.5 py-0.5 font-mono text-[var(--gf-text)]">{{ gitIdentity.username }}</code>
                            </p>

                            <div v-if="gitIdentity?.canRetryProvisioning">
                                <button type="button" class="gf-btn-primary text-xs" :disabled="busy" @click="retryGitIdentity">
                                    {{ t('workspace.repository.gitIdentityRetryBtn') }}
                                </button>
                            </div>

                            <div v-if="gitIdentity?.automaticProvisioningEnabled && gitIdentity.status === 'Ready'" class="space-y-3">
                                <button
                                    type="button"
                                    class="gf-btn-primary text-xs"
                                    :disabled="generatingCredentials"
                                    @click="generateGitCredentials"
                                >
                                    {{ generatingCredentials ? t('workspace.repository.gitCredentialsGenerating') : t('workspace.repository.gitCredentialsBtn') }}
                                </button>

                                <div v-if="generatedCredentials" class="space-y-2.5 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] p-3.5 text-xs">
                                    <div class="flex flex-wrap items-center justify-between gap-2">
                                        <p class="font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.gitCredentialsTitle') }}</p>
                                        <button type="button" class="workspace-button min-h-7 px-2.5 text-xs" @click="generatedCredentials = null">
                                            {{ t('workspace.repository.gitCredentialsHide') }}
                                        </button>
                                    </div>
                                    <p class="text-[var(--gf-text-secondary)]">{{ t('workspace.repository.gitCredentialsHint') }}</p>
                                    <div class="grid gap-2 sm:grid-cols-2">
                                        <div class="flex items-center justify-between gap-2 rounded border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2">
                                            <div class="min-w-0">
                                                <span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('workspace.repository.gitCredentialsUsername') }}</span>
                                                <code class="break-all font-mono text-xs text-[var(--gf-text)]">{{ generatedCredentials.username }}</code>
                                            </div>
                                            <button type="button" class="workspace-button min-h-7 shrink-0 px-2 text-xs" @click="copyText(generatedCredentials.username)">{{ t('common.actions.copy') }}</button>
                                        </div>
                                        <div class="flex items-center justify-between gap-2 rounded border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2">
                                            <div class="min-w-0">
                                                <span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('workspace.repository.gitCredentialsPassword') }}</span>
                                                <code class="break-all font-mono text-xs text-[var(--gf-text)]">{{ generatedCredentials.password }}</code>
                                            </div>
                                            <button type="button" class="workspace-button min-h-7 shrink-0 px-2 text-xs" @click="copyText(generatedCredentials.password)">{{ t('common.actions.copy') }}</button>
                                        </div>
                                    </div>
                                </div>
                            </div>

                            <!-- Advanced connection options (SSH keys & legacy fallback) collapsed by default -->
                            <details v-if="gitIdentity?.automaticProvisioningEnabled && gitIdentity.status === 'Ready'" class="border-t border-[var(--gf-border)] pt-3">
                                <summary class="cursor-pointer text-xs font-medium text-[var(--gf-text-muted)] hover:text-[var(--gf-text)]">
                                    {{ t('workspace.repository.advancedConnectionTitle') }}
                                </summary>
                                <div class="mt-4 space-y-4">
                                    <div v-if="repository.sshCloneUrl" class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2 text-xs">
                                        <div class="min-w-0">
                                            <span class="block text-[10px] text-[var(--gf-text-muted)]">{{ t('workspace.repository.sshCloneLabel') }}</span>
                                            <code class="break-all font-mono text-xs text-[var(--gf-text)]">{{ repository.sshCloneUrl }}</code>
                                        </div>
                                        <button type="button" class="workspace-button min-h-7 shrink-0 px-2.5 text-xs" @click="copyText(repository.sshCloneUrl)">{{ t('workspace.repository.copySshUrl') }}</button>
                                    </div>

                                    <div>
                                        <h4 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.repository.sshKeysTitle') }}</h4>
                                        <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.repository.sshKeysDesc') }}</p>
                                    </div>

                                    <ul v-if="sshKeys.length" class="divide-y divide-[var(--gf-border)] rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)]">
                                        <li v-for="key in sshKeys" :key="key.id" class="flex flex-wrap items-center justify-between gap-2 px-3 py-2.5 text-xs">
                                            <div class="min-w-0">
                                                <p class="font-medium text-[var(--gf-text)]">{{ key.title }}</p>
                                                <p class="truncate font-mono text-[11px] text-[var(--gf-text-muted)]">{{ key.fingerprint }}</p>
                                            </div>
                                            <button type="button" class="workspace-button min-h-7 px-2.5 text-xs text-[var(--gf-danger)]" :disabled="busy" @click="removeSshKey(key.id)">
                                                {{ t('workspace.repository.sshKeyRemoveBtn') }}
                                            </button>
                                        </li>
                                    </ul>
                                    <p v-else-if="!sshKeysLoading" class="text-xs text-[var(--gf-text-muted)]">{{ t('workspace.repository.sshKeyEmpty') }}</p>

                                    <form class="grid gap-3" @submit.prevent="addSshKey">
                                        <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                            {{ t('workspace.repository.sshKeyTitleLabel') }}
                                            <input
                                                v-model="sshTitle"
                                                class="workspace-input mt-1 w-full"
                                                :placeholder="t('workspace.repository.sshKeyTitlePlaceholder')"
                                                required
                                                maxlength="80"
                                            />
                                        </label>
                                        <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                            {{ t('workspace.repository.sshKeyPublicLabel') }}
                                            <textarea
                                                v-model="sshPublicKey"
                                                class="workspace-input mt-1 w-full font-mono text-xs"
                                                rows="3"
                                                :placeholder="t('workspace.repository.sshKeyPublicPlaceholder')"
                                                required
                                                maxlength="4096"
                                            />
                                        </label>
                                        <button class="workspace-button w-fit text-xs" :disabled="busy">
                                            {{ t('workspace.repository.sshKeyAddBtn') }}
                                        </button>
                                    </form>
                                </div>
                            </details>

                            <!-- Legacy Manual Token Link: ONLY visible when automated identity provisioning is explicitly disabled -->
                            <details v-if="gitIdentity && !gitIdentity.automaticProvisioningEnabled" class="border-t border-[var(--gf-border)] pt-3">
                                <summary class="cursor-pointer text-xs font-medium text-[var(--gf-text-muted)]">
                                    {{ t('workspace.repository.legacyManualSection') }}
                                </summary>
                                <form class="mt-3 grid gap-3" @submit.prevent="bindLegacyForgejoToken">
                                    <p class="text-xs text-[var(--gf-text-secondary)]">{{ t('ui.useAPersonalTokenWithReadUser') }}</p>
                                    <label class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ t('ui.personalVerificationToken') }}
                                        <input v-model="legacyToken" class="workspace-input mt-1 w-full" type="password" autocomplete="off" required maxlength="1000" />
                                    </label>
                                    <button class="workspace-button w-fit text-xs" :disabled="busy">{{ t('ui.verifyAccount') }}</button>
                                </form>
                            </details>
                        </div>

                        <template v-if="repository.mode === 'InternalHosted' && branch">
                            <div class="gf-card-elevated max-w-2xl p-5">
                                <p class="text-sm">
                                    {{ t('ui.branchProtection') }}
                                    <strong class="font-mono">{{ protection ? t('common.status.enabled') : t('common.status.disabled') }}</strong>
                                </p>
                                <div class="mt-4 flex flex-wrap gap-2.5">
                                    <button type="button" class="workspace-button text-xs" @click="checkProtection">{{ t('ui.checkProtection') }}</button>
                                    <template v-if="canManage">
                                        <button type="button" class="workspace-button text-xs" :disabled="busy" @click="runAction(id => repositoryApi.protect(id, branch, true))">{{ t('ui.protectSelectedBranch') }}</button>
                                        <button type="button" class="workspace-button text-xs" :disabled="busy" @click="runAction(id => repositoryApi.protect(id, branch, false))">{{ t('ui.removeProtection') }}</button>
                                    </template>
                                </div>
                            </div>
                        </template>
                        <p v-else-if="repository.mode === 'ExternalLinked'" class="text-sm text-[var(--gf-text-muted)]">
                            {{ t('ui.anonymousHttpsReadOnlyCachedRevisionsSynchronize') }}
                        </p>
                    </div>
                </section>
            </template>
        </template>
    </ResourceState>
</template>

<style scoped>
.repo-details {
    position: relative;
    flex: none;
    background: var(--gf-surface);
    border-bottom: 1px solid var(--gf-border);
    font-size: 0.78rem;
}

.repo-details summary {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 5px 14px;
    cursor: pointer;
    color: var(--gf-text-secondary);
    font-weight: 500;
    list-style: none;
}

.repo-details summary::-webkit-details-marker {
    display: none;
}

.repo-details summary:hover {
    color: var(--gf-brand);
}

.repo-details-panel {
    padding: 12px 14px;
    border-top: 1px solid var(--gf-border);
    background: var(--gf-surface);
}
</style>
