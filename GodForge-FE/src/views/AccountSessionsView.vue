<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { onMounted, ref } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { authApi } from '@/api/auth/auth.api';
import type { SessionDto } from '@/api/auth/auth.models';
import { useAuthStore } from '@/stores/auth.store';
import { formatLocaleDate } from '@/i18n';
import GfBadge from '@/components/ui/GfBadge.vue';

const { t } = useI18n();
const router = useRouter();
const authStore = useAuthStore();
const sessions = ref<SessionDto[]>([]);
const loading = ref(true);
const errorMessage = ref('');
const revokingId = ref<string | null>(null);

const loadSessions = async () => {
    loading.value = true;
    errorMessage.value = '';
    try {
        const response = await authApi.getSessions();
        sessions.value = response.data;
    } catch {
        errorMessage.value = messageCatalog.global.t('feedback.sessionsCouldNotBeLoadedPleaseTry');
    } finally {
        loading.value = false;
    }
};

const revokeSession = async (session: SessionDto) => {
    revokingId.value = session.id;
    errorMessage.value = '';
    try {
        await authApi.revokeSession(session.id);
        if (session.current) {
            authStore.invalidateAuthentication('session-revoked');
            await router.push({ name: 'login' });
            return;
        }
        await loadSessions();
    } catch {
        errorMessage.value = messageCatalog.global.t('feedback.theSessionCouldNotBeRevokedRefresh');
    } finally {
        revokingId.value = null;
    }
};

onMounted(loadSessions);
</script>

<template>
        <section>
            <div class="mb-8 flex flex-wrap items-start justify-between gap-4">
                <div>
                    <p class="font-mono text-xs font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('common.nav.securitySessions') }}</p>
                    <h1 class="mt-1 text-2xl font-bold tracking-tight sm:text-3xl">{{ $t('ui.activeAndRecentSessions') }}</h1>
                    <p class="mt-1.5 text-sm text-[var(--gf-text-secondary)]">{{ $t('ui.reviewAuthenticatedDevicesAndImmediatelyRevokeAccess') }}</p>
                </div>
                <div class="flex items-center gap-2">
                </div>
            </div>

            <div v-if="errorMessage" role="alert" class="mb-5 flex items-center justify-between gap-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-4 text-sm text-[var(--gf-danger)]">
                <span>{{ errorMessage }}</span>
                <button type="button" class="underline" @click="loadSessions">{{ t('common.actions.retry') }}</button>
            </div>

            <div v-if="loading" aria-live="polite" class="space-y-3">
                <div v-for="index in 3" :key="index" class="h-24 animate-pulse rounded-xl border border-[var(--gf-border)] bg-[var(--gf-surface)]" />
                <span class="sr-only">{{ $t('ui.loadingSessions') }}</span>
            </div>

            <div v-else-if="sessions.length === 0" class="workspace-panel text-center text-sm text-[var(--gf-text-muted)]">
                {{ $t('ui.noRecentSessionsAreAvailable') }}
            </div>

            <ul v-else class="space-y-3" :aria-label="$t('ui.accountSessions')">
                <li v-for="session in sessions" :key="session.id" class="gf-card p-5">
                    <div class="flex flex-wrap items-start justify-between gap-4">
                        <div>
                            <div class="flex flex-wrap items-center gap-2">
                                <i class="bi bi-laptop text-[var(--gf-brand)]" aria-hidden="true" />
                                <h2 class="font-semibold text-[var(--gf-text)]">{{ session.deviceName || $t('feedback.unknownDevice') }}</h2>
                                <GfBadge v-if="session.current" tone="success" dot>{{ $t('ui.current') }}</GfBadge>
                                <GfBadge v-else-if="session.revokedAt" tone="neutral">{{ $t('ui.revoked') }}</GfBadge>
                            </div>
                            <dl class="mt-3 grid gap-x-8 gap-y-1 text-xs text-[var(--gf-text-secondary)] sm:grid-cols-2">
                                <div><dt class="inline text-[var(--gf-text-muted)]">{{ $t('ui.created') }}</dt> <dd class="inline font-mono">{{ session.createdAt ? formatLocaleDate(session.createdAt, true) : t('common.status.never') }}</dd></div>
                                <div><dt class="inline text-[var(--gf-text-muted)]">{{ $t('ui.lastRefreshed') }}</dt> <dd class="inline font-mono">{{ session.lastSeenAt ? formatLocaleDate(session.lastSeenAt, true) : t('common.status.never') }}</dd></div>
                                <div><dt class="inline text-[var(--gf-text-muted)]">{{ $t('ui.expires') }}</dt> <dd class="inline font-mono">{{ session.expiresAt ? formatLocaleDate(session.expiresAt, true) : t('common.status.never') }}</dd></div>
                            </dl>
                        </div>
                        <button
                            v-if="!session.revokedAt"
                            type="button"
                            :disabled="revokingId !== null"
                            class="workspace-button border-[var(--gf-danger)]/50 text-xs text-[var(--gf-danger)] hover:bg-[var(--gf-danger-soft)]"
                            :aria-label="t('feedback.revokeSessionAria', { device: session.deviceName || t('feedback.unknownDevice') })"
                            @click="revokeSession(session)"
                        >
                            {{ revokingId === session.id ? t('feedback.revoking') : session.current ? $t('feedback.signOutThisSession') : t('feedback.revoke') }}
                        </button>
                    </div>
                </li>
            </ul>
        </section>

</template>
