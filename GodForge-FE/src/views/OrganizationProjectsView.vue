<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { projectsApi } from '@/api/workspace/projects.api';
import { canCreateProject, useResource } from '@/features/workspace/workspaceState';
import { useWorkspaceContext } from '@/features/workspace/context';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import CreateWorkspaceForm from '@/features/workspace/CreateWorkspaceForm.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';
import PageControls from '@/components/workspace/PageControls.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import type { ProjectInput } from '@/api/workspace/workspace.models';

const route = useRoute();
const router = useRouter();
const context = useWorkspaceContext();
const id = computed(() => String(route.params.organizationId));
const page = ref(1);
const catalog = ref(false);
const creating = ref(false);

const { data, loading, error, load } = useResource(async () => {
    const organizationId = id.value;
    const requestedCatalog = catalog.value;
    const requestedPage = page.value;
    const org = (await context.organization.get(organizationId)).data;
    const isCatalog = requestedCatalog && canCreateProject(org.currentUserRole, org.status);
    const projects = isCatalog ? await projectsApi.catalog(organizationId, requestedPage) : await projectsApi.list(organizationId, requestedPage);
    return { org, projects, isCatalog };
});

const mayCreate = computed(() => !!data.value && canCreateProject(data.value.org.currentUserRole, data.value.org.status));
watch(id, () => { page.value = 1; catalog.value = false; creating.value = false; void load(); }, { immediate: true });
watch([page, catalog], load);

function changeCatalog(value: boolean) { page.value = 1; catalog.value = value; }

async function create(input: ProjectInput, key: string) {
    const organizationId = id.value;
    const result = await projectsApi.create(organizationId, input, key);
    if (organizationId === id.value) await router.push({ name: 'projectDetail', params: { organizationId, projectId: result.data.id } });
}
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <div class="mb-6 flex flex-wrap items-start justify-between gap-4">
                <div>
                    <p class="font-mono text-xs text-[var(--gf-brand)]">{{ data.org.name }} / {{ data.org.slug }}</p>
                    <h1 class="mt-1 text-2xl font-semibold tracking-tight sm:text-3xl">{{ $t('ui.projects') }}</h1>
                    <p class="mt-1.5 text-sm text-[var(--gf-text-secondary)]">{{ formatRoleLabel(data.org.currentUserRole) }} · {{ formatStatusLabel(data.org.status) }}</p>
                </div>
                <button v-if="mayCreate" class="gf-btn-primary" :aria-expanded="creating" @click="creating = !creating">{{ creating ? $t('feedback.closeForm') : $t('feedback.newProject') }}</button>
            </div>

            <CreateWorkspaceForm v-if="creating && mayCreate" :key="id" kind="project" :submit="create" class="mb-6" />
            <p v-if="!mayCreate" class="mb-5 text-sm text-[var(--gf-text-secondary)]">{{ $t('ui.projectCreationRequiresAnActiveOrganizationAnd') }}</p>

            <div class="mb-5 flex flex-wrap gap-2" :aria-label="$t('ui.projectListScope')">
                <button class="workspace-button" :aria-pressed="!catalog" :aria-current="!catalog ? 'page' : undefined" @click="changeCatalog(false)">{{ $t('ui.yourProjects') }}</button>
                <button v-if="mayCreate" class="workspace-button" :aria-pressed="catalog" :aria-current="catalog ? 'page' : undefined" @click="changeCatalog(true)">{{ $t('ui.organizationCatalog') }}</button>
            </div>

            <p v-if="data.isCatalog" class="mb-5 rounded-xl border border-[var(--gf-border)] bg-[var(--gf-elevated)] px-4 py-3 text-xs text-[var(--gf-text-secondary)]">
                {{ $t('ui.administrationMetadataOnlyOrganizationAdministrationDoesNot') }}
            </p>

            <div v-if="!data.projects.data.length" class="workspace-panel text-center">
                <h2 class="text-lg font-semibold">{{ page > 1 ? $t('feedback.noProjectsOnThisPage') : data.isCatalog ? $t('feedback.noProjectsYet') : $t('feedback.noAssignedProjectsYet') }}</h2>
                <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">{{ mayCreate ? $t('feedback.createAProjectToStartYourTeam') : $t('feedback.askAProjectOwnerToAddYou') }}</p>
            </div>

            <ul v-else class="grid gap-4 lg:grid-cols-2" :aria-label="$t('ui.projects')">
                <li v-for="project in data.projects.data" :key="project.id" class="gf-card flex flex-col justify-between p-5 transition hover:border-[var(--gf-brand)]">
                    <div>
                        <div class="flex items-start justify-between gap-3">
                            <h2 class="text-lg font-semibold">
                                <router-link v-if="!data.isCatalog" class="text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectDetail', params: { organizationId: id, projectId: project.id } }">{{ project.name }}</router-link>
                                <span v-else>{{ project.name }}</span>
                            </h2>
                            <GfBadge :tone="project.status === 'active' ? 'success' : 'warning'" dot>{{ formatStatusLabel(project.status) }}</GfBadge>
                        </div>
                        <p class="mt-1.5 break-all font-mono text-xs text-[var(--gf-text-muted)]">{{ project.slug }} · {{ formatStatusLabel(project.status) }}</p>
                        <p v-if="'currentUserRole' in project" class="mt-3 text-sm text-[var(--gf-text-secondary)]">{{ $t('ui.yourProjectRole') }} <span class="font-medium text-[var(--gf-text)]">{{ formatRoleLabel(project.currentUserRole) }}</span></p>
                        <p v-if="'memberCount' in project" class="mt-3 text-sm text-[var(--gf-text-secondary)]">{{ project.memberCount }} {{ $t('ui.activeMembers') }} {{ project.ownerCount }} {{ $t('ui.owners') }}</p>
                    </div>
                </li>
            </ul>
            <PageControls :page="page" :total="data.projects.meta.totalCount" @change="page = $event" />
        </template>
    </ResourceState>
</template>
