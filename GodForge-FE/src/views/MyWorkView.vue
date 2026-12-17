<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type MyWorkItemEntry,
    type MyWorkMentionEntry,
    type MyWorkSummary,
} from '@/api/delivery.api';
import { resolveTargetRoute } from '@/features/workspace/deepLinks';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { workspaceError } from '@/features/workspace/workspaceState';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

const router = useRouter();
const { t, te } = useI18n();
const loading = ref(true);
const error = ref('');
const actionMessage = ref('');
const busyKey = ref('');
const summary = ref<MyWorkSummary | null>(null);

const statusFilter = ref('');
const priorityFilter = ref('');
const deadlineFilter = ref('');
const searchQuery = ref('');
const page = ref(1);
const pageSize = 25;

const counts = computed(() => summary.value?.counts ?? {
    assignedTotal: summary.value?.assignedWork.length ?? 0,
    dueSoonTotal: summary.value?.dueSoon.length ?? 0,
    overdueTotal: summary.value?.overdue.length ?? 0,
    blockedTotal: summary.value?.blocked.length ?? 0,
    actionRequiredTotal: summary.value?.actionRequired.length ?? 0,
    requestedReviewsTotal: summary.value?.requestedReviews.length ?? 0,
    mentionedDiscussionsTotal: summary.value?.mentionedDiscussions.length ?? 0,
});

function formatReason(entry: MyWorkItemEntry) {
    if (entry.actionReasonKey && te(entry.actionReasonKey)) return t(entry.actionReasonKey);
    return entry.actionReason;
}

function deadlineTone(bucket?: string): 'danger' | 'warning' | 'brand' | 'neutral' {
    if (bucket === 'overdue') return 'danger';
    if (bucket === 'due_today' || bucket === 'due_tomorrow' || bucket === 'due_soon') return 'warning';
    return 'neutral';
}

function deadlineLabel(bucket?: string) {
    if (!bucket || bucket === 'no_due_date') return '';
    const key = `delivery.deadlines.${bucket}`;
    return te(key) ? t(key) : bucket;
}

async function load() {
    loading.value = true;
    error.value = '';
    try {
        summary.value = (await deliveryApi.getGlobalMyWork({
            status: statusFilter.value || undefined,
            priority: priorityFilter.value || undefined,
            deadlineBucket: deadlineFilter.value || undefined,
            search: searchQuery.value.trim() || undefined,
            page: page.value,
            pageSize,
        })).data;
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function quickStart(entry: MyWorkItemEntry) {
    if (busyKey.value) return;
    busyKey.value = entry.workItem.id;
    actionMessage.value = '';
    try {
        await deliveryApi.transitionWorkItem(entry.projectId, entry.workItem.key, {
            toStatus: 'in_progress',
            expectedVersion: entry.workItem.version,
        });
        actionMessage.value = t('delivery.myWork.startedNotice', { key: entry.workItem.key });
        await load();
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busyKey.value = '';
    }
}

async function openMention(entry: MyWorkMentionEntry) {
    if (entry.target) {
        const loc = resolveTargetRoute(entry.target, entry.organizationId, entry.projectId);
        if (loc) {
            await router.push(loc);
            return;
        }
    }
    await router.push({
        name: 'projectRepository',
        params: { organizationId: entry.organizationId, projectId: entry.projectId },
        query: { thread: entry.thread.id },
    });
}

watch([statusFilter, priorityFilter, deadlineFilter], () => {
    page.value = 1;
    void load();
});

useRealtimeSubscription({
    eventTypes: ['work_item.updated', 'pull_request.updated', 'notification.created'],
    debounceMs: 300,
    onEvent: () => { void load(); },
});

onMounted(() => { void load(); });
</script>

<template>
    <div class="space-y-5">
        <div class="flex flex-wrap items-start justify-between gap-3">
            <div>
                <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('delivery.myWork.title') }}</h1>
                <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.myWork.subtitle') }}</p>
            </div>
            <div class="flex flex-wrap items-center gap-2 text-xs">
                <input
                    v-model="searchQuery"
                    type="search"
                    class="workspace-input !mt-0 w-44 text-xs"
                    :placeholder="t('delivery.work.searchPlaceholder')"
                    @keyup.enter="page = 1; load()"
                />
                <select v-model="statusFilter" class="workspace-input !mt-0 w-36 text-xs">
                    <option value="">{{ t('delivery.myWork.allStatuses') }}</option>
                    <option value="backlog">{{ t('delivery.work.status.backlog') }}</option>
                    <option value="ready">{{ t('delivery.work.status.ready') }}</option>
                    <option value="in_progress">{{ t('delivery.work.status.in_progress') }}</option>
                    <option value="in_review">{{ t('delivery.work.status.in_review') }}</option>
                    <option value="changes_requested">{{ t('delivery.work.status.changes_requested') }}</option>
                    <option value="awaiting_acceptance">{{ t('delivery.work.status.awaiting_acceptance') }}</option>
                </select>
                <select v-model="priorityFilter" class="workspace-input !mt-0 w-32 text-xs">
                    <option value="">{{ t('delivery.work.allPriorities') }}</option>
                    <option value="critical">critical</option>
                    <option value="high">high</option>
                    <option value="medium">medium</option>
                    <option value="low">low</option>
                </select>
                <select v-model="deadlineFilter" class="workspace-input !mt-0 w-36 text-xs">
                    <option value="">{{ t('delivery.myWork.allDeadlines') }}</option>
                    <option value="overdue">{{ t('delivery.deadlines.overdue') }}</option>
                    <option value="due_today">{{ t('delivery.deadlines.due_today') }}</option>
                    <option value="due_tomorrow">{{ t('delivery.deadlines.due_tomorrow') }}</option>
                    <option value="due_soon">{{ t('delivery.deadlines.due_soon') }}</option>
                </select>
                <button type="button" class="workspace-button text-xs" @click="page = 1; load()">
                    <i class="bi bi-arrow-clockwise" aria-hidden="true" />
                </button>
            </div>
        </div>

        <p v-if="actionMessage" role="status" class="rounded-lg border border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] px-3.5 py-2 text-xs text-[var(--gf-text)]">{{ actionMessage }}</p>

        <ResourceState :loading="loading" :error="error" @retry="load">
            <div v-if="summary" class="space-y-5">
                <div class="grid gap-4 md:grid-cols-2">
                    <!-- Action Required & Requested Reviews -->
                    <section class="workspace-panel space-y-3">
                        <h2 class="text-sm font-semibold">
                            {{ t('delivery.myWork.actionRequired') }} ({{ counts.actionRequiredTotal + counts.requestedReviewsTotal }})
                        </h2>
                        <ul class="space-y-2 text-xs">
                            <li v-for="entry in summary.actionRequired" :key="entry.workItem.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                                <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                    {{ entry.workItem.key }} · {{ entry.workItem.title }}
                                </router-link>
                                <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                    <GfBadge tone="warning">{{ formatReason(entry) }}</GfBadge>
                                    <span>{{ entry.projectName }}</span>
                                </div>
                            </li>
                            <li v-for="rev in summary.requestedReviews" :key="rev.pullRequest.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                                <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectPullRequests', params: { organizationId: rev.organizationId, projectId: rev.projectId }, query: { pr: rev.pullRequest.id } }">
                                    PR #{{ rev.pullRequest.number }} · {{ rev.pullRequest.title }}
                                </router-link>
                                <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                    <GfBadge tone="brand">{{ t('delivery.myWork.reviewRequested') }}</GfBadge>
                                    <span>{{ rev.projectName }}</span>
                                </div>
                            </li>
                            <li v-if="summary.actionRequired.length === 0 && summary.requestedReviews.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                        </ul>
                    </section>

                    <!-- Overdue & Due Soon (Canonical Project Timezone Policy) -->
                    <section class="workspace-panel space-y-3">
                        <h2 class="text-sm font-semibold">
                            {{ t('delivery.myWork.deadlines') }} ({{ counts.overdueTotal + counts.dueSoonTotal }})
                        </h2>
                        <ul class="space-y-2 text-xs">
                            <li v-for="entry in summary.overdue" :key="entry.workItem.id" class="rounded border border-[var(--gf-danger)]/35 bg-[var(--gf-canvas)] p-2.5">
                                <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                    {{ entry.workItem.key }} · {{ entry.workItem.title }}
                                </router-link>
                                <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px]">
                                    <GfBadge tone="danger">{{ t('delivery.deadlines.overdue') }}</GfBadge>
                                    <span class="font-mono text-[var(--gf-text-muted)]">{{ entry.workItem.dueDate }}</span>
                                    <span class="text-[var(--gf-text-muted)]">{{ entry.projectName }} ({{ entry.projectTimezone || 'UTC' }})</span>
                                </div>
                            </li>
                            <li v-for="entry in summary.dueSoon" :key="entry.workItem.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                                <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                    {{ entry.workItem.key }} · {{ entry.workItem.title }}
                                </router-link>
                                <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px]">
                                    <GfBadge :tone="deadlineTone(entry.deadlineBucket)">{{ deadlineLabel(entry.deadlineBucket) || t('delivery.myWork.dueSoon') }}</GfBadge>
                                    <span class="font-mono text-[var(--gf-text-muted)]">{{ entry.workItem.dueDate }}</span>
                                    <span class="text-[var(--gf-text-muted)]">{{ entry.projectName }}</span>
                                </div>
                            </li>
                            <li v-if="summary.overdue.length === 0 && summary.dueSoon.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                        </ul>
                    </section>

                    <!-- All Assigned Work (with Safe Quick Start Action) -->
                    <section class="workspace-panel space-y-3">
                        <h2 class="text-sm font-semibold">{{ t('delivery.myWork.assigned') }} ({{ counts.assignedTotal }})</h2>
                        <ul class="space-y-2 text-xs">
                            <li v-for="entry in summary.assignedWork" :key="entry.workItem.id" class="flex flex-wrap items-center justify-between gap-2 rounded bg-[var(--gf-canvas)] p-2.5">
                                <div class="min-w-0 flex-1">
                                    <router-link class="block truncate font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                        {{ entry.workItem.key }} · {{ entry.workItem.title }}
                                    </router-link>
                                    <div class="mt-0.5 flex items-center gap-1.5 text-[11px] text-[var(--gf-text-muted)]">
                                        <span>{{ entry.projectName }}</span>
                                        <span v-if="entry.isCollaborator">· {{ t('delivery.myWork.collaborator') }}</span>
                                        <span v-if="entry.workItem.dueDate" class="font-mono">· {{ entry.workItem.dueDate }}</span>
                                    </div>
                                </div>
                                <div class="flex shrink-0 items-center gap-1.5">
                                    <button
                                        v-if="entry.workItem.status === 'backlog' || entry.workItem.status === 'ready'"
                                        type="button"
                                        class="workspace-button !px-2 !py-0.5 text-[11px]"
                                        :disabled="busyKey === entry.workItem.id"
                                        @click="quickStart(entry)"
                                    >
                                        {{ t('delivery.myWork.startBtn') }}
                                    </button>
                                    <GfBadge v-if="entry.workItem.isBlocked" tone="danger">{{ t('delivery.work.blocked') }}</GfBadge>
                                    <GfBadge tone="neutral">{{ entry.workItem.status }}</GfBadge>
                                </div>
                            </li>
                            <li v-if="summary.assignedWork.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                        </ul>
                        <div v-if="page > 1 || summary.hasMoreAssigned" class="flex items-center justify-between border-t border-[var(--gf-border)] pt-2 text-xs">
                            <button type="button" class="workspace-button !py-1" :disabled="page <= 1" @click="page--; load()">{{ t('ui.previous') }}</button>
                            <span class="font-mono text-[var(--gf-text-muted)]">{{ t('delivery.myWork.pageLabel', { page }) }}</span>
                            <button type="button" class="workspace-button !py-1" :disabled="!summary.hasMoreAssigned" @click="page++; load()">{{ t('ui.next') }}</button>
                        </div>
                    </section>

                    <!-- Mentioned Discussions (Clickable Deep-Links!) -->
                    <section class="workspace-panel space-y-3">
                        <h2 class="text-sm font-semibold">{{ t('delivery.myWork.mentions') }} ({{ counts.mentionedDiscussionsTotal }})</h2>
                        <ul class="space-y-2 text-xs">
                            <li v-for="entry in (summary.mentionEntries ?? [])" :key="entry.thread.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                                <button type="button" class="text-left font-medium text-[var(--gf-brand)] hover:underline" @click="openMention(entry)">
                                    {{ entry.thread.title || entry.thread.filePath || entry.thread.targetId }}
                                </button>
                                <div class="mt-0.5 flex flex-wrap items-center gap-1.5 text-[11px] text-[var(--gf-text-muted)]">
                                    <GfBadge tone="neutral">{{ entry.thread.contextType }}</GfBadge>
                                    <span>{{ entry.thread.createdByDisplayName }}</span>
                                    <span>· {{ entry.projectName }}</span>
                                </div>
                            </li>
                            <li v-if="(summary.mentionEntries?.length ?? 0) === 0" class="text-[var(--gf-text-muted)]">—</li>
                        </ul>
                    </section>
                </div>
            </div>
        </ResourceState>
    </div>
</template>
