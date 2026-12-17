<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type ProjectAssetItem } from '@/api/intelligence.api';
import { codeIntelligenceApi } from '@/api/codeIntelligence.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatLocaleBytes } from '@/i18n';
import { formatEntityTypeLabel, formatVisibilityLabel } from '@/i18n/labels';
import { normalizeRepoPath } from '@/utils/codeTokenizer';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';
import AssetThumbnail from '@/components/media/AssetThumbnail.vue';
import AssetPreview from '@/components/media/AssetPreview.vue';
import type { MediaRevisionOption } from '@/components/media/AssetImageViewer.vue';

const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const { org, project, revisions, selectedCommit, loading, error, loadContext } = useProjectIntelligenceContext();

const assets = ref<ProjectAssetItem[]>([]);
const totalCount = ref(0);
const page = ref(1);
const pageSize = ref(24);
const listLoading = ref(false);
const selectedAsset = ref<ProjectAssetItem | null>(null);

const assetType = ref('');
const moduleKey = ref('');
const folderPrefix = ref('');
const search = ref('');
const minSizeKb = ref<string>('');
const minDimension = ref<string>('');
const onlyOrphans = ref(false);
const onlyDuplicates = ref(false);
const sortBy = ref<'name' | 'size_desc' | 'usage_desc'>('name');
const layout = ref<'grid' | 'table'>('grid');
const modules = ref<string[]>([]);

const totalPages = computed(() => Math.max(1, Math.ceil(totalCount.value / pageSize.value)));

const mediaRevisions = computed<MediaRevisionOption[]>(() =>
    revisions.value.map(r => ({
        commitSha: r.commitSha,
        shortSha: r.shortSha,
        branch: r.branch,
    })),
);

let generation = 0;
async function loadModules() {
    if (!project.value || !selectedCommit.value) {
        modules.value = [];
        return;
    }
    try {
        const res = await codeIntelligenceApi.getArchitecture(project.value.id, selectedCommit.value);
        modules.value = (res.data?.modules ?? []).map(m => m.moduleKey).sort();
    } catch {
        modules.value = [];
    }
}

async function loadAssets(resetPage = false) {
    if (resetPage) page.value = 1;
    const gen = ++generation;
    if (!project.value || !selectedCommit.value) {
        assets.value = [];
        totalCount.value = 0;
        selectedAsset.value = null;
        return;
    }
    listLoading.value = true;
    try {
        const parsedMinKb = Number.parseInt(minSizeKb.value, 10);
        const parsedMinDim = Number.parseInt(minDimension.value, 10);
        const res = await intelligenceApi.listAssets(project.value.id, selectedCommit.value, {
            assetType: assetType.value || undefined,
            search: search.value.trim() || undefined,
            moduleKey: moduleKey.value || undefined,
            folderPrefix: folderPrefix.value.trim() || undefined,
            minSizeBytes: Number.isFinite(parsedMinKb) && parsedMinKb > 0 ? parsedMinKb * 1024 : undefined,
            minWidth: Number.isFinite(parsedMinDim) && parsedMinDim > 0 ? parsedMinDim : undefined,
            onlyOrphans: onlyOrphans.value || undefined,
            onlyDuplicates: onlyDuplicates.value || undefined,
            sortBy: sortBy.value,
            page: page.value,
            pageSize: pageSize.value,
        });
        if (gen !== generation) return;
        const rows = res.data ?? [];
        assets.value = rows;
        totalCount.value = res.meta?.totalCount ?? rows.length;

        // Honor deep-link ?path=... or preserve current selection if still in page
        const deepPath = typeof route.query.path === 'string' && route.query.path.trim()
            ? normalizeRepoPath(route.query.path)
            : '';
        if (deepPath) {
            const matched = rows.find(a => normalizeRepoPath(a.filePath) === deepPath);
            if (matched) selectedAsset.value = matched;
        } else if (selectedAsset.value) {
            const stillPresent = rows.find(a => a.id === selectedAsset.value?.id);
            selectedAsset.value = stillPresent ?? null;
        }
    } catch {
        if (gen === generation) {
            assets.value = [];
            totalCount.value = 0;
        }
    } finally {
        if (gen === generation) listLoading.value = false;
    }
}

function openInRepository(filePath: string) {
    if (!org.value || !project.value) return;
    void router.push({
        name: 'projectRepository',
        params: { organizationId: org.value.id, projectId: project.value.id },
        query: { commit: selectedCommit.value, path: normalizeRepoPath(filePath) },
    });
}

function openInGraph(filePath: string) {
    if (!org.value || !project.value) return;
    void router.push({
        name: 'projectDependencyGraph',
        params: { organizationId: org.value.id, projectId: project.value.id },
        query: { commit: selectedCommit.value, node: normalizeRepoPath(filePath) },
    });
}

function selectAsset(item: ProjectAssetItem) {
    selectedAsset.value = item;
}

async function init() {
    await loadContext();
    const queryCommit = typeof route.query.commit === 'string' ? route.query.commit.trim() : '';
    if (queryCommit && revisions.value.some(r => r.commitSha === queryCommit)) {
        selectedCommit.value = queryCommit;
    }
    if (typeof route.query.path === 'string' && route.query.path.trim() && !search.value) {
        const clean = normalizeRepoPath(route.query.path);
        const fileName = clean.split('/').pop() ?? clean;
        search.value = fileName;
    }
    await Promise.all([loadModules(), loadAssets(true)]);
}

watch(selectedCommit, () => {
    void loadModules();
    void loadAssets(true);
});

watch([assetType, moduleKey, onlyOrphans, onlyDuplicates, sortBy], () => {
    void loadAssets(true);
});

watch(page, () => {
    void loadAssets(false);
});

onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <div class="mb-4 flex flex-wrap items-center justify-between gap-4">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('intelligence.assets.title') }}</h1>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.assets.subtitle') }}</p>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                    <select v-if="revisions.length" v-model="selectedCommit" :aria-label="t('ui.revision')" class="workspace-input mt-0 h-9 w-48 font-mono text-xs">
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                    <button
                        type="button"
                        class="workspace-button min-h-9 text-xs"
                        :class="layout === 'grid' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        :aria-pressed="layout === 'grid'"
                        @click="layout = 'grid'"
                    >
                        <i class="bi bi-grid-3x3-gap" aria-hidden="true" />
                        {{ t('workspace.dashboard.viewGrid') }}
                    </button>
                    <button
                        type="button"
                        class="workspace-button min-h-9 text-xs"
                        :class="layout === 'table' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        :aria-pressed="layout === 'table'"
                        @click="layout = 'table'"
                    >
                        <i class="bi bi-table" aria-hidden="true" />
                        {{ t('intelligence.graph.viewTable') }}
                    </button>
                </div>
            </div>

            <!-- Filter Bar -->
            <div class="mb-4 flex flex-wrap items-center gap-2.5 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                <select v-model="assetType" :aria-label="t('ui.assetType')" class="workspace-input mt-0 h-8 w-36 py-1 text-xs">
                    <option value="">{{ t('intelligence.assets.allTypes') }}</option>
                    <option value="texture">{{ t('intelligence.assets.textures') }}</option>
                    <option value="audio">{{ t('intelligence.assets.audio') }}</option>
                    <option value="model">{{ t('intelligence.assets.models') }}</option>
                    <option value="shader">{{ t('intelligence.assets.shaders') }}</option>
                    <option value="font">{{ t('intelligence.assets.fonts') }}</option>
                </select>
                <select v-if="modules.length" v-model="moduleKey" class="workspace-input mt-0 h-8 w-40 py-1 font-mono text-xs">
                    <option value="">{{ t('intelligence.assets.moduleAll') }}</option>
                    <option v-for="m in modules" :key="m" :value="m">{{ m }}</option>
                </select>
                <input
                    v-model="folderPrefix"
                    type="search"
                    :placeholder="t('intelligence.assets.folderPlaceholder')"
                    class="workspace-input mt-0 h-8 w-44 py-1 font-mono text-xs"
                    @keyup.enter="loadAssets(true)"
                />
                <input
                    v-model="search"
                    type="search"
                    :placeholder="t('intelligence.assets.searchPlaceholder')"
                    class="workspace-input mt-0 h-8 w-48 py-1 text-xs"
                    @keyup.enter="loadAssets(true)"
                />
                <input
                    v-model="minSizeKb"
                    type="number"
                    min="0"
                    :placeholder="t('intelligence.assets.minSizeKbPlaceholder')"
                    class="workspace-input mt-0 h-8 w-24 py-1 font-mono text-xs"
                    @keyup.enter="loadAssets(true)"
                />
                <input
                    v-model="minDimension"
                    type="number"
                    min="0"
                    :placeholder="t('intelligence.assets.minDimPlaceholder')"
                    class="workspace-input mt-0 h-8 w-24 py-1 font-mono text-xs"
                    @keyup.enter="loadAssets(true)"
                />
                <select v-model="sortBy" :aria-label="t('ui.sortAssets')" class="workspace-input mt-0 h-8 w-36 py-1 text-xs">
                    <option value="name">{{ t('workspace.dashboard.sortName') }}</option>
                    <option value="size_desc">{{ t('ui.size') }}</option>
                    <option value="usage_desc">{{ t('ui.usage') }}</option>
                </select>
                <label class="flex items-center gap-1.5 text-xs text-[var(--gf-text-secondary)]">
                    <input v-model="onlyOrphans" type="checkbox" /> {{ t('intelligence.assets.orphansOnly') }}
                </label>
                <label class="flex items-center gap-1.5 text-xs text-[var(--gf-text-secondary)]">
                    <input v-model="onlyDuplicates" type="checkbox" /> {{ t('intelligence.assets.duplicatesOnly') }}
                </label>
                <button type="button" class="workspace-button min-h-8 px-3 text-xs" @click="loadAssets(true)">
                    <i class="bi bi-funnel" aria-hidden="true" />
                    {{ t('intelligence.codeIntelligence.symbols.search') }}
                </button>
            </div>

            <div v-if="listLoading && assets.length === 0" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-10 text-center text-xs text-[var(--gf-text-muted)]">
                {{ t('intelligence.media.loading') }}
            </div>

            <GfEmptyState v-else-if="assets.length === 0" :title="t('intelligence.assets.emptyTitle')" :description="t('intelligence.assets.emptyDesc')" icon="bi-images" />

            <div v-else class="grid gap-5 lg:grid-cols-12">
                <!-- Gallery Grid or Compact Table -->
                <div :class="selectedAsset ? 'lg:col-span-7' : 'lg:col-span-12'" class="space-y-4">
                    <!-- Grid Gallery -->
                    <div v-if="layout === 'grid'" class="grid gap-3.5 sm:grid-cols-2 xl:grid-cols-3">
                        <article
                            v-for="a in assets"
                            :key="a.id"
                            class="gf-card flex cursor-pointer flex-col p-3 transition hover:border-[var(--gf-brand)]"
                            :class="selectedAsset?.id === a.id ? 'border-[var(--gf-brand)] ring-1 ring-[var(--gf-brand)]/40' : ''"
                            @click="selectAsset(a)"
                        >
                            <div class="mb-2.5 h-36 w-full">
                                <AssetThumbnail
                                    :project-id="project.id"
                                    :commit-sha="selectedCommit"
                                    :path="a.filePath"
                                    :asset-type="a.assetType"
                                    :size="256"
                                    :pixel-art="Boolean(a.width && a.height && a.width <= 128 && a.height <= 128)"
                                    :alt="a.fileName"
                                />
                            </div>
                            <p class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]" :title="a.filePath">{{ a.fileName }}</p>
                            <p class="truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ a.filePath }}</p>
                            <div class="mt-2 flex flex-wrap items-center justify-between gap-1 text-[11px] text-[var(--gf-text-secondary)]">
                                <span class="font-mono">
                                    {{ formatLocaleBytes(a.fileSizeBytes) }}
                                    <template v-if="a.width && a.height"> · {{ a.width }}×{{ a.height }}</template>
                                </span>
                                <span class="font-mono">{{ t('intelligence.assets.refsCount', { count: a.usageCount }) }}</span>
                            </div>
                            <div class="mt-2 flex flex-wrap gap-1">
                                <GfBadge tone="neutral">{{ formatEntityTypeLabel(a.assetType) }}</GfBadge>
                                <GfBadge v-if="a.isOrphan" tone="warning">{{ t('intelligence.assets.orphanBadge') }}</GfBadge>
                                <GfBadge v-if="a.isDuplicate" tone="danger">{{ t('intelligence.assets.duplicateBadge') }}</GfBadge>
                                <GfBadge v-if="(a.findingCount ?? 0) > 0" tone="warning">{{ t('intelligence.assets.findingsBadge', { count: a.findingCount ?? 0 }) }}</GfBadge>
                                <GfBadge v-if="a.vaultAssetId" tone="brand">{{ t('ui.vault') }} {{ formatVisibilityLabel(a.vaultVisibility) }}</GfBadge>
                            </div>
                        </article>
                    </div>

                    <!-- Compact Table -->
                    <section v-else class="workspace-panel overflow-x-auto">
                        <table class="w-full text-left text-xs">
                            <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                                <tr>
                                    <th class="pb-2 pr-3 w-12"></th>
                                    <th class="pb-2 pr-3">{{ t('ui.assetPath') }}</th>
                                    <th class="pb-2 pr-3">{{ t('ui.type') }}</th>
                                    <th class="pb-2 pr-3">{{ t('intelligence.assets.dimensions') }}</th>
                                    <th class="pb-2 pr-3">{{ t('ui.size') }}</th>
                                    <th class="pb-2 pr-3">{{ t('ui.usage') }}</th>
                                    <th class="pb-2">{{ t('ui.flags') }}</th>
                                </tr>
                            </thead>
                            <tbody class="divide-y divide-[var(--gf-border)]">
                                <tr
                                    v-for="a in assets"
                                    :key="a.id"
                                    class="cursor-pointer transition hover:bg-[var(--gf-canvas)]"
                                    :class="selectedAsset?.id === a.id ? 'bg-[var(--gf-brand-soft)]/35' : ''"
                                    @click="selectAsset(a)"
                                >
                                    <td class="py-1.5 pr-2">
                                        <div class="h-9 w-9">
                                            <AssetThumbnail
                                                :project-id="project.id"
                                                :commit-sha="selectedCommit"
                                                :path="a.filePath"
                                                :asset-type="a.assetType"
                                                :size="64"
                                                :pixel-art="Boolean(a.width && a.height && a.width <= 128 && a.height <= 128)"
                                                :alt="a.fileName"
                                            />
                                        </div>
                                    </td>
                                    <td class="py-2 pr-3 font-mono text-[var(--gf-text)]">{{ a.filePath }}</td>
                                    <td class="py-2 pr-3"><GfBadge tone="neutral">{{ formatEntityTypeLabel(a.assetType) }}</GfBadge></td>
                                    <td class="py-2 pr-3 font-mono text-[var(--gf-text-secondary)]">
                                        {{ a.width && a.height ? `${a.width}×${a.height}` : '—' }}
                                    </td>
                                    <td class="py-2 pr-3 font-mono text-[var(--gf-text-secondary)]">{{ formatLocaleBytes(a.fileSizeBytes) }}</td>
                                    <td class="py-2 pr-3 font-mono">{{ t('intelligence.assets.refsCount', { count: a.usageCount }) }}</td>
                                    <td class="space-x-1 py-2">
                                        <GfBadge v-if="a.isOrphan" tone="warning">{{ t('intelligence.assets.orphanBadge') }}</GfBadge>
                                        <GfBadge v-if="a.isDuplicate" tone="danger">{{ t('intelligence.assets.duplicateBadge') }}</GfBadge>
                                        <GfBadge v-if="(a.findingCount ?? 0) > 0" tone="warning">{{ a.findingCount }}</GfBadge>
                                        <GfBadge v-if="a.vaultAssetId" tone="brand">{{ t('ui.vault') }}</GfBadge>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                    </section>

                    <!-- Pagination Controls -->
                    <div class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3.5 py-2 text-xs">
                        <span class="font-mono text-[var(--gf-text-secondary)]">
                            {{ t('intelligence.assets.pageSummary', { page, pages: totalPages, total: totalCount }) }}
                        </span>
                        <div class="flex items-center gap-2">
                            <button type="button" class="workspace-button min-h-7 px-2.5 text-xs" :disabled="page <= 1" @click="page--">
                                {{ t('common.actions.previous') }}
                            </button>
                            <button type="button" class="workspace-button min-h-7 px-2.5 text-xs" :disabled="page >= totalPages" @click="page++">
                                {{ t('common.actions.next') }}
                            </button>
                        </div>
                    </div>
                </div>

                <!-- Rich Asset Inspector Panel -->
                <aside v-if="selectedAsset" class="lg:col-span-5 space-y-4">
                    <div class="workspace-panel space-y-4">
                        <div class="flex items-start justify-between gap-2">
                            <div class="min-w-0">
                                <p class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                    {{ t('intelligence.assets.inspectorTitle') }}
                                </p>
                                <h2 class="mt-0.5 truncate font-mono text-sm font-bold text-[var(--gf-text)]" :title="selectedAsset.filePath">
                                    {{ selectedAsset.fileName }}
                                </h2>
                                <p class="truncate font-mono text-[11px] text-[var(--gf-text-muted)]">{{ selectedAsset.filePath }}</p>
                            </div>
                            <button type="button" class="workspace-button min-h-7 px-2 text-xs" @click="selectedAsset = null">
                                <i class="bi bi-x-lg" aria-hidden="true" />
                            </button>
                        </div>

                        <!-- Real Media Preview (Zoom/Pan/Sprite/TileSet/Audio/Compare) -->
                        <AssetPreview
                            :project-id="project.id"
                            :commit-sha="selectedCommit"
                            :path="selectedAsset.filePath"
                            :revisions="mediaRevisions"
                        />

                        <!-- Quick navigation actions -->
                        <div class="flex flex-wrap gap-2">
                            <button type="button" class="workspace-button flex-1 text-xs" @click="openInRepository(selectedAsset.filePath)">
                                <i class="bi bi-git" aria-hidden="true" />
                                {{ t('intelligence.assets.openInRepo') }}
                            </button>
                            <button type="button" class="workspace-button flex-1 text-xs" @click="openInGraph(selectedAsset.filePath)">
                                <i class="bi bi-diagram-3" aria-hidden="true" />
                                {{ t('intelligence.assets.openInGraph') }}
                            </button>
                            <router-link
                                v-if="selectedAsset.vaultAssetId && org && project"
                                :to="{ name: 'projectAssetVault', params: { organizationId: org.id, projectId: project.id } }"
                                class="workspace-button flex-1 justify-center text-xs"
                            >
                                <i class="bi bi-shield-lock" aria-hidden="true" />
                                {{ t('common.nav.assetVault') }} ({{ selectedAsset.vaultVisibility || 'protected' }})
                            </router-link>
                            <router-link
                                v-if="(selectedAsset.findingCount ?? 0) > 0 && org && project"
                                :to="{
                                    name: 'projectFindings',
                                    params: { organizationId: org.id, projectId: project.id },
                                    query: { search: selectedAsset.filePath, commit: selectedCommit || undefined },
                                }"
                                class="workspace-button flex-1 justify-center text-xs"
                            >
                                <i class="bi bi-bug" aria-hidden="true" />
                                {{ selectedAsset.findingCount }} {{ t('common.nav.findings') }}
                            </router-link>
                        </div>

                        <!-- Metadata Summary -->
                        <dl class="grid grid-cols-2 gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs">
                            <div>
                                <dt class="text-[11px] text-[var(--gf-text-muted)]">{{ t('ui.type') }}</dt>
                                <dd class="font-semibold text-[var(--gf-text)]">{{ formatEntityTypeLabel(selectedAsset.assetType) }}</dd>
                            </div>
                            <div>
                                <dt class="text-[11px] text-[var(--gf-text-muted)]">{{ t('ui.size') }}</dt>
                                <dd class="font-mono font-semibold text-[var(--gf-text)]">{{ formatLocaleBytes(selectedAsset.fileSizeBytes) }}</dd>
                            </div>
                            <div v-if="selectedAsset.width && selectedAsset.height">
                                <dt class="text-[11px] text-[var(--gf-text-muted)]">{{ t('intelligence.assets.dimensions') }}</dt>
                                <dd class="font-mono font-semibold text-[var(--gf-text)]">{{ selectedAsset.width }} × {{ selectedAsset.height }} px</dd>
                            </div>
                            <div v-if="selectedAsset.moduleKey">
                                <dt class="text-[11px] text-[var(--gf-text-muted)]">Module</dt>
                                <dd class="truncate font-mono text-[var(--gf-text)]">{{ selectedAsset.moduleKey }}</dd>
                            </div>
                            <div class="col-span-2">
                                <dt class="text-[11px] text-[var(--gf-text-muted)]">SHA-256</dt>
                                <dd class="break-all font-mono text-[11px] text-[var(--gf-text-secondary)]">{{ selectedAsset.fileHash }}</dd>
                            </div>
                        </dl>

                        <!-- Clickable Usage References -->
                        <div class="space-y-1.5">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                {{ t('intelligence.graph.inboundRefs', { count: selectedAsset.usageCount }) }}
                            </h3>
                            <ul v-if="selectedAsset.referencedBy.length" class="max-h-44 space-y-1 overflow-y-auto">
                                <li v-for="refPath in selectedAsset.referencedBy" :key="refPath">
                                    <button
                                        type="button"
                                        class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-1.5 text-left font-mono text-[11px] text-[var(--gf-text)] transition hover:border-[var(--gf-brand)]"
                                        @click="openInRepository(refPath)"
                                    >
                                        <span class="truncate">{{ refPath }}</span>
                                        <i class="bi bi-box-arrow-up-right shrink-0 text-[var(--gf-text-muted)]" aria-hidden="true" />
                                    </button>
                                </li>
                            </ul>
                            <p v-else class="text-xs text-[var(--gf-text-muted)]">
                                {{ t('intelligence.assets.orphanBadge') }}
                            </p>
                        </div>
                    </div>
                </aside>
            </div>
        </template>
    </ResourceState>
</template>
