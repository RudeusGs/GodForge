<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import { formatLocaleDate } from '@/i18n';
import { useWorkspaceInbox } from '@/features/workspace/useWorkspaceInbox';
import IncomingInvitations from '@/components/workspace/IncomingInvitations.vue';
import type { NotificationItem } from '@/api/collaboration.api';
const { t } = useI18n();
const { items, unread, count, notificationTotal, page, pageSize, unreadOnly, loading, busy, error, refresh, markRead, markAll, changePage, setUnreadOnly, openNotification } = useWorkspaceInbox();
const open = ref(false);
const route = useRoute();
watch(() => route.fullPath, () => { open.value = false; });
const root = ref<HTMLElement>();
const bell = ref<HTMLButtonElement>();
function toggle() { open.value = !open.value; if (open.value) void refresh(); }
function outside(event: MouseEvent) { if (open.value && event.target instanceof Node && !root.value?.contains(event.target)) open.value = false; }
function close() { open.value = false; bell.value?.focus(); }
async function navigate(item: NotificationItem) { if (await openNotification(item)) close(); }
function title(item: NotificationItem) {
    if (item.type === 'finding_assigned') return t('common.notifications.findingAssigned');
    if (item.type === 'finding_commented') return t('common.notifications.findingCommented');
    return item.title;
}
onMounted(() => document.addEventListener('click', outside));
onBeforeUnmount(() => document.removeEventListener('click', outside));
</script>
<template>
    <div ref="root" class="relative" @keydown.esc.stop="close">
        <button ref="bell" type="button" class="relative inline-flex h-8 w-8 items-center justify-center rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]" :aria-label="t('common.notifications.openBell')" :aria-expanded="open" @click="toggle">
            <i class="bi bi-bell text-sm" aria-hidden="true" />
            <span v-if="count > 0" class="absolute -right-1 -top-1 flex h-4 min-w-4 items-center justify-center rounded-full bg-[var(--gf-brand)] px-1 text-[10px] font-bold text-[var(--gf-brand-contrast)]">{{ count > 99 ? '99+' : count }}</span>
        </button>
        <section v-if="open" class="notification-popover absolute right-0 z-50 mt-2 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]" :aria-label="t('common.notifications.title')">
            <header class="flex items-center justify-between gap-2 border-b border-[var(--gf-border)] px-4 py-3"><strong class="text-sm">{{ t('common.notifications.title') }}</strong><button type="button" class="text-xs text-[var(--gf-brand)] hover:underline" :disabled="!unread || !!busy" @click="markAll">{{ t('common.notifications.markAllRead') }}</button><button type="button" class="gf-icon-btn" :aria-label="t('common.actions.close')" @click="close"><i class="bi bi-x-lg" aria-hidden="true" /></button></header>
            <div class="inbox-scroll overflow-y-auto overscroll-contain">
                <IncomingInvitations compact />
                <div class="flex items-center gap-2 px-3 py-2"><button type="button" class="workspace-button text-xs" :aria-pressed="!unreadOnly" @click="setUnreadOnly(false)">{{ t('common.notifications.all') }}</button><button type="button" class="workspace-button text-xs" :aria-pressed="unreadOnly" @click="setUnreadOnly(true)">{{ t('common.notifications.unread') }} ({{ unread }})</button><button type="button" class="gf-icon-btn ml-auto" :aria-label="t('common.actions.retry')" @click="refresh"><i class="bi bi-arrow-clockwise" aria-hidden="true" /></button></div>
                <p v-if="error" role="alert" class="p-3 text-xs text-[var(--gf-danger)]">{{ error }}</p>
                <p v-if="loading && !items.length" class="p-4 text-center text-xs" role="status">{{ t('common.shell.loading') }}</p>
                <p v-else-if="!items.length && !error" class="p-6 text-center text-xs text-[var(--gf-text-muted)]">{{ t('common.notifications.empty') }}</p>
                <ul v-else class="divide-y divide-[var(--gf-border)]">
                    <li v-for="item in items" :key="item.id" class="flex items-start gap-2 p-3 text-xs" :class="item.isRead ? '' : 'bg-[var(--gf-brand-soft)]/35'">
                        <span class="mt-1 h-2 w-2 shrink-0 rounded-full" :class="item.isRead ? 'bg-[var(--gf-border)]' : 'bg-[var(--gf-brand)]'" />
                        <div class="min-w-0 flex-1"><button v-if="item.projectId" type="button" class="break-words text-left font-semibold hover:underline" :disabled="!!busy" @click="navigate(item)">{{ title(item) }}</button><p v-else class="font-semibold">{{ title(item) }}</p><p v-if="item.type !== 'finding_assigned' && item.type !== 'finding_commented' && item.message" class="mt-1 break-words text-[var(--gf-text-secondary)]">{{ item.message }}</p><p class="mt-1 text-[10px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(item.createdAt, true) }}</p></div>
                        <button v-if="!item.isRead" type="button" class="shrink-0 text-[11px] text-[var(--gf-brand)] hover:underline" :disabled="!!busy" @click="markRead(item.id)">{{ t('common.notifications.markRead') }}</button>
                    </li>
                </ul>
                <div v-if="notificationTotal > pageSize" class="flex items-center justify-between gap-2 border-t border-[var(--gf-border)] p-3 text-xs"><button class="workspace-button" :disabled="page <= 1" @click="changePage(page - 1)">{{ t('ui.previous') }}</button><span>{{ page }} / {{ Math.ceil(notificationTotal / pageSize) }}</span><button class="workspace-button" :disabled="page * pageSize >= notificationTotal" @click="changePage(page + 1)">{{ t('ui.next') }}</button></div>
            </div>
        </section>
    </div>
</template>
<style scoped>
.notification-popover { width: min(380px, calc(100vw - 24px)); }
.inbox-scroll { max-height: min(65dvh, 560px); }
@media (max-width: 600px) { .notification-popover { position: fixed; top: 52px; right:12px; } }
</style>
