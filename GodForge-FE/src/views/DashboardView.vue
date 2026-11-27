<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { getActivePinia } from 'pinia';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { collaborationApi, type ProjectDashboardData } from '@/api/collaboration.api';
import { useAuthStore } from '@/stores/auth.store';
import {
    notifyWorkspaceChanged,
    useResource,
} from '@/features/workspace/workspaceState';
import CreateWorkspaceForm from '@/features/workspace/CreateWorkspaceForm.vue';
import ResourceState from '@/components/workspace/ResourceState.vue';
import PageControls from '@/components/workspace/PageControls.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import type { Organization, Project, ProjectInput } from '@/api/workspace/workspace.models';

interface EnrichedProject {
    organizationId: string;
    organizationName: string;
    project: Project;
    dashboard: ProjectDashboardData | null;
}

const router = useRouter();
const auth = getActivePinia() ? useAuthStore() : null;
const { t } = useI18n();

const page = ref(1);
const creating = ref(false);
const enrichedProjects = ref<EnrichedProject[]>([]);
const insightsLoading = ref(false);
const projectSearch = ref('');
const projectSort = ref<'recent' | 'health' | 'name'>('recent');
const projectLayout = ref<'grid' | 'list'>('list');
const directory = computed(() => router.currentRoute.value.name === 'organizations');
let generation = 0;

async function loadProjectInsights(orgs: Organization[]) {
    const gen = ++generation;
    if (orgs.length === 0) {
        enrichedProjects.value = [];
        return;
    }
    insightsLoading.value = true;
    try {
        const collected: EnrichedProject[] = [];
        for (const org of orgs.slice(0, 3)) {
            const projRes = await projectsApi.list(org.id, 1).catch(() => null);
            const projs = projRes?.data ?? [];
            for (const project of projs.slice(0, 6)) {
                const dash = await collaborationApi.getDashboard(project.id).then(r => r.data).catch(() => null);
                collected.push({ organizationId: org.id, organizationName: org.name, project, dashboard: dash });
            }
        }
        if (gen === generation) enrichedProjects.value = collected;
    } catch {
        enrichedProjects.value = [];
    } finally {
        if (gen === generation) insightsLoading.value = false;
    }
}

const { data, loading, error, load } = useResource(async () => {
    const res = await organizationsApi.list(page.value);
    if (!directory.value && res.data.length > 0) {
        void loadProjectInsights(res.data);
    } else {
        enrichedProjects.value = [];
    }
    return res;
});

watch(page, load, { immediate: true });

const filteredProjects = computed(() => {
    const q = projectSearch.value.trim().toLowerCase();
    const list = enrichedProjects.value.filter(entry =>
        !q || entry.project.name.toLowerCase().includes(q) || entry.organizationName.toLowerCase().includes(q)
    );
    return [...list].sort((a, b) => {
        if (projectSort.value === 'name') return a.project.name.localeCompare(b.project.name);
        if (projectSort.value === 'health') return (b.dashboard?.latestHealthScore ?? -1) - (a.dashboard?.latestHealthScore ?? -1);
        return new Date(b.project.updatedAt).getTime() - new Date(a.project.updatedAt).getTime();
    });
});



async function create(input: ProjectInput, key: string) {
    const response = await organizationsApi.create({ name: input.name, slug: input.slug }, key);
    notifyWorkspaceChanged();
    if (router.currentRoute.value.name === 'dashboard') {
        await router.push({ name: 'organizationProjects', params: { organizationId: response.data.id } });
    }
}

function scoreColor(score?: number | null): string {
    if (score == null) return 'var(--gf-brand)';
    if (score >= 85) return 'var(--gf-success)';
    if (score >= 65) return 'var(--gf-warning)';
    return 'var(--gf-danger)';
}
</script>

<template>
    <div class="mb-6 flex flex-wrap items-start justify-between gap-4">
        <div>
            <p class="font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">
                {{ auth?.user?.displayName ? t('workspace.dashboard.welcome', { name: auth.user.displayName }) : t('workspace.dashboard.eyebrow') }}
            </p>
            <h1 class="mt-1 text-2xl font-bold tracking-tight sm:text-3xl">{{ t(directory ? 'common.nav.organizations' : 'workspace.dashboard.title') }}</h1>
            <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.dashboard.subtitle') }}</p>
        </div>
        <button v-if="data && data.meta.totalCount > 0" class="gf-btn-primary" :aria-expanded="creating" @click="creating = !creating">
            <i class="bi" :class="creating ? 'bi-x-lg' : 'bi-plus-lg'" aria-hidden="true" />
            <span>{{ creating ? t('common.actions.close') : t('workspace.dashboard.newOrg') }}</span>
        </button>
    </div>

    <ResourceState :loading="loading" :error="error" @retry="load">
        <template v-if="data">
            <section v-if="data.meta.totalCount === 0" class="workspace-panel mb-5 gf-blueprint-grid">
                <div class="flex items-start gap-4">
                    <div class="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-[var(--gf-brand-soft)] text-lg text-[var(--gf-brand)]" aria-hidden="true">
                        <i class="bi bi-diagram-3" />
                    </div>
                    <div>
                        <h2 class="text-lg font-semibold">{{ t('workspace.dashboard.emptyOrgTitle') }}</h2>
                        <p class="mt-1.5 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.dashboard.emptyOrgDesc') }}</p>
                    </div>
                </div>
            </section>

            <CreateWorkspaceForm v-if="creating || data.meta.totalCount === 0" kind="organization" :submit="create" class="mb-6" />

            <!-- Workspace Intelligence Summary -->
            <section v-if="enrichedProjects.length > 0" :aria-label="$t('ui.workspaceIntelligenceOverview')" class="mb-8 space-y-5">
                <div>
                    <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
                        <div class="flex items-center gap-2">
                            <h2 class="text-base font-semibold">{{ t('workspace.dashboard.activeProjects') }}</h2>
                            <span v-if="insightsLoading" class="text-xs text-[var(--gf-text-muted)]">…</span>
                        </div>
                        <div class="flex flex-wrap items-center gap-2">
                            <input v-model="projectSearch" type="search" :placeholder="t('workspace.dashboard.searchProjects')" :aria-label="t('workspace.dashboard.searchProjects')" class="workspace-input mt-0 min-h-8 w-44 py-1 text-xs" />
                            <select v-model="projectSort" :aria-label="$t('ui.sortProjects')" class="workspace-input mt-0 min-h-8 w-44 py-1 text-xs">
                                <option value="recent">{{ t('workspace.dashboard.sortRecent') }}</option>
                                <option value="health">{{ t('workspace.dashboard.sortHealth') }}</option>
                                <option value="name">{{ t('workspace.dashboard.sortName') }}</option>
                            </select>
                            <div class="inline-flex rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)] p-0.5 text-xs">
                                <button type="button" class="rounded px-2 py-1" :class="projectLayout === 'grid' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="projectLayout = 'grid'">{{ t('workspace.dashboard.viewGrid') }}</button>
                                <button type="button" class="rounded px-2 py-1" :class="projectLayout === 'list' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'" @click="projectLayout = 'list'">{{ t('workspace.dashboard.viewList') }}</button>
                            </div>
                        </div>
                    </div>

                    <div :class="projectLayout === 'grid' ? 'grid gap-4 lg:grid-cols-3' : 'space-y-3'">
                        <article v-for="entry in filteredProjects" :key="entry.project.id" class="project-record">
                            <div>
                                <div class="flex items-start justify-between gap-3">
                                    <div class="min-w-0">
                                        <p class="truncate font-mono text-[10px] font-medium uppercase tracking-wider text-[var(--gf-text-muted)]">{{ entry.organizationName }}</p>
                                        <router-link :to="{ name: 'projectDetail', params: { organizationId: entry.organizationId, projectId: entry.project.id } }" class="mt-0.5 block truncate text-base font-semibold text-[var(--gf-text)] hover:text-[var(--gf-brand)]">
                                            {{ entry.project.name }}
                                        </router-link>
                                    </div>
                                    <div class="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg border-2 font-mono text-sm font-bold" :style="{ borderColor: scoreColor(entry.dashboard?.latestHealthScore), color: scoreColor(entry.dashboard?.latestHealthScore) }">
                                        {{ entry.dashboard?.latestHealthScore ?? '—' }}
                                    </div>
                                </div>

                                <div class="mt-2.5 flex flex-wrap items-center gap-1.5">
                                    <GfBadge v-if="entry.dashboard?.godotVersion && entry.dashboard.godotVersion !== 'unknown'" tone="brand">Godot {{ entry.dashboard.godotVersion }}</GfBadge>
                                    <GfBadge v-if="entry.dashboard?.repositoryStatus" :tone="entry.dashboard.repositoryStatus === 'Ready' ? 'success' : 'neutral'">
                                        {{ t('workspace.dashboard.repoStatus', { status: formatStatusLabel(entry.dashboard.repositoryStatus) }) }}
                                    </GfBadge>
                                    <GfBadge v-if="entry.dashboard?.latestCommitSha" tone="neutral">{{ entry.dashboard.latestCommitSha.slice(0, 8) }}</GfBadge>
                                </div>

                                <div class="mt-3 grid grid-cols-3 gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2 text-center font-mono text-xs">
                                    <div>
                                        <span class="block font-semibold text-[var(--gf-text)]">{{ entry.dashboard?.sceneCount ?? 0 }}</span>
                                        <span class="text-[10px] text-[var(--gf-text-muted)]">{{ $t('ui.scenes') }}</span>
                                    </div>
                                    <div>
                                        <span class="block font-semibold text-[var(--gf-text)]">{{ entry.dashboard?.scriptCount ?? 0 }}</span>
                                        <span class="text-[10px] text-[var(--gf-text-muted)]">{{ $t('ui.scripts') }}</span>
                                    </div>
                                    <div>
                                        <span class="block font-semibold text-[var(--gf-text)]">{{ entry.dashboard?.openFindings ?? 0 }}</span>
                                        <span class="text-[10px] text-[var(--gf-text-muted)]">{{ $t('ui.findings') }}</span>
                                    </div>
                                </div>
                            </div>

                        </article>
                    </div>
                </div>
            </section>

            <!-- Organizations Directory -->
            <div v-if="data.data.length > 0">
                <h2 class="mb-3 text-base font-semibold">{{ t('workspace.dashboard.yourOrganizations') }}</h2>
                <ul class="grid gap-4 md:grid-cols-2"  :aria-label="t('common.nav.organizations')">
                    <li v-for="org in data.data" :key="org.id" class="project-record">
                        <div class="flex flex-wrap items-start justify-between gap-3">
                            <div class="min-w-0">
                                <router-link :to="{ name: 'organizationProjects', params: { organizationId: org.id } }" class="block truncate text-base font-semibold text-[var(--gf-brand)] hover:underline">
                                    {{ org.name }}
                                </router-link>
                                <p class="mt-0.5 break-all font-mono text-xs text-[var(--gf-text-muted)]">{{ org.slug }}</p>
                            </div>
                            <GfBadge :tone="org.status === 'active' ? 'success' : 'warning'" dot>{{ formatStatusLabel(org.status) }}</GfBadge>
                        </div>
                        <p class="mt-2.5 text-xs text-[var(--gf-text-secondary)]">{{ formatRoleLabel(org.currentUserRole) }} · {{ formatStatusLabel(org.status) }}</p>
                    </li>
                </ul>
            </div>

            <PageControls :page="page" :total="data.meta.totalCount" @change="page = $event" />
        </template>
    </ResourceState>
</template>

<style scoped>
.project-record {
    padding: 16px 18px;
    border: 1px solid var(--gf-border);
    border-left: 3px solid var(--gf-brand);
    background: var(--gf-surface);
    border-radius: var(--gf-radius-lg);
    box-shadow: var(--gf-shadow-xs);
    transition: border-color 0.16s ease, box-shadow 0.16s ease;
}

.project-record:hover {
    border-color: color-mix(in srgb, var(--gf-brand) 65%, var(--gf-border));
    box-shadow: var(--gf-shadow-sm);
}
</style>
