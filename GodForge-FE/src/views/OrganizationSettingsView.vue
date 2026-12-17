<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import { computed, onScopeDispose, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { organizationsApi } from '@/api/workspace/organizations.api';
import type { OrganizationMember } from '@/api/workspace/workspace.models';
import {
    canDeleteOrganization,
    canManageOrganization,
    canTransferOrganizationOwnership,
    extractErrorCode,
    notifyWorkspaceChanged,
    ORGANIZATION_MAX_NAME_LENGTH,
    useResource,
    validateOrganizationFields,
    workspaceError,
    WORKSPACE_MAX_SLUG_LENGTH,
} from '@/features/workspace/workspaceState';
import { useAuthStore } from '@/stores/auth.store';
import PageControls from '@/components/workspace/PageControls.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';
import OrganizationPolicyPanel from '@/components/workspace/OrganizationPolicyPanel.vue';

const route = useRoute();
const auth = useAuthStore();
const id = computed(() => String(route.params.organizationId));

const nameInput = ref('');
const slugInput = ref('');
const initializedOrgId = ref('');
const generalDirty = ref(false);
const generalFieldError = ref('');
const generalError = ref('');
const generalSuccess = ref('');
const savingGeneral = ref(false);

const candidatePage = ref(1);
const candidateSearchInput = ref('');
const appliedCandidateSearch = ref('');
const pageCandidates = ref<OrganizationMember[]>([]);
const candidateTotalCount = ref(0);
const candidatesLoading = ref(false);
const candidatesError = ref('');
const selectedCandidate = ref<OrganizationMember | null>(null);

const targetOwnerUserId = ref('');
const retainRole = ref<'organizationAdmin' | 'organizationMember'>('organizationAdmin');
const confirmingTransfer = ref(false);
const transferError = ref('');
const transferSuccess = ref('');
const transferring = ref(false);

const confirmationSlug = ref('');
const confirmingDelete = ref(false);
const deleteError = ref('');
const deleteSuccess = ref('');
const deleting = ref(false);

let activeTenantEpoch = 0;
let candidateGeneration = 0;
let disposed = false;
let searchDebounceTimer: ReturnType<typeof setTimeout> | null = null;

function clearSearchDebounce() {
    if (searchDebounceTimer !== null) {
        clearTimeout(searchDebounceTimer);
        searchDebounceTimer = null;
    }
}

onScopeDispose(() => {
    disposed = true;
    activeTenantEpoch++;
    candidateGeneration++;
    clearSearchDebounce();
});

function isCurrentTenant(orgId: string, epoch: number): boolean {
    return !disposed && epoch === activeTenantEpoch && id.value === orgId;
}

async function loadCandidates() {
    const organizationId = id.value;
    const epoch = activeTenantEpoch;
    const currentGen = ++candidateGeneration;
    const requestedPage = candidatePage.value;
    const requestedSearch = appliedCandidateSearch.value;

    candidatesLoading.value = true;
    candidatesError.value = '';
    try {
        const res = await organizationsApi.listMembers(organizationId, {
            page: requestedPage,
            pageSize: 20,
            status: 'active',
            search: requestedSearch || undefined,
        });
        if (!isCurrentTenant(organizationId, epoch) || currentGen !== candidateGeneration) {
            return;
        }
        const eligible = res.data.filter(
            (m) => m.userId !== auth.user?.id && m.status === 'active'
        );
        pageCandidates.value = eligible;
        candidateTotalCount.value = res.meta.totalCount;

        if (selectedCandidate.value) {
            const refreshedMatch = eligible.find((m) => m.userId === selectedCandidate.value?.userId);
            if (refreshedMatch) {
                selectedCandidate.value = refreshedMatch;
            }
        } else if (eligible.length > 0) {
            selectedCandidate.value = eligible[0]!;
            targetOwnerUserId.value = eligible[0]!.userId;
        }
    } catch (cause) {
        if (!isCurrentTenant(organizationId, epoch) || currentGen !== candidateGeneration) {
            return;
        }
        candidatesError.value = workspaceError(cause);
    } finally {
        if (isCurrentTenant(organizationId, epoch) && currentGen === candidateGeneration) {
            candidatesLoading.value = false;
        }
    }
}

const { data, loading, error, load } = useResource(
    async () => {
        const organizationId = id.value;
        const org = (await organizationsApi.get(organizationId)).data;
        return { org };
    },
    (result) => {
        if (disposed || result.org.id !== id.value) {
            return;
        }
        if (initializedOrgId.value !== result.org.id || !generalDirty.value) {
            nameInput.value = result.org.name;
            slugInput.value = result.org.slug;
            initializedOrgId.value = result.org.id;
            generalDirty.value = false;
        }
        if (canTransferOrganizationOwnership(result.org.currentUserRole, result.org.status)) {
            void loadCandidates();
        } else {
            pageCandidates.value = [];
            candidateTotalCount.value = 0;
            selectedCandidate.value = null;
            targetOwnerUserId.value = '';
        }
    }
);

function resetTransient() {
    clearSearchDebounce();
    initializedOrgId.value = '';
    generalDirty.value = false;
    nameInput.value = '';
    slugInput.value = '';
    generalFieldError.value = '';
    generalError.value = '';
    generalSuccess.value = '';
    savingGeneral.value = false;

    candidatePage.value = 1;
    candidateSearchInput.value = '';
    appliedCandidateSearch.value = '';
    pageCandidates.value = [];
    candidateTotalCount.value = 0;
    candidatesLoading.value = false;
    candidatesError.value = '';
    selectedCandidate.value = null;
    targetOwnerUserId.value = '';
    retainRole.value = 'organizationAdmin';
    confirmingTransfer.value = false;
    transferError.value = '';
    transferSuccess.value = '';
    transferring.value = false;

    confirmationSlug.value = '';
    confirmingDelete.value = false;
    deleteError.value = '';
    deleteSuccess.value = '';
    deleting.value = false;
}

watch(
    id,
    () => {
        activeTenantEpoch++;
        candidateGeneration++;
        resetTransient();
        void load();
    },
    { immediate: true }
);

function markGeneralEdited() {
    generalDirty.value = true;
    generalFieldError.value = '';
}

function handleCandidateSearchInput() {
    clearSearchDebounce();
    searchDebounceTimer = setTimeout(() => {
        applyCandidateSearch();
    }, 250);
}

function applyCandidateSearch() {
    clearSearchDebounce();
    const nextSearch = candidateSearchInput.value.trim();
    const changed = appliedCandidateSearch.value !== nextSearch || candidatePage.value !== 1;
    candidatePage.value = 1;
    appliedCandidateSearch.value = nextSearch;
    if (changed && data.value && canTransferOrganizationOwnership(data.value.org.currentUserRole, data.value.org.status)) {
        void loadCandidates();
    }
}

function clearCandidateSearch() {
    clearSearchDebounce();
    candidateSearchInput.value = '';
    candidatePage.value = 1;
    appliedCandidateSearch.value = '';
    if (data.value && canTransferOrganizationOwnership(data.value.org.currentUserRole, data.value.org.status)) {
        void loadCandidates();
    }
}

function changeCandidatePage(nextPage: number) {
    candidatePage.value = nextPage;
    if (data.value && canTransferOrganizationOwnership(data.value.org.currentUserRole, data.value.org.status)) {
        void loadCandidates();
    }
}

const displayedCandidates = computed(() => {
    const list = [...pageCandidates.value];
    if (
        selectedCandidate.value &&
        !list.some((m) => m.userId === selectedCandidate.value?.userId)
    ) {
        list.unshift(selectedCandidate.value);
    }
    return list;
});

function handleCandidateSelectChange() {
    confirmingTransfer.value = false;
    const found = displayedCandidates.value.find((m) => m.userId === targetOwnerUserId.value);
    if (found) {
        selectedCandidate.value = found;
    }
}

function validateGeneral(): boolean {
    const validationMsg = validateOrganizationFields(nameInput.value, slugInput.value);
    if (validationMsg) {
        generalFieldError.value = validationMsg;
        return false;
    }
    generalFieldError.value = '';
    return true;
}

async function saveGeneralSettings() {
    if (!data.value || savingGeneral.value) return;
    generalError.value = '';
    generalSuccess.value = '';
    if (!validateGeneral()) return;

    const mutationOrgId = id.value;
    const mutationEpoch = activeTenantEpoch;
    const nextName = nameInput.value.trim();
    const nextSlug = slugInput.value.trim();
    const expectedVersion = data.value.org.version;

    savingGeneral.value = true;
    try {
        const updated = await organizationsApi.update(mutationOrgId, {
            name: nextName,
            slug: nextSlug,
            version: expectedVersion,
        });
        if (!isCurrentTenant(mutationOrgId, mutationEpoch)) return;
        generalDirty.value = false;
        generalSuccess.value = messageCatalog.global.t('feedback.orgSettingsSaved', { version: updated.data.version });
        notifyWorkspaceChanged();
        await load();
    } catch (cause) {
        if (!isCurrentTenant(mutationOrgId, mutationEpoch)) return;
        generalError.value = workspaceError(cause);
    } finally {
        if (isCurrentTenant(mutationOrgId, mutationEpoch)) {
            savingGeneral.value = false;
        }
    }
}

const selectedTargetMember = computed(() =>
    displayedCandidates.value.find((m) => m.userId === targetOwnerUserId.value)
);

function requestTransferReview() {
    transferError.value = '';
    transferSuccess.value = '';
    if (!targetOwnerUserId.value || !selectedTargetMember.value) {
        transferError.value = messageCatalog.global.t('feedback.selectAnActiveOrganizationMemberToReceive');
        return;
    }
    confirmingTransfer.value = true;
}

async function confirmOwnershipTransfer() {
    if (!data.value || !targetOwnerUserId.value || transferring.value) return;
    const mutationOrgId = id.value;
    const mutationEpoch = activeTenantEpoch;
    const targetId = targetOwnerUserId.value;
    const retained = retainRole.value;
    const expectedVersion = data.value.org.version;

    transferring.value = true;
    transferError.value = '';
    transferSuccess.value = '';

    try {
        const result = await organizationsApi.transferOwnership(mutationOrgId, {
            newOwnerUserId: targetId,
            retainCurrentOwnerAs: retained,
            version: expectedVersion,
        });
        if (!isCurrentTenant(mutationOrgId, mutationEpoch)) return;
        confirmingTransfer.value = false;
        transferSuccess.value = messageCatalog.global.t('feedback.orgOwnershipTransferred', {
            name: result.data.newOwner.displayName,
            role: messageCatalog.global.locale.value === 'vi-VN'
                ? formatRoleLabel(result.data.previousOwner.role)
                : result.data.previousOwner.role,
        });
        notifyWorkspaceChanged();
        await load();
    } catch (cause) {
        if (!isCurrentTenant(mutationOrgId, mutationEpoch)) return;
        transferError.value = workspaceError(cause);
        confirmingTransfer.value = false;
        const code = extractErrorCode(cause);
        if (code === 'CONCURRENCY_CONFLICT' || code === 'MEMBERSHIP_NOT_FOUND') {
            selectedCandidate.value = null;
            targetOwnerUserId.value = '';
            await load();
        }
    } finally {
        if (isCurrentTenant(mutationOrgId, mutationEpoch)) {
            transferring.value = false;
        }
    }
}

function requestDeletionReview() {
    deleteError.value = '';
    deleteSuccess.value = '';
    if (!data.value) return;
    if (confirmationSlug.value.trim() !== data.value.org.slug) {
        deleteError.value = messageCatalog.global.t('feedback.orgSlugConfirmError', { slug: data.value.org.slug });
        return;
    }
    confirmingDelete.value = true;
}

async function confirmDeletionRequest() {
    if (!data.value || deleting.value) return;
    const mutationOrgId = id.value;
    const mutationEpoch = activeTenantEpoch;
    const expectedVersion = data.value.org.version;
    const confirmedSlug = confirmationSlug.value.trim();

    deleting.value = true;
    deleteError.value = '';
    deleteSuccess.value = '';

    try {
        const response = await organizationsApi.requestDeletion(mutationOrgId, {
            version: expectedVersion,
            confirmationSlug: confirmedSlug,
        });
        if (!isCurrentTenant(mutationOrgId, mutationEpoch)) return;
        confirmingDelete.value = false;
        confirmationSlug.value = '';
        deleteSuccess.value = messageCatalog.global.t('feedback.orgDeletionRequested', {
            status: messageCatalog.global.locale.value === 'vi-VN'
                ? formatStatusLabel(response.data.status)
                : response.data.status,
            version: response.data.version,
        });
        notifyWorkspaceChanged();
        await load();
    } catch (cause) {
        if (!isCurrentTenant(mutationOrgId, mutationEpoch)) return;
        deleteError.value = workspaceError(cause);
        confirmingDelete.value = false;
        if (extractErrorCode(cause) === 'CONCURRENCY_CONFLICT') {
            await load();
        }
    } finally {
        if (isCurrentTenant(mutationOrgId, mutationEpoch)) {
            deleting.value = false;
        }
    }
}
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <div class="mb-6">
                <p class="font-mono text-xs text-[var(--gf-brand)]">{{ data.org.name }} / {{ data.org.slug }}</p>
                <h1 class="mt-1.5 text-2xl font-semibold tracking-tight">{{ $t('ui.settings') }}</h1>
                <p class="mt-1 text-xs text-[var(--gf-text-muted)]">
                    {{ formatRoleLabel(data.org.currentUserRole) }} · {{ formatStatusLabel(data.org.status) }} · v{{ data.org.version }}
                </p>
            </div>

            <OrganizationPolicyPanel v-if="['organizationOwner', 'organizationAdmin'].includes(data.org.currentUserRole)" :key="id" :organization-id="id" :mutable="canManageOrganization(data.org.currentUserRole, data.org.status)" />

            <div
                v-if="!['organizationOwner', 'organizationAdmin'].includes(data.org.currentUserRole)"
                role="alert"
                class="workspace-panel border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] text-[var(--gf-warning)]"
            >
                <h2 class="text-base font-semibold">{{ $t('ui.permissionRequired') }}</h2>
                <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">
                    {{ $t('ui.onlyAnOrganizationownerOrOrganizationadminCanAccess') }}
                </p>
            </div>

            <div v-else class="space-y-6">
                <div
                    v-if="transferSuccess"
                    role="status"
                    class="workspace-panel border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] text-[var(--gf-success)]"
                >
                    <p class="text-sm">{{ transferSuccess }}</p>
                </div>

                <div
                    v-if="deleteSuccess"
                    role="status"
                    class="workspace-panel border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] text-[var(--gf-warning)]"
                >
                    <p class="text-sm">{{ deleteSuccess }}</p>
                </div>

                <!-- 1. General Settings -->
                <section :aria-label="$t('ui.generalSettings')" class="workspace-panel">
                    <h2 class="text-base font-semibold">{{ $t('ui.generalSettings') }}</h2>
                    <p class="mt-1 text-xs text-[var(--gf-text-muted)]">
                        {{ $t('ui.updateTheOrganizationDisplayName1') }}{{ ORGANIZATION_MAX_NAME_LENGTH }} {{ $t('ui.charactersAndUrlSlug1') }}{{ WORKSPACE_MAX_SLUG_LENGTH }} {{ $t('ui.charactersChangesRequireTheCurrentMetadataVersion') }}{{ data.org.version }}).
                    </p>

                    <div
                        v-if="generalError"
                        role="alert"
                        class="mt-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3 text-sm text-[var(--gf-danger)]"
                    >
                        <p>{{ generalError }}</p>
                        <button type="button" class="workspace-button mt-2" @click="load">
                            {{ $t('ui.reloadLatestSettings') }}
                        </button>
                    </div>

                    <div
                        v-if="generalSuccess"
                        role="status"
                        class="mt-4 rounded-xl border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] p-3 text-sm text-[var(--gf-success)]"
                    >
                        {{ generalSuccess }}
                    </div>

                    <p
                        v-if="!canManageOrganization(data.org.currentUserRole, data.org.status)"
                        class="mt-4 text-xs text-[var(--gf-warning)]"
                    >
                        {{ $t('ui.generalSettingsAreReadOnlyWhileThe') }} {{ formatStatusLabel(data.org.status) }}.
                    </p>

                    <form
                        class="mt-4 grid gap-4 sm:grid-cols-2"
                        novalidate
                        @submit.prevent="saveGeneralSettings"
                    >
                        <div>
                            <label for="org-settings-name" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.organizationName') }}</label>
                            <input
                                id="org-settings-name"
                                v-model="nameInput"
                                type="text"
                                :maxlength="ORGANIZATION_MAX_NAME_LENGTH"
                                class="workspace-input"
                                :disabled="
                                    savingGeneral ||
                                    !canManageOrganization(data.org.currentUserRole, data.org.status)
                                "
                                @input="markGeneralEdited"
                            />
                        </div>
                        <div>
                            <label for="org-settings-slug" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.organizationSlug') }}</label>
                            <input
                                id="org-settings-slug"
                                v-model="slugInput"
                                type="text"
                                :maxlength="WORKSPACE_MAX_SLUG_LENGTH"
                                class="workspace-input font-mono"
                                autocapitalize="none"
                                spellcheck="false"
                                :disabled="
                                    savingGeneral ||
                                    !canManageOrganization(data.org.currentUserRole, data.org.status)
                                "
                                @input="markGeneralEdited"
                            />
                        </div>
                        <p
                            v-if="generalFieldError"
                            role="alert"
                            class="text-xs text-[var(--gf-danger)] sm:col-span-2"
                        >
                            {{ generalFieldError }}
                        </p>
                        <div class="sm:col-span-2">
                            <button
                                type="submit"
                                class="gf-btn-primary"
                                :disabled="
                                    savingGeneral ||
                                    !canManageOrganization(data.org.currentUserRole, data.org.status)
                                "
                            >
                                {{ savingGeneral ? $t('feedback.savingChanges') : $t('feedback.saveGeneralSettings') }}
                            </button>
                        </div>
                    </form>
                </section>

                <!-- 2. Ownership Transfer -->
                <section :aria-label="$t('ui.ownershipTransfer')" class="workspace-panel">
                    <h2 class="text-base font-semibold text-[var(--gf-text)]">{{ $t('ui.ownershipTransfer') }}</h2>
                    <p class="mt-1.5 text-sm text-[var(--gf-text-secondary)]">
                        {{ $t('ui.transferOrganizationownerAuthorityToAnotherActiveMember') }}
                    </p>

                    <p
                        v-if="data.org.currentUserRole !== 'organizationOwner'"
                        class="mt-4 text-sm text-[var(--gf-text-muted)]"
                    >
                        {{ $t('ui.onlyAnOrganizationownerCanTransferOrganizationOwnership') }}
                    </p>
                    <p
                        v-else-if="data.org.status !== 'active'"
                        class="mt-4 text-sm text-[var(--gf-warning)]"
                    >
                        {{ $t('ui.ownershipCannotBeTransferredWhileTheOrganization') }} {{ formatStatusLabel(data.org.status) }}.
                    </p>
                    <template v-else>
                        <div
                            v-if="transferError"
                            role="alert"
                            class="mt-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3 text-sm text-[var(--gf-danger)]"
                        >
                            {{ transferError }}
                        </div>

                        <div
                            v-if="candidatesError"
                            role="alert"
                            class="mt-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3 text-sm text-[var(--gf-danger)]"
                        >
                            <p>{{ candidatesError }}</p>
                            <button type="button" class="workspace-button mt-2" @click="loadCandidates">
                                {{ $t('ui.retryLoadingCandidates') }}
                            </button>
                        </div>

                        <form
                            :aria-label="$t('ui.searchOwnershipCandidates')"
                            class="mt-4 flex flex-wrap items-end gap-3"
                            @submit.prevent="applyCandidateSearch"
                        >
                            <div class="min-w-[220px] flex-1">
                                <label for="transfer-candidate-search" class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                    {{ $t('ui.searchActiveMembers') }}
                                </label>
                                <input
                                    id="transfer-candidate-search"
                                    v-model="candidateSearchInput"
                                    type="search"
                                    maxlength="200"
                                    :placeholder="$t('ui.searchByNameOrEmail')"
                                    class="workspace-input"
                                    :disabled="transferring"
                                    @input="handleCandidateSearchInput"
                                />
                            </div>
                            <button
                                type="submit"
                                class="workspace-button"
                                :disabled="transferring || candidatesLoading"
                            >
                                {{ $t('ui.searchCandidates') }}
                            </button>
                            <button
                                v-if="appliedCandidateSearch || candidateSearchInput"
                                type="button"
                                class="workspace-button"
                                :disabled="transferring || candidatesLoading"
                                @click="clearCandidateSearch"
                            >
                                {{ $t('ui.clearSearch') }}
                            </button>
                        </form>

                        <p
                            v-if="candidatesLoading && !displayedCandidates.length"
                            role="status"
                            class="mt-4 text-sm text-[var(--gf-text-muted)]"
                        >
                            {{ $t('ui.loadingEligibleMembers') }}
                        </p>

                        <p
                            v-else-if="!displayedCandidates.length"
                            class="mt-4 text-sm text-[var(--gf-text-muted)]"
                        >
                            {{
                                appliedCandidateSearch
                                    ? $t('feedback.noActiveMembersMatchedYourSearch')
                                    : $t('feedback.noOtherActiveOrganizationMembersAreAvailable')
                            }}
                        </p>

                        <div v-else class="mt-4 space-y-4">
                            <div class="grid gap-4 sm:grid-cols-2">
                                <div>
                                    <label for="transfer-target-member" class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ $t('ui.newOrganizationOwner') }}
                                    </label>
                                    <select
                                        id="transfer-target-member"
                                        v-model="targetOwnerUserId"
                                        class="workspace-input"
                                        :disabled="transferring"
                                        @change="handleCandidateSelectChange"
                                    >
                                        <option
                                            v-for="member in displayedCandidates"
                                            :key="member.userId"
                                            :value="member.userId"
                                        >
                                            {{ member.displayName }} ({{ member.email }} · {{ formatRoleLabel(member.role) }})
                                        </option>
                                    </select>
                                </div>

                                <div>
                                    <label for="transfer-retain-role" class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                        {{ $t('ui.retainYourMembershipAs') }}
                                    </label>
                                    <select
                                        id="transfer-retain-role"
                                        v-model="retainRole"
                                        class="workspace-input"
                                        :disabled="transferring"
                                        @change="confirmingTransfer = false"
                                    >
                                        <option value="organizationAdmin">{{ $t('ui.organizationadmin') }}</option>
                                        <option value="organizationMember">{{ $t('ui.organizationmember') }}</option>
                                    </select>
                                </div>
                            </div>

                            <PageControls
                                :page="candidatePage"
                                :total="candidateTotalCount"
                                @change="changeCandidatePage"
                            />

                            <div v-if="!confirmingTransfer">
                                <button
                                    type="button"
                                    class="workspace-button border-[var(--gf-warning)]/50 text-[var(--gf-warning)]"
                                    :disabled="transferring || !targetOwnerUserId"
                                    @click="requestTransferReview"
                                >
                                    {{ $t('ui.reviewOwnershipTransfer') }}
                                </button>
                            </div>

                            <div
                                v-else
                                role="region"
                                :aria-label="$t('ui.confirmOwnershipTransfer')"
                                class="rounded-xl border border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] p-4"
                            >
                                <p class="text-sm text-[var(--gf-text)]">
                                    {{ $t('ui.confirmTransferring') }} <strong>{{ data.org.name }}</strong> {{ $t('ui.ownershipTo') }}
                                    <strong>{{ selectedTargetMember?.displayName }}</strong> ({{ selectedTargetMember?.email }}{{ $t('ui.yourRoleWillImmediatelyChangeTo') }} <strong>{{ formatRoleLabel(retainRole) }}</strong>.
                                </p>
                                <div class="mt-4 flex flex-wrap gap-3">
                                    <button
                                        type="button"
                                        class="workspace-button border-[var(--gf-warning)]/60 text-[var(--gf-warning)]"
                                        :disabled="transferring"
                                        @click="confirmOwnershipTransfer"
                                    >
                                        {{ transferring ? $t('feedback.transferringOwnership') : $t('feedback.confirmOwnershipTransfer') }}
                                    </button>
                                    <button
                                        type="button"
                                        class="workspace-button"
                                        :disabled="transferring"
                                        @click="confirmingTransfer = false"
                                    >
                                        {{ $t('ui.cancel') }}
                                    </button>
                                </div>
                            </div>
                        </div>
                    </template>
                </section>

                <!-- 3. Danger Zone -->
                <section
                    :aria-label="$t('ui.dangerZone')"
                    class="workspace-panel border-[var(--gf-danger)]/40"
                >
                    <h2 class="text-base font-semibold text-[var(--gf-danger)]">{{ $t('ui.dangerZone') }}</h2>
                    <p class="mt-1.5 text-sm text-[var(--gf-text-secondary)]">
                        {{ $t('ui.requestingOrganizationDeletionTransitionsTheOrganizationTo') }}
                        <code>{{ $t('ui.deleting') }}</code> {{ $t('ui.lifecycleStateAndBlocksFurtherMutationsWhile') }}
                    </p>

                    <p
                        v-if="data.org.currentUserRole !== 'organizationOwner'"
                        class="mt-4 text-sm text-[var(--gf-text-muted)]"
                    >
                        {{ $t('ui.onlyAnOrganizationownerCanRequestOrganizationDeletion') }}
                    </p>
                    <p
                        v-else-if="data.org.status === 'deleting'"
                        role="status"
                        class="mt-4 text-sm text-[var(--gf-warning)]"
                    >
                        {{ $t('ui.deletionHasAlreadyBeenRequestedForThis') }}
                        <strong>{{ formatStatusLabel(data.org.status) }}</strong> {{ $t('ui.versionLabel') }} {{ data.org.version }}).
                    </p>
                    <template v-else-if="canDeleteOrganization(data.org.currentUserRole, data.org.status)">
                        <div
                            v-if="deleteError"
                            role="alert"
                            class="mt-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3 text-sm text-[var(--gf-danger)]"
                        >
                            {{ deleteError }}
                        </div>

                        <div class="mt-4 max-w-md">
                            <label for="delete-confirmation-slug" class="text-xs font-medium text-[var(--gf-text-secondary)]">
                                {{ $t('ui.type') }} <code>{{ data.org.slug }}</code> {{ $t('ui.toConfirmDeletionRequest') }}
                            </label>
                            <input
                                id="delete-confirmation-slug"
                                v-model="confirmationSlug"
                                type="text"
                                class="workspace-input"
                                :placeholder="data.org.slug"
                                :disabled="deleting"
                                @input="confirmingDelete = false"
                            />
                        </div>

                        <div v-if="!confirmingDelete" class="mt-4">
                            <button
                                type="button"
                                class="workspace-button border-[var(--gf-danger)]/50 text-[var(--gf-danger)]"
                                :disabled="deleting"
                                @click="requestDeletionReview"
                            >
                                {{ $t('ui.requestOrganizationDeletion') }}
                            </button>
                        </div>

                        <div
                            v-else
                            role="region"
                            :aria-label="$t('ui.confirmOrganizationDeletionRequest')"
                            class="mt-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-4"
                        >
                            <p class="text-sm text-[var(--gf-text)]">
                                {{ $t('ui.confirmPlacing') }} <strong>{{ data.org.name }}</strong> ({{ data.org.slug }}{{ $t('ui.intoThe') }}
                                <strong>{{ $t('ui.deleting') }}</strong> {{ $t('ui.lifecycleState') }}
                            </p>
                            <div class="mt-4 flex flex-wrap gap-3">
                                <button
                                    type="button"
                                    class="workspace-button border-[var(--gf-danger)]/60 text-[var(--gf-danger)]"
                                    :disabled="deleting"
                                    @click="confirmDeletionRequest"
                                >
                                    {{ deleting ? $t('feedback.submittingRequest') : $t('feedback.confirmDeletionRequest') }}
                                </button>
                                <button
                                    type="button"
                                    class="workspace-button"
                                    :disabled="deleting"
                                    @click="confirmingDelete = false"
                                >
                                    {{ $t('ui.cancel') }}
                                </button>
                            </div>
                        </div>
                    </template>
                </section>
            </div>
        </template>
    </ResourceState>
</template>
