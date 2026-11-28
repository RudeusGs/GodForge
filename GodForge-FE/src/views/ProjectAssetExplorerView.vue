<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type ProjectAssetItem } from '@/api/intelligence.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatLocaleBytes } from '@/i18n';
import { formatEntityTypeLabel, formatVisibilityLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const { t } = useI18n();
const { org, project, revisions, selectedCommit, loading, error, loadContext } = useProjectIntelligenceContext();

const assets = ref<ProjectAssetItem[]>([]);
const selectedAsset = ref<ProjectAssetItem | null>(null);
const assetType = ref('');
const search = ref('');
const onlyOrphans = ref(false);
const onlyDuplicates = ref(false);
const sortBy = ref<'name' | 'size' | 'usage'>('name');
const layout = ref<'table' | 'grid'>('table');

const sortedAssets = computed(() => {
    const list = [...assets.value];
    if (sortBy.value === 'size') return list.sort((a, b) => b.fileSizeBytes - a.fileSizeBytes);
    if (sortBy.value === 'usage') return list.sort((a, b) => b.usageCount - a.usageCount);
    return list.sort((a, b) => a.filePath.localeCompare(b.filePath));
});

let generation = 0;
async function loadAssets() {
    const gen = ++generation;
    selectedAsset.value = null;
    if (!project.value || !selectedCommit.value) {
        assets.value = [];
        selectedAsset.value = null;
        return;
    }
    try {
        const res = await intelligenceApi.listAssets(project.value.id, selectedCommit.value, {
            assetType: assetType.value || undefined,
            search: search.value.trim() || undefined,
            onlyOrphans: onlyOrphans.value || undefined,
            onlyDuplicates: onlyDuplicates.value || undefined,
            page: 1,
            pageSize: 50,
        });
        if (gen === generation) assets.value = res.data ?? [];
    } catch {
        if (gen === generation) assets.value = [];
    }
}

function assetIcon(type: string): string {
    const lower = type.toLowerCase();
    if (lower.includes('texture') || lower.includes('image')) return 'bi-image text-[var(--gf-node-texture)]';
    if (lower.includes('audio')) return 'bi-volume-up text-[var(--gf-node-audio)]';
    if (lower.includes('shader')) return 'bi-stars text-[var(--gf-node-shader)]';
    if (lower.includes('model')) return 'bi-box text-[var(--gf-node-resource)]';
    return 'bi-file-earmark text-[var(--gf-brand)]';
}

async function init() {
    await loadContext();
}

watch([selectedCommit, assetType, onlyOrphans, onlyDuplicates], () => { void loadAssets(); });
onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <div class="flex flex-wrap items-center justify-between gap-4">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('intelligence.assets.title') }}</h1>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.assets.subtitle') }}</p>
                </div>
                <div class="flex items-center gap-2">
                    <select v-if="revisions.length" v-model="selectedCommit" :aria-label="$t('ui.revision')" class="workspace-input mt-0 h-9 w-44 font-mono text-xs">
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                    <button type="button" class="workspace-button min-h-9 text-xs" :class="layout === 'table' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''" :aria-current="layout === 'table' ? 'page' : undefined" @click="layout = 'table'">{{ t('intelligence.graph.viewTable') }}</button>
                    <button type="button" class="workspace-button min-h-9 text-xs" :class="layout === 'grid' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''" :aria-current="layout === 'grid' ? 'page' : undefined" @click="layout = 'grid'">{{ t('workspace.dashboard.viewGrid') }}</button>
                </div>
            </div>

            <div class="mb-4 flex flex-wrap items-center gap-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                <select v-model="assetType" :aria-label="$t('ui.assetType')" class="workspace-input mt-0 h-8 w-36 py-1 text-xs">
                    <option value="">{{ t('intelligence.assets.allTypes') }}</option>
                    <option value="texture">{{ t('intelligence.assets.textures') }}</option>
                    <option value="audio">{{ t('intelligence.assets.audio') }}</option>
                    <option value="model">{{ t('intelligence.assets.models') }}</option>
                    <option value="shader">{{ t('intelligence.assets.shaders') }}</option>
                    <option value="font">{{ t('intelligence.assets.fonts') }}</option>
                </select>
                <input v-model="search" type="search" :placeholder="t('intelligence.assets.searchPlaceholder')" class="workspace-input mt-0 h-8 w-56 py-1 text-xs" @keyup.enter="loadAssets" />
                <select v-model="sortBy" :aria-label="$t('ui.sortAssets')" class="workspace-input mt-0 h-8 w-36 py-1 text-xs">
                    <option value="name">{{ t('workspace.dashboard.sortName') }}</option>
                    <option value="size">{{ $t('ui.size') }}</option>
                    <option value="usage">{{ $t('ui.usage') }}</option>
                </select>
                <label class="flex items-center gap-1.5 text-xs text-[var(--gf-text-secondary)]"><input v-model="onlyOrphans" type="checkbox" /> {{ t('intelligence.assets.orphansOnly') }}</label>
                <label class="flex items-center gap-1.5 text-xs text-[var(--gf-text-secondary)]"><input v-model="onlyDuplicates" type="checkbox" /> {{ t('intelligence.assets.duplicatesOnly') }}</label>
            </div>

            <GfEmptyState v-if="sortedAssets.length === 0" :title="t('intelligence.assets.emptyTitle')" :description="t('intelligence.assets.emptyDesc')" icon="bi-images" />

            <div v-else class="grid gap-5 lg:grid-cols-12">
                <!-- Table or Grid Catalog -->
                <div :class="selectedAsset ? 'lg:col-span-8' : 'lg:col-span-12'">
                    <section v-if="layout === 'table'" class="workspace-panel overflow-x-auto">
                        <table class="w-full text-left text-xs">
                            <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                                <tr>
                                    <th class="pb-2 pr-3">{{ $t('ui.assetPath') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.type') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.size') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.usage') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.flags') }}</th>
                                    <th class="pb-2">SHA-256</th>
                                </tr>
                            </thead>
                            <tbody class="divide-y divide-[var(--gf-border)]">
                                <tr
                                    v-for="a in sortedAssets"
                                    :key="a.id"
                                    class="cursor-pointer transition hover:bg-[var(--gf-canvas)]"
                                    :class="selectedAsset?.id === a.id ? 'bg-[var(--gf-brand-soft)]/35' : ''"
                                    @click="selectedAsset = a"
                                >
                                    <td class="py-2.5 pr-3 font-mono text-[var(--gf-text)]">{{ a.filePath }}</td>
                                    <td class="py-2.5 pr-3"><GfBadge tone="neutral">{{ formatEntityTypeLabel(a.assetType) }}</GfBadge></td>
                                    <td class="py-2.5 pr-3 font-mono text-[var(--gf-text-secondary)]">{{ formatLocaleBytes(a.fileSizeBytes) }}</td>
                                    <td class="py-2.5 pr-3 font-mono">{{ t('intelligence.assets.refsCount', { count: a.usageCount }) }}</td>
                                    <td class="space-x-1 py-2.5 pr-3">
                                        <GfBadge v-if="a.isOrphan" tone="warning">{{ t('intelligence.assets.orphanBadge') }}</GfBadge>
                                        <GfBadge v-if="a.isDuplicate" tone="danger">{{ t('intelligence.assets.duplicateBadge') }}</GfBadge>
                                        <GfBadge v-if="a.vaultAssetId" tone="brand">{{ $t('ui.vault') }} {{ formatVisibilityLabel(a.vaultVisibility) }}</GfBadge>
                                    </td>
                                    <td class="py-2.5 font-mono text-[11px] text-[var(--gf-text-muted)]">{{ a.fileHash.slice(0, 12) }}</td>
                                </tr>
                            </tbody>
                        </table>
                    </section>

                    <div v-else class="grid gap-3.5 sm:grid-cols-2">
                        <article
                            v-for="a in sortedAssets"
                            :key="a.id"
                            class="gf-card cursor-pointer p-4 transition hover:border-[var(--gf-brand)]"
                            :class="selectedAsset?.id === a.id ? 'border-[var(--gf-brand)]' : ''"
                            @click="selectedAsset = a"
                        >
                            <div class="gf-checkerboard mb-3 flex h-24 items-center justify-center rounded-md border border-[var(--gf-border)]">
                                <i class="bi text-2xl" :class="assetIcon(a.assetType)" aria-hidden="true" />
                            </div>
                            <div class="flex items-start justify-between gap-2">
                                <p class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">{{ a.fileName }}</p>
                                <GfBadge tone="neutral">{{ formatEntityTypeLabel(a.assetType) }}</GfBadge>
                            </div>
                            <p class="mt-1 truncate font-mono text-[11px] text-[var(--gf-text-muted)]">{{ a.filePath }}</p>
                            <div class="mt-2.5 flex flex-wrap gap-1.5">
                                <GfBadge tone="brand">{{ formatLocaleBytes(a.fileSizeBytes) }}</GfBadge>
                                <GfBadge tone="neutral">{{ t('intelligence.assets.refsCount', { count: a.usageCount }) }}</GfBadge>
                                <GfBadge v-if="a.isOrphan" tone="warning">{{ t('intelligence.assets.orphanBadge') }}</GfBadge>
                                <GfBadge v-if="a.isDuplicate" tone="danger">{{ t('intelligence.assets.duplicateBadge') }}</GfBadge>
                            </div>
                        </article>
                    </div>
                </div>

                <!-- Right Asset Inspector -->
                <aside v-if="selectedAsset" class="gf-card h-fit p-4 lg:col-span-4">
                    <div class="gf-checkerboard flex h-36 items-center justify-center rounded-lg border border-[var(--gf-border)]">
                        <i class="bi text-4xl" :class="assetIcon(selectedAsset.assetType)" aria-hidden="true" />
                    </div>
                    <h2 class="mt-3 truncate font-mono text-sm font-semibold text-[var(--gf-text)]">{{ selectedAsset.fileName }}</h2>
                    <p class="mt-0.5 break-all font-mono text-[11px] text-[var(--gf-text-muted)]">{{ selectedAsset.filePath }}</p>

                    <dl class="mt-4 space-y-2 border-t border-[var(--gf-border)] pt-3 text-xs">
                        <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ $t('ui.type') }}</dt><dd class="font-mono">{{ formatEntityTypeLabel(selectedAsset.assetType) }}</dd></div>
                        <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ $t('ui.size') }}</dt><dd class="font-mono">{{ formatLocaleBytes(selectedAsset.fileSizeBytes) }}</dd></div>
                        <div class="flex justify-between"><dt class="text-[var(--gf-text-muted)]">{{ $t('ui.references') }}</dt><dd class="font-mono">{{ selectedAsset.usageCount }}</dd></div>
                        <div class="flex justify-between gap-2"><dt class="text-[var(--gf-text-muted)]">SHA-256</dt><dd class="truncate font-mono text-[11px]">{{ selectedAsset.fileHash }}</dd></div>
                    </dl>

                    <div v-if="selectedAsset.referencedBy?.length" class="mt-4 border-t border-[var(--gf-border)] pt-3">
                        <p class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ $t('ui.referencedBy') }}</p>
                        <ul class="mt-1.5 space-y-1 font-mono text-[11px] text-[var(--gf-text-secondary)]">
                            <li v-for="refPath in selectedAsset.referencedBy" :key="refPath" class="truncate rounded bg-[var(--gf-canvas)] px-2 py-1">{{ refPath }}</li>
                        </ul>
                    </div>

                    <router-link
                        :to="{ name: 'projectDependencyGraph', params: { organizationId: org.id, projectId: project.id } }"
                        class="workspace-button mt-4 w-full text-xs"
                    >
                        <i class="bi bi-diagram-3 text-[var(--gf-brand)]" aria-hidden="true" />
                        {{ t('intelligence.health.openInGraph') }}
                    </router-link>
                </aside>
            </div>
        </template>
    </ResourceState>
</template>
