<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { organizationsApi } from '@/api/workspace/organizations.api';
import type { OrganizationInvitationAcceptance } from '@/api/workspace/workspace.models';
import {
    captureInvitationToken,
    clearPendingInvitationToken,
    extractErrorCode,
    getPendingInvitationToken,
    notifyWorkspaceChanged,
    workspaceError,
} from '@/features/workspace/workspaceState';
import { useAuthStore } from '@/stores/auth.store';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();

if (route.query.token) {
    captureInvitationToken(route.query.token);
}

const token = ref(getPendingInvitationToken());
const accepting = ref(false);
const errorMsg = ref('');
const terminalTokenError = ref(false);
const accepted = ref<OrganizationInvitationAcceptance | null>(null);

const hasToken = computed(() => Boolean(token.value));

onMounted(async () => {
    if (route.query.token) {
        captureInvitationToken(route.query.token);
        token.value = getPendingInvitationToken();
        await router.replace({ path: route.path, query: {} });
    }
});

async function handleAccept() {
    if (!token.value || accepting.value) return;
    accepting.value = true;
    errorMsg.value = '';

    try {
        const response = await organizationsApi.acceptInvitation({ token: token.value });
        accepted.value = response.data;
        clearPendingInvitationToken();
        token.value = '';
        notifyWorkspaceChanged();
    } catch (cause) {
        errorMsg.value = workspaceError(cause);
        const code = extractErrorCode(cause);
        if (code === 'INVITE_INVALID_OR_EXPIRED') {
            terminalTokenError.value = true;
            clearPendingInvitationToken();
            token.value = '';
        }
    } finally {
        accepting.value = false;
    }
}
</script>

<template>
    <div class="mx-auto max-w-2xl">
        <p class="font-mono text-xs uppercase tracking-wider text-[var(--gf-brand)]">{{ $t('ui.organizationCollaboration') }}</p>
        <h1 class="mt-1.5 text-2xl font-semibold tracking-tight">{{ $t('ui.organizationInvitation') }}</h1>
        <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">
            {{ $t('ui.acceptAnInvitationToJoinAGodforge') }}
        </p>

        <section
            v-if="accepted"
            role="status"
            :aria-label="$t('ui.invitationAccepted')"
            class="workspace-panel mt-6 border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)]"
        >
            <h2 class="text-lg font-semibold text-[var(--gf-success)]">
                {{ $t('ui.joined') }} {{ accepted.organization.name }}
            </h2>
            <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">
                {{ $t('ui.yourMembershipIn') }} <strong>{{ accepted.organization.name }}</strong> ({{ accepted.organization.slug }}{{ $t('ui.isNow') }}
                <strong>{{ $i18n.locale === 'vi-VN' ? formatStatusLabel(accepted.membership.status) : accepted.membership.status }}</strong> {{ $t('ui.withRole') }}
                <strong>{{ $i18n.locale === 'vi-VN' ? formatRoleLabel(accepted.membership.role) : accepted.membership.role }}</strong>.
            </p>
            <div class="mt-6 flex flex-wrap gap-3">
                <router-link
                    class="gf-btn-primary"
                    :to="{
                        name: 'organizationProjects',
                        params: { organizationId: accepted.organization.id },
                    }"
                >
                    {{ $t('ui.openOrganizationProjects') }}
                </router-link>
                <router-link
                    class="workspace-button"
                    :to="{
                        name: 'organizationOverview',
                        params: { organizationId: accepted.organization.id },
                    }"
                >
                    {{ $t('ui.organizationOverview') }}
                </router-link>
            </div>
        </section>

        <section v-else class="workspace-panel mt-6">
            <div class="mb-4 text-sm text-[var(--gf-text-secondary)]">
                {{ $t('ui.signedInAs') }} <strong>{{ auth.user?.displayName || $t('common.nav.account') }}</strong>
                <span v-if="auth.user?.email" class="ml-1 font-mono text-xs text-[var(--gf-text-muted)]">({{ auth.user.email }})</span>
            </div>

            <div
                v-if="errorMsg"
                role="alert"
                class="mb-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-4 text-sm text-[var(--gf-danger)]"
            >
                <p>{{ errorMsg }}</p>
            </div>

            <template v-if="hasToken">
                <p class="text-sm text-[var(--gf-text-secondary)]">
                    {{ $t('ui.confirmBelowToAcceptThisOrganizationInvitation') }}
                </p>
                <div class="mt-6 flex flex-wrap gap-3">
                    <button
                        type="button"
                        class="gf-btn-primary"
                        :disabled="accepting"
                        @click="handleAccept"
                    >
                        {{ accepting ? $t('feedback.acceptingInvitation') : $t('feedback.acceptInvitation') }}
                    </button>
                    <router-link class="workspace-button" :to="{ name: 'dashboard' }">
                        {{ $t('ui.returnToDashboard') }}
                    </router-link>
                </div>
            </template>

            <template v-else>
                <p v-if="!terminalTokenError" role="alert" class="text-sm text-[var(--gf-warning)]">
                    {{ $t('ui.thisInvitationLinkIsMissingItsToken') }}
                </p>
                <div class="mt-6">
                    <router-link class="workspace-button inline-block" :to="{ name: 'dashboard' }">
                        {{ $t('ui.returnToDashboard') }}
                    </router-link>
                </div>
            </template>
        </section>
    </div>
</template>
