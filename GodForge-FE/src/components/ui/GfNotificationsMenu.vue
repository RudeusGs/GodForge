<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import { formatLocaleDate } from '@/i18n';
import { useWorkspaceInbox } from '@/features/workspace/useWorkspaceInbox';
import { formatNotificationText } from '@/features/workspace/deepLinks';
import IncomingInvitations from '@/components/workspace/IncomingInvitations.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import type { ActionRequiredItem, NotificationItem } from '@/api/collaboration.api';

const { t, te } = useI18n();
const {
    items, actionRequired, actionRequiredCount, unread, count, notificationTotal,
    page, pageSize, unreadOnly, loading, busy, error,
    refresh, markRead, archive, markAll, changePage, setUnreadOnly, openNotification, openTarget,
} = useWorkspaceInbox();

const open = ref(false);
const mode = ref<'notifications' | 'action_required'>('notifications');
const route = useRoute();
watch(() => route.fullPath, () => { open.value = false; });
const root = ref<HTMLElement>();
const bell = ref<HTMLButtonElement>();

function toggle() { open.value = !open.value; if (open.value) void refresh(); }
function outside(event: MouseEvent) { if (open.value && event.target instanceof Node && !root.value?.contains(event.target)) open.value = false; }
function close() { open.value = false; bell.value?.focus(); }
async function navigate(item: NotificationItem) { if (await openNotification(item)) close(); }
async function navigateAction(item: ActionRequiredItem) { if (await openTarget(item.target)) close(); }

function localized(item: NotificationItem) {
    return formatNotificationText(item, (k, p) => t(k, p ?? {}), te);
}

function actionTitle(item: ActionRequiredItem) {
    return te(item.titleKey) ? t(item.titleKey, item.params) : item.titleKey;
}

onMounted(() => document.addEventListener('click', outside));
onBeforeUnmount(() => document.removeEventListener('click', outside));
</script>
<template>
    <div ref="root" class="relative" @keydown.esc.stop="close">
        <button ref="bell" type="button" class="relative inline-flex h-8 w-8 items-center justify-center rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]" :aria-label="t('common.notifications.openBell')" :aria-expanded="open" @click="toggle">
            <i class="bi bi-bell text-sm" aria-hidden="true" />
            <span v-if="count > 0 || actionRequiredCount > 0" class="absolute -right-1 -top-1 flex h-4 min-w-4 items-center justify-center rounded-full bg-[var(--gf-brand)] px-1 text-[10px] font-bold text-[var(--gf-brand-contrast)]">
                {{ (count || actionRequiredCount) > 99 ? '99+' : (count || actionRequiredCount) }}
            </span>
        </button>
        <section v-if="open" class="notification-popover absolute right-0 z-50 mt-2 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]" :aria-label="t('common.notifications.title')">
            <header class="flex items-center justify-between gap-2 border-b border-[var(--gf-border)] px-4 py-3">
                <strong class="text-sm">{{ t('common.notifications.title') }}</strong>
                <div class="flex items-center gap-2">
                    <button type="button" class="text-xs text-[var(--gf-brand)] hover:underline" :disabled="!unread || !!busy" @click="markAll">{{ t('common.notifications.markAllRead') }}</button>
                    <button type="button" class="gf-icon-btn" :aria-label="t('common.actions.close')" @click="close"><i class="bi bi-x-lg" aria-hidden="true" /></button>
                </div>
            </header>
            <div class="inbox-scroll overflow-y-auto overscroll-contain">
                <IncomingInvitations compact />
                <div class="flex flex-wrap items-center gap-1.5 border-b border-[var(--gf-border)] px-3 py-2">
                    <button type="button" class="workspace-button !px-2 !py-1 text-xs" :aria-pressed="mode === 'notifications' && !unreadOnly" @click="mode = 'notifications'; setUnreadOnly(false)">
                        {{ t('common.notifications.all') }}
                    </button>
                    <button type="button" class="workspace-button !px-2 !py-1 text-xs" :aria-pressed="mode === 'notifications' && unreadOnly" @click="mode = 'notifications'; setUnreadOnly(true)">
                        {{ t('common.notifications.unread') }} ({{ unread }})
                    </button>
                    <button type="button" class="workspace-button !px-2 !py-1 text-xs" :aria-pressed="mode === 'action_required'" @click="mode = 'action_required'">
                        {{ t('notifications.center.tabs.actionRequired') }} ({{ actionRequiredCount }})
                    </button>
                    <button type="button" class="gf-icon-btn ml-auto" :aria-label="t('common.actions.retry')" @click="refresh"><i class="bi bi-arrow-clockwise" aria-hidden="true" /></button>
                </div>

                <p v-if="error" role="alert" class="p-3 text-xs text-[var(--gf-danger)]">{{ error }}</p>

                <!-- Action Required Popover List -->
                <template v-if="mode === 'action_required'">
                    <p v-if="!actionRequired || actionRequired.items.length === 0" class="p-6 text-center text-xs text-[var(--gf-text-muted)]">
                        {{ t('notifications.center.noActionRequired') }}
                    </p>
                    <ul v-else class="divide-y divide-[var(--gf-border)]">
                        <li v-for="ar in actionRequired.items.slice(0, 10)" :key="ar.id" class="flex items-start justify-between gap-2 p-3 text-xs">
                            <div class="min-w-0 flex-1">
                                <button type="button" class="break-words text-left font-semibold text-[var(--gf-brand)] hover:underline" @click="navigateAction(ar)">
                                    {{ actionTitle(ar) }}
                                </button>
                                <div class="mt-1 flex items-center gap-1.5 text-[10px] text-[var(--gf-text-muted)]">
                                    <GfBadge :tone="ar.severity === 'critical' ? 'danger' : 'warning'">{{ ar.actionType.replace(/_/g, ' ') }}</GfBadge>
                                    <span>{{ ar.projectName }}</span>
                                </div>
                            </div>
                        </li>
                    </ul>
                </template>

                <!-- Standard Notifications Popover List -->
                <template v-else>
                    <p v-if="loading && !items.length" class="p-4 text-center text-xs" role="status">{{ t('common.shell.loading') }}</p>
                    <p v-else-if="!items.length && !error" class="p-6 text-center text-xs text-[var(--gf-text-muted)]">{{ t('common.notifications.empty') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)]">
                        <li v-for="item in items" :key="item.id" class="flex items-start gap-2 p-3 text-xs" :class="item.isRead ? '' : 'bg-[var(--gf-brand-soft)]/35'">
                            <span class="mt-1.5 h-2 w-2 shrink-0 rounded-full" :class="item.isRead ? 'bg-[var(--gf-border)]' : 'bg-[var(--gf-brand)]'" />
                            <div class="min-w-0 flex-1">
                                <button v-if="item.projectId" type="button" class="break-words text-left font-semibold hover:text-[var(--gf-brand)] hover:underline" :disabled="!!busy" @click="navigate(item)">
                                    {{ localized(item).title }}
                                </button>
                                <p v-else class="font-semibold">{{ localized(item).title }}</p>
                                <p v-if="localized(item).message" class="mt-0.5 break-words text-[var(--gf-text-secondary)]">{{ localized(item).message }}</p>
                                <p class="mt-1 text-[10px] text-[var(--gf-text-muted)]">
                                    <span v-if="item.projectName">{{ item.projectName }} · </span>
                                    {{ formatLocaleDate(item.createdAt, true) }}
                                </p>
                            </div>
                            <div class="flex shrink-0 flex-col items-end gap-1">
                                <button v-if="!item.isRead" type="button" class="text-[11px] text-[var(--gf-brand)] hover:underline" :disabled="!!busy" @click="markRead(item.id)">{{ t('common.notifications.markRead') }}</button>
                                <button type="button" class="text-[10px] text-[var(--gf-text-muted)] hover:underline" :disabled="!!busy" @click="archive(item.id)">{{ t('notifications.center.archive') }}</button>
                            </div>
                        </li>
                    </ul>
                    <div v-if="notificationTotal > pageSize" class="flex items-center justify-between gap-2 border-t border-[var(--gf-border)] p-3 text-xs">
                        <button class="workspace-button" :disabled="page <= 1" @click="changePage(page - 1)">{{ t('ui.previous') }}</button>
                        <span>{{ page }} / {{ Math.ceil(notificationTotal / pageSize) }}</span>
                        <button class="workspace-button" :disabled="page * pageSize >= notificationTotal" @click="changePage(page + 1)">{{ t('ui.next') }}</button>
                    </div>
                </template>
            </div>
            <footer class="flex items-center justify-between border-t border-[var(--gf-border)] px-4 py-2 text-xs">
                <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'notifications' }" @click="close">
                    {{ t('notifications.center.openCenter') }}
                </router-link>
                <router-link class="text-[var(--gf-text-muted)] hover:underline" :to="{ name: 'accountPreferences' }" @click="close">
                    {{ t('common.nav.preferences') }}
                </router-link>
            </footer>
        </section>
    </div>
</template>
<style scoped>
.notification-popover { width: min(410px, calc(100vw - 24px)); }
.inbox-scroll { max-height: min(62dvh, 520px); }
@media (max-width: 600px) { .notification-popover { position: fixed; top: 52px; right: 12px; } }
</style>
