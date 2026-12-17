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
import GfStatCard from '@/components/ui/GfStatCard.vue';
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

const LAYOUT_STORAGE_KEY = 'godforge:dashboard:project-layout';
function loadStoredLayout(): 'grid' | 'list' {
    try {
        const stored = localStorage.getItem(LAYOUT_STORAGE_KEY);
        if (stored === 'grid' || stored === 'list') return stored;
    } catch { /* optional */ }
    return 'grid';
}

const page = ref(1);
const creating = ref(false);
const enrichedProjects = ref<EnrichedProject[]>([]);
const insightsLoading = ref(false);
const projectSearch = ref('');
const projectSort = ref<'recent' | 'health' | 'name'>('recent');
const projectLayout = ref<'grid' | 'list'>(loadStoredLayout());
const directory = computed(() => router.currentRoute.value.name === 'organizations');
let generation = 0;

function setProjectLayout(layout: 'grid' | 'list') {
    projectLayout.value = layout;
    try { localStorage.setItem(LAYOUT_STORAGE_KEY, layout); } catch { /* optional */ }
}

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

const workspacePulse = computed(() => {
    const list = enrichedProjects.value;
    const scored = list.map(e => e.dashboard?.latestHealthScore).filter((s): s is number => typeof s === 'number');
    const avgHealth = scored.length > 0 ? Math.round(scored.reduce((acc, n) => acc + n, 0) / scored.length) : null;
    const openFindings = list.reduce((acc, e) => acc + (e.dashboard?.openFindings ?? 0), 0);
    const criticalFindings = list.reduce((acc, e) => acc + (e.dashboard?.criticalFindings ?? 0), 0);
    const scenes = list.reduce((acc, e) => acc + (e.dashboard?.sceneCount ?? 0), 0);
    const scripts = list.reduce((acc, e) => acc + (e.dashboard?.scriptCount ?? 0), 0);
    const assets = list.reduce((acc, e) => acc + (e.dashboard?.assetCount ?? 0), 0);
    const vaultAssets = list.reduce((acc, e) => acc + (e.dashboard?.vaultAssetCount ?? 0), 0);
    return { avgHealth, openFindings, criticalFindings, scenes, scripts, assets, vaultAssets };
});

async function create(input: ProjectInput, key: string) {
    const response = await organizationsApi.create({ name: input.name, slug: input.slug }, key);
    notifyWorkspaceChanged();
    creating.value = false;
    if (router.currentRoute.value.name === 'dashboard') {
        await router.push({ name: 'organizationProjects', params: { organizationId: response.data.id } });
    } else {
        await load();
    }
}

function scoreTone(score?: number | null): 'success' | 'warning' | 'danger' | 'brand' {
    if (score == null) return 'brand';
    if (score >= 85) return 'success';
    if (score >= 65) return 'warning';
    return 'danger';
}

function scoreColor(score?: number | null): string {
    if (score == null) return 'var(--gf-brand)';
    if (score >= 85) return 'var(--gf-success)';
    if (score >= 65) return 'var(--gf-warning)';
    return 'var(--gf-danger)';
}

function monogram(name: string): string {
    const parts = name.trim().split(/[\s_-]+/).filter(Boolean);
    if (parts.length >= 2) return `${parts[0]![0]}${parts[1]![0]}`.toUpperCase();
    return name.trim().slice(0, 2).toUpperCase() || 'GF';
}
</script>

<template>
    <div class="mb-6 flex flex-wrap items-end justify-between gap-4">
        <div>
            <p class="font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">
                {{ auth?.user?.displayName ? t('workspace.dashboard.welcome', { name: auth.user.displayName }) : t('workspace.dashboard.eyebrow') }}
            </p>
            <h1 class="mt-1 text-2xl font-bold tracking-tight text-[var(--gf-text)] sm:text-3xl">
                {{ t(directory ? 'common.nav.organizations' : 'workspace.dashboard.title') }}
            </h1>
            <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.dashboard.subtitle') }}</p>
        </div>
        <button v-if="data && data.meta.totalCount > 0" class="gf-btn-primary shrink-0" :aria-expanded="creating" @click="creating = !creating">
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
            <section v-if="!directory && enrichedProjects.length > 0" :aria-label="$t('ui.workspaceIntelligenceOverview')" class="mb-8 space-y-6">
                <!-- Executive KPI Strip -->
                <div class="grid gap-3.5 sm:grid-cols-2 xl:grid-cols-4">
                    <GfStatCard
                        :label="t('workspace.dashboard.averageHealth')"
                        :value="workspacePulse.avgHealth != null ? `${workspacePulse.avgHealth} / 100` : '—'"
                        :hint="t('workspace.dashboard.acrossProjects', { count: enrichedProjects.length })"
                        :tone="scoreTone(workspacePulse.avgHealth)"
                    />
                    <GfStatCard
                        :label="t('workspace.dashboard.openFindings')"
                        :value="workspacePulse.openFindings"
                        :hint="t('workspace.dashboard.criticalCount', { count: workspacePulse.criticalFindings })"
                        :tone="workspacePulse.criticalFindings > 0 ? 'danger' : workspacePulse.openFindings > 0 ? 'warning' : 'success'"
                    />
                    <GfStatCard
                        :label="t('workspace.dashboard.godotArchitecture')"
                        :value="t('workspace.dashboard.scenesCount', { count: workspacePulse.scenes })"
                        :hint="t('workspace.dashboard.architectureCounts', { scenes: workspacePulse.scenes, scripts: workspacePulse.scripts, assets: workspacePulse.assets })"
                        tone="brand"
                    />
                    <GfStatCard
                        :label="t('workspace.dashboard.protectedVault')"
                        :value="workspacePulse.vaultAssets"
                        :hint="t('workspace.dashboard.vaultCountLabel')"
                    />
                </div>

                <!-- Active Projects Header & Toolbar -->
                <div>
                    <div class="mb-3.5 flex flex-wrap items-center justify-between gap-3">
                        <div class="flex items-center gap-2.5">
                            <h2 class="text-base font-semibold tracking-tight text-[var(--gf-text)]">
                                {{ t('workspace.dashboard.activeProjects') }}
                            </h2>
                            <span class="inline-flex h-5 min-w-5 items-center justify-center rounded-full bg-[var(--gf-surface-secondary)] px-1.5 font-mono text-[11px] font-semibold text-[var(--gf-text-secondary)]">
                                {{ filteredProjects.length }}
                            </span>
                            <span v-if="insightsLoading" class="h-3.5 w-3.5 animate-spin rounded-full border-2 border-[var(--gf-brand)] border-t-transparent" aria-hidden="true" />
                        </div>

                        <div class="flex flex-wrap items-center gap-2">
                            <div class="relative">
                                <i class="bi bi-search pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-xs text-[var(--gf-text-muted)]" aria-hidden="true" />
                                <input
                                    v-model="projectSearch"
                                    type="search"
                                    :placeholder="t('workspace.dashboard.searchProjects')"
                                    :aria-label="t('workspace.dashboard.searchProjects')"
                                    class="workspace-input !mt-0 h-9 w-48 !pl-8 !pr-3 text-xs sm:w-56"
                                />
                            </div>
                            <select
                                v-model="projectSort"
                                :aria-label="$t('ui.sortProjects')"
                                class="workspace-input !mt-0 h-9 w-44 text-xs"
                            >
                                <option value="recent">{{ t('workspace.dashboard.sortRecent') }}</option>
                                <option value="health">{{ t('workspace.dashboard.sortHealth') }}</option>
                                <option value="name">{{ t('workspace.dashboard.sortName') }}</option>
                            </select>
                            <div class="inline-flex h-9 items-center rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5 text-xs" role="group">
                                <button
                                    type="button"
                                    class="inline-flex h-full items-center gap-1.5 rounded-md px-2.5 font-medium transition"
                                    :class="projectLayout === 'grid' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
                                    :aria-pressed="projectLayout === 'grid'"
                                    @click="setProjectLayout('grid')"
                                >
                                    <i class="bi bi-grid text-[11px]" aria-hidden="true" />
                                    <span>{{ t('workspace.dashboard.viewGrid') }}</span>
                                </button>
                                <button
                                    type="button"
                                    class="inline-flex h-full items-center gap-1.5 rounded-md px-2.5 font-medium transition"
                                    :class="projectLayout === 'list' ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]' : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
                                    :aria-pressed="projectLayout === 'list'"
                                    @click="setProjectLayout('list')"
                                >
                                    <i class="bi bi-list-ul text-[12px]" aria-hidden="true" />
                                    <span>{{ t('workspace.dashboard.viewList') }}</span>
                                </button>
                            </div>
                        </div>
                    </div>

                    <!-- Filtered Empty State -->
                    <div
                        v-if="filteredProjects.length === 0"
                        class="flex flex-col items-center justify-center rounded-xl border border-dashed border-[var(--gf-border-strong)] bg-[var(--gf-surface)] px-6 py-10 text-center"
                    >
                        <i class="bi bi-search text-xl text-[var(--gf-text-muted)]" aria-hidden="true" />
                        <p class="mt-2 text-sm font-medium text-[var(--gf-text)]">{{ t('common.shell.noProjects') }}</p>
                        <button
                            v-if="projectSearch"
                            type="button"
                            class="workspace-button mt-3 text-xs"
                            @click="projectSearch = ''"
                        >
                            {{ t('common.actions.clear') }}
                        </button>
                    </div>

                    <!-- GRID VIEW: Clean 3-column Studio cards -->
                    <div v-else-if="projectLayout === 'grid'" class="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
                        <router-link
                            v-for="entry in filteredProjects"
                            :key="entry.project.id"
                            :to="{ name: 'projectDetail', params: { organizationId: entry.organizationId, projectId: entry.project.id } }"
                            class="dash-card group flex flex-col justify-between"
                        >
                            <div>
                                <div class="flex items-start justify-between gap-3">
                                    <div class="flex min-w-0 items-center gap-3">
                                        <span class="dash-monogram shrink-0" aria-hidden="true">
                                            {{ monogram(entry.project.name) }}
                                        </span>
                                        <div class="min-w-0">
                                            <p class="truncate font-mono text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                                {{ entry.organizationName }}
                                            </p>
                                            <h3 class="mt-0.5 truncate text-[15px] font-semibold text-[var(--gf-text)] transition group-hover:text-[var(--gf-brand)]">
                                                {{ entry.project.name }}
                                            </h3>
                                        </div>
                                    </div>
                                    <div
                                        class="dash-score-pill shrink-0"
                                        :style="{ '--score-color': scoreColor(entry.dashboard?.latestHealthScore) }"
                                        :title="t('workspace.project.healthScore')"
                                    >
                                        <span>{{ entry.dashboard?.latestHealthScore ?? '—' }}</span>
                                    </div>
                                </div>

                                <div class="mt-3.5 flex flex-wrap items-center gap-1.5">
                                    <GfBadge v-if="entry.dashboard?.repositoryStatus" :tone="entry.dashboard.repositoryStatus === 'Ready' ? 'success' : 'neutral'" dot>
                                        {{ t('workspace.dashboard.repoStatus', { status: formatStatusLabel(entry.dashboard.repositoryStatus) }) }}
                                    </GfBadge>
                                    <GfBadge v-if="entry.dashboard?.godotVersion && entry.dashboard.godotVersion !== 'unknown'" tone="brand">
                                        Godot {{ entry.dashboard.godotVersion }}
                                    </GfBadge>
                                    <span
                                        v-if="entry.dashboard?.latestCommitSha"
                                        class="inline-flex items-center gap-1 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-1.5 py-0.5 font-mono text-[11px] text-[var(--gf-text-secondary)]"
                                    >
                                        <i class="bi bi-git text-[10px] text-[var(--gf-text-muted)]" aria-hidden="true" />
                                        {{ entry.dashboard.latestCommitSha.slice(0, 8) }}
                                    </span>
                                </div>
                            </div>

                            <div class="mt-4 flex items-center justify-between gap-2 border-t border-[var(--gf-border)] pt-3 text-xs">
                                <div class="flex flex-wrap items-center gap-3.5 font-mono text-[11px] text-[var(--gf-text-secondary)]">
                                    <span class="inline-flex items-center gap-1" :title="$t('ui.scenes')">
                                        <i class="bi bi-layers text-[var(--gf-text-muted)]" aria-hidden="true" />
                                        <strong class="font-semibold text-[var(--gf-text)]">{{ entry.dashboard?.sceneCount ?? 0 }}</strong>
                                        <span class="font-sans text-[var(--gf-text-muted)]">{{ $t('ui.scenes') }}</span>
                                    </span>
                                    <span class="inline-flex items-center gap-1" :title="$t('ui.scripts')">
                                        <i class="bi bi-code-slash text-[var(--gf-text-muted)]" aria-hidden="true" />
                                        <strong class="font-semibold text-[var(--gf-text)]">{{ entry.dashboard?.scriptCount ?? 0 }}</strong>
                                        <span class="font-sans text-[var(--gf-text-muted)]">{{ $t('ui.scripts') }}</span>
                                    </span>
                                    <span class="inline-flex items-center gap-1" :title="$t('ui.findings')">
                                        <i
                                            class="bi bi-exclamation-circle"
                                            :class="(entry.dashboard?.openFindings ?? 0) > 0 ? 'text-[var(--gf-warning)]' : 'text-[var(--gf-text-muted)]'"
                                            aria-hidden="true"
                                        />
                                        <strong class="font-semibold text-[var(--gf-text)]">{{ entry.dashboard?.openFindings ?? 0 }}</strong>
                                        <span class="font-sans text-[var(--gf-text-muted)]">{{ $t('ui.findings') }}</span>
                                    </span>
                                </div>
                                <i class="bi bi-arrow-right shrink-0 text-xs text-[var(--gf-text-muted)] transition group-hover:translate-x-0.5 group-hover:text-[var(--gf-brand)]" aria-hidden="true" />
                            </div>
                        </router-link>
                    </div>

                    <!-- LIST VIEW: Compact, aligned, single-row enterprise table surface -->
                    <div v-else class="overflow-hidden rounded-xl border border-[var(--gf-border)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-xs)]">
                        <div class="divide-y divide-[var(--gf-border)]">
                            <router-link
                                v-for="entry in filteredProjects"
                                :key="entry.project.id"
                                :to="{ name: 'projectDetail', params: { organizationId: entry.organizationId, projectId: entry.project.id } }"
                                class="dash-list-row group"
                            >
                                <!-- Identity -->
                                <div class="flex min-w-0 items-center gap-3">
                                    <span class="dash-monogram shrink-0" aria-hidden="true">
                                        {{ monogram(entry.project.name) }}
                                    </span>
                                    <div class="min-w-0">
                                        <div class="flex flex-wrap items-center gap-2">
                                            <span class="truncate text-sm font-semibold text-[var(--gf-text)] transition group-hover:text-[var(--gf-brand)]">
                                                {{ entry.project.name }}
                                            </span>
                                            <span class="rounded bg-[var(--gf-canvas)] px-1.5 py-0.5 font-mono text-[10px] font-medium uppercase tracking-wider text-[var(--gf-text-muted)]">
                                                {{ entry.organizationName }}
                                            </span>
                                            <GfBadge v-if="entry.dashboard?.godotVersion && entry.dashboard.godotVersion !== 'unknown'" tone="brand">
                                                Godot {{ entry.dashboard.godotVersion }}
                                            </GfBadge>
                                        </div>
                                        <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-[var(--gf-text-secondary)]">
                                            <GfBadge v-if="entry.dashboard?.repositoryStatus" :tone="entry.dashboard.repositoryStatus === 'Ready' ? 'success' : 'neutral'" dot>
                                                {{ t('workspace.dashboard.repoStatus', { status: formatStatusLabel(entry.dashboard.repositoryStatus) }) }}
                                            </GfBadge>
                                            <span
                                                v-if="entry.dashboard?.latestCommitSha"
                                                class="inline-flex items-center gap-1 font-mono text-[11px] text-[var(--gf-text-muted)]"
                                            >
                                                <i class="bi bi-git text-[10px]" aria-hidden="true" />
                                                {{ entry.dashboard.latestCommitSha.slice(0, 8) }}
                                            </span>
                                        </div>
                                    </div>
                                </div>

                                <!-- Compact aligned metrics -->
                                <div class="flex items-center gap-5 sm:gap-7">
                                    <div class="grid grid-cols-3 gap-4 text-right font-mono sm:gap-6">
                                        <div class="min-w-[52px]">
                                            <span class="block text-sm font-semibold leading-tight text-[var(--gf-text)]">{{ entry.dashboard?.sceneCount ?? 0 }}</span>
                                            <span class="block font-sans text-[11px] text-[var(--gf-text-muted)]">{{ $t('ui.scenes') }}</span>
                                        </div>
                                        <div class="min-w-[58px]">
                                            <span class="block text-sm font-semibold leading-tight text-[var(--gf-text)]">{{ entry.dashboard?.scriptCount ?? 0 }}</span>
                                            <span class="block font-sans text-[11px] text-[var(--gf-text-muted)]">{{ $t('ui.scripts') }}</span>
                                        </div>
                                        <div class="min-w-[54px]">
                                            <span
                                                class="block text-sm font-semibold leading-tight"
                                                :class="(entry.dashboard?.criticalFindings ?? 0) > 0 ? 'text-[var(--gf-danger)]' : (entry.dashboard?.openFindings ?? 0) > 0 ? 'text-[var(--gf-warning)]' : 'text-[var(--gf-text)]'"
                                            >
                                                {{ entry.dashboard?.openFindings ?? 0 }}
                                            </span>
                                            <span class="block font-sans text-[11px] text-[var(--gf-text-muted)]">{{ $t('ui.findings') }}</span>
                                        </div>
                                    </div>

                                    <div class="flex items-center gap-3">
                                        <div
                                            class="dash-score-pill"
                                            :style="{ '--score-color': scoreColor(entry.dashboard?.latestHealthScore) }"
                                            :title="t('workspace.project.healthScore')"
                                        >
                                            <span>{{ entry.dashboard?.latestHealthScore ?? '—' }}</span>
                                        </div>
                                        <i class="bi bi-chevron-right hidden text-xs text-[var(--gf-text-muted)] transition group-hover:translate-x-0.5 group-hover:text-[var(--gf-brand)] sm:inline" aria-hidden="true" />
                                    </div>
                                </div>
                            </router-link>
                        </div>
                    </div>
                </div>
            </section>

            <!-- Organizations Directory -->
            <section v-if="data.data.length > 0">
                <div class="mb-3.5 flex items-center gap-2.5">
                    <h2 class="text-base font-semibold tracking-tight text-[var(--gf-text)]">
                        {{ t('workspace.dashboard.yourOrganizations') }}
                    </h2>
                    <span class="inline-flex h-5 min-w-5 items-center justify-center rounded-full bg-[var(--gf-surface-secondary)] px-1.5 font-mono text-[11px] font-semibold text-[var(--gf-text-secondary)]">
                        {{ data.meta.totalCount }}
                    </span>
                </div>

                <ul class="grid gap-3.5 sm:grid-cols-2 lg:grid-cols-3" :aria-label="t('common.nav.organizations')">
                    <li v-for="org in data.data" :key="org.id">
                        <router-link
                            :to="{ name: 'organizationProjects', params: { organizationId: org.id } }"
                            class="dash-card group flex h-full flex-col justify-between"
                        >
                            <div class="flex items-start justify-between gap-3">
                                <div class="flex min-w-0 items-center gap-3">
                                    <span class="dash-org-avatar shrink-0" aria-hidden="true">
                                        {{ monogram(org.name) }}
                                    </span>
                                    <div class="min-w-0">
                                        <h3 class="truncate text-sm font-semibold text-[var(--gf-text)] transition group-hover:text-[var(--gf-brand)]">
                                            {{ org.name }}
                                        </h3>
                                        <p class="mt-0.5 truncate font-mono text-xs text-[var(--gf-text-muted)]">/{{ org.slug }}</p>
                                    </div>
                                </div>
                                <GfBadge :tone="org.status === 'active' ? 'success' : 'warning'" dot>
                                    {{ formatStatusLabel(org.status) }}
                                </GfBadge>
                            </div>
                            <div class="mt-4 flex items-center justify-between border-t border-[var(--gf-border)] pt-2.5 text-xs text-[var(--gf-text-secondary)]">
                                <span class="inline-flex items-center gap-1.5">
                                    <i class="bi bi-person-badge text-[var(--gf-text-muted)]" aria-hidden="true" />
                                    {{ formatRoleLabel(org.currentUserRole) }}
                                </span>
                                <i class="bi bi-arrow-right text-xs text-[var(--gf-text-muted)] transition group-hover:translate-x-0.5 group-hover:text-[var(--gf-brand)]" aria-hidden="true" />
                            </div>
                        </router-link>
                    </li>
                </ul>
            </section>

            <PageControls :page="page" :total="data.meta.totalCount" @change="page = $event" />
        </template>
    </ResourceState>
</template>

<style scoped>
.dash-card {
    padding: 16px 18px;
    border: 1px solid var(--gf-border);
    background: var(--gf-surface);
    border-radius: var(--gf-radius-lg);
    box-shadow: var(--gf-shadow-xs);
    text-decoration: none;
    transition: border-color 0.16s ease, box-shadow 0.16s ease, transform 0.16s ease;
}

.dash-card:hover {
    border-color: color-mix(in srgb, var(--gf-brand) 48%, var(--gf-border));
    box-shadow: var(--gf-shadow-sm);
    transform: translateY(-1px);
}

.dash-card:focus-visible,
.dash-list-row:focus-visible {
    outline: 2px solid var(--gf-brand);
    outline-offset: -2px;
}

.dash-list-row {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    justify-content: space-between;
    gap: 14px 20px;
    padding: 14px 18px;
    text-decoration: none;
    transition: background-color 0.14s ease;
}

.dash-list-row:hover {
    background: color-mix(in srgb, var(--gf-brand) 4%, var(--gf-surface));
}

.dash-monogram {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 36px;
    height: 36px;
    border-radius: 10px;
    border: 1px solid color-mix(in srgb, var(--gf-brand) 22%, var(--gf-border));
    background: var(--gf-brand-soft);
    color: var(--gf-brand);
    font-family: var(--gf-font-mono, ui-monospace, SFMono-Regular, Menlo, monospace);
    font-size: 12px;
    font-weight: 700;
    letter-spacing: 0.04em;
}

.dash-org-avatar {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 36px;
    height: 36px;
    border-radius: 10px;
    border: 1px solid var(--gf-border);
    background: var(--gf-canvas);
    color: var(--gf-text-secondary);
    font-family: var(--gf-font-mono, ui-monospace, SFMono-Regular, Menlo, monospace);
    font-size: 12px;
    font-weight: 700;
}

.dash-score-pill {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    min-width: 44px;
    height: 38px;
    padding: 0 10px;
    border-radius: 10px;
    border: 1.5px solid color-mix(in srgb, var(--score-color) 45%, transparent);
    background: color-mix(in srgb, var(--score-color) 10%, var(--gf-surface));
    color: var(--score-color);
    font-family: var(--gf-font-mono, ui-monospace, SFMono-Regular, Menlo, monospace);
    font-size: 14px;
    font-weight: 700;
    letter-spacing: -0.02em;
}
</style>
