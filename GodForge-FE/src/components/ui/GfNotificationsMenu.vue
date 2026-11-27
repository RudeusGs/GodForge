<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { collaborationApi, type NotificationItem } from '@/api/collaboration.api';
import { formatLocaleDate } from '@/i18n';

const { t } = useI18n();
const open = ref(false);
const items = ref<NotificationItem[]>([]);
const unreadCount = ref(0);
const loading = ref(false);

async function load() {
    loading.value = true;
    try {
        const res = await collaborationApi.listNotifications({ unreadOnly: false, page: 1, pageSize: 15 });
        items.value = res.data ?? [];
        unreadCount.value = items.value.filter(i => !i.isRead).length;
    } catch {
        // Ignore transient notification fetch failures
    } finally {
        loading.value = false;
    }
}

async function markRead(id: string) {
    try {
        await collaborationApi.markNotificationRead(id);
        await load();
    } catch { /* ignore */ }
}

async function markAll() {
    try {
        await collaborationApi.markAllNotificationsRead();
        await load();
    } catch { /* ignore */ }
}

function toggle() {
    open.value = !open.value;
    if (open.value) void load();
}

onMounted(() => { void load(); });
</script>

<template>
    <div class="relative">
        <button
            type="button"
            class="relative inline-flex h-8 w-8 items-center justify-center rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] transition hover:border-[var(--gf-brand)] hover:text-[var(--gf-text)]"
            :aria-label="t('common.notifications.openBell')"
            :aria-expanded="open"
            @click="toggle"
        >
            <i class="bi bi-bell text-sm" aria-hidden="true" />
            <span
                v-if="unreadCount > 0"
                class="absolute -right-1 -top-1 flex h-4 min-w-4 items-center justify-center rounded-full bg-[var(--gf-brand)] px-1 font-mono text-[10px] font-bold text-[var(--gf-brand-contrast)]"
            >
                {{ unreadCount > 9 ? '9+' : unreadCount }}
            </span>
        </button>

        <div
            v-if="open"
            class="absolute right-0 z-40 mt-1.5 w-80 overflow-hidden rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]"
        >
            <div class="flex items-center justify-between border-b border-[var(--gf-border)] px-3.5 py-2.5">
                <span class="text-xs font-semibold text-[var(--gf-text)]">{{ t('common.notifications.title') }}</span>
                <button
                    v-if="unreadCount > 0"
                    type="button"
                    class="text-[11px] font-medium text-[var(--gf-brand)] hover:underline"
                    @click="markAll"
                >
                    {{ t('common.notifications.markAllRead') }}
                </button>
            </div>
            <div class="max-h-80 overflow-y-auto">
                <p v-if="loading && items.length === 0" class="p-4 text-center text-xs text-[var(--gf-text-muted)]">…</p>
                <p v-else-if="items.length === 0" class="p-6 text-center text-xs text-[var(--gf-text-muted)]">{{ t('common.notifications.empty') }}</p>
                <ul v-else class="divide-y divide-[var(--gf-border)]">
                    <li v-for="n in items" :key="n.id" class="p-3 text-xs" :class="n.isRead ? 'opacity-70' : 'bg-[var(--gf-brand-soft)]/35'">
                        <div class="flex items-start justify-between gap-2">
                            <p class="font-medium text-[var(--gf-text)]">{{ n.title }}</p>
                            <button v-if="!n.isRead" type="button" class="shrink-0 text-[10px] font-medium text-[var(--gf-brand)] hover:underline" @click="markRead(n.id)">
                                {{ t('common.notifications.markRead') }}
                            </button>
                        </div>
                        <p v-if="n.message" class="mt-1 text-[var(--gf-text-secondary)]">{{ n.message }}</p>
                        <p class="mt-1 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(n.createdAt, true) }}</p>
                    </li>
                </ul>
            </div>
        </div>
    </div>
</template>
