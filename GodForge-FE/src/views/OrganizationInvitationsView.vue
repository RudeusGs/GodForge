<script setup lang="ts">
import { formatLocaleDate, i18n as messageCatalog } from '@/i18n';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import { computed, onScopeDispose, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { organizationsApi } from '@/api/workspace/organizations.api';
import type {
    CreateOrganizationInvitationInput,
    OrganizationInvitation,
} from '@/api/workspace/workspace.models';
import {
    canInviteAdmin,
    canInviteMembers,
    useResource,
    workspaceError,
} from '@/features/workspace/workspaceState';
import PageControls from '@/components/workspace/PageControls.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';

const route = useRoute();
const id = computed(() => String(route.params.organizationId));

const page = ref(1);
const statusFilter = ref('');
const emailFilterInput = ref('');
const appliedEmailFilter = ref('');

const inviteEmail = ref('');
const inviteRole = ref<CreateOrganizationInvitationInput['role']>('organizationMember');
const inviteFieldError = ref('');
const submitError = ref('');
const submitSuccess = ref('');
const submitting = ref(false);
let idempotencyKey = crypto.randomUUID();

const confirmingRevoke = ref<OrganizationInvitation | null>(null);
const revokingId = ref('');
const revokeError = ref('');

let activeTenantEpoch = 0;
let disposed = false;

onScopeDispose(() => {
    disposed = true;
    activeTenantEpoch++;
});

function isCurrentTenant(orgId: string, epoch: number): boolean {
    return !disposed && epoch === activeTenantEpoch && id.value === orgId;
}

const { data, loading, error, load } = useResource(async () => {
    const organizationId = id.value;
    const requestedPage = page.value;
    const requestedStatus = statusFilter.value;
    const requestedEmail = appliedEmailFilter.value;

    const org = (await organizationsApi.get(organizationId)).data;
    if (!['organizationOwner', 'organizationAdmin'].includes(org.currentUserRole)) {
        return {
            org,
            forbidden: true,
            invitations: {
                data: [] as OrganizationInvitation[],
                meta: { page: 1, pageSize: 20, totalCount: 0 },
            },
        };
    }

    const invitations = await organizationsApi.listInvitations(organizationId, {
        page: requestedPage,
        pageSize: 20,
        status: requestedStatus || undefined,
        email: requestedEmail || undefined,
    });
    return { org, forbidden: false, invitations };
});

function resetTransient() {
    inviteEmail.value = '';
    inviteRole.value = 'organizationMember';
    inviteFieldError.value = '';
    submitError.value = '';
    submitSuccess.value = '';
    submitting.value = false;
    confirmingRevoke.value = null;
    revokingId.value = '';
    revokeError.value = '';
    idempotencyKey = crypto.randomUUID();
}

watch(
    id,
    () => {
        activeTenantEpoch++;
        page.value = 1;
        statusFilter.value = '';
        emailFilterInput.value = '';
        appliedEmailFilter.value = '';
        resetTransient();
        void load();
    },
    { immediate: true }
);

watch([page, statusFilter, appliedEmailFilter], () => {
    void load();
});

watch([inviteEmail, inviteRole], () => {
    inviteFieldError.value = '';
    idempotencyKey = crypto.randomUUID();
});

function applyEmailFilter() {
    page.value = 1;
    appliedEmailFilter.value = emailFilterInput.value.trim();
}

function clearFilters() {
    page.value = 1;
    statusFilter.value = '';
    emailFilterInput.value = '';
    appliedEmailFilter.value = '';
}

function validateInvitationForm(): boolean {
    const normalized = inviteEmail.value.trim();
    if (!normalized) {
        inviteFieldError.value = messageCatalog.global.t('feedback.enterAnEmailAddressToInvite');
        return false;
    }
    if (!/^\S+@\S+\.\S+$/.test(normalized)) {
        inviteFieldError.value = messageCatalog.global.t('feedback.enterAValidEmailAddress');
        return false;
    }
    inviteFieldError.value = '';
    return true;
}

async function submitInvitation() {
    if (submitting.value || !data.value) return;
    submitError.value = '';
    submitSuccess.value = '';
    if (!validateInvitationForm()) return;

    submitting.value = true;
    const targetEmail = inviteEmail.value.trim();
    const targetRole = inviteRole.value;
    const organizationId = id.value;
    const mutationEpoch = activeTenantEpoch;

    try {
        await organizationsApi.createInvitation(
            organizationId,
            { email: targetEmail, role: targetRole },
            idempotencyKey
        );
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        inviteEmail.value = '';
        inviteRole.value = 'organizationMember';
        idempotencyKey = crypto.randomUUID();
        submitSuccess.value = messageCatalog.global.t('feedback.invitationSentTo', { email: targetEmail, role: formatRoleLabel(targetRole) });
        await load();
    } catch (cause) {
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        submitError.value = workspaceError(cause);
    } finally {
        if (isCurrentTenant(organizationId, mutationEpoch)) {
            submitting.value = false;
        }
    }
}

function promptRevoke(invitation: OrganizationInvitation) {
    revokeError.value = '';
    submitSuccess.value = '';
    confirmingRevoke.value = invitation;
}

async function confirmRevokeInvitation() {
    if (!confirmingRevoke.value) return;
    const target = confirmingRevoke.value;
    const organizationId = id.value;
    const mutationEpoch = activeTenantEpoch;
    revokingId.value = target.id;
    revokeError.value = '';
    submitSuccess.value = '';

    try {
        await organizationsApi.revokeInvitation(organizationId, target.id);
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        confirmingRevoke.value = null;
        submitSuccess.value = messageCatalog.global.t('feedback.invitationRevokedFor', { email: target.email });
        await load();
    } catch (cause) {
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        revokeError.value = workspaceError(cause);
        confirmingRevoke.value = null;
        await load();
    } finally {
        if (isCurrentTenant(organizationId, mutationEpoch)) {
            revokingId.value = '';
        }
    }
}

const formatDate = (value: string) => formatLocaleDate(value);
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <div class="mb-6">
                <p class="font-mono text-xs text-[var(--gf-brand)]">{{ data.org.name }} / {{ data.org.slug }}</p>
                <h1 class="mt-1.5 text-2xl font-semibold tracking-tight">{{ $t('ui.invitations') }}</h1>
                <p class="mt-1 text-xs text-[var(--gf-text-muted)]">{{ formatRoleLabel(data.org.currentUserRole) }} · {{ formatStatusLabel(data.org.status) }}</p>
            </div>


            <div
                v-if="data.forbidden"
                role="alert"
                class="workspace-panel border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] text-[var(--gf-warning)]"
            >
                <h2 class="text-base font-semibold">{{ $t('ui.permissionRequired') }}</h2>
                <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">
                    {{ $t('ui.onlyAnOrganizationownerOrOrganizationadminCanView') }}
                </p>
            </div>

            <div v-else>
                <div
                    v-if="submitError"
                    role="alert"
                    class="mb-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3.5 text-sm text-[var(--gf-danger)]"
                >
                    {{ submitError }}
                </div>

                <div
                    v-if="submitSuccess"
                    role="status"
                    class="mb-4 rounded-xl border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] p-3.5 text-sm text-[var(--gf-success)]"
                >
                    {{ submitSuccess }}
                </div>

                <details
                    v-if="canInviteMembers(data.org.currentUserRole, data.org.status)"
                    :aria-label="$t('ui.inviteOrganizationMember')"
                    class="work-disclosure workspace-panel mb-6"
                >
                    <summary>{{ $t('ui.inviteOrganizationMember') }} ＋</summary>
                    <h2 class="text-base font-semibold">{{ $t('ui.sendOrganizationInvitation') }}</h2>
                    <p class="mt-1 text-xs text-[var(--gf-text-muted)]">
                        {{ $t('ui.invitationsExpireAfter7DaysAndMust') }}
                    </p>

                    <form class="mt-4 grid gap-4 sm:grid-cols-3" novalidate @submit.prevent="submitInvitation">
                        <div class="sm:col-span-2">
                            <label for="invite-email" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.inviteeEmail') }}</label>
                            <input
                                id="invite-email"
                                v-model="inviteEmail"
                                type="email"
                                maxlength="254"
                                placeholder="collaborator@example.com"
                                class="workspace-input"
                                :disabled="submitting"
                                :aria-invalid="Boolean(inviteFieldError)"
                            />
                            <p v-if="inviteFieldError" role="alert" class="mt-1 text-xs text-[var(--gf-danger)]">
                                {{ inviteFieldError }}
                            </p>
                        </div>

                        <div>
                            <label for="invite-role" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.organizationRole') }}</label>
                            <select
                                id="invite-role"
                                v-model="inviteRole"
                                class="workspace-input"
                                :disabled="submitting"
                            >
                                <option value="organizationMember">{{ $t('ui.organizationmember') }}</option>
                                <option
                                    v-if="canInviteAdmin(data.org.currentUserRole, data.org.status)"
                                    value="organizationAdmin"
                                >
                                    {{ $t('ui.organizationadmin') }}
                                </option>
                            </select>
                        </div>

                        <div class="sm:col-span-3">
                            <button
                                type="submit"
                                class="gf-btn-primary"
                                :disabled="submitting"
                            >
                                {{ submitting ? $t('feedback.sendingInvitation') : $t('feedback.sendInvitation') }}
                            </button>
                        </div>
                    </form>
                </details>

                <p v-else class="workspace-panel mb-6 text-sm text-[var(--gf-text-muted)]">
                    {{ $t('ui.newInvitationsCannotBeCreatedWhileThe') }} {{ formatStatusLabel(data.org.status) }}.
                </p>

                <div
                    v-if="revokeError"
                    role="alert"
                    class="workspace-panel mb-6 border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] text-[var(--gf-danger)]"
                >
                    <p class="text-sm">{{ revokeError }}</p>
                </div>

                <section
                    v-if="confirmingRevoke"
                    role="dialog"
                    aria-modal="false"
                    :aria-label="$t('ui.confirmInvitationRevocation')"
                    class="workspace-panel mb-6 border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)]"
                >
                    <h2 class="text-base font-semibold text-[var(--gf-danger)]">{{ $t('ui.revokeInvitation') }}</h2>
                    <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">
                        {{ $t('ui.revokeThePendingInvitationFor') }} <strong>{{ confirmingRevoke.email }}</strong> ({{ formatRoleLabel(confirmingRevoke.role) }}{{ $t('ui.theirInvitationLinkWillStopWorkingImmediately') }}
                    </p>
                    <div class="mt-4 flex flex-wrap gap-3">
                        <button
                            type="button"
                            class="workspace-button border-[var(--gf-danger)]/50 text-[var(--gf-danger)]"
                            :disabled="revokingId === confirmingRevoke.id"
                            @click="confirmRevokeInvitation"
                        >
                            {{ revokingId === confirmingRevoke.id ? $t('feedback.revoking') : $t('feedback.confirmRevoke') }}
                        </button>
                        <button
                            type="button"
                            class="workspace-button"
                            :disabled="revokingId === confirmingRevoke.id"
                            @click="confirmingRevoke = null"
                        >
                            {{ $t('ui.cancel') }}
                        </button>
                    </div>
                </section>

                <form
                    :aria-label="$t('ui.filterInvitations')"
                    class="workspace-panel mb-6 grid gap-4 sm:grid-cols-3"
                    @submit.prevent="applyEmailFilter"
                >
                    <div>
                        <label for="invitation-email-filter" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.filterByEmail') }}</label>
                        <input
                            id="invitation-email-filter"
                            v-model="emailFilterInput"
                            type="search"
                            maxlength="254"
                            :placeholder="$t('ui.filterEmail')"
                            class="workspace-input"
                        />
                    </div>
                    <div>
                        <label for="invitation-status-filter" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.invitationStatus') }}</label>
                        <select
                            id="invitation-status-filter"
                            v-model="statusFilter"
                            class="workspace-input"
                            @change="page = 1"
                        >
                            <option value="">{{ $t('ui.allStatuses') }}</option>
                            <option value="pending">{{ $t('ui.pending') }}</option>
                            <option value="accepted">{{ $t('ui.accepted') }}</option>
                            <option value="revoked">{{ $t('ui.revokedLabel') }}</option>
                            <option value="expired">{{ $t('ui.expired') }}</option>
                        </select>
                    </div>
                    <div class="flex items-end gap-2">
                        <button type="submit" class="workspace-button">{{ $t('ui.filter') }}</button>
                        <button
                            v-if="statusFilter || appliedEmailFilter || emailFilterInput"
                            type="button"
                            class="workspace-button"
                            @click="clearFilters"
                        >
                            {{ $t('ui.clearFilters') }}
                        </button>
                    </div>
                </form>

                <div v-if="!data.invitations.data.length" class="workspace-panel">
                    <h2 class="text-base font-semibold">{{ $t('ui.noInvitationsFound') }}</h2>
                    <p class="mt-2 text-sm text-[var(--gf-text-muted)]">
                        {{ statusFilter || appliedEmailFilter ? $t('feedback.noInvitationsMatchedTheSelectedFilters') : $t('feedback.sendAnInvitationAboveToAddMembers') }}
                    </p>
                </div>

                <ul v-else :aria-label="$t('ui.organizationInvitations')" class="space-y-3">
                    <li
                        v-for="invitation in data.invitations.data"
                        :key="invitation.id"
                        class="workspace-panel flex flex-wrap items-start justify-between gap-4"
                    >
                        <div>
                            <div class="flex flex-wrap items-center gap-2">
                                <h2 class="break-all font-mono text-sm font-semibold">{{ invitation.email }}</h2>
                                <span class="rounded-full border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2 py-0.5 font-mono text-[11px] text-[var(--gf-brand)]">{{ formatRoleLabel(invitation.role) }}</span>
                                <span class="rounded-full border border-[var(--gf-border)] bg-[var(--gf-elevated)] px-2 py-0.5 text-[11px] text-[var(--gf-text-secondary)]">{{ formatStatusLabel(invitation.status) }}</span>
                            </div>
                            <p class="mt-1.5 text-xs text-[var(--gf-text-muted)]">
                                <span class="font-medium text-[var(--gf-brand)]">{{ formatRoleLabel(invitation.role) }}</span>
                                ·
                                <span>{{ formatStatusLabel(invitation.status) }}</span>
                                {{ $t('ui.sent') }} {{ formatDate(invitation.createdAt) }} {{ $t('ui.expiresLabel') }} {{ formatDate(invitation.expiresAt) }}
                            </p>
                        </div>

                        <div v-if="invitation.status === 'pending' && data.org.status === 'active'">
                            <button
                                type="button"
                                class="workspace-button text-xs text-[var(--gf-danger)]"
                                :disabled="Boolean(revokingId)"
                                @click="promptRevoke(invitation)"
                            >
                                {{ $t('ui.revokeInvitation') }}
                            </button>
                        </div>
                    </li>
                </ul>

                <PageControls
                    :page="page"
                    :total="data.invitations.meta.totalCount"
                    @change="page = $event"
                />
            </div>
        </template>
    </ResourceState>
</template>
