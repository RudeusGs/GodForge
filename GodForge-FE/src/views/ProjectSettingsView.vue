<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import { ref, watch } from 'vue';
import { projectsApi } from '@/api/workspace/projects.api';
import type { OrganizationMember, ProjectInput, TransferProjectOwnershipInput, UpdateProjectSettingsInput } from '@/api/workspace/workspace.models';
import { useProjectWorkspace } from '@/features/workspace/projectWorkspace';
import { isValidProjectName, isValidWorkspaceSlug, useResource } from '@/features/workspace/workspaceState';
import { useAuthStore } from '@/stores/auth.store';
import ProjectMemberPicker from '@/components/workspace/ProjectMemberPicker.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';
import WorkspaceActionPanel from '@/components/workspace/WorkspaceActionPanel.vue';

const { data, loading, error, load, id, identity, busy, actionError, success, manager, owner, mutable, mutate, captureContext } = useProjectWorkspace();
const auth = useAuthStore();
const general = ref<ProjectInput>({ name: '', slug: '', description: null, visibility: 'private' });
const preferences = ref<UpdateProjectSettingsInput>();
const candidate = ref<OrganizationMember>();
const retainedRole = ref<TransferProjectOwnershipInput['retainCurrentOwnerAs']>('maintainer');
const confirmation = ref<'archive' | 'restore' | 'delete' | 'ownership' | ''>('');
const confirmationSlug = ref('');
const validation = ref('');
let initialized = '';
const settings = useResource(async () => (await projectsApi.getSettings(id.value)).data);
const { data: settingsData, loading: settingsLoading, error: settingsError, load: loadSettings } = settings;
watch(identity, () => { settings.reset(); initialized = ''; preferences.value = undefined; candidate.value = undefined; confirmation.value = ''; confirmationSlug.value = ''; validation.value = ''; });
watch(data, value => {
    if (!value || initialized === value.project.id) return;
    initialized = value.project.id;
    general.value = { name: value.project.name, slug: value.project.slug, description: value.project.description, visibility: value.project.visibility as ProjectInput['visibility'] };
    if (manager.value) void loadSettings();
});
watch(settingsData, value => {
    if (value && value.projectId === id.value && !preferences.value) preferences.value = { analysisProfileKey: value.analysisProfileKey, aiAdvisoryEnabled: value.aiAdvisoryEnabled, defaultAssetVisibility: value.defaultAssetVisibility, notificationPolicyVersion: value.notificationPolicyVersion, version: value.version };
});
async function saveGeneral() {
    validation.value = '';
    if (!isValidProjectName(general.value.name) || !isValidWorkspaceSlug(general.value.slug)) { validation.value = messageCatalog.global.t('feedback.nameAndSlugMustBe180'); return; }
    const input = { ...general.value, name: general.value.name.trim(), slug: general.value.slug.trim(), version: data.value!.project.version };
    await mutate(projectId => projectsApi.update(projectId, input), messageCatalog.global.t('feedback.projectMetadataSaved'));
}
async function saveSettings() {
    if (!preferences.value || !settingsData.value) return;
    const input = { ...preferences.value, version: settingsData.value.version };
    const isCurrent = captureContext();
    await mutate(projectId => projectsApi.updateSettings(projectId, input), messageCatalog.global.t('feedback.projectSettingsSaved'));
    // Refresh settings' independent concurrency domain even after a conflict; keep edits.
    if (isCurrent()) await loadSettings();
}
async function execute() {
    if (!data.value || !confirmation.value) return;
    const action = confirmation.value;
    const version = data.value.project.version;
    const target = candidate.value?.userId;
    const retained = retainedRole.value;
    const slug = confirmationSlug.value;
    if (action === 'ownership' && !target) return;
    if (action === 'delete' && slug !== data.value.project.slug) return;
    await mutate(projectId => {
        if (action === 'archive') return projectsApi.archive(projectId, version);
        if (action === 'restore') return projectsApi.restore(projectId, version);
        if (action === 'delete') return projectsApi.requestDeletion(projectId, { version, confirmationSlug: slug });
        return projectsApi.transferOwnership(projectId, { newOwnerUserId: target!, retainCurrentOwnerAs: retained, version });
    }, action === 'delete'
        ? messageCatalog.global.t('feedback.deletionRequestAcceptedStatusDeletingDataIs')
        : action === 'ownership'
            ? messageCatalog.global.t('feedback.projectOwnershipTransferred')
            : action === 'archive'
                ? messageCatalog.global.t('feedback.projectArchived')
                : messageCatalog.global.t('feedback.projectRestored'), () => { confirmation.value = ''; candidate.value = undefined; });
}
</script>
<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <nav :aria-label="$t('ui.breadcrumb')" class="text-xs font-medium text-[var(--gf-brand)]"><router-link :to="{ name: 'organizationProjects', params: { organizationId: data.org.id } }" class="hover:underline">{{ data.org.name }} {{ $t('ui.projectsLabel') }}</router-link></nav>
            <div class="mt-2 flex flex-wrap items-center justify-between gap-3">
                <div>
                    <h1 class="break-words text-2xl font-semibold tracking-tight">{{ data.project.name }} {{ $t('ui.settingsLabel') }}</h1>
                    <p class="mt-1 text-xs text-[var(--gf-text-muted)]">{{ $t('ui.statusLabel') }} {{ $i18n.locale === 'vi-VN' ? formatStatusLabel(data.project.status) : data.project.status }} {{ $t('ui.projectVersion') }} {{ data.project.version }}</p>
                </div>
            </div>
            <p v-if="actionError || validation" role="alert" class="my-4 rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-4 py-2.5 text-sm text-[var(--gf-danger)]">{{ actionError || validation }}</p>
            <p v-if="success" role="status" class="my-4 rounded-lg border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-4 py-2.5 text-sm text-[var(--gf-success)]">{{ success }}</p>
            <p v-if="!manager" class="workspace-panel text-sm text-[var(--gf-text-muted)]">{{ $t('ui.youDoNotHaveProjectSettingsPermission') }}</p>
            <template v-else>
                <nav :aria-label="$t('ui.settingsSections')" class="my-5 flex flex-wrap gap-2 text-xs">
                    <a href="#general" class="workspace-button py-1.5">{{ $t('ui.general') }}</a>
                    <a href="#analysis" class="workspace-button py-1.5">{{ $t('ui.analysisAndPreferences') }}</a>
                    <a v-if="owner" href="#ownership" class="workspace-button py-1.5">{{ $t('ui.ownership') }}</a>
                    <a href="#lifecycle" class="workspace-button py-1.5">{{ $t('ui.lifecycle') }}</a>
                    <a v-if="owner" href="#danger" class="workspace-button py-1.5 text-[var(--gf-danger)]">{{ $t('ui.dangerZoneLabel') }}</a>
                </nav>
                <section id="general" class="workspace-panel my-5"><h2 class="text-base font-semibold">{{ $t('ui.generalSettings') }}</h2>
                    <form class="mt-4 space-y-4" @submit.prevent="saveGeneral"><fieldset :disabled="busy || !mutable" class="grid gap-4 sm:grid-cols-2">
                        <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.projectName') }}<input v-model="general.name" class="workspace-input" required maxlength="80" /></label>
                        <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.projectSlug') }}<input v-model="general.slug" class="workspace-input font-mono" required maxlength="80" /></label>
                        <label class="block text-xs font-medium text-[var(--gf-text-secondary)] sm:col-span-2">{{ $t('ui.projectDescription') }}<textarea v-model="general.description" class="workspace-input" rows="3" /></label>
                        <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.projectVisibility') }}<select v-model="general.visibility" class="workspace-input"><option value="private">{{ $t('ui.private') }}</option><option value="internal">{{ $t('ui.internal') }}</option><option value="public">{{ $t('ui.publicLabel') }}</option></select></label>
                        <div class="sm:col-span-2"><button class="gf-btn-primary">{{ $t('ui.saveGeneralSettings') }}</button></div>
                    </fieldset></form>
                </section>
                <section id="analysis" class="workspace-panel my-5"><h2 class="text-base font-semibold">{{ $t('ui.analysisAndPreferences') }}</h2>
                    <ResourceState :loading="settingsLoading" :error="settingsError" @retry="loadSettings">
                        <form v-if="preferences && settingsData" class="mt-4 space-y-4" @submit.prevent="saveSettings"><fieldset :disabled="busy || !mutable" class="space-y-4">
                            <div v-if="settingsData.availableAnalysisProfiles"><label for="project-analysis-profile" class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.analysisProfile') }}</label><select id="project-analysis-profile" v-model="preferences.analysisProfileKey" class="workspace-input"><option v-for="profile in settingsData.availableAnalysisProfiles" :key="profile.key" :value="profile.key" :disabled="!profile.enabled || !profile.compatible">{{ profile.key }} {{ $t('ui.versionLabelLabel') }} {{ profile.version }}</option></select></div>
                            <p v-else class="text-sm">{{ $t('ui.analysisProfileLabel') }} <span class="font-mono">{{ settingsData.analysisProfileKey }}</span></p>
                            <p class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.profileSelectionDoesNotCertifyImmutableAnalysis') }}</p>
                            <label class="flex items-center gap-3 text-sm"><input v-model="preferences.aiAdvisoryEnabled" type="checkbox" :disabled="settingsData.effectiveAiAdvisory && !settingsData.effectiveAiAdvisory.editable && !preferences.aiAdvisoryEnabled" /> {{ $t('ui.enableAiAdvisoryPreference') }}</label>
                            <p class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.optionalGeminiAiAdvisoryRunsServerSide') }}</p>
                            <p v-if="settingsData.effectiveAiAdvisory" role="status" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-bg)] px-3 py-2 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.effectiveAiAdvisory') }} <strong>{{ settingsData.effectiveAiAdvisory.value ? $t('common.status.enabled') : $t('common.status.disabled') }}</strong> {{ $t('ui.source') }} {{ settingsData.effectiveAiAdvisory.sourceScope }}. {{ settingsData.effectiveAiAdvisory.restrictionReason }}</p>
                            <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.defaultAssetVisibility') }}<select v-model="preferences.defaultAssetVisibility" class="workspace-input"><option value="private">{{ $t('ui.private') }}</option><option value="internal">{{ $t('ui.internal') }}</option></select></label>
                            <p class="text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.notificationPolicyVersion') }} <span class="font-mono">{{ settingsData.notificationPolicyVersion }}</span></p>
                            <p class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.sourceLabel') }} {{ settingsData.sourceScope }} {{ $t('ui.settingsVersion') }} {{ settingsData.version }}</p>
                            <button class="gf-btn-primary">{{ $t('ui.saveAnalysisPreferences') }}</button>
                        </fieldset></form>
                    </ResourceState>
                </section>
                <section v-if="owner" id="ownership" class="workspace-panel my-5"><h2 class="text-base font-semibold">{{ $t('ui.ownershipTransfer') }}</h2><p class="my-2 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.yourRole') }} {{ formatRoleLabel(data.project.currentUserRole) }}{{ $t('ui.selectAnotherActiveProjectMemberTheirAccount') }}</p>
                    <template v-if="mutable"><ProjectMemberPicker :key="identity" :organization-id="data.org.id" :project-id="id" source="project" :exclude-user-id="auth.user?.id" @select="candidate = $event; confirmation = ''" />
                        <div v-if="candidate" class="mt-3 space-y-4"><p class="text-sm">{{ $t('ui.newOwner') }} <strong>{{ candidate.displayName }}</strong> · {{ candidate.email }}</p><label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.yourRetainedRole') }}<select v-model="retainedRole" class="workspace-input"><option value="maintainer">{{ $t('ui.maintainer') }}</option><option value="developer">{{ $t('ui.developer') }}</option><option value="reviewer">{{ $t('ui.reviewer') }}</option><option value="viewer">{{ $t('ui.viewer') }}</option></select></label><button class="workspace-button" :disabled="busy" @click="confirmation = 'ownership'">{{ $t('ui.reviewOwnershipTransfer') }}</button></div>
                    </template>
                </section>
                <section id="lifecycle" class="workspace-panel my-5"><h2 class="text-base font-semibold">{{ $t('ui.archiveAndRestore') }}</h2><p class="my-2 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.archivedProjectsRemainReadableRestoreAllowsChanges') }}</p><div class="mt-3 flex gap-2.5"><button v-if="mutable" class="workspace-button" :disabled="busy" @click="confirmation = 'archive'">{{ $t('ui.archiveProject') }}</button><button v-if="data.project.status === 'archived' && data.org.status === 'active'" class="gf-btn-primary" :disabled="busy" @click="confirmation = 'restore'">{{ $t('ui.restoreProject') }}</button></div></section>
                <section v-if="owner" id="danger" class="workspace-panel my-5 border-[var(--gf-danger)]/40"><h2 class="text-base font-semibold text-[var(--gf-danger)]">{{ $t('ui.dangerZoneLabel') }}</h2><p class="my-2 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.deletionRequestsRetainTheProjectInDeleting') }}</p><template v-if="['active', 'archived'].includes(data.project.status)"><label class="mt-3 block max-w-md text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.confirmProjectSlug') }}<input v-model="confirmationSlug" class="workspace-input font-mono" :placeholder="data.project.slug" /></label><button class="workspace-button mt-4 border-[var(--gf-danger)]/50 text-[var(--gf-danger)]" :disabled="busy || confirmationSlug !== data.project.slug" @click="confirmation = 'delete'">{{ $t('ui.requestProjectDeletion') }}</button></template></section>
                <WorkspaceActionPanel v-if="confirmation" :aria-label="$t('ui.confirmProjectAction')"><h2 class="text-lg font-semibold">{{ $t('ui.confirm') }} {{ confirmation }}</h2><p class="my-3 text-sm text-[var(--gf-text-secondary)]">{{ confirmation === 'ownership' ? $t('feedback.confirmTransferProjectOwnership', { name: candidate?.displayName ?? '', role: formatRoleLabel(retainedRole) }) : $t('feedback.confirmProjectLifecycleAction', { action: confirmation, name: data.project.name }) }}</p><button class="gf-btn-primary" :disabled="busy" @click="execute">{{ $t('ui.confirm') }} {{ confirmation }}</button><button class="workspace-button ml-3" :disabled="busy" @click="confirmation = ''">{{ $t('ui.cancel') }}</button></WorkspaceActionPanel>
            </template>
        </template>
    </ResourceState>
</template>
