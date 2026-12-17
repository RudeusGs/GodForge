<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import {
    collaborationApi,
    type ActionRequiredItem,
    type ActionRequiredSummary,
    type NotificationItem,
} from '@/api/collaboration.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { formatNotificationText, resolveNotificationRoute, resolveTargetRoute } from '@/features/workspace/deepLinks';
import { useWorkspaceInbox } from '@/features/workspace/useWorkspaceInbox';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { workspaceError } from '@/features/workspace/workspaceState';
import { formatLocaleDate } from '@/i18n';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import IncomingInvitations from '@/components/workspace/IncomingInvitations.vue';

type TabKey = 'all' | 'unread' | 'action_required' | 'mention' | 'work_item' | 'pull_request' | 'analysis' | 'system';

const router = useRouter();
const { t, te } = useI18n();
const inbox = useWorkspaceInbox();

const activeTab = ref<TabKey>('all');
const includeArchived = ref(false);
const page = ref(1);
const pageSize = 20;
const totalCount = ref(0);
const items = ref<NotificationItem[]>([]);
const actionRequired = ref<ActionRequiredSummary | null>(null);
const loading = ref(true);
const busyId = ref('');
const error = ref('');

const tabs = computed<{ key: TabKey; label: string; count?: number }[]>(() => [
    { key: 'all', label: t('notifications.center.tabs.all') },
    { key: 'unread', label: t('notifications.center.tabs.unread'), count: inbox.unread.value },
    { key: 'action_required', label: t('notifications.center.tabs.actionRequired'), count: actionRequired.value?.totalCount ?? inbox.actionRequiredCount.value },
    { key: 'mention', label: t('notifications.center.tabs.mentions') },
    { key: 'work_item', label: t('notifications.center.tabs.workItems') },
    { key: 'pull_request', label: t('notifications.center.tabs.reviews') },
    { key: 'analysis', label: t('notifications.center.tabs.analysis') },
    { key: 'system', label: t('notifications.center.tabs.system') },
]);

const totalPages = computed(() => Math.max(1, Math.ceil(totalCount.value / pageSize)));

function severityTone(severity?: string): 'danger' | 'warning' | 'success' | 'brand' | 'neutral' {
    switch (severity) {
        case 'critical': return 'danger';
        case 'warning': return 'warning';
        case 'success': return 'success';
        default: return 'brand';
    }
}

function localized(item: NotificationItem) {
    return formatNotificationText(item, (k, p) => t(k, p ?? {}), te);
}

function formatActionTitle(item: ActionRequiredItem) {
    return te(item.titleKey) ? t(item.titleKey, item.params) : item.titleKey;
}

function formatActionReason(item: ActionRequiredItem) {
    return te(item.reasonKey) ? t(item.reasonKey, item.params) : item.reasonKey;
}

async function load() {
    loading.value = true;
    error.value = '';
    try {
        const [arRes, notifRes] = await Promise.all([
            collaborationApi.getActionRequired({ limit: 50 }),
            activeTab.value === 'action_required'
                ? Promise.resolve(null)
                : collaborationApi.listNotifications({
                    unreadOnly: activeTab.value === 'unread',
                    category: ['mention', 'work_item', 'pull_request', 'analysis', 'system'].includes(activeTab.value)
                        ? activeTab.value
                        : undefined,
                    includeArchived: includeArchived.value,
                    page: page.value,
                    pageSize,
                }),
        ]);
        actionRequired.value = arRes.data ?? null;
        if (notifRes) {
            items.value = notifRes.data ?? [];
            totalCount.value = notifRes.meta?.totalCount ?? items.value.length;
        }
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function openNotification(item: NotificationItem) {
    if (!item.projectId || busyId.value) return;
    busyId.value = item.id;
    try {
        let orgId = item.organizationId ?? '';
        if (!orgId) {
            const { data: project } = await projectsApi.get(item.projectId);
            orgId = project.organizationId;
        }
        const location = resolveNotificationRoute(item, orgId, item.projectId);
        if (!item.isRead) {
            await collaborationApi.markNotificationRead(item.id);
            void inbox.refresh();
        }
        await router.push(location);
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busyId.value = '';
    }
}

async function openActionItem(item: ActionRequiredItem) {
    const location = resolveTargetRoute(item.target, item.organizationId, item.projectId);
    if (location) await router.push(location);
}

async function toggleRead(item: NotificationItem) {
    if (busyId.value) return;
    busyId.value = item.id;
    try {
        if (item.isRead) await collaborationApi.markNotificationUnread(item.id);
        else await collaborationApi.markNotificationRead(item.id);
        await Promise.all([load(), inbox.refresh()]);
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busyId.value = '';
    }
}

async function archiveItem(item: NotificationItem) {
    if (busyId.value) return;
    busyId.value = item.id;
    try {
        await collaborationApi.archiveNotification(item.id);
        await Promise.all([load(), inbox.refresh()]);
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busyId.value = '';
    }
}

async function markAllRead() {
    if (busyId.value) return;
    busyId.value = 'all';
    try {
        await collaborationApi.markAllNotificationsRead();
        await Promise.all([load(), inbox.refresh()]);
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busyId.value = '';
    }
}

function categoryLabel(category?: string | null): string {
    const key = (category || 'system').toLowerCase();
    const map: Record<string, string> = {
        work_item: 'notifications.center.tabs.workItems',
        pull_request: 'notifications.center.tabs.reviews',
        mention: 'notifications.center.tabs.mentions',
        discussion: 'notifications.center.tabs.mentions',
        analysis: 'notifications.center.tabs.analysis',
        system: 'notifications.center.tabs.system',
    };
    return t(map[key] ?? 'notifications.center.tabs.system');
}

watch([activeTab, includeArchived], () => {
    page.value = 1;
    void load();
});

useRealtimeSubscription({
    eventTypes: ['notification.created', 'work_item.updated', 'pull_request.updated'],
    debounceMs: 300,
    onEvent: () => { void load(); },
});

onMounted(() => { void load(); });
</script>

<template>
    <div class="space-y-5">
        <div class="flex flex-wrap items-start justify-between gap-3">
            <div>
                <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('notifications.center.title') }}</h1>
                <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('notifications.center.subtitle') }}</p>
            </div>
            <div class="flex flex-wrap items-center gap-2 text-xs">
                <label v-if="activeTab !== 'action_required'" class="inline-flex items-center gap-1.5 text-[var(--gf-text-secondary)]">
                    <input v-model="includeArchived" type="checkbox" />
                    {{ t('notifications.center.showArchived') }}
                </label>
                <button type="button" class="workspace-button text-xs" :disabled="!!busyId || !inbox.unread.value" @click="markAllRead">
                    {{ t('common.notifications.markAllRead') }}
                </button>
                <router-link class="workspace-button text-xs" :to="{ name: 'accountPreferences' }">
                    <i class="bi bi-sliders" aria-hidden="true" /> {{ t('common.nav.preferences') }}
                </router-link>
                <button type="button" class="workspace-button text-xs" :disabled="loading" @click="load">
                    <i class="bi bi-arrow-clockwise" aria-hidden="true" />
                </button>
            </div>
        </div>

        <IncomingInvitations />

        <!-- Category & Action Required Tabs -->
        <div class="flex flex-wrap items-center gap-1.5 border-b border-[var(--gf-border)] pb-2.5" role="tablist">
            <button
                v-for="tab in tabs"
                :key="tab.key"
                type="button"
                role="tab"
                :aria-selected="activeTab === tab.key"
                class="inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition"
                :class="activeTab === tab.key
                    ? 'bg-[var(--gf-brand)] text-[var(--gf-brand-contrast)]'
                    : 'bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)] border border-[var(--gf-border)]'"
                @click="activeTab = tab.key"
            >
                <span>{{ tab.label }}</span>
                <span
                    v-if="tab.count && tab.count > 0"
                    class="rounded-full px-1.5 py-0.2 font-mono text-[10px]"
                    :class="activeTab === tab.key ? 'bg-white/20 text-white' : 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'"
                >
                    {{ tab.count }}
                </span>
            </button>
        </div>

        <ResourceState :loading="loading" :error="error" @retry="load">
            <!-- Live Action Required View (never cleared by reading notifications) -->
            <section v-if="activeTab === 'action_required'" class="workspace-panel space-y-3">
                <div class="flex flex-wrap items-center justify-between gap-2">
                    <div>
                        <h2 class="text-sm font-semibold">{{ t('notifications.center.actionRequiredHeading') }}</h2>
                        <p class="mt-0.5 text-xs text-[var(--gf-text-muted)]">{{ t('notifications.center.actionRequiredNote') }}</p>
                    </div>
                    <div v-if="actionRequired" class="flex flex-wrap gap-1.5 text-[11px]">
                        <GfBadge v-if="actionRequired.pendingReviewCount" tone="warning">{{ t('notifications.center.pendingReviews', { count: actionRequired.pendingReviewCount }) }}</GfBadge>
                        <GfBadge v-if="actionRequired.awaitingAcceptanceCount" tone="brand">{{ t('notifications.center.awaitingAcceptance', { count: actionRequired.awaitingAcceptanceCount }) }}</GfBadge>
                        <GfBadge v-if="actionRequired.overdueOrDueTodayCount" tone="danger">{{ t('notifications.center.overdueOrToday', { count: actionRequired.overdueOrDueTodayCount }) }}</GfBadge>
                    </div>
                </div>

                <p v-if="!actionRequired || actionRequired.items.length === 0" class="rounded-lg border border-dashed border-[var(--gf-border)] p-6 text-center text-xs text-[var(--gf-text-muted)]">
                    {{ t('notifications.center.noActionRequired') }}
                </p>

                <ul v-else class="divide-y divide-[var(--gf-border)]">
                    <li v-for="ar in actionRequired.items" :key="ar.id" class="flex flex-wrap items-center justify-between gap-3 py-3 text-xs">
                        <div class="min-w-0 flex-1 space-y-1">
                            <div class="flex flex-wrap items-center gap-1.5">
                                <GfBadge :tone="severityTone(ar.severity)">{{ ar.actionType.replace(/_/g, ' ') }}</GfBadge>
                                <span class="font-medium text-[var(--gf-text)]">{{ formatActionTitle(ar) }}</span>
                                <span class="text-[11px] text-[var(--gf-text-muted)]">· {{ ar.projectName }}</span>
                            </div>
                            <p class="text-[var(--gf-text-secondary)]">{{ formatActionReason(ar) }}</p>
                        </div>
                        <button type="button" class="gf-btn-primary !py-1 text-xs" @click="openActionItem(ar)">
                            {{ t('notifications.center.openAction') }}
                        </button>
                    </li>
                </ul>
            </section>

            <!-- Notifications List -->
            <section v-else class="workspace-panel space-y-3">
                <p v-if="items.length === 0" class="rounded-lg border border-dashed border-[var(--gf-border)] p-8 text-center text-xs text-[var(--gf-text-muted)]">
                    {{ t('common.notifications.empty') }}
                </p>

                <ul v-else class="divide-y divide-[var(--gf-border)]">
                    <li
                        v-for="item in items"
                        :key="item.id"
                        class="flex flex-wrap items-start justify-between gap-3 py-3 text-xs transition"
                        :class="item.isRead ? '' : 'rounded-md bg-[var(--gf-brand-soft)]/30 px-2.5'"
                    >
                        <div class="flex min-w-0 flex-1 items-start gap-2.5">
                            <span
                                class="mt-1.5 h-2 w-2 shrink-0 rounded-full"
                                :class="item.isRead ? 'bg-[var(--gf-border-strong)]' : 'bg-[var(--gf-brand)]'"
                            />
                            <div class="min-w-0 flex-1 space-y-1">
                                <div class="flex flex-wrap items-center gap-1.5">
                                    <GfBadge :tone="severityTone(item.severity)">{{ categoryLabel(item.category) }}</GfBadge>
                                    <button
                                        v-if="item.projectId"
                                        type="button"
                                        class="text-left font-semibold text-[var(--gf-text)] hover:text-[var(--gf-brand)] hover:underline"
                                        :disabled="!!busyId"
                                        @click="openNotification(item)"
                                    >
                                        {{ localized(item).title }}
                                    </button>
                                    <span v-else class="font-semibold text-[var(--gf-text)]">{{ localized(item).title }}</span>
                                    <span v-if="item.projectName" class="text-[11px] text-[var(--gf-text-muted)]">· {{ item.projectName }}</span>
                                </div>
                                <p v-if="localized(item).message" class="text-[var(--gf-text-secondary)]">{{ localized(item).message }}</p>
                                <div class="flex flex-wrap items-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                    <span v-if="item.actorDisplayName">{{ item.actorDisplayName }} ·</span>
                                    <time :datetime="item.createdAt" :title="item.createdAt">{{ formatLocaleDate(item.createdAt, true) }}</time>
                                </div>
                            </div>
                        </div>

                        <div class="flex shrink-0 items-center gap-1.5">
                            <button type="button" class="workspace-button !px-2 !py-1 text-[11px]" :disabled="!!busyId" @click="toggleRead(item)">
                                {{ item.isRead ? t('notifications.center.markUnread') : t('common.notifications.markRead') }}
                            </button>
                            <button v-if="!item.isArchived" type="button" class="workspace-button !px-2 !py-1 text-[11px]" :disabled="!!busyId" @click="archiveItem(item)">
                                {{ t('notifications.center.archive') }}
                            </button>
                        </div>
                    </li>
                </ul>

                <div v-if="totalCount > pageSize" class="flex items-center justify-between border-t border-[var(--gf-border)] pt-3 text-xs">
                    <button type="button" class="workspace-button" :disabled="page <= 1" @click="page--; load()">{{ t('ui.previous') }}</button>
                    <span class="font-mono text-[var(--gf-text-muted)]">{{ page }} / {{ totalPages }} ({{ totalCount }})</span>
                    <button type="button" class="workspace-button" :disabled="page >= totalPages" @click="page++; load()">{{ t('ui.next') }}</button>
                </div>
            </section>
        </ResourceState>
    </div>
</template>
