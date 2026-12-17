<script setup lang="ts">
import { formatLocaleDate, i18n as messageCatalog } from '@/i18n';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import { computed, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { projectsApi } from '@/api/workspace/projects.api';
import type { OrganizationMember, ProjectMember, ProjectRole } from '@/api/workspace/workspace.models';
import { projectRoles, useProjectWorkspace } from '@/features/workspace/projectWorkspace';
import { useResource } from '@/features/workspace/workspaceState';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { useAuthStore } from '@/stores/auth.store';
import ProjectMemberPicker from '@/components/workspace/ProjectMemberPicker.vue';
import PageControls from '@/components/workspace/PageControls.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';
import WorkspaceActionPanel from '@/components/workspace/WorkspaceActionPanel.vue';

const { data, loading, error, load, id, identity, busy, actionError, success, owner, mutable, mutate, captureContext } = useProjectWorkspace();
const auth = useAuthStore();
const router = useRouter();

// Centralized authorization: adding, updating and removing project members requires
// `projectMembers.add` / `projectMembers.updateRole` / `projectMembers.remove`
// (maintainer and project owner only). The role-ownership guard below stays explicit
// because it is a per-target rule, not a role-capability rule.
const permissions = useProjectPermissions({
    role: () => data.value?.project.currentUserRole,
    mutable: () => mutable.value,
});
const page = ref(1);
const search = ref('');
const applied = ref('');
const role = ref('');
const status = ref('');
const adding = ref(false);
const candidate = ref<OrganizationMember>();
const newRole = ref<ProjectRole>('developer');
const editing = ref<ProjectMember>();
const editedRole = ref<ProjectRole>('developer');
const removing = ref<ProjectMember>();
let addKey = '';
const allowedRoles = computed(() => projectRoles.filter(value => owner.value || value !== 'projectOwner'));
const members = useResource(async () => {
    return projectsApi.listMembers(id.value, { page: page.value, pageSize: 20, search: applied.value || undefined, role: role.value || undefined, status: status.value || undefined });
});
const { data: directory, loading: membersLoading, error: membersError, load: loadMembers } = members;
watch(identity, () => {
    page.value = 1; search.value = ''; applied.value = ''; role.value = ''; status.value = '';
    adding.value = false; candidate.value = undefined; editing.value = undefined; removing.value = undefined; addKey = '';
});
watch([() => data.value?.project.id, page, applied, role, status], () => { if (data.value) void loadMembers(); });
watch([candidate, newRole], () => { addKey = ''; });
function canManage(member: ProjectMember) {
    return permissions.canManageMembers.value && member.status === 'active' && (owner.value || member.role !== 'projectOwner');
}
function edit(member: ProjectMember) { editing.value = { ...member }; editedRole.value = member.role; }
async function add() {
    if (!candidate.value || !permissions.canManageMembers.value) return;
    addKey ||= crypto.randomUUID();
    const input = { userId: candidate.value.userId, role: newRole.value };
    await mutate(projectId => projectsApi.addMember(projectId, input, addKey), messageCatalog.global.t('feedback.projectMemberAdded'), async () => { adding.value = false; candidate.value = undefined; await loadMembers(); });
}
async function update() {
    if (!editing.value) return;
    const isCurrent = captureContext();
    const member = editing.value;
    await mutate(projectId => projectsApi.updateMember(projectId, member.userId, { role: editedRole.value, version: member.version }), messageCatalog.global.t('feedback.projectRoleUpdated'), async () => { editing.value = undefined; await loadMembers(); });
    // A conflict requires selecting the freshly loaded member before another submission.
    if (isCurrent() && actionError.value) { editing.value = undefined; await loadMembers(); }
}
async function remove() {
    if (!removing.value) return;
    const member = removing.value;
    const self = member.userId === auth.user?.id;
    await mutate(projectId => projectsApi.removeMember(projectId, member.userId), self ? messageCatalog.global.t('feedback.youLeftTheProject') : messageCatalog.global.t('feedback.projectMemberRemovedOrganizationMembershipIsRetained'), async () => {
        removing.value = undefined;
        if (self) await router.replace({ name: 'organizationProjects', params: { organizationId: data.value?.org.id ?? String(router.currentRoute.value.params.organizationId) } });
        else await loadMembers();
    });
}
</script>
<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <nav :aria-label="$t('ui.breadcrumb')" class="text-xs font-medium text-[var(--gf-brand)]"><router-link :to="{ name: 'organizationProjects', params: { organizationId: data.org.id } }" class="hover:underline">{{ data.org.name }} {{ $t('ui.projectsLabel') }}</router-link></nav>
            <div class="mt-2 flex flex-wrap items-start justify-between gap-4">
                <div>
                    <h1 class="break-words text-2xl font-semibold tracking-tight">{{ data.project.name }} {{ $t('ui.membersLabel') }}</h1>
                    <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.projectStatus') }} {{ formatStatusLabel(data.project.status) }}{{ $t('ui.projectAccessRequiresActiveOrganizationMembership') }}</p>
                </div>
                <button v-if="permissions.canManageMembers.value" class="gf-btn-primary" :disabled="busy" @click="adding = !adding; candidate = undefined">{{ $t('ui.addMember') }}</button>
            </div>
            <p v-if="actionError" role="alert" class="my-4 rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-4 py-2.5 text-sm text-[var(--gf-danger)]">{{ actionError }}</p>
            <p v-if="success" role="status" class="my-4 rounded-lg border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-4 py-2.5 text-sm text-[var(--gf-success)]">{{ success }}</p>
            <WorkspaceActionPanel v-if="adding && permissions.canManageMembers.value" :aria-label="$t('ui.addProjectMember')">
                <h2 class="text-lg font-semibold">{{ $t('ui.addOrganizationMember') }}</h2>
                <p class="my-2 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.selectAnActiveOrganizationMemberExternalCollaborators') }} <router-link class="text-[var(--gf-brand)] underline" :to="{ name: 'organizationOverview', params: { organizationId: data.org.id } }">{{ $t('ui.organizationInvitationLabel') }}</router-link>.</p>
                <ProjectMemberPicker :key="identity" :organization-id="data.org.id" :project-id="id" source="organization" @select="candidate = $event" />
                <form v-if="candidate" class="mt-3 space-y-4" @submit.prevent="add">
                    <p class="text-sm">{{ $t('ui.selectedLabel') }} <strong>{{ candidate.displayName }}</strong> · {{ candidate.email }}</p>
                    <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.newMemberRole') }}<select v-model="newRole" class="workspace-input"><option v-for="value in allowedRoles" :key="value" :value="value">{{ formatRoleLabel(value) }}</option></select></label>
                    <button class="gf-btn-primary" :disabled="busy">{{ $t('ui.confirmAddMember') }}</button>
                </form>
                <button class="workspace-button mt-3" :disabled="busy" @click="adding = false">{{ $t('ui.cancelAdding') }}</button>
            </WorkspaceActionPanel>
            <form class="workspace-panel my-5 flex flex-wrap items-end gap-3" @submit.prevent="page = 1; applied = search.trim()">
                <label class="grow text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.searchMembers') }}<input v-model="search" class="workspace-input" type="search" :placeholder="$t('ui.nameOrEmail')" /></label>
                <label class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.roleFilter') }}<select v-model="role" class="workspace-input" @change="page = 1"><option value="">{{ $t('ui.allRoles') }}</option><option v-for="value in projectRoles" :key="value" :value="value">{{ formatRoleLabel(value) }}</option></select></label>
                <label class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.statusFilter') }}<select v-model="status" class="workspace-input" @change="page = 1"><option value="">{{ $t('ui.allStatuses') }}</option><option value="active">{{ $t('ui.active') }}</option><option value="suspended">{{ $t('ui.suspended') }}</option><option value="removed">{{ $t('ui.removed') }}</option></select></label>
                <button class="workspace-button">{{ $t('ui.search') }}</button>
            </form>
            <ResourceState :loading="membersLoading" :error="membersError" @retry="loadMembers">
                <p v-if="directory && !directory.data.length" class="workspace-panel text-sm text-[var(--gf-text-muted)]">{{ $t('ui.noProjectMembersMatchTheseFilters') }}</p>
                <ul v-if="directory" :aria-label="$t('ui.projectMembers')" class="space-y-3">
                    <li v-for="member in directory.data" :key="member.userId" class="workspace-panel flex flex-wrap items-center justify-between gap-4">
                        <div class="min-w-0 break-words">
                            <div class="flex flex-wrap items-center gap-2">
                                <h2 class="text-sm font-semibold">
                                    <router-link v-if="member.username" :to="{ name: 'userProfile', params: { username: member.username } }" class="text-[var(--gf-brand)] hover:underline">{{ member.displayName }}</router-link>
                                    <span v-else>{{ member.displayName }}</span>
                                </h2>
                                <router-link v-if="member.username" :to="{ name: 'userProfile', params: { username: member.username } }" class="font-mono text-xs text-[var(--gf-text-muted)] hover:text-[var(--gf-brand)]">@{{ member.username }}</router-link>
                                <span class="rounded-full border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2 py-0.5 font-mono text-[11px] text-[var(--gf-brand)]">{{ formatRoleLabel(member.role) }}</span>
                                <span class="rounded-full border border-[var(--gf-border)] bg-[var(--gf-elevated)] px-2 py-0.5 text-[11px] text-[var(--gf-text-secondary)]">{{ formatStatusLabel(member.status) }}</span>
                            </div>
                            <p class="mt-1 break-all font-mono text-xs text-[var(--gf-text-muted)]">{{ member.email }}</p>
                            <p class="mt-1.5 text-xs text-[var(--gf-text-muted)]"><span>{{ formatRoleLabel(member.role) }} · {{ formatStatusLabel(member.status) }}</span> {{ $t('ui.joinedLabel') }} {{ formatLocaleDate(member.joinedAt) }} {{ $t('ui.membershipVersion') }} {{ member.version }}</p>
                        </div>
                        <div class="flex flex-wrap gap-2">
                            <button v-if="canManage(member)" class="workspace-button text-xs" :disabled="busy" @click="edit(member)">{{ $t('ui.changeRole') }}</button>
                            <button v-if="canManage(member) || (mutable && member.status === 'active' && member.userId === auth.user?.id)" class="workspace-button text-xs text-[var(--gf-danger)]" :disabled="busy" @click="removing = member">{{ member.userId === auth.user?.id ? $t('feedback.leaveProject') : $t('feedback.removeMember') }}</button>
                        </div>
                    </li>
                </ul>
                <PageControls v-if="directory" :page="page" :total="directory.meta.totalCount" @change="page = $event" />
            </ResourceState>
            <WorkspaceActionPanel v-if="editing" :aria-label="$t('ui.confirmRoleChange')">
                <h2 class="text-lg font-semibold">{{ $t('ui.changeRoleFor') }} {{ editing.displayName }}</h2>
                <form class="mt-4 space-y-4" @submit.prevent="update"><label for="project-member-role" class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.projectRole') }}</label><select id="project-member-role" v-model="editedRole" class="workspace-input"><option v-for="value in allowedRoles" :key="value" :value="value">{{ formatRoleLabel(value) }}</option></select><p class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.confirmThisChangeToProjectAuthorityThe') }}</p><button class="gf-btn-primary" :disabled="busy">{{ $t('ui.confirmRoleChange') }}</button><button type="button" class="workspace-button ml-3" :disabled="busy" @click="editing = undefined">{{ $t('ui.cancel') }}</button></form>
            </WorkspaceActionPanel>
            <WorkspaceActionPanel v-if="removing" :aria-label="$t('ui.confirmMemberRemoval')">
                <h2 class="text-lg font-semibold">{{ $t('ui.remove') }} {{ removing.displayName }} {{ $t('ui.fromThisProject') }}</h2><p class="my-3 text-sm text-[var(--gf-text-secondary)]">{{ $t('ui.projectAccessIsRevokedImmediatelyOrganizationMembership') }}</p><button class="workspace-button border-[var(--gf-danger)]/50 text-[var(--gf-danger)]" :disabled="busy" @click="remove">{{ $t('ui.confirmRemoval') }}</button><button class="workspace-button ml-3" :disabled="busy" @click="removing = undefined">{{ $t('ui.cancel') }}</button>
            </WorkspaceActionPanel>
        </template>
    </ResourceState>
</template>
