<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { projectsApi } from '@/api/workspace/projects.api';
import type { ProjectInput } from '@/api/workspace/workspace.models';
import { canCreateProject, useResource } from '@/features/workspace/workspaceState';
import { useWorkspaceContext } from '@/features/workspace/context';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import PageControls from '@/components/workspace/PageControls.vue';
import CreateWorkspaceForm from '@/features/workspace/CreateWorkspaceForm.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const { t, locale } = useI18n();
const route = useRoute();
const router = useRouter();
const context = useWorkspaceContext();
const id = computed(() => String(route.params.organizationId));
const page = ref(1);
const creating = ref(false);

const org = useResource(() => context.organization.get(id.value));
const projects = useResource(() => projectsApi.list(id.value, page.value));

watch(id, () => {
    creating.value = false;
    page.value = 1;
    void org.load();
}, { immediate: true });

watch([id, page], projects.load, { immediate: true });

async function create(input: ProjectInput, key: string) {
    const organizationId = id.value;
    const result = await projectsApi.create(organizationId, input, key);
    if (organizationId === id.value) {
        await router.push({ name: 'projectDetail', params: { organizationId, projectId: result.data.id } });
    }
}
</script>

<template>
    <ResourceState :loading="org.loading.value" :error="org.error.value" @retry="org.load">
        <template v-if="org.data.value">
            <header class="mb-6 flex flex-wrap items-start justify-between gap-4">
                <div>
                    <p class="font-mono text-xs text-[var(--gf-brand)]">{{ org.data.value.data.slug }}</p>
                    <div class="mt-1 flex flex-wrap items-center gap-2.5">
                        <h1 class="text-2xl font-bold tracking-tight sm:text-3xl">{{ org.data.value.data.name }}</h1>
                        <GfBadge :tone="org.data.value.data.status === 'active' ? 'success' : 'warning'" dot>
                            <span class="inline-block first-letter:uppercase">{{ locale === 'vi-VN' ? formatStatusLabel(org.data.value.data.status) : org.data.value.data.status }}</span>
                        </GfBadge>
                    </div>
                    <p class="mt-1.5 text-sm text-[var(--gf-text-secondary)]">
                        {{ formatRoleLabel(org.data.value.data.currentUserRole) }} · {{ t('feedback.orgOverviewSubtitle') }}
                    </p>
                </div>
                <button
                    v-if="canCreateProject(org.data.value.data.currentUserRole, org.data.value.data.status)"
                    type="button"
                    class="gf-btn-primary"
                    :aria-expanded="creating"
                    @click="creating = !creating"
                >
                    <i class="bi" :class="creating ? 'bi-x-lg' : 'bi-plus-lg'" aria-hidden="true" />
                    <span>{{ t(creating ? 'common.actions.close' : 'common.shell.createProject') }}</span>
                </button>
            </header>

            <div
                v-if="org.data.value.data.status === 'deleting'"
                role="status"
                class="mb-6 flex items-center gap-3 rounded-xl border border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] px-4 py-3 text-sm text-[var(--gf-warning)]"
            >
                <i class="bi bi-exclamation-triangle" aria-hidden="true" />
                <span>{{ t('common.shell.deleted') }} ({{ locale === 'vi-VN' ? formatStatusLabel(org.data.value.data.status) : org.data.value.data.status }})</span>
            </div>

            <CreateWorkspaceForm v-if="creating" kind="project" :submit="create" class="mb-6" />

            <section>
                <div class="mb-3 flex items-center justify-between gap-2">
                    <h2 class="text-base font-semibold text-[var(--gf-text)]">{{ t('common.nav.projects') }}</h2>
                    <router-link
                        class="text-xs font-medium text-[var(--gf-brand)] hover:underline"
                        :to="{ name: 'organizationProjects', params: { organizationId: id } }"
                    >
                        {{ t('common.actions.viewAll') }} →
                    </router-link>
                </div>
                <ResourceState :loading="projects.loading.value" :error="projects.error.value" @retry="projects.load">
                    <ul v-if="projects.data.value?.data.length" class="grid gap-4 md:grid-cols-2">
                        <li v-for="p in projects.data.value.data" :key="p.id" class="gf-card p-5 transition hover:border-[var(--gf-brand)]">
                            <div class="flex items-start justify-between gap-3">
                                <router-link
                                    class="truncate text-base font-semibold text-[var(--gf-brand)] hover:underline"
                                    :to="{ name: 'projectDetail', params: { organizationId: id, projectId: p.id } }"
                                >
                                    {{ p.name }}
                                </router-link>
                                <GfBadge :tone="p.status === 'active' ? 'success' : 'warning'" dot>
                                    {{ formatStatusLabel(p.status) }}
                                </GfBadge>
                            </div>
                            <p class="mt-1 font-mono text-xs text-[var(--gf-text-muted)]">{{ p.slug }}</p>
                            <div class="mt-3 flex flex-wrap items-center gap-2 text-xs text-[var(--gf-text-secondary)]">
                                <GfBadge tone="neutral">{{ formatRoleLabel(p.currentUserRole) }}</GfBadge>
                            </div>
                        </li>
                    </ul>
                    <GfEmptyState
                        v-else
                        :title="t('feedback.noProjectsYet')"
                        :description="t('common.shell.noProjects')"
                        icon="bi-folder2"
                    />
                    <PageControls v-if="projects.data.value" :page="page" :total="projects.data.value.meta.totalCount" @change="page = $event" />
                </ResourceState>
            </section>
        </template>
    </ResourceState>
</template>
