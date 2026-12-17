<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type Milestone,
    type MyWorkSummary,
    type Sprint,
    type WorkItemDetail,
    type WorkItemDevelopmentPanel,
    type WorkItemSavedFilter,
    type WorkItemSummary,
} from '@/api/delivery.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { repositoryApi } from '@/api/repository/repository.api';
import type { ProjectMember } from '@/api/workspace/workspace.models';
import type { RepositoryBranch } from '@/api/repository/repository.models';
import { useWorkspaceContext } from '@/features/workspace/context';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { useAuthStore } from '@/stores/auth.store';
import { workspaceError } from '@/features/workspace/workspaceState';
import { localizeGateName, localizeGateReason } from '@/features/delivery/gateLocalization';
import { formatLocaleDate } from '@/i18n';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import DiscussionThreadPanel from '@/components/delivery/DiscussionThreadPanel.vue';
import TaskDependencyGraphPanel from '@/components/delivery/TaskDependencyGraphPanel.vue';
import AssignmentRecommendationPanel from '@/components/delivery/AssignmentRecommendationPanel.vue';

const route = useRoute();
const { t, te, locale } = useI18n();
const authStore = useAuthStore();
const context = useWorkspaceContext();

const orgId = computed(() => String(route.params.organizationId ?? ''));
const projectId = computed(() => String(route.params.projectId ?? ''));

const loading = ref(true);
const error = ref('');
const projectRole = ref('');
const projectActive = ref(true);
const projectName = ref('');

const perms = useProjectPermissions({
    role: () => projectRole.value,
    mutable: () => projectActive.value,
});

const viewMode = ref<'board' | 'table' | 'graph' | 'mywork'>('board');
const tableGroupBy = ref<'none' | 'assignee' | 'milestone' | 'priority'>('none');
const selectedBulkKeys = ref<string[]>([]);
const bulkAssigneeId = ref('');
const highlightThreadId = computed(() => (typeof route.query.thread === 'string' ? route.query.thread : null));
const items = ref<WorkItemSummary[]>([]);
const WORK_ITEMS_PAGE_SIZE = 100;
const page = ref(1);
const totalCount = ref(0);
const listError = ref('');
const totalPages = computed(() => Math.max(1, Math.ceil(totalCount.value / WORK_ITEMS_PAGE_SIZE)));
const myWork = ref<MyWorkSummary | null>(null);
const members = ref<ProjectMember[]>([]);
const milestones = ref<Milestone[]>([]);
const sprints = ref<Sprint[]>([]);
const branches = ref<RepositoryBranch[]>([]);
const savedFilters = ref<WorkItemSavedFilter[]>([]);

// Filters
const search = ref('');
const typeFilter = ref('');
const priorityFilter = ref('');
const assigneeFilter = ref('');
const milestoneFilter = ref('');
const blockedOnly = ref(false);
const needsReassignOnly = ref(false);
const newFilterName = ref('');

// Create modal
const showCreate = ref(false);
const createForm = ref({
    title: '',
    description: '',
    type: 'task',
    priority: 'medium',
    workflowMode: 'code_review',
    primaryAssigneeUserId: '',
    milestoneId: '',
    sprintId: '',
    estimatedEffort: '' as string | number,
    estimatedDurationDays: '' as string | number,
    requiredSkillsText: '',
    startDate: '',
    dueDate: '',
    acceptanceCriteriaText: '',
});

// Detail panel
const selectedKey = ref<string | null>(null);
const detail = ref<WorkItemDetail | null>(null);
const devPanel = ref<WorkItemDevelopmentPanel | null>(null);
const detailTab = ref<'overview' | 'development' | 'discussions' | 'acceptance'>('overview');
const detailLoading = ref(false);
const actionError = ref('');
const actionSuccess = ref('');
const busy = ref(false);

// Sub-forms inside detail — isolated strictly per work item key so switching items NEVER leaks drafts/evidence/notes.
interface WorkItemDraft {
    newChecklistTitle: string;
    depTargetKey: string;
    depRelationType: string;
    effortAmount: number | string;
    effortUnit: string;
    effortNotes: string;
    taskBranchBase: string;
    taskBranchName: string;
    acceptTestingEvidence: string;
    acceptDeliverables: string;
    acceptNotes: string;
    rejectNotes: string;
    reopenNotes: string;
}

const defaultBranchBase = ref('main');
const draftsByItemKey = ref<Record<string, WorkItemDraft>>({});

function defaultWorkItemDraft(): WorkItemDraft {
    return {
        newChecklistTitle: '',
        depTargetKey: '',
        depRelationType: 'blocks',
        effortAmount: 1,
        effortUnit: 'hours',
        effortNotes: '',
        taskBranchBase: defaultBranchBase.value,
        taskBranchName: '',
        acceptTestingEvidence: '',
        acceptDeliverables: '',
        acceptNotes: '',
        rejectNotes: '',
        reopenNotes: '',
    };
}

const activeItemDraftKey = computed(() => {
    if (!detail.value || !selectedKey.value || detail.value.workItem.key !== selectedKey.value) return '';
    return detail.value.workItem.key;
});

function getOrCreateItemDraft(itemKey: string): WorkItemDraft {
    if (!draftsByItemKey.value[itemKey]) {
        draftsByItemKey.value[itemKey] = defaultWorkItemDraft();
    }
    return draftsByItemKey.value[itemKey]!;
}

function itemDraftField<K extends keyof WorkItemDraft>(field: K) {
    return computed<WorkItemDraft[K]>({
        get: () => {
            const k = activeItemDraftKey.value;
            if (!k) return defaultWorkItemDraft()[field];
            return draftsByItemKey.value[k]?.[field] ?? defaultWorkItemDraft()[field];
        },
        set: (val) => {
            const k = activeItemDraftKey.value;
            if (!k) return;
            getOrCreateItemDraft(k)[field] = val;
        },
    });
}

const newChecklistTitle = itemDraftField('newChecklistTitle');
const depTargetKey = itemDraftField('depTargetKey');
const depRelationType = itemDraftField('depRelationType');
const effortAmount = itemDraftField('effortAmount');
const effortUnit = itemDraftField('effortUnit');
const effortNotes = itemDraftField('effortNotes');
const taskBranchBase = itemDraftField('taskBranchBase');
const taskBranchName = itemDraftField('taskBranchName');
const acceptTestingEvidence = itemDraftField('acceptTestingEvidence');
const acceptDeliverables = itemDraftField('acceptDeliverables');
const acceptNotes = itemDraftField('acceptNotes');
const rejectNotes = itemDraftField('rejectNotes');
const reopenNotes = itemDraftField('reopenNotes');

const kanbanColumns = [
    { key: 'backlog', labelKey: 'delivery.work.status.backlog' },
    { key: 'ready', labelKey: 'delivery.work.status.ready' },
    { key: 'in_progress', labelKey: 'delivery.work.status.in_progress' },
    { key: 'in_review', labelKey: 'delivery.work.status.in_review' },
    { key: 'changes_requested', labelKey: 'delivery.work.status.changes_requested' },
    { key: 'awaiting_acceptance', labelKey: 'delivery.work.status.awaiting_acceptance' },
    { key: 'done', labelKey: 'delivery.work.status.done' },
] as const;

const workItemTypes = ['epic', 'feature', 'task', 'bug', 'improvement', 'refactoring', 'asset', 'documentation'] as const;

const draggingKey = ref<string | null>(null);

function itemsInColumn(colKey: string) {
    return items.value.filter(i => i.status === colKey);
}

function priorityTone(p: string): 'danger' | 'warning' | 'brand' | 'neutral' {
    if (p === 'critical') return 'danger';
    if (p === 'high') return 'warning';
    if (p === 'medium') return 'brand';
    return 'neutral';
}

async function init() {
    loading.value = true;
    error.value = '';
    try {
        const resolved = await context.resolve(orgId.value, projectId.value);
        projectRole.value = resolved.project.currentUserRole;
        projectActive.value = resolved.project.status === 'active' && resolved.org.status === 'active';
        projectName.value = resolved.project.name;

        const [memRes, msRes, spRes, sfRes] = await Promise.all([
            projectsApi.listMembers(projectId.value, { page: 1, pageSize: 100 }).catch(() => ({ data: [] })),
            deliveryApi.listMilestones(projectId.value).catch(() => ({ data: [] })),
            deliveryApi.listSprints(projectId.value).catch(() => ({ data: [] })),
            deliveryApi.listSavedFilters(projectId.value).catch(() => ({ data: [] })),
        ]);
        members.value = memRes.data ?? [];
        milestones.value = msRes.data ?? [];
        sprints.value = spRes.data ?? [];
        savedFilters.value = sfRes.data ?? [];

        try {
            const brRes = await repositoryApi.branches(projectId.value, 1);
            branches.value = brRes.data ?? [];
            const def = branches.value.find(b => b.isDefault);
            if (def) defaultBranchBase.value = def.name;
        } catch { branches.value = []; }

        if (route.query.needsReassignment === 'true') needsReassignOnly.value = true;
        if (route.query.blocked === 'true') blockedOnly.value = true;

        await loadWorkItems();

        if (typeof route.query.item === 'string' && route.query.item) {
            await openDetail(route.query.item);
            if (typeof route.query.tab === 'string' && ['overview', 'development', 'discussions', 'acceptance'].includes(route.query.tab)) {
                detailTab.value = route.query.tab as typeof detailTab.value;
            }
        }
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

// Same-route query watcher so clicking a notification for another work item updates detail panel immediately.
watch(
    () => [route.query.item, route.query.tab, route.query.blocked, route.query.needsReassignment],
    ([nextItem, nextTab, nextBlocked, nextReassign]) => {
        if (nextBlocked === 'true') blockedOnly.value = true;
        if (nextReassign === 'true') needsReassignOnly.value = true;
        if (typeof nextTab === 'string' && ['overview', 'development', 'discussions', 'acceptance'].includes(nextTab)) {
            detailTab.value = nextTab as typeof detailTab.value;
        }
        if (typeof nextItem === 'string' && nextItem && nextItem !== selectedKey.value) {
            void openDetail(nextItem);
        }
    },
);

async function assignRecommended(userId: string) {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        const res = await deliveryApi.updateWorkItem(projectId.value, targetKey, {
            expectedVersion: targetVersion,
            primaryAssigneeUserId: userId,
            updateAssignee: true,
        });
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            detail.value = res.data;
            actionSuccess.value = t('delivery.recommend.assignedSuccess');
        }
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            actionError.value = workspaceError(cause);
        }
    } finally {
        busy.value = false;
    }
}

async function selectRecommendedReviewer(userId: string) {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.updateWorkItem(projectId.value, targetKey, {
            expectedVersion: targetVersion,
            reviewerUserId: userId,
            updateReviewer: true,
        });
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            detail.value = res.data;
            actionSuccess.value = t('delivery.recommend.reviewerSelected');
        }
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            actionError.value = workspaceError(cause);
        }
    } finally {
        busy.value = false;
    }
}

async function runBulkAssign() {
    if (busy.value || selectedBulkKeys.value.length === 0) return;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        const payloadItems = selectedBulkKeys.value
            .map(k => items.value.find(i => i.key === k))
            .filter((i): i is WorkItemSummary => Boolean(i))
            .map(i => ({ key: i.key, expectedVersion: i.version }));
        const res = await deliveryApi.bulkAssignWorkItems(projectId.value, {
            items: payloadItems,
            primaryAssigneeUserId: bulkAssigneeId.value || null,
        });
        selectedBulkKeys.value = [];
        actionSuccess.value = t('delivery.work.bulkAssignResult', { succeeded: res.data.succeededCount, failed: res.data.failedCount });
        await loadWorkItems();
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

const groupedTableItems = computed(() => {
    if (tableGroupBy.value === 'none') {
        return [{ label: '', rows: items.value }];
    }
    const groups = new Map<string, WorkItemSummary[]>();
    for (const wi of items.value) {
        const key = tableGroupBy.value === 'assignee'
            ? (wi.primaryAssigneeDisplayName || t('delivery.work.unassigned'))
            : tableGroupBy.value === 'milestone'
                ? (wi.milestoneTitle || t('delivery.work.noMilestone'))
                : wi.priority;
        const arr = groups.get(key) ?? [];
        arr.push(wi);
        groups.set(key, arr);
    }
    return Array.from(groups.entries()).map(([label, rows]) => ({ label, rows }));
});

let workItemsListGen = 0;

async function loadWorkItems(targetPage = page.value) {
    if (!projectId.value) return;
    const requestedPage = Math.max(1, targetPage);
    const gen = ++workItemsListGen;
    listError.value = '';
    try {
        const res = await deliveryApi.listWorkItems(projectId.value, {
            type: typeFilter.value || undefined,
            priority: priorityFilter.value || undefined,
            assigneeId: assigneeFilter.value || undefined,
            milestoneId: milestoneFilter.value || undefined,
            blocked: blockedOnly.value ? true : undefined,
            needsReassignment: needsReassignOnly.value ? true : undefined,
            search: search.value.trim() || undefined,
            sort: viewMode.value === 'board' ? 'board' : 'updated',
            page: requestedPage,
            pageSize: WORK_ITEMS_PAGE_SIZE,
        });
        if (gen !== workItemsListGen) return;
        items.value = res.data ?? [];
        page.value = requestedPage;
        totalCount.value = typeof res.meta?.totalCount === 'number' ? res.meta.totalCount : items.value.length;
    } catch (cause) {
        if (gen === workItemsListGen) {
            listError.value = workspaceError(cause);
            actionError.value = listError.value;
        }
    }
}

async function loadMyWork() {
    if (!projectId.value) return;
    try {
        const res = await deliveryApi.getProjectMyWork(projectId.value);
        myWork.value = res.data;
    } catch (cause) {
        actionError.value = workspaceError(cause);
    }
}

let detailGeneration = 0;

function closeDetail() {
    detailGeneration++;
    selectedKey.value = null;
    detail.value = null;
    devPanel.value = null;
    detailLoading.value = false;
    actionError.value = '';
    actionSuccess.value = '';
}

async function openDetail(key: string) {
    const gen = ++detailGeneration;
    const switchingItems = selectedKey.value !== key;
    selectedKey.value = key;
    if (switchingItems) {
        detail.value = null;
        devPanel.value = null;
    }
    detailLoading.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        const [dRes, devRes] = await Promise.all([
            deliveryApi.getWorkItem(projectId.value, key),
            deliveryApi.getDevelopmentPanel(projectId.value, key).catch(() => null),
        ]);
        if (gen !== detailGeneration || selectedKey.value !== key) return;
        detail.value = dRes.data;
        devPanel.value = devRes?.data ?? null;
        if (devPanel.value && !draftsByItemKey.value[key]?.taskBranchName) {
            getOrCreateItemDraft(key).taskBranchName = devPanel.value.suggestedBranchName;
        }
    } catch (cause) {
        if (gen === detailGeneration) {
            detail.value = null;
            devPanel.value = null;
            actionError.value = workspaceError(cause);
        }
    } finally {
        if (gen === detailGeneration) detailLoading.value = false;
    }
}

async function submitCreate() {
    if (!createForm.value.title.trim() || busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        const criteria = createForm.value.acceptanceCriteriaText
            .split('\n')
            .map(s => s.trim())
            .filter(Boolean);
        const canEff = perms.canManageEstimates.value || perms.canManagePlans.value;
        const canScope = perms.canManagePlanScope.value || perms.canManagePlans.value;
        const canGov = perms.canManageGovernance.value;
        const eff = canEff && createForm.value.estimatedEffort !== '' ? Number(createForm.value.estimatedEffort) : null;
        const dur = canEff && createForm.value.estimatedDurationDays !== '' ? Number(createForm.value.estimatedDurationDays) : null;
        const skills = createForm.value.requiredSkillsText.split(',').map(s => s.trim()).filter(Boolean);
        const res = await deliveryApi.createWorkItem(projectId.value, {
            title: createForm.value.title.trim(),
            description: createForm.value.description.trim(),
            type: createForm.value.type,
            priority: createForm.value.priority,
            workflowMode: canGov ? createForm.value.workflowMode : undefined,
            primaryAssigneeUserId: perms.canAssignWorkItems.value ? (createForm.value.primaryAssigneeUserId || null) : null,
            milestoneId: canScope ? (createForm.value.milestoneId || null) : null,
            sprintId: canScope ? (createForm.value.sprintId || null) : null,
            estimatedEffort: eff && eff > 0 ? eff : null,
            estimatedDurationDays: dur !== null && dur >= 0 ? dur : null,
            requiredSkills: skills.length > 0 ? skills : undefined,
            startDate: canScope ? (createForm.value.startDate || null) : null,
            dueDate: canScope ? (createForm.value.dueDate || null) : null,
            acceptanceCriteria: canGov ? criteria : undefined,
        });
        showCreate.value = false;
        createForm.value = {
            title: '', description: '', type: 'task', priority: 'medium', workflowMode: 'code_review',
            primaryAssigneeUserId: '', milestoneId: '', sprintId: '', estimatedEffort: '', estimatedDurationDays: '', requiredSkillsText: '', startDate: '', dueDate: '', acceptanceCriteriaText: '',
        };
        actionSuccess.value = t('delivery.work.createdSuccess', { key: res.data.workItem.key });
        await loadWorkItems();
        await openDetail(res.data.workItem.key);
    } catch (cause) {
        actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

function canAcceptOrReopen(item: WorkItemSummary): boolean {
    return perms.canAcceptWorkItems.value || (Boolean(authStore.user?.id) && item.acceptanceOwnerUserId === authStore.user?.id);
}

/**
 * Kanban drag/keyboard status transition:
 * - Done ALWAYS uses canonical acceptance (never shown optimistically before server approval).
 * - Cancel requires cancel permission + explicit reason.
 * - Reopen from Done requires acceptance authority + explicit reason via canonical reopen endpoint.
 * - Standard workflow moves apply optimistic UI with immediate rollback on server rejection.
 */
async function transitionItem(item: WorkItemSummary, targetStatus: string, selectEl?: HTMLSelectElement) {
    if (item.status === targetStatus || busy.value) return;
    const prevStatus = item.status;
    actionError.value = '';
    actionSuccess.value = '';

    // 1. Canonical Done acceptance (never optimistically show Done before server accepts)
    if (targetStatus === 'done') {
        if (selectEl) selectEl.value = prevStatus;
        if (!canAcceptOrReopen(item)) {
            actionError.value = t('delivery.work.acceptForbidden');
            return;
        }
        busy.value = true;
        try {
            const idempotencyKey = typeof crypto !== 'undefined' && crypto.randomUUID ? crypto.randomUUID() : `acc-${Date.now()}`;
            const res = await deliveryApi.acceptWorkItem(projectId.value, item.key, {
                expectedVersion: item.version,
                idempotencyKey,
            });
            const idx = items.value.findIndex(x => x.id === item.id);
            if (idx >= 0) items.value[idx] = res.data.workItem;
            if (detail.value?.workItem.id === item.id) detail.value = res.data;
            actionSuccess.value = t('delivery.work.acceptedSuccess', { key: res.data.workItem.key });
        } catch (cause) {
            if (selectEl) selectEl.value = prevStatus;
            actionError.value = workspaceError(cause);
            detailTab.value = 'acceptance';
            void openDetail(item.key);
        } finally {
            busy.value = false;
        }
        return;
    }

    // 2. Canonical reopen when moving out of Done
    if (prevStatus === 'done') {
        if (selectEl) selectEl.value = prevStatus;
        if (!canAcceptOrReopen(item)) {
            actionError.value = t('delivery.work.reopenForbidden');
            return;
        }
        const reason = (window.prompt(t('delivery.work.reopenReasonPrompt')) ?? '').trim();
        if (!reason) return;
        busy.value = true;
        try {
            const idempotencyKey = typeof crypto !== 'undefined' && crypto.randomUUID ? crypto.randomUUID() : `reo-${Date.now()}`;
            const res = await deliveryApi.reopenWorkItem(projectId.value, item.key, {
                notes: reason,
                expectedVersion: item.version,
                idempotencyKey,
            });
            const idx = items.value.findIndex(x => x.id === item.id);
            if (idx >= 0) items.value[idx] = res.data.workItem;
            if (detail.value?.workItem.id === item.id) detail.value = res.data;
            actionSuccess.value = `${item.key} → ${t(`delivery.work.status.${res.data.workItem.status}`)}`;
        } catch (cause) {
            if (selectEl) selectEl.value = prevStatus;
            actionError.value = workspaceError(cause);
        } finally {
            busy.value = false;
        }
        return;
    }

    // 3. Authorized cancellation with mandatory reason
    if (targetStatus === 'cancelled') {
        if (selectEl) selectEl.value = prevStatus;
        if (!perms.canCancelWorkItems.value) {
            actionError.value = t('delivery.work.cancelForbidden');
            return;
        }
        const reason = (window.prompt(t('delivery.work.cancelReasonPrompt')) ?? '').trim();
        if (!reason) return;
        busy.value = true;
        try {
            const res = await deliveryApi.transitionWorkItem(projectId.value, item.key, {
                toStatus: 'cancelled',
                reason,
                expectedVersion: item.version,
            });
            const idx = items.value.findIndex(x => x.id === item.id);
            if (idx >= 0) items.value[idx] = res.data.workItem;
            if (detail.value?.workItem.id === item.id) detail.value = res.data;
            actionSuccess.value = `${item.key} → ${t('delivery.work.status.cancelled')}`;
        } catch (cause) {
            if (selectEl) selectEl.value = prevStatus;
            actionError.value = workspaceError(cause);
        } finally {
            busy.value = false;
        }
        return;
    }

    if (!perms.canTransitionWorkItems.value) {
        if (selectEl) selectEl.value = prevStatus;
        return;
    }

    // 4. Standard optimistic Kanban/keyboard transition with automatic rollback on server rejection
    item.status = targetStatus;
    try {
        const res = await deliveryApi.transitionWorkItem(projectId.value, item.key, {
            toStatus: targetStatus,
            expectedVersion: item.version,
        });
        const idx = items.value.findIndex(x => x.id === item.id);
        if (idx >= 0) items.value[idx] = res.data.workItem;
        if (detail.value?.workItem.id === item.id) detail.value = res.data;
        actionSuccess.value = `${item.key} → ${t(`delivery.work.status.${targetStatus}`)}`;
    } catch (cause) {
        // Rollback immediately and surface exact server rejection reason
        item.status = prevStatus;
        if (selectEl) selectEl.value = prevStatus;
        actionError.value = workspaceError(cause);
    }
}

function onDragStart(key: string) {
    draggingKey.value = key;
}

function onDropColumn(colKey: string) {
    if (!draggingKey.value) return;
    const item = items.value.find(i => i.key === draggingKey.value);
    draggingKey.value = null;
    if (item) void transitionItem(item, colKey);
}

async function addChecklist() {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || !newChecklistTitle.value.trim() || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const title = newChecklistTitle.value.trim();
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.addChecklistItem(projectId.value, targetKey, title, targetVersion);
        if (draftsByItemKey.value[targetKey]) draftsByItemKey.value[targetKey]!.newChecklistTitle = '';
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function toggleChecklist(itemId: string, isCompleted: boolean) {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.updateChecklistItem(projectId.value, targetKey, itemId, {
            isCompleted: !isCompleted,
            expectedVersion: targetVersion,
        });
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function addDependency() {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || !depTargetKey.value.trim() || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const depTarget = depTargetKey.value.trim();
    const relation = depRelationType.value;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.addDependency(projectId.value, targetKey, depTarget, relation);
        if (draftsByItemKey.value[targetKey]) draftsByItemKey.value[targetKey]!.depTargetKey = '';
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function removeDependency(depId: string, relationType?: string) {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const gen = detailGeneration;
    const reason = relationType === 'blocks' ? (window.prompt(t('delivery.work.changeReasonPrompt')) ?? '').trim() : undefined;
    if (relationType === 'blocks' && !reason) return;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.removeDependency(projectId.value, targetKey, depId, {
            reason,
            expectedVersion: targetVersion,
        });
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function logEffort() {
    const amount = Number(effortAmount.value);
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || !Number.isFinite(amount) || amount <= 0 || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const unit = effortUnit.value;
    const notes = effortNotes.value.trim() || undefined;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.logEffort(projectId.value, targetKey, {
            amount,
            unit,
            notes,
        });
        if (draftsByItemKey.value[targetKey]) draftsByItemKey.value[targetKey]!.effortNotes = '';
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function createBranchFromTask() {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || !taskBranchBase.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const baseBranch = taskBranchBase.value;
    const branchName = taskBranchName.value.trim() || undefined;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.createBranchFromTask(projectId.value, targetKey, {
            baseBranch,
            branchName,
        });
        if (draftsByItemKey.value[targetKey]) draftsByItemKey.value[targetKey]!.taskBranchName = '';
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            actionSuccess.value = t('delivery.work.branchCreated', { branch: res.data.name });
            await openDetail(targetKey);
        }
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function promoteGitLink(gl: { targetType: string; branchName?: string | null; commitSha?: string | null; pullRequestId?: string | null }) {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const res = await deliveryApi.addGitLink(projectId.value, targetKey, {
            targetType: gl.targetType,
            branchName: gl.branchName ?? undefined,
            commitSha: gl.commitSha ?? undefined,
            pullRequestId: gl.pullRequestId ?? undefined,
            isDeliveryEvidence: true,
            expectedVersion: targetVersion,
            reason: 'Approved proposed Git artifact as mandatory delivery evidence',
        });
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            detail.value = res.data;
            await openDetail(targetKey);
        }
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function acceptWork() {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const testingEvidence = acceptTestingEvidence.value.trim() || undefined;
    const deliverablesSummary = acceptDeliverables.value.trim() || undefined;
    const notes = acceptNotes.value.trim() || undefined;
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const idempotencyKey = typeof crypto !== 'undefined' && crypto.randomUUID ? crypto.randomUUID() : `acc-${Date.now()}`;
        const res = await deliveryApi.acceptWorkItem(projectId.value, targetKey, {
            testingEvidence,
            deliverablesSummary,
            notes,
            expectedVersion: targetVersion,
            idempotencyKey,
        });
        if (draftsByItemKey.value[targetKey]) {
            draftsByItemKey.value[targetKey]!.acceptTestingEvidence = '';
            draftsByItemKey.value[targetKey]!.acceptDeliverables = '';
            draftsByItemKey.value[targetKey]!.acceptNotes = '';
        }
        if (gen === detailGeneration && selectedKey.value === targetKey) {
            detail.value = res.data;
            actionSuccess.value = t('delivery.work.acceptedSuccess', { key: res.data.workItem.key });
        }
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function rejectWork() {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || !rejectNotes.value.trim() || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const notes = rejectNotes.value.trim();
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const idempotencyKey = typeof crypto !== 'undefined' && crypto.randomUUID ? crypto.randomUUID() : `rej-${Date.now()}`;
        const res = await deliveryApi.rejectWorkItem(projectId.value, targetKey, {
            notes,
            expectedVersion: targetVersion,
            idempotencyKey,
        });
        if (draftsByItemKey.value[targetKey]) draftsByItemKey.value[targetKey]!.rejectNotes = '';
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function reopenWork() {
    if (!detail.value || detail.value.workItem.key !== selectedKey.value || !reopenNotes.value.trim() || busy.value) return;
    const targetKey = detail.value.workItem.key;
    const targetVersion = detail.value.workItem.version;
    const notes = reopenNotes.value.trim();
    const gen = detailGeneration;
    busy.value = true;
    actionError.value = '';
    try {
        const idempotencyKey = typeof crypto !== 'undefined' && crypto.randomUUID ? crypto.randomUUID() : `reo-${Date.now()}`;
        const res = await deliveryApi.reopenWorkItem(projectId.value, targetKey, {
            notes,
            expectedVersion: targetVersion,
            idempotencyKey,
        });
        if (draftsByItemKey.value[targetKey]) draftsByItemKey.value[targetKey]!.reopenNotes = '';
        if (gen === detailGeneration && selectedKey.value === targetKey) detail.value = res.data;
        await loadWorkItems();
    } catch (cause) {
        if (gen === detailGeneration && selectedKey.value === targetKey) actionError.value = workspaceError(cause);
    } finally { busy.value = false; }
}

async function saveCurrentFilter() {
    if (!newFilterName.value.trim()) return;
    try {
        const filterJson = JSON.stringify({
            type: typeFilter.value, priority: priorityFilter.value, assignee: assigneeFilter.value,
            milestone: milestoneFilter.value, blocked: blockedOnly.value, search: search.value,
        });
        const res = await deliveryApi.createSavedFilter(projectId.value, { name: newFilterName.value.trim(), isShared: true, filterJson });
        savedFilters.value.push(res.data);
        newFilterName.value = '';
    } catch (cause) { actionError.value = workspaceError(cause); }
}

function applySavedFilter(f: WorkItemSavedFilter) {
    try {
        const parsed = JSON.parse(f.filterJson);
        typeFilter.value = parsed.type ?? '';
        priorityFilter.value = parsed.priority ?? '';
        assigneeFilter.value = parsed.assignee ?? '';
        milestoneFilter.value = parsed.milestone ?? '';
        blockedOnly.value = Boolean(parsed.blocked);
        search.value = parsed.search ?? '';
        void loadWorkItems();
    } catch { /* ignore */ }
}

useRealtimeSubscription({
    projectId: () => projectId.value,
    eventTypes: ['work_item.updated', 'pull_request.updated'],
    debounceMs: 300,
    onEvent: () => {
        void loadWorkItems();
        if (selectedKey.value) void openDetail(selectedKey.value);
    },
});

watch([typeFilter, priorityFilter, assigneeFilter, milestoneFilter, blockedOnly, needsReassignOnly], () => { void loadWorkItems(1); });
watch(viewMode, (m) => { if (m === 'mywork') void loadMyWork(); });
onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div class="space-y-4">
            <!-- Header -->
            <div class="flex flex-wrap items-center justify-between gap-3">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">
                        {{ projectName }} · {{ t('delivery.work.title') }}
                    </h1>
                    <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.work.subtitle') }}</p>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                    <div class="inline-flex rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5 text-xs">
                        <button type="button" class="rounded px-2.5 py-1" :class="viewMode === 'board' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="viewMode = 'board'">
                            {{ t('delivery.work.boardTab') }}
                        </button>
                        <button type="button" class="rounded px-2.5 py-1" :class="viewMode === 'table' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="viewMode = 'table'">
                            {{ t('delivery.work.tableTab') }}
                        </button>
                        <button type="button" class="rounded px-2.5 py-1" :class="viewMode === 'graph' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="viewMode = 'graph'">
                            {{ t('delivery.cpm.tabLabel') }}
                        </button>
                        <button type="button" class="rounded px-2.5 py-1" :class="viewMode === 'mywork' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="viewMode = 'mywork'">
                            {{ t('delivery.work.myWorkTab') }}
                        </button>
                    </div>
                    <button v-if="perms.canCreateWorkItems.value" type="button" class="gf-btn-primary text-xs" @click="showCreate = !showCreate">
                        <i class="bi bi-plus-lg" aria-hidden="true" />
                        <span>{{ t('delivery.work.newWorkItem') }}</span>
                    </button>
                </div>
            </div>

            <p v-if="actionError" role="alert" class="rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3.5 py-2 text-xs text-[var(--gf-danger)]">
                {{ actionError }}
            </p>
            <p v-if="actionSuccess" role="status" class="rounded-md border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-3.5 py-2 text-xs text-[var(--gf-success)]">
                {{ actionSuccess }}
            </p>

            <!-- Create Work Item Inline Panel -->
            <section v-if="showCreate" class="workspace-panel space-y-3">
                <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('delivery.work.createHeading') }}</h2>
                <div class="grid gap-3 md:grid-cols-3">
                    <label class="text-xs text-[var(--gf-text-secondary)] md:col-span-2">
                        {{ t('delivery.work.fieldTitle') }}
                        <input v-model="createForm.title" type="text" class="workspace-input mt-1 text-xs" />
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldType') }}
                        <select v-model="createForm.type" class="workspace-input mt-1 text-xs">
                            <option v-for="wt in workItemTypes" :key="wt" :value="wt">{{ t(`delivery.work.types.${wt}`) }}</option>
                        </select>
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldPriority') }}
                        <select v-model="createForm.priority" class="workspace-input mt-1 text-xs">
                            <option value="low">low</option>
                            <option value="medium">medium</option>
                            <option value="high">high</option>
                            <option value="critical">critical</option>
                        </select>
                    </label>
                    <label v-if="perms.canManageGovernance.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldWorkflow') }}
                        <select v-model="createForm.workflowMode" class="workspace-input mt-1 text-xs">
                            <option value="code_review">{{ t('delivery.work.workflowCodeReview') }}</option>
                            <option value="lightweight">{{ t('delivery.work.workflowLightweight') }}</option>
                        </select>
                    </label>
                    <label v-if="perms.canManageEstimates.value || perms.canManagePlans.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldEffort') }}
                        <input v-model="createForm.estimatedEffort" type="number" min="0" step="0.5" class="workspace-input mt-1 text-xs" />
                    </label>
                    <label v-if="perms.canManageEstimates.value || perms.canManagePlans.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldDurationDays') }}
                        <input v-model="createForm.estimatedDurationDays" type="number" min="0" step="0.5" class="workspace-input mt-1 text-xs" placeholder="e.g. 3" />
                    </label>
                    <label class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldRequiredSkills') }}
                        <input v-model="createForm.requiredSkillsText" type="text" class="workspace-input mt-1 text-xs" placeholder="gdscript, shaders, ui" />
                    </label>
                    <label v-if="perms.canAssignWorkItems.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldAssignee') }}
                        <select v-model="createForm.primaryAssigneeUserId" class="workspace-input mt-1 text-xs">
                            <option value="">—</option>
                            <option v-for="m in members" :key="m.userId" :value="m.userId">{{ m.displayName }}</option>
                        </select>
                    </label>
                    <label v-if="perms.canManagePlanScope.value || perms.canManagePlans.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldMilestone') }}
                        <select v-model="createForm.milestoneId" class="workspace-input mt-1 text-xs">
                            <option value="">—</option>
                            <option v-for="ms in milestones" :key="ms.id" :value="ms.id">{{ ms.title }}</option>
                        </select>
                    </label>
                    <label v-if="perms.canManagePlanScope.value || perms.canManagePlans.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldDueDate') }}
                        <input v-model="createForm.dueDate" type="date" class="workspace-input mt-1 text-xs" />
                    </label>
                </div>
                <div class="grid gap-3 md:grid-cols-2">
                    <label class="text-xs text-[var(--gf-text-secondary)]" :class="!perms.canManageGovernance.value ? 'md:col-span-2' : ''">
                        {{ t('delivery.work.fieldDescription') }}
                        <textarea v-model="createForm.description" rows="2" class="workspace-input mt-1 text-xs" />
                    </label>
                    <label v-if="perms.canManageGovernance.value" class="text-xs text-[var(--gf-text-secondary)]">
                        {{ t('delivery.work.fieldAcceptanceCriteria') }}
                        <textarea v-model="createForm.acceptanceCriteriaText" rows="2" class="workspace-input mt-1 text-xs" :placeholder="t('delivery.work.onePerLine')" />
                    </label>
                </div>
                <div class="flex justify-end gap-2">
                    <button type="button" class="workspace-button text-xs" @click="showCreate = false">{{ t('common.actions.cancel') }}</button>
                    <button type="button" class="gf-btn-primary text-xs" :disabled="busy || !createForm.title.trim()" @click="submitCreate">{{ t('delivery.work.createBtn') }}</button>
                </div>
            </section>

            <!-- Filter Bar -->
            <div v-if="viewMode !== 'mywork'" class="workspace-panel !p-3">
                <div class="flex flex-wrap items-center gap-2 text-xs">
                    <input v-model="search" type="search" class="workspace-input !mt-0 w-48 text-xs" :placeholder="t('delivery.work.searchPlaceholder')" @keyup.enter="loadWorkItems(1)" />
                    <select v-model="typeFilter" class="workspace-input !mt-0 w-36 text-xs">
                        <option value="">{{ t('delivery.work.allTypes') }}</option>
                        <option v-for="wt in workItemTypes" :key="wt" :value="wt">{{ t(`delivery.work.types.${wt}`) }}</option>
                    </select>
                    <select v-model="priorityFilter" class="workspace-input !mt-0 w-32 text-xs">
                        <option value="">{{ t('delivery.work.allPriorities') }}</option>
                        <option value="critical">critical</option>
                        <option value="high">high</option>
                        <option value="medium">medium</option>
                        <option value="low">low</option>
                    </select>
                    <select v-model="assigneeFilter" class="workspace-input !mt-0 w-40 text-xs">
                        <option value="">{{ t('delivery.work.allAssignees') }}</option>
                        <option v-for="m in members" :key="m.userId" :value="m.userId">{{ m.displayName }}</option>
                    </select>
                    <select v-model="milestoneFilter" class="workspace-input !mt-0 w-40 text-xs">
                        <option value="">{{ t('delivery.work.allMilestones') }}</option>
                        <option v-for="ms in milestones" :key="ms.id" :value="ms.id">{{ ms.title }}</option>
                    </select>
                    <label class="inline-flex items-center gap-1.5 text-xs text-[var(--gf-text-secondary)]">
                        <input v-model="blockedOnly" type="checkbox" /> {{ t('delivery.work.blockedOnly') }}
                    </label>
                    <label class="inline-flex items-center gap-1.5 text-xs text-[var(--gf-text-secondary)]">
                        <input v-model="needsReassignOnly" type="checkbox" /> {{ t('delivery.work.needsReassignment') }}
                    </label>
                    <div class="ml-auto flex items-center gap-1.5">
                        <input v-model="newFilterName" type="text" class="workspace-input !mt-0 w-32 text-xs" :placeholder="t('delivery.work.saveFilterName')" />
                        <button type="button" class="workspace-button !py-1 text-xs" :disabled="!newFilterName.trim()" @click="saveCurrentFilter">{{ t('common.actions.save') }}</button>
                    </div>
                </div>
                <div v-if="savedFilters.length" class="mt-2 flex flex-wrap items-center gap-1.5">
                    <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.work.savedFilters') }}:</span>
                    <button
                        v-for="sf in savedFilters"
                        :key="sf.id"
                        type="button"
                        class="rounded border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-0.5 text-[11px] text-[var(--gf-text-secondary)] hover:border-[var(--gf-brand)]"
                        @click="applySavedFilter(sf)"
                    >
                        {{ sf.name }}
                    </button>
                </div>
            </div>

            <!-- Load Error Banner (distinct from empty list) -->
            <div v-if="listError && viewMode !== 'mywork' && viewMode !== 'graph'" role="alert" class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3.5 py-2 text-xs text-[var(--gf-danger)]">
                <span>{{ listError || t('delivery.work.loadFailed') }}</span>
                <button type="button" class="workspace-button !py-1 text-xs" @click="loadWorkItems(page)">{{ t('common.actions.retry') }}</button>
            </div>

            <!-- KANBAN BOARD -->
            <div v-if="viewMode === 'board'" class="flex gap-3 overflow-x-auto pb-2">
                <section
                    v-for="col in kanbanColumns"
                    :key="col.key"
                    class="flex w-72 shrink-0 flex-col rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5"
                    @dragover.prevent
                    @drop="onDropColumn(col.key)"
                >
                    <header class="mb-2 flex items-center justify-between px-1">
                        <h2 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-secondary)]">{{ t(col.labelKey) }}</h2>
                        <GfBadge tone="neutral">{{ itemsInColumn(col.key).length }}</GfBadge>
                    </header>
                    <div class="space-y-2">
                        <article
                            v-for="wi in itemsInColumn(col.key)"
                            :key="wi.id"
                            role="button"
                            tabindex="0"
                            draggable="true"
                            class="cursor-pointer rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] p-2.5 shadow-[var(--gf-shadow-xs)] transition hover:border-[var(--gf-brand)]/60 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]"
                            @dragstart="onDragStart(wi.key)"
                            @click="openDetail(wi.key)"
                            @keydown.enter.prevent="openDetail(wi.key)"
                            @keydown.space.prevent="openDetail(wi.key)"
                        >
                            <div class="flex items-center justify-between gap-1.5">
                                <span class="font-mono text-[11px] font-bold text-[var(--gf-brand)]">{{ wi.key }}</span>
                                <div class="flex items-center gap-1">
                                    <GfBadge :tone="priorityTone(wi.priority)">{{ wi.priority }}</GfBadge>
                                    <GfBadge v-if="wi.isBlocked" tone="danger">{{ t('delivery.work.blocked') }}</GfBadge>
                                    <GfBadge v-if="wi.needsReassignment" tone="warning">{{ t('delivery.work.reassign') }}</GfBadge>
                                </div>
                            </div>
                            <p class="mt-1 text-xs font-medium text-[var(--gf-text)]">{{ wi.title }}</p>
                            <div class="mt-2 flex flex-wrap items-center justify-between gap-1 text-[11px] text-[var(--gf-text-muted)]">
                                <span>{{ wi.primaryAssigneeDisplayName || t('delivery.work.unassigned') }}</span>
                                <span v-if="wi.estimatedEffort != null" class="font-mono">{{ wi.estimatedEffort }} {{ wi.estimationUnit }}</span>
                            </div>
                            <div v-if="wi.milestoneTitle || wi.dueDate || wi.checklistTotal > 0 || (wi.subtaskCount ?? 0) > 0 || wi.linkedPrStatus" class="mt-1.5 flex flex-wrap items-center justify-between gap-1 text-[10px] text-[var(--gf-text-muted)]">
                                <span class="truncate">{{ wi.milestoneTitle }}</span>
                                <div class="flex items-center gap-1.5 font-mono">
                                    <span v-if="wi.checklistTotal > 0">✓{{ wi.checklistCompleted }}/{{ wi.checklistTotal }}</span>
                                    <span v-if="(wi.subtaskCount ?? 0) > 0">↳{{ wi.subtaskCompletedCount ?? 0 }}/{{ wi.subtaskCount }}</span>
                                    <GfBadge v-if="wi.linkedPrStatus" :tone="wi.linkedPrStatus === 'merged' ? 'success' : 'brand'">PR {{ wi.linkedPrStatus }}</GfBadge>
                                    <span v-if="wi.dueDate" :class="wi.deadlineBucket === 'overdue' ? 'font-bold text-[var(--gf-danger)]' : ''">{{ wi.dueDate }}</span>
                                </div>
                            </div>
                            <!-- Accessible keyboard alternative to drag-and-drop -->
                            <div v-if="perms.canTransitionWorkItems.value || canAcceptOrReopen(wi) || perms.canCancelWorkItems.value" class="mt-2 flex items-center gap-1 border-t border-[var(--gf-border)]/60 pt-1.5" @click.stop @keydown.stop>
                                <select
                                    :aria-label="`${t('delivery.work.moveStatus')} ${wi.key}`"
                                    class="workspace-input !mt-0 !py-0.5 text-[11px] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--gf-brand)]"
                                    :value="wi.status"
                                    @change="transitionItem(wi, ($event.target as HTMLSelectElement).value, $event.target as HTMLSelectElement)"
                                >
                                    <option v-for="c in kanbanColumns" :key="c.key" :value="c.key" :disabled="c.key === 'done' && !canAcceptOrReopen(wi)">{{ t(c.labelKey) }}</option>
                                    <option v-if="perms.canCancelWorkItems.value || wi.status === 'cancelled'" value="cancelled">{{ t('delivery.work.status.cancelled') }}</option>
                                </select>
                            </div>
                        </article>
                    </div>
                </section>
            </div>

            <!-- TABLE VIEW (with Group-By & Authorized Bulk Assign) -->
            <section v-else-if="viewMode === 'table'" class="workspace-panel space-y-3 overflow-x-auto">
                <div class="flex flex-wrap items-center justify-between gap-2 text-xs">
                    <div class="flex items-center gap-2">
                        <span class="text-[var(--gf-text-muted)]">{{ t('delivery.work.groupBy') }}:</span>
                        <select v-model="tableGroupBy" class="workspace-input !mt-0 w-36 text-xs">
                            <option value="none">{{ t('delivery.work.groupNone') }}</option>
                            <option value="assignee">{{ t('delivery.work.fieldAssignee') }}</option>
                            <option value="milestone">{{ t('delivery.work.fieldMilestone') }}</option>
                            <option value="priority">{{ t('delivery.work.fieldPriority') }}</option>
                        </select>
                    </div>
                    <div v-if="perms.canAssignWorkItems.value && selectedBulkKeys.length > 0" class="flex flex-wrap items-center gap-2">
                        <span class="font-mono text-[11px] text-[var(--gf-brand)]">{{ selectedBulkKeys.length }} {{ t('delivery.work.selected') }}</span>
                        <select v-model="bulkAssigneeId" class="workspace-input !mt-0 w-40 text-xs">
                            <option value="">{{ t('delivery.work.unassigned') }}</option>
                            <option v-for="m in members" :key="m.userId" :value="m.userId">{{ m.displayName }}</option>
                        </select>
                        <button type="button" class="gf-btn-primary !py-1 text-xs" :disabled="busy" @click="runBulkAssign">
                            {{ t('delivery.work.bulkAssignBtn') }}
                        </button>
                    </div>
                </div>
                <table class="w-full text-left text-xs">
                    <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                        <tr>
                            <th v-if="perms.canAssignWorkItems.value" class="w-8 pb-2 pr-2" />
                            <th class="pb-2 pr-3">Key</th>
                            <th class="pb-2 pr-3">{{ t('delivery.work.fieldTitle') }}</th>
                            <th class="pb-2 pr-3">{{ t('delivery.work.fieldType') }}</th>
                            <th class="pb-2 pr-3">{{ t('common.status.status') }}</th>
                            <th class="pb-2 pr-3">{{ t('delivery.work.fieldPriority') }}</th>
                            <th class="pb-2 pr-3">{{ t('delivery.work.fieldAssignee') }}</th>
                            <th class="pb-2 pr-3">{{ t('delivery.work.fieldMilestone') }}</th>
                            <th class="pb-2 pr-3">{{ t('delivery.work.fieldEffort') }}</th>
                            <th class="pb-2">{{ t('delivery.work.fieldDueDate') }}</th>
                        </tr>
                    </thead>
                    <tbody v-for="grp in groupedTableItems" :key="grp.label || 'all'" class="divide-y divide-[var(--gf-border)]">
                        <tr v-if="grp.label" class="bg-[var(--gf-canvas)]">
                            <td :colspan="perms.canAssignWorkItems.value ? 10 : 9" class="px-2 py-1.5 text-[11px] font-semibold uppercase tracking-wide text-[var(--gf-text-secondary)]">
                                {{ grp.label }} ({{ grp.rows.length }})
                            </td>
                        </tr>
                        <tr
                            v-for="wi in grp.rows"
                            :key="wi.id"
                            tabindex="0"
                            class="cursor-pointer hover:bg-[var(--gf-canvas)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-[var(--gf-brand)]"
                            @click="openDetail(wi.key)"
                            @keydown.enter.prevent="openDetail(wi.key)"
                        >
                            <td v-if="perms.canAssignWorkItems.value" class="py-2.5 pr-2" @click.stop>
                                <input v-model="selectedBulkKeys" type="checkbox" :value="wi.key" />
                            </td>
                            <td class="py-2.5 pr-3 font-mono font-semibold text-[var(--gf-brand)]">{{ wi.key }}</td>
                            <td class="py-2.5 pr-3 font-medium text-[var(--gf-text)]">
                                {{ wi.title }}
                                <GfBadge v-if="wi.isBlocked" tone="danger" class="ml-1">{{ t('delivery.work.blocked') }}</GfBadge>
                            </td>
                            <td class="py-2.5 pr-3">{{ t(`delivery.work.types.${wi.type}`) }}</td>
                            <td class="py-2.5 pr-3"><GfBadge tone="neutral">{{ t(`delivery.work.status.${wi.status}`) }}</GfBadge></td>
                            <td class="py-2.5 pr-3"><GfBadge :tone="priorityTone(wi.priority)">{{ wi.priority }}</GfBadge></td>
                            <td class="py-2.5 pr-3">{{ wi.primaryAssigneeDisplayName || '—' }}</td>
                            <td class="py-2.5 pr-3">{{ wi.milestoneTitle || '—' }}</td>
                            <td class="py-2.5 pr-3 font-mono">{{ wi.estimatedEffort ?? '—' }}</td>
                            <td class="py-2.5 font-mono">{{ wi.dueDate || '—' }}</td>
                        </tr>
                    </tbody>
                </table>
            </section>

            <!-- Bounded Pagination Bar (100/page using API totalCount) -->
            <div v-if="(viewMode === 'board' || viewMode === 'table') && totalCount > WORK_ITEMS_PAGE_SIZE" class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2 text-xs">
                <span class="text-[var(--gf-text-muted)]">
                    {{ t('delivery.work.paginationSummary', { page, totalPages, total: totalCount }) }}
                </span>
                <div class="flex items-center gap-1.5">
                    <button type="button" class="workspace-button !py-1 text-xs" :disabled="page <= 1" @click="loadWorkItems(page - 1)">
                        {{ t('common.actions.previous') }}
                    </button>
                    <button type="button" class="workspace-button !py-1 text-xs" :disabled="page >= totalPages" @click="loadWorkItems(page + 1)">
                        {{ t('common.actions.next') }}
                    </button>
                </div>
            </div>

            <!-- DEPENDENCY GRAPH & CPM TAB -->
            <section v-else-if="viewMode === 'graph'" class="workspace-panel">
                <TaskDependencyGraphPanel :project-id="projectId" @select-item="openDetail" />
            </section>

            <!-- PROJECT MY WORK VIEW -->
            <div v-else-if="viewMode === 'mywork' && myWork" class="grid gap-4 md:grid-cols-2">
                <section class="workspace-panel">
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('delivery.myWork.assigned') }} ({{ myWork.assignedWork.length }})</h2>
                    <ul class="mt-3 space-y-2 text-xs">
                        <li v-for="entry in myWork.assignedWork" :key="entry.workItem.id" class="cursor-pointer rounded bg-[var(--gf-canvas)] p-2.5 hover:border-[var(--gf-brand)]" @click="openDetail(entry.workItem.key)">
                            <span class="font-mono font-bold text-[var(--gf-brand)]">{{ entry.workItem.key }}</span> · {{ entry.workItem.title }}
                        </li>
                    </ul>
                </section>
                <section class="workspace-panel">
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('delivery.myWork.actionRequired') }} ({{ myWork.actionRequired.length + myWork.requestedReviews.length }})</h2>
                    <ul class="mt-3 space-y-2 text-xs">
                        <li v-for="entry in myWork.actionRequired" :key="entry.workItem.id" class="cursor-pointer rounded bg-[var(--gf-canvas)] p-2.5" @click="openDetail(entry.workItem.key)">
                            <GfBadge tone="warning" class="mr-1.5">{{ entry.actionReason }}</GfBadge>
                            <span class="font-mono font-bold">{{ entry.workItem.key }}</span> · {{ entry.workItem.title }}
                        </li>
                        <li v-for="rev in myWork.requestedReviews" :key="rev.pullRequest.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <router-link class="text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectPullRequests', params: { organizationId: orgId, projectId }, query: { pr: rev.pullRequest.id } }">
                                PR #{{ rev.pullRequest.number }} · {{ rev.pullRequest.title }}
                            </router-link>
                        </li>
                    </ul>
                </section>
            </div>

            <!-- WORK ITEM DETAIL PANEL -->
            <section v-if="detail" class="workspace-panel space-y-4 border-[var(--gf-brand)]/40">
                <header class="flex flex-wrap items-start justify-between gap-3 border-b border-[var(--gf-border)] pb-3">
                    <div>
                        <div class="flex flex-wrap items-center gap-2">
                            <span class="font-mono text-sm font-bold text-[var(--gf-brand)]">{{ detail.workItem.key }}</span>
                            <GfBadge tone="neutral">{{ t(`delivery.work.types.${detail.workItem.type}`) }}</GfBadge>
                            <GfBadge tone="brand">{{ t(`delivery.work.status.${detail.workItem.status}`) }}</GfBadge>
                            <GfBadge :tone="priorityTone(detail.workItem.priority)">{{ detail.workItem.priority }}</GfBadge>
                            <GfBadge v-if="detail.workItem.isBlocked" tone="danger">{{ detail.workItem.blockedReason }}</GfBadge>
                        </div>
                        <h2 class="mt-1 text-lg font-bold text-[var(--gf-text)]">{{ detail.workItem.title }}</h2>
                    </div>
                    <button type="button" class="workspace-button text-xs" @click="closeDetail">
                        {{ t('common.actions.close') }}
                    </button>
                </header>

                <!-- Detail Tabs -->
                <div class="flex flex-wrap gap-2 border-b border-[var(--gf-border)] pb-2 text-xs">
                    <button type="button" class="rounded px-2.5 py-1" :class="detailTab === 'overview' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="detailTab = 'overview'">
                        {{ t('delivery.work.tabOverview') }}
                    </button>
                    <button type="button" class="rounded px-2.5 py-1" :class="detailTab === 'development' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="detailTab = 'development'">
                        {{ t('delivery.work.tabDevelopment') }} ({{ detail.gitLinks.length }})
                    </button>
                    <button type="button" class="rounded px-2.5 py-1" :class="detailTab === 'acceptance' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="detailTab = 'acceptance'">
                        {{ t('delivery.work.tabAcceptance') }}
                    </button>
                    <button type="button" class="rounded px-2.5 py-1" :class="detailTab === 'discussions' ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="detailTab = 'discussions'">
                        {{ t('delivery.discussions.heading') }} ({{ detail.discussions.length }})
                    </button>
                </div>

                <!-- OVERVIEW TAB -->
                <div v-if="detailTab === 'overview'" class="grid gap-4 lg:grid-cols-3">
                    <div class="space-y-4 lg:col-span-2">
                        <div>
                            <h3 class="text-xs font-semibold uppercase text-[var(--gf-text-muted)]">{{ t('delivery.work.fieldDescription') }}</h3>
                            <p class="mt-1 whitespace-pre-wrap text-xs text-[var(--gf-text)]">{{ detail.description || '—' }}</p>
                        </div>

                        <!-- Acceptance Criteria -->
                        <div v-if="detail.acceptanceCriteria.length">
                            <h3 class="text-xs font-semibold uppercase text-[var(--gf-text-muted)]">{{ t('delivery.work.fieldAcceptanceCriteria') }}</h3>
                            <ul class="mt-1.5 list-disc space-y-1 pl-4 text-xs text-[var(--gf-text)]">
                                <li v-for="(ac, idx) in detail.acceptanceCriteria" :key="idx">{{ ac }}</li>
                            </ul>
                        </div>

                        <!-- Checklist -->
                        <div>
                            <h3 class="text-xs font-semibold uppercase text-[var(--gf-text-muted)]">{{ t('delivery.work.checklist') }} ({{ detail.workItem.checklistCompleted }}/{{ detail.workItem.checklistTotal }})</h3>
                            <ul class="mt-2 space-y-1.5 text-xs">
                                <li v-for="c in detail.checklist" :key="c.id" class="flex items-center gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                    <input type="checkbox" :checked="c.isCompleted" :disabled="!perms.canUpdateWorkItems.value" @change="toggleChecklist(c.id, c.isCompleted)" />
                                    <span :class="c.isCompleted ? 'line-through text-[var(--gf-text-muted)]' : 'text-[var(--gf-text)]'">{{ c.title }}</span>
                                </li>
                            </ul>
                            <div v-if="perms.canUpdateWorkItems.value" class="mt-2 flex gap-2">
                                <input v-model="newChecklistTitle" type="text" class="workspace-input !mt-0 flex-1 text-xs" :placeholder="t('delivery.work.addChecklistPlaceholder')" @keyup.enter="addChecklist" />
                                <button type="button" class="workspace-button !py-1 text-xs" @click="addChecklist">{{ t('common.actions.add') }}</button>
                            </div>
                        </div>

                        <!-- Dependencies -->
                        <div>
                            <h3 class="text-xs font-semibold uppercase text-[var(--gf-text-muted)]">{{ t('delivery.work.dependencies') }}</h3>
                            <ul class="mt-2 space-y-1.5 text-xs">
                                <li v-for="dep in detail.dependencies" :key="dep.id" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                    <span>
                                        <GfBadge tone="neutral" class="mr-1.5">{{ dep.relationType }}</GfBadge>
                                        <button type="button" class="font-mono font-semibold text-[var(--gf-brand)] hover:underline" @click="openDetail(dep.otherWorkItemKey)">{{ dep.otherWorkItemKey }}</button>
                                        · {{ dep.otherWorkItemTitle }} ({{ dep.otherWorkItemStatus }})
                                    </span>
                                    <button v-if="dep.relationType === 'blocks' ? (perms.canManageGovernance.value || perms.canManagePlanScope.value || perms.canManagePlans.value) : perms.canUpdateWorkItems.value" type="button" class="text-[var(--gf-danger)] hover:underline" @click="removeDependency(dep.id, dep.relationType)">×</button>
                                </li>
                            </ul>
                            <div v-if="perms.canUpdateWorkItems.value" class="mt-2 flex flex-wrap gap-2">
                                <select v-model="depRelationType" class="workspace-input !mt-0 w-36 text-xs">
                                    <option value="blocks">blocks</option>
                                    <option value="relates_to">relates_to</option>
                                    <option value="duplicates">duplicates</option>
                                </select>
                                <input v-model="depTargetKey" type="text" class="workspace-input !mt-0 flex-1 font-mono text-xs" placeholder="GF-002" />
                                <button type="button" class="workspace-button !py-1 text-xs" @click="addDependency">{{ t('common.actions.add') }}</button>
                            </div>
                        </div>
                    </div>

                    <!-- Sidebar Metadata & Effort -->
                    <div class="space-y-3 rounded-lg bg-[var(--gf-canvas)] p-3 text-xs">
                        <dl class="space-y-2">
                            <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ t('delivery.work.fieldAssignee') }}</dt><dd>{{ detail.workItem.primaryAssigneeDisplayName || '—' }}</dd></div>
                            <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ t('delivery.work.fieldMilestone') }}</dt><dd>{{ detail.workItem.milestoneTitle || '—' }}</dd></div>
                            <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ t('delivery.work.fieldEffort') }}</dt><dd class="font-mono">{{ detail.workItem.estimatedEffort ?? '—' }} {{ detail.workItem.estimationUnit }}</dd></div>
                            <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ t('delivery.work.actualEffort') }}</dt><dd class="font-mono">{{ detail.totalActualEffort }}</dd></div>
                            <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ t('delivery.work.fieldDueDate') }}</dt><dd class="font-mono">{{ detail.workItem.dueDate || '—' }}</dd></div>
                        </dl>

                        <div v-if="perms.canUpdateWorkItems.value" class="space-y-1.5 border-t border-[var(--gf-border)] pt-2">
                            <h4 class="font-semibold text-[var(--gf-text-secondary)]">{{ t('delivery.work.logEffort') }}</h4>
                            <div class="flex gap-1.5">
                                <input v-model="effortAmount" type="number" step="0.5" min="0.5" class="workspace-input !mt-0 w-20 text-xs" />
                                <select v-model="effortUnit" class="workspace-input !mt-0 w-24 text-xs">
                                    <option value="hours">hours</option>
                                    <option value="points">points</option>
                                    <option value="days">days</option>
                                </select>
                            </div>
                            <input v-model="effortNotes" type="text" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.work.effortNotes')" />
                            <button type="button" class="workspace-button w-full !py-1 text-xs" @click="logEffort">{{ t('delivery.work.logEffortBtn') }}</button>
                        </div>

                        <div class="border-t border-[var(--gf-border)] pt-2">
                            <h4 class="font-semibold text-[var(--gf-text-secondary)]">{{ t('delivery.work.statusHistory') }}</h4>
                            <ul class="mt-1.5 space-y-1 text-[11px] text-[var(--gf-text-muted)]">
                                <li v-for="h in detail.statusHistory.slice(0, 8)" :key="h.id">
                                    {{ h.fromStatus }} → <strong>{{ h.toStatus }}</strong> · {{ h.actorDisplayName }} · {{ formatLocaleDate(h.createdAt) }}
                                </li>
                            </ul>
                        </div>
                    </div>

                    <div v-if="perms.canReadWorkload.value || perms.canAssignWorkItems.value || perms.canSelectReviewer.value" class="lg:col-span-3">
                        <AssignmentRecommendationPanel
                            :project-id="projectId"
                            :work-item-key="detail.workItem.key"
                            :can-assign="perms.canAssignWorkItems.value"
                            :can-select-reviewer="perms.canSelectReviewer.value"
                            :busy="busy"
                            @assign="assignRecommended"
                            @select-reviewer="selectRecommendedReviewer"
                        />
                    </div>
                </div>

                <!-- DEVELOPMENT PANEL TAB -->
                <div v-else-if="detailTab === 'development'" class="space-y-4 text-xs">
                    <div v-if="devPanel?.canCreateHostedBranch" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                        <h3 class="font-semibold text-[var(--gf-text)]">{{ t('delivery.work.createBranchHeading') }}</h3>
                        <div class="mt-2 flex flex-wrap items-end gap-2">
                            <label class="text-xs text-[var(--gf-text-secondary)]">
                                {{ t('delivery.work.baseBranch') }}
                                <select v-model="taskBranchBase" class="workspace-input mt-1 w-44 font-mono text-xs">
                                    <option v-for="b in branches" :key="b.name" :value="b.name">{{ b.name }}</option>
                                </select>
                            </label>
                            <label class="min-w-56 flex-1 text-xs text-[var(--gf-text-secondary)]">
                                {{ t('delivery.work.newBranchName') }}
                                <input v-model="taskBranchName" type="text" class="workspace-input mt-1 font-mono text-xs" />
                            </label>
                            <button type="button" class="gf-btn-primary text-xs" :disabled="busy" @click="createBranchFromTask">
                                <i class="bi bi-git" aria-hidden="true" /> {{ t('delivery.work.createBranchBtn') }}
                            </button>
                        </div>
                    </div>

                    <div class="grid gap-4 md:grid-cols-2">
                        <div class="rounded-lg bg-[var(--gf-canvas)] p-3">
                            <h3 class="font-semibold">{{ t('delivery.work.linkedGit') }}</h3>
                            <ul class="mt-2 space-y-1.5">
                                <li v-for="gl in detail.gitLinks" :key="gl.id" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-surface)] p-2">
                                    <div class="flex flex-wrap items-center gap-1.5">
                                        <GfBadge tone="neutral">{{ gl.targetType }}</GfBadge>
                                        <GfBadge :tone="gl.isDeliveryEvidence ? 'success' : 'warning'">{{ gl.isDeliveryEvidence ? 'required' : 'proposed' }}</GfBadge>
                                        <span class="font-mono">{{ gl.pullRequestNumber ? `PR #${gl.pullRequestNumber}` : gl.branchName || gl.commitSha?.slice(0, 8) }}</span>
                                        <span class="text-[10px] text-[var(--gf-text-muted)]">({{ gl.linkMethod }})</span>
                                    </div>
                                    <div class="flex items-center gap-2">
                                        <button
                                            v-if="gl.targetType === 'pull_request' && !gl.isDeliveryEvidence && (perms.canManageGovernance.value || perms.canAcceptWorkItems.value) && detail.workItem.status !== 'done' && detail.workItem.status !== 'cancelled'"
                                            type="button"
                                            class="workspace-button !px-2 !py-0.5 text-[11px]"
                                            :disabled="busy"
                                            @click="promoteGitLink(gl)"
                                        >
                                            Approve evidence
                                        </button>
                                        <router-link v-if="gl.pullRequestId" class="text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectPullRequests', params: { organizationId: orgId, projectId }, query: { pr: gl.pullRequestId } }">
                                            {{ t('common.actions.open') }}
                                        </router-link>
                                        <router-link v-else-if="gl.branchName || gl.commitSha" class="text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectRepository', params: { organizationId: orgId, projectId }, query: gl.commitSha ? { commit: gl.commitSha } : { branch: gl.branchName } }">
                                            {{ t('common.actions.open') }}
                                        </router-link>
                                    </div>
                                </li>
                                <li v-if="detail.gitLinks.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                            </ul>
                        </div>
                        <div class="rounded-lg bg-[var(--gf-canvas)] p-3">
                            <h3 class="font-semibold">{{ t('delivery.work.linkedFindings') }}</h3>
                            <ul class="mt-2 space-y-1.5">
                                <li v-for="fl in detail.findingLinks" :key="fl.id" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-surface)] p-2">
                                    <span class="font-mono">{{ fl.ruleCode || fl.stableFindingKey }} ({{ fl.findingStatus || '—' }})</span>
                                    <router-link class="text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectFindings', params: { organizationId: orgId, projectId }, query: { finding: fl.stableFindingKey } }">
                                        {{ t('common.actions.open') }}
                                    </router-link>
                                </li>
                                <li v-if="detail.findingLinks.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                            </ul>
                        </div>
                    </div>
                </div>

                <!-- ACCEPTANCE WORKFLOW TAB -->
                <div v-else-if="detailTab === 'acceptance'" class="space-y-4 text-xs">
                    <div class="rounded-lg bg-[var(--gf-canvas)] p-3">
                        <h3 class="font-semibold text-[var(--gf-text)]">{{ t('delivery.work.acceptanceGates') }}</h3>
                        <ul class="mt-2 space-y-1.5">
                            <li v-for="g in detail.acceptanceGates" :key="g.gate" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-surface)] px-3 py-2">
                                <div>
                                    <span class="font-semibold">{{ localizeGateName(g.gate, t, te) }}</span>
                                    <span v-if="g.required" class="ml-1.5 text-[10px] font-medium text-[var(--gf-danger)]">{{ t('delivery.work.requiredLabel') }}</span>
                                    <p class="text-[11px] text-[var(--gf-text-muted)]">{{ localizeGateReason(g.gate, g.detail, g.satisfied, locale, t) }}</p>
                                </div>
                                <GfBadge :tone="g.satisfied ? 'success' : g.required ? 'danger' : 'neutral'">
                                    {{ g.satisfied ? t('delivery.pr.passed') : t('delivery.pr.blocked') }}
                                </GfBadge>
                            </li>
                        </ul>
                    </div>

                    <div v-if="perms.canAcceptWorkItems.value || detail.workItem.acceptanceOwnerUserId === authStore.user?.id" class="grid gap-3 md:grid-cols-2">
                        <div class="space-y-2 rounded-lg border border-[var(--gf-success)]/40 bg-[var(--gf-canvas)] p-3">
                            <h4 class="font-semibold text-[var(--gf-success)]">{{ t('delivery.work.acceptAction') }}</h4>
                            <input v-model="acceptTestingEvidence" type="text" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.work.testingEvidencePlaceholder')" />
                            <input v-model="acceptDeliverables" type="text" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.work.deliverablesPlaceholder')" />
                            <textarea v-model="acceptNotes" rows="2" class="workspace-input !mt-0 text-xs" :placeholder="t('delivery.work.acceptanceNotesPlaceholder')" />
                            <button type="button" class="gf-btn-primary text-xs" :disabled="busy" @click="acceptWork">{{ t('delivery.work.acceptBtn') }}</button>
                        </div>
                        <div class="space-y-2 rounded-lg border border-[var(--gf-warning)]/40 bg-[var(--gf-canvas)] p-3">
                            <h4 class="font-semibold text-[var(--gf-warning)]">{{ detail.workItem.status === 'done' ? t('delivery.work.reopenAction') : t('delivery.work.rejectAction') }}</h4>
                            <textarea
                                v-if="detail.workItem.status === 'done'"
                                v-model="reopenNotes"
                                rows="2"
                                class="workspace-input !mt-0 text-xs"
                                :placeholder="t('delivery.work.reasonRequired')"
                            />
                            <textarea
                                v-else
                                v-model="rejectNotes"
                                rows="2"
                                class="workspace-input !mt-0 text-xs"
                                :placeholder="t('delivery.work.reasonRequired')"
                            />
                            <button v-if="detail.workItem.status === 'done'" type="button" class="workspace-button text-xs" :disabled="busy || !reopenNotes.trim()" @click="reopenWork">
                                {{ t('delivery.work.reopenBtn') }}
                            </button>
                            <button v-else type="button" class="workspace-button text-xs" :disabled="busy || !rejectNotes.trim()" @click="rejectWork">
                                {{ t('delivery.work.rejectBtn') }}
                            </button>
                        </div>
                    </div>

                    <div v-if="detail.acceptances.length" class="rounded-lg bg-[var(--gf-canvas)] p-3">
                        <h4 class="font-semibold">{{ t('delivery.work.acceptanceHistory') }}</h4>
                        <ul class="mt-2 space-y-1.5 text-[11px]">
                            <li v-for="acc in detail.acceptances" :key="acc.id" class="rounded bg-[var(--gf-surface)] p-2">
                                <GfBadge :tone="acc.action === 'accepted' ? 'success' : 'warning'" class="mr-1.5">{{ acc.action }}</GfBadge>
                                <strong>{{ acc.actorDisplayName }}</strong> · {{ formatLocaleDate(acc.createdAt) }}
                                <router-link v-if="acc.targetCommitSha" class="ml-2 font-mono text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectRepository', params: { organizationId: orgId, projectId }, query: { commit: acc.targetCommitSha } }">
                                    {{ acc.targetCommitSha.slice(0, 8) }}
                                </router-link>
                                <p v-if="acc.notes" class="mt-1 text-[var(--gf-text-secondary)]">{{ acc.notes }}</p>
                            </li>
                        </ul>
                    </div>
                </div>

                <!-- DISCUSSIONS TAB -->
                <div v-else-if="detailTab === 'discussions'">
                    <DiscussionThreadPanel
                        :project-id="projectId"
                        :organization-id="orgId"
                        :highlight-thread-id="highlightThreadId"
                        context-type="work_item"
                        :target-id="detail.workItem.key"
                        :can-create="perms.canCreateDiscussions.value"
                        :can-moderate="perms.canModerateDiscussions.value"
                        :current-user-id="authStore.user?.id ?? null"
                    />
                </div>
            </section>
        </div>
    </ResourceState>
</template>
