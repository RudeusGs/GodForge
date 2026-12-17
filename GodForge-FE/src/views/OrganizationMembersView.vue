<script setup lang="ts">
import { computed, onScopeDispose, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { organizationsApi } from '@/api/workspace/organizations.api';
import type { OrganizationMember, UpdateOrganizationMemberInput } from '@/api/workspace/workspace.models';
import {
    canInviteMembers,
    canManageMember,
    extractErrorCode,
    notifyWorkspaceChanged,
    useResource,
    workspaceError,
} from '@/features/workspace/workspaceState';
import { useAuthStore } from '@/stores/auth.store';
import { formatLocaleDate, i18n as messageCatalog } from '@/i18n';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import PageControls from '@/components/workspace/PageControls.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();

const id = computed(() => String(route.params.organizationId));
const page = ref(1);
const roleFilter = ref('');
const statusFilter = ref('');
const searchInput = ref('');
const appliedSearch = ref('');

const actionError = ref('');
const actionSuccess = ref('');
const busyUserId = ref('');

interface PendingEdit {
    userId: string;
    displayName: string;
    email: string;
    role: UpdateOrganizationMemberInput['role'];
    status: UpdateOrganizationMemberInput['status'];
    version: number;
}

interface PendingRemoval {
    userId: string;
    displayName: string;
    email: string;
    isSelf: boolean;
}

const editingMember = ref<PendingEdit | null>(null);
const confirmingEdit = ref(false);
const confirmingRemoval = ref<PendingRemoval | null>(null);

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
    const requestedRole = roleFilter.value;
    const requestedStatus = statusFilter.value;
    const requestedSearch = appliedSearch.value;
    const [orgRes, membersRes] = await Promise.all([
        organizationsApi.get(organizationId),
        organizationsApi.listMembers(organizationId, {
            page: requestedPage,
            pageSize: 20,
            role: requestedRole || undefined,
            status: requestedStatus || undefined,
            search: requestedSearch || undefined,
        }),
    ]);
    return { org: orgRes.data, members: membersRes };
});

function resetTransientState() {
    actionError.value = '';
    actionSuccess.value = '';
    busyUserId.value = '';
    editingMember.value = null;
    confirmingEdit.value = false;
    confirmingRemoval.value = null;
}

watch(
    id,
    () => {
        activeTenantEpoch++;
        page.value = 1;
        roleFilter.value = '';
        statusFilter.value = '';
        searchInput.value = '';
        appliedSearch.value = '';
        resetTransientState();
        void load();
    },
    { immediate: true }
);

watch([page, roleFilter, statusFilter, appliedSearch], () => {
    void load();
});

function applySearch() {
    page.value = 1;
    appliedSearch.value = searchInput.value.trim();
}

function clearFilters() {
    page.value = 1;
    roleFilter.value = '';
    statusFilter.value = '';
    searchInput.value = '';
    appliedSearch.value = '';
}

function allowedRolesForActor(actorRole: string): UpdateOrganizationMemberInput['role'][] {
    if (actorRole === 'organizationOwner') {
        return ['organizationOwner', 'organizationAdmin', 'organizationMember'];
    }
    return ['organizationMember'];
}

function canEditRow(member: OrganizationMember): boolean {
    if (!data.value || member.status === 'removed') return false;
    return canManageMember(data.value.org.currentUserRole, data.value.org.status, member.role);
}

function canRemoveRow(member: OrganizationMember): boolean {
    if (!data.value || data.value.org.status !== 'active' || member.status === 'removed') {
        return false;
    }
    const isSelf = auth.user?.id === member.userId;
    if (isSelf) {
        return true;
    }
    if (!['organizationOwner', 'organizationAdmin'].includes(data.value.org.currentUserRole)) {
        return false;
    }
    return canManageMember(data.value.org.currentUserRole, data.value.org.status, member.role);
}

function startEdit(member: OrganizationMember) {
    actionError.value = '';
    actionSuccess.value = '';
    confirmingRemoval.value = null;
    confirmingEdit.value = false;
    editingMember.value = {
        userId: member.userId,
        displayName: member.displayName,
        email: member.email,
        role: (member.role as UpdateOrganizationMemberInput['role']) || 'organizationMember',
        status: member.status === 'suspended' ? 'suspended' : 'active',
        version: member.version,
    };
}

function cancelEdit() {
    editingMember.value = null;
    confirmingEdit.value = false;
}

function requestEditConfirmation() {
    if (!editingMember.value) return;
    confirmingEdit.value = true;
}

async function submitEdit() {
    if (!editingMember.value || !data.value) return;
    const currentEdit = editingMember.value;
    const organizationId = id.value;
    const mutationEpoch = activeTenantEpoch;
    busyUserId.value = currentEdit.userId;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        await organizationsApi.updateMember(organizationId, currentEdit.userId, {
            role: currentEdit.role,
            status: currentEdit.status,
            version: currentEdit.version,
        });
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        editingMember.value = null;
        confirmingEdit.value = false;
        actionSuccess.value = messageCatalog.global.t('feedback.membershipUpdatedFor', { name: currentEdit.displayName });
        notifyWorkspaceChanged();
        await load();
    } catch (cause) {
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        actionError.value = workspaceError(cause);
        const code = extractErrorCode(cause);
        if (code === 'CONCURRENCY_CONFLICT' || code === 'LAST_OWNER_REQUIRED' || code === 'MEMBERSHIP_NOT_FOUND') {
            editingMember.value = null;
            confirmingEdit.value = false;
            await load();
        }
    } finally {
        if (isCurrentTenant(organizationId, mutationEpoch)) {
            busyUserId.value = '';
        }
    }
}

function startRemoval(member: OrganizationMember) {
    actionError.value = '';
    actionSuccess.value = '';
    editingMember.value = null;
    confirmingEdit.value = false;
    confirmingRemoval.value = {
        userId: member.userId,
        displayName: member.displayName,
        email: member.email,
        isSelf: auth.user?.id === member.userId,
    };
}

async function confirmRemoveMember() {
    if (!confirmingRemoval.value) return;
    const target = confirmingRemoval.value;
    const organizationId = id.value;
    const mutationEpoch = activeTenantEpoch;
    busyUserId.value = target.userId;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        await organizationsApi.removeMember(organizationId, target.userId);
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        confirmingRemoval.value = null;
        notifyWorkspaceChanged();
        if (target.isSelf) {
            await router.replace({ name: 'dashboard' });
            return;
        }
        actionSuccess.value = messageCatalog.global.t('feedback.memberRemovedFromOrg', { name: target.displayName });
        await load();
    } catch (cause) {
        if (!isCurrentTenant(organizationId, mutationEpoch)) return;
        actionError.value = workspaceError(cause);
        confirmingRemoval.value = null;
        await load();
    } finally {
        if (isCurrentTenant(organizationId, mutationEpoch)) {
            busyUserId.value = '';
        }
    }
}

const formatDate = (value: string) => formatLocaleDate(value);
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <div class="mb-6 flex flex-wrap items-start justify-between gap-4">
                <div>
                    <p class="font-mono text-xs text-[var(--gf-brand)]">{{ data.org.name }} / {{ data.org.slug }}</p>
                    <h1 class="mt-1.5 text-2xl font-semibold tracking-tight">{{ $t('ui.members') }}</h1>
                    <p class="mt-1 text-xs text-[var(--gf-text-muted)]">{{ formatRoleLabel(data.org.currentUserRole) }} · {{ formatStatusLabel(data.org.status) }}</p>
                </div>
                <router-link
                    v-if="canInviteMembers(data.org.currentUserRole, data.org.status)"
                    class="gf-btn-primary"
                    :to="{ name: 'organizationInvitations', params: { organizationId: data.org.id } }"
                >
                    {{ $t('ui.inviteMembers') }}
                </router-link>
            </div>


            <div
                v-if="actionError"
                role="alert"
                class="workspace-panel mb-6 border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] text-[var(--gf-danger)]"
            >
                <p class="text-sm">{{ actionError }}</p>
            </div>

            <div
                v-if="actionSuccess"
                role="status"
                class="workspace-panel mb-6 border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] text-[var(--gf-success)]"
            >
                <p class="text-sm">{{ actionSuccess }}</p>
            </div>

            <form
                :aria-label="$t('ui.filterOrganizationMembers')"
                class="workspace-panel mb-6 grid gap-4 sm:grid-cols-2 lg:grid-cols-4"
                @submit.prevent="applySearch"
            >
                <div>
                    <label for="member-search" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.searchMembers') }}</label>
                    <input
                        id="member-search"
                        v-model="searchInput"
                        type="search"
                        maxlength="200"
                        :placeholder="$t('ui.nameOrEmail')"
                        class="workspace-input"
                    />
                </div>
                <div>
                    <label for="member-role-filter" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.roleFilter') }}</label>
                    <select
                        id="member-role-filter"
                        v-model="roleFilter"
                        class="workspace-input"
                        @change="page = 1"
                    >
                        <option value="">{{ $t('ui.allRoles') }}</option>
                        <option value="organizationOwner">{{ $t('ui.organizationowner') }}</option>
                        <option value="organizationAdmin">{{ $t('ui.organizationadmin') }}</option>
                        <option value="organizationMember">{{ $t('ui.organizationmember') }}</option>
                    </select>
                </div>
                <div>
                    <label for="member-status-filter" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.statusFilter') }}</label>
                    <select
                        id="member-status-filter"
                        v-model="statusFilter"
                        class="workspace-input"
                        @change="page = 1"
                    >
                        <option value="">{{ $t('ui.activeAndSuspended') }}</option>
                        <option value="active">{{ $t('ui.active') }}</option>
                        <option value="suspended">{{ $t('ui.suspended') }}</option>
                        <option value="removed">{{ $t('ui.removed') }}</option>
                    </select>
                </div>
                <div class="flex items-end gap-2">
                    <button type="submit" class="workspace-button">{{ $t('ui.search') }}</button>
                    <button
                        v-if="roleFilter || statusFilter || appliedSearch || searchInput"
                        type="button"
                        class="workspace-button"
                        @click="clearFilters"
                    >
                        {{ $t('ui.clearFilters') }}
                    </button>
                </div>
            </form>

            <section
                v-if="confirmingRemoval"
                role="dialog"
                aria-modal="false"
                :aria-label="$t('ui.confirmMemberRemoval')"
                class="workspace-panel mb-6 border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)]"
            >
                <h2 class="text-base font-semibold text-[var(--gf-danger)]">
                    {{ confirmingRemoval.isSelf ? $t('feedback.leaveOrganization') : $t('feedback.removeOrganizationMember') }}
                </h2>
                <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">
                    <template v-if="confirmingRemoval.isSelf">
                        {{ $t('ui.areYouSureYouWantToLeave') }} <strong>{{ data.org.name }}</strong>{{ $t('ui.yourOrganizationAndProjectMembershipsInThis') }}
                    </template>
                    <template v-else>
                        {{ $t('ui.remove') }} <strong>{{ confirmingRemoval.displayName }}</strong> ({{ confirmingRemoval.email }}{{ $t('ui.from') }} <strong>{{ data.org.name }}</strong>{{ $t('ui.allProjectMembershipsInThisOrganizationWill') }}
                    </template>
                </p>
                <div class="mt-4 flex flex-wrap gap-3">
                    <button
                        type="button"
                        class="workspace-button border-[var(--gf-danger)]/50 text-[var(--gf-danger)]"
                        :disabled="busyUserId === confirmingRemoval.userId"
                        @click="confirmRemoveMember"
                    >
                        {{ confirmingRemoval.isSelf ? $t('feedback.confirmLeave') : $t('feedback.confirmRemoval') }}
                    </button>
                    <button
                        type="button"
                        class="workspace-button"
                        :disabled="busyUserId === confirmingRemoval.userId"
                        @click="confirmingRemoval = null"
                    >
                        {{ $t('ui.cancel') }}
                    </button>
                </div>
            </section>

            <div v-if="!data.members.data.length" class="workspace-panel">
                <h2 class="text-base font-semibold">{{ $t('ui.noMatchingMembers') }}</h2>
                <p class="mt-2 text-sm text-[var(--gf-text-muted)]">
                    {{ $t('ui.noOrganizationMembersMatchedTheCurrentFilters') }}
                </p>
            </div>

            <ul v-else :aria-label="$t('ui.organizationMembers')" class="space-y-3">
                <li
                    v-for="member in data.members.data"
                    :key="member.userId"
                    class="workspace-panel"
                >
                    <div class="flex flex-wrap items-start justify-between gap-4">
                        <div>
                            <div class="flex flex-wrap items-center gap-2">
                                <h2 class="text-base font-semibold">
                                    <router-link v-if="member.username" :to="{ name: 'userProfile', params: { username: member.username } }" class="text-[var(--gf-brand)] hover:underline">{{ member.displayName }}</router-link>
                                    <span v-else>{{ member.displayName }}</span>
                                    <router-link
                                        v-if="member.username"
                                        :to="{ name: 'userProfile', params: { username: member.username } }"
                                        class="ml-1.5 font-mono text-xs font-normal text-[var(--gf-text-muted)] hover:text-[var(--gf-brand)]"
                                    >
                                        @{{ member.username }}
                                    </router-link>
                                    <span
                                        v-if="auth.user?.id === member.userId"
                                        class="ml-2 rounded-full border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2 py-0.5 text-[11px] text-[var(--gf-brand)]"
                                    >
                                        {{ $t('ui.you') }}
                                    </span>
                                </h2>
                                <span class="rounded-full border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2 py-0.5 font-mono text-[11px] text-[var(--gf-brand)]">{{ formatRoleLabel(member.role) }}</span>
                                <span class="rounded-full border border-[var(--gf-border)] bg-[var(--gf-elevated)] px-2 py-0.5 text-[11px] text-[var(--gf-text-secondary)]">{{ formatStatusLabel(member.status) }}</span>
                            </div>
                            <p class="mt-1 break-all font-mono text-xs text-[var(--gf-text-muted)]">{{ member.email }}</p>
                            <p class="mt-1.5 text-xs text-[var(--gf-text-muted)]">
                                <span class="font-medium text-[var(--gf-brand)]">{{ formatRoleLabel(member.role) }}</span>
                                ·
                                <span>{{ formatStatusLabel(member.status) }}</span>
                                ·
                                <span>{{ $t('ui.joined') }} {{ formatDate(member.joinedAt) }}</span>
                                ·
                                <span class="font-mono">v{{ member.version }}</span>
                            </p>
                            <p
                                v-if="member.role === 'organizationOwner' && member.status === 'active'"
                                class="mt-1.5 text-xs text-[var(--gf-text-muted)]"
                            >
                                {{ $t('ui.organizationOwnerAtLeastOneActiveOwner') }}
                            </p>
                        </div>

                        <div class="flex flex-wrap gap-2">
                            <button
                                v-if="canEditRow(member) && editingMember?.userId !== member.userId"
                                type="button"
                                class="workspace-button text-xs"
                                :disabled="Boolean(busyUserId)"
                                @click="startEdit(member)"
                            >
                                {{ $t('ui.manageRole') }}
                            </button>
                            <button
                                v-if="canRemoveRow(member)"
                                type="button"
                                class="workspace-button text-xs text-[var(--gf-danger)]"
                                :disabled="Boolean(busyUserId)"
                                @click="startRemoval(member)"
                            >
                                {{ auth.user?.id === member.userId ? $t('feedback.leaveOrganization') : $t('feedback.removeMember') }}
                            </button>
                        </div>
                    </div>

                    <div
                        v-if="editingMember && editingMember.userId === member.userId"
                        class="mt-4 border-t border-[var(--gf-border)] pt-4"
                    >
                        <div class="grid gap-4 sm:grid-cols-2">
                            <div>
                                <label :for="`role-${member.userId}`" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.organizationRole') }}</label>
                                <select
                                    :id="`role-${member.userId}`"
                                    v-model="editingMember.role"
                                    class="workspace-input"
                                    :disabled="busyUserId === member.userId"
                                    @change="confirmingEdit = false"
                                >
                                    <option
                                        v-for="roleOption in allowedRolesForActor(data.org.currentUserRole)"
                                        :key="roleOption"
                                        :value="roleOption"
                                    >
                                        {{ formatRoleLabel(roleOption) }}
                                    </option>
                                </select>
                            </div>
                            <div>
                                <label :for="`status-${member.userId}`" class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.membershipStatus') }}</label>
                                <select
                                    :id="`status-${member.userId}`"
                                    v-model="editingMember.status"
                                    class="workspace-input"
                                    :disabled="busyUserId === member.userId"
                                    @change="confirmingEdit = false"
                                >
                                    <option value="active">{{ $t('ui.active') }}</option>
                                    <option value="suspended">{{ $t('ui.suspended') }}</option>
                                </select>
                            </div>
                        </div>

                        <div v-if="!confirmingEdit" class="mt-4 flex flex-wrap gap-3">
                            <button
                                type="button"
                                class="gf-btn-primary text-xs"
                                :disabled="busyUserId === member.userId"
                                @click="requestEditConfirmation"
                            >
                                {{ $t('ui.reviewChange') }}
                            </button>
                            <button
                                type="button"
                                class="workspace-button text-xs"
                                :disabled="busyUserId === member.userId"
                                @click="cancelEdit"
                            >
                                {{ $t('ui.cancel') }}
                            </button>
                        </div>

                        <div
                            v-else
                            role="region"
                            :aria-label="$t('ui.confirmMembershipUpdate')"
                            class="mt-4 rounded-xl border border-[var(--gf-brand)]/40 bg-[var(--gf-bg)] p-4"
                        >
                            <p class="text-sm text-[var(--gf-text-secondary)]">
                                {{ $t('ui.confirmUpdating') }} <strong>{{ member.displayName }}</strong> {{ $t('ui.toRole') }}
                                <strong>{{ formatRoleLabel(editingMember.role) }}</strong> {{ $t('ui.andStatus') }}
                                <strong>{{ formatStatusLabel(editingMember.status) }}</strong> {{ $t('ui.versionLabel') }} {{ editingMember.version }})?
                            </p>
                            <div class="mt-3 flex flex-wrap gap-3">
                                <button
                                    type="button"
                                    class="gf-btn-primary text-xs"
                                    :disabled="busyUserId === member.userId"
                                    @click="submitEdit"
                                >
                                    {{ busyUserId === member.userId ? $t('common.actions.saving') : $t('feedback.confirmUpdate') }}
                                </button>
                                <button
                                    type="button"
                                    class="workspace-button text-xs"
                                    :disabled="busyUserId === member.userId"
                                    @click="cancelEdit"
                                >
                                    {{ $t('ui.cancel') }}
                                </button>
                            </div>
                        </div>
                    </div>
                </li>
            </ul>

            <PageControls
                :page="page"
                :total="data.members.meta.totalCount"
                @change="page = $event"
            />
        </template>
    </ResourceState>
</template>
