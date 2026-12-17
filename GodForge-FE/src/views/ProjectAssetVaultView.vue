<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { vaultApi, type VaultAssetDetail, type VaultAssetItem, type VaultManifestEntry, type VaultManifestValidation } from '@/api/vault.api';
import AssetAccessEditor from '@/components/workspace/AssetAccessEditor.vue';
import { workspaceError } from '@/features/workspace/workspaceState';
import axiosClient from '@/api/axiosClient';
import { downloadAuthorizedFile } from '@/utils/fileDownload';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { formatLocaleDate } from '@/i18n';
import { formatStatusLabel, formatVisibilityLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

defineProps<{ embedded?: boolean }>();
const { t } = useI18n();
const { org, project, loading, error, loadContext } = useProjectIntelligenceContext(false);

// Centralized authorization: the upload affordance is gated by the `assets.upload`
// permission (maintainer, project owner, developer), which matches the backend
// `RolePermissions` table instead of a hand-rolled role list.
const permissions = useProjectPermissions({
    role: () => project.value?.currentUserRole,
    mutable: () => project.value?.status === 'active' && org.value?.status === 'active',
});

const assets = ref<VaultAssetItem[]>([]);
const manifest = ref<VaultManifestEntry[]>([]);
const validation = ref<VaultManifestValidation | null>(null);
const selectedDetail = ref<VaultAssetDetail | null>(null);
const previewUrl = ref<string | null>(null);
const previewLoading = ref(false);
const visibilityFilter = ref('');
const search = ref('');
// The vault list is paginated end-to-end. Previously the view fetched a single
// default page and silently hid every protected asset beyond it.
const page = ref(1);
const pageSize = 20;
const totalAssets = ref(0);
const totalPages = computed(() => Math.max(1, Math.ceil(totalAssets.value / pageSize)));
const uploadFile = ref<File | null>(null);
const uploadPath = ref('');
const uploadVisibility = ref('project');
const uploadLicense = ref('Proprietary');
const uploading = ref(false);
const dragOver = ref(false);
const notice = ref('');

function revokePreview() {
    if (previewUrl.value) {
        if (previewUrl.value.startsWith('blob:')) URL.revokeObjectURL(previewUrl.value);
        previewUrl.value = null;
    }
}

let selection = 0;
let listGeneration = 0;
onUnmounted(() => { selection++; listGeneration++; revokePreview(); });

async function loadVault() {
    if (!project.value) return;
    const gen = ++listGeneration;
    try {
    const [aRes, mRes] = await Promise.all([
        vaultApi.list(project.value.id, { visibility: visibilityFilter.value || undefined, search: search.value.trim() || undefined, page: page.value, pageSize }),
        vaultApi.getManifest(project.value.id).catch(() => ({ data: [] as VaultManifestEntry[] })),
    ]);
    if (gen !== listGeneration) return;
    assets.value = aRes.data ?? [];
    totalAssets.value = aRes.meta?.totalCount ?? assets.value.length;
    // A filter change can move the current page out of range. Clamp instead of
    // rendering an empty list with no explanation.
    if (page.value > totalPages.value) {
        page.value = totalPages.value;
        await loadVault();
        return;
    }
    manifest.value = mRes.data ?? [];
    } catch (cause) {
        if (gen === listGeneration) notice.value = workspaceError(cause);
    }
}

async function selectAsset(assetId: string) {
    if (!project.value) return;
    const gen = ++selection;
    selectedDetail.value = null;
    previewLoading.value = false;
    revokePreview();
    try {
        const detail = (await vaultApi.getDetail(project.value.id, assetId)).data;
        if (gen !== selection) return;
        selectedDetail.value = detail;
        // The API does not project the quarantine state onto the asset itself. It is
        // authoritative on the version rows, so the current version decides whether
        // the bytes may be previewed. Reading a field the API never sends silently
        // compared `undefined` and let a quarantined asset look previewable.
        const current = detail.versions.find(v => v.versionNumber === detail.asset.currentVersionNumber);
        const quarantine = current?.quarantineStatus ?? 'Clean';
        selectedDetail.value.asset.latestQuarantineStatus = quarantine;
        const latestMime = detail.asset.latestMimeType ?? '';
        if (/^image\/(png|jpeg|webp|gif)$/i.test(latestMime) && quarantine !== 'Quarantined') {
            previewLoading.value = true;
            try {
                const grant = (await vaultApi.requestDownload(project.value.id, assetId, detail.asset.currentVersionNumber)).data;
                if (gen !== selection) return;
                if (grant.isExternalSignedUrl) {
                    previewUrl.value = grant.downloadUrl;
                } else {
                    const normalizedPath = grant.downloadUrl.startsWith('/api/v1/')
                        ? grant.downloadUrl.slice('/api/v1'.length)
                        : grant.downloadUrl;
                    const res = await axiosClient.get<Blob>(normalizedPath, { responseType: 'blob' });
                    if (gen !== selection) return;
                    previewUrl.value = URL.createObjectURL(res.data);
                }
            } catch {
                if (gen === selection) revokePreview();
            } finally {
                if (gen === selection) previewLoading.value = false;
            }
        }
    } catch (cause) {
        if (gen === selection) notice.value = workspaceError(cause);
    }
}

function attachSelectedFile(file: File | null) {
    uploadFile.value = file;
    if (file && !uploadPath.value) {
        uploadPath.value = `res://assets/${file.name}`;
    }
}

function onFileChange(e: Event) {
    const files = (e.target as HTMLInputElement).files;
    attachSelectedFile(files && files[0] ? files[0] : null);
}

function onDrop(e: DragEvent) {
    dragOver.value = false;
    const file = e.dataTransfer?.files?.[0] ?? null;
    if (file) attachSelectedFile(file);
}

async function submitUpload() {
    if (!project.value || !uploadFile.value || uploading.value) return;
    uploading.value = true;
    notice.value = '';
    try {
        const fd = new FormData();
        fd.append('file', uploadFile.value);
        fd.append('logicalPath', uploadPath.value.trim() || `res://assets/${uploadFile.value.name}`);
        fd.append('displayName', uploadFile.value.name);
        fd.append('visibility', uploadVisibility.value);
        if (uploadLicense.value.trim()) fd.append('licenseSpdx', uploadLicense.value.trim());
        await vaultApi.upload(project.value.id, fd);
        uploadFile.value = null;
        uploadPath.value = '';
        notice.value = t('intelligence.vault.uploadSuccess');
        await loadVault();
    } catch {
        notice.value = t('intelligence.vault.uploadRejected');
    } finally {
        uploading.value = false;
    }
}

async function downloadAsset(assetId: string) {
    if (!project.value) return;
    try {
        const asset = assets.value.find(a => a.id === assetId);
        const fileName = asset?.displayName || asset?.logicalPath.split('/').pop() || `vault-asset-${assetId.slice(0, 8)}`;
        const grant = (await vaultApi.requestDownload(project.value.id, assetId)).data;
        await downloadAuthorizedFile({
            downloadUrl: grant.downloadUrl,
            isExternalSignedUrl: grant.isExternalSignedUrl,
            fileName,
        });
        notice.value = messageCatalog.global.t(
            grant.isExternalSignedUrl ? 'feedback.vaultDownloadedSigned' : 'feedback.vaultDownloadedStream',
            { fileName, expires: formatLocaleDate(grant.expiresAt, true) },
        );
        await selectAsset(assetId);
    } catch {
        notice.value = messageCatalog.global.t('feedback.downloadDeniedExpiredOrAssetIsQuarantined');
    }
}

async function validateManifest() {
    if (!project.value) return;
    try {
        validation.value = (await vaultApi.validateManifest(project.value.id)).data;
    } catch {
        notice.value = messageCatalog.global.t('feedback.manifestValidationFailed');
    }
}

async function init() {
    const ctx = await loadContext();
    if (ctx) await loadVault();
}

watch(visibilityFilter, () => { page.value = 1; void loadVault(); });
onMounted(() => { void init(); });

function changePage(next: number) {
    if (next < 1 || next > totalPages.value || next === page.value) return;
    page.value = next;
    void loadVault();
}

const visTone = (v: string) => v === 'owner' ? 'danger' : v === 'selected' ? 'warning' : v === 'project' ? 'brand' : v === 'organization' ? 'accent' : 'success';
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <div v-if="!embedded" class="flex flex-wrap items-start justify-between gap-3">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('intelligence.vault.title') }}</h1>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.vault.subtitle') }}</p>
                </div>
                <router-link
                    :to="{ name: 'projectAssets', params: { organizationId: org.id, projectId: project.id } }"
                    class="workspace-button text-xs"
                >
                    <i class="bi bi-images" aria-hidden="true" />
                    {{ t('common.nav.assetExplorer') }}
                </router-link>
            </div>

            <p v-if="notice" role="status" class="mb-4 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-sm text-[var(--gf-text)]">{{ notice }}</p>

            <!-- Drag-and-Drop Upload Panel -->
            <details v-if="permissions.canUploadAssets.value" class="work-disclosure">
                <summary>{{ t('common.shell.upload') }}</summary>
                <section class="transition"
                :class="dragOver ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)]/30' : ''"
                @dragover.prevent="dragOver = true"
                @dragleave="dragOver = false"
                @drop.prevent="onDrop"
            >
                <div class="flex flex-wrap items-center justify-between gap-2">
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.vault.uploadHeading') }}</h2>
                    <span class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.vault.dropHint') }}</span>
                </div>
                <form class="mt-4 grid gap-3 sm:grid-cols-2 lg:grid-cols-5" @submit.prevent="submitUpload">
                    <input type="file" :aria-label="$t('ui.assetFile')" class="workspace-input mt-0 text-xs" @change="onFileChange" />
                    <input v-model="uploadPath" type="text" placeholder="res://assets/sprites/hero.png" class="workspace-input mt-0 font-mono text-xs" />
                    <select v-model="uploadVisibility" :aria-label="$t('ui.visibilityScope')" class="workspace-input mt-0 text-xs">
                        <option value="project">{{ t('intelligence.vault.scopeProject') }}</option>
                        <option value="organization">{{ t('intelligence.vault.scopeOrganization') }}</option>
                        <option value="selected">{{ t('intelligence.vault.scopeSelected') }}</option>
                        <option value="owner">{{ t('intelligence.vault.scopeOwner') }}</option>
                        <option value="public">{{ t('intelligence.vault.scopePublic') }}</option>
                    </select>
                    <input v-model="uploadLicense" type="text" :placeholder="$t('ui.licenseSpdx')" class="workspace-input mt-0 text-xs" />
                    <button type="submit" class="gf-btn-primary text-xs" :disabled="!uploadFile || uploading">
                        {{ uploading ? t('intelligence.vault.uploading') : t('intelligence.vault.uploadBtn') }}
                    </button>
                </form>
            </section>

            </details>
            <!-- Vault Assets + Inspector -->
            <div class="grid gap-4" :class="selectedDetail ? 'lg:grid-cols-[minmax(0,1fr)_minmax(280px,32%)]' : ''">
                <section class="workspace-panel min-w-0">
                    <div class="flex flex-wrap items-center justify-between gap-3">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.vault.protectedAssets', { count: totalAssets }) }}</h2>
                        <div class="flex gap-2">
                            <select v-model="visibilityFilter" :aria-label="$t('ui.filterVisibility')" class="workspace-input mt-0 h-8 w-36 py-1 text-xs">
                                <option value="">{{ t('intelligence.vault.allScopes') }}</option>
                                <option value="project">{{ $t('ui.project') }}</option>
                                <option value="organization">{{ $t('ui.organization') }}</option>
                                <option value="selected">{{ $t('ui.selected') }}</option>
                                <option value="owner">{{ $t('ui.owner') }}</option>
                                <option value="public">{{ $t('ui.public') }}</option>
                            </select>
                            <input v-model="search" type="search" :placeholder="t('intelligence.assets.searchPlaceholder')" class="workspace-input mt-0 h-8 w-40 py-1 text-xs" @keyup.enter="() => { page = 1; void loadVault(); }" />
                        </div>
                    </div>

                    <GfEmptyState v-if="assets.length === 0" class="mt-4" :title="t('intelligence.vault.emptyTitle')" :description="t('intelligence.vault.emptyDesc')" icon="bi-shield-lock" />

                    <div v-else class="mt-4 space-y-2.5">
                        <article v-for="a in assets" :key="a.id" class="gf-card-elevated flex flex-wrap items-center justify-between gap-3 p-3.5">
                            <div class="min-w-0 flex-1 cursor-pointer" @click="selectAsset(a.id)">
                                <div class="flex flex-wrap items-center gap-2">
                                    <span class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">{{ a.logicalPath }}</span>
                                    <GfBadge :tone="visTone(a.visibility)"><span class="inline-block first-letter:uppercase">{{ $i18n.locale === 'vi-VN' ? formatVisibilityLabel(a.visibility) : a.visibility }}</span></GfBadge>
                                    <GfBadge tone="neutral">v{{ a.currentVersionNumber }}</GfBadge>
                                    <GfBadge v-if="a.latestQuarantineStatus === 'Quarantined'" tone="danger">{{ $t('ui.quarantined') }}</GfBadge>
                                </div>
                                <p class="mt-1 font-mono text-[11px] text-[var(--gf-text-muted)]">{{ a.latestMimeType || t('common.entityTypes.binary') }} · SHA {{ a.latestSha256?.slice(0, 12) || '—' }}</p>
                            </div>
                            <div class="flex items-center gap-2">
                                <button type="button" class="workspace-button text-xs" @click="selectAsset(a.id)">{{ t('intelligence.vault.inspectBtn') }}</button>
                                <button type="button" class="gf-btn-primary text-xs" @click="downloadAsset(a.id)">{{ t('intelligence.vault.signedDownload') }}</button>
                            </div>
                        </article>
                    </div>

                    <nav v-if="totalPages > 1" class="mt-4 flex items-center justify-between gap-2 border-t border-[var(--gf-border)] pt-3 text-xs" :aria-label="$t('ui.pagination')">
                        <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.findings.pageSummary', { page, pages: totalPages, total: totalAssets }) }}</span>
                        <div class="flex gap-1.5">
                            <button type="button" class="workspace-button min-h-7 px-2 py-1 text-xs" :disabled="page <= 1" @click="changePage(page - 1)">{{ t('ui.previous') }}</button>
                            <button type="button" class="workspace-button min-h-7 px-2 py-1 text-xs" :disabled="page >= totalPages" @click="changePage(page + 1)">{{ t('ui.next') }}</button>
                        </div>
                    </nav>
                </section>

                <!-- Asset Detail + Manifest Validation -->
                <aside class="min-w-0 space-y-3">
                    <section class="workspace-panel">
                        <div class="flex items-center justify-between">
                            <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.vault.manifestHeading', { count: manifest.length }) }}</h2>
                            <button type="button" class="workspace-button text-xs" @click="validateManifest">{{ t('intelligence.vault.validateChecksums') }}</button>
                        </div>
                        <p v-if="validation" class="mt-3 rounded-lg p-2.5 text-xs" :class="validation.isValid ? 'bg-[var(--gf-success-soft)] text-[var(--gf-success)]' : 'bg-[var(--gf-danger-soft)] text-[var(--gf-danger)]'">
                            {{ validation.isValid ? t('intelligence.vault.manifestValid', { count: validation.totalEntries }) : t('feedback.manifestErrors', { errors: validation.errors?.length ? validation.errors.join(', ') : t('feedback.manifestValidationFailed') }) }}
                        </p>
                        <ul v-if="manifest.length" class="mt-3 space-y-1.5 font-mono text-[11px]">
                            <li v-for="m in manifest" :key="m.logicalPath" class="flex justify-between gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                <span class="truncate">{{ m.logicalPath }}</span>
                                <span class="shrink-0 text-[var(--gf-text-muted)]">v{{ m.versionNumber }} · {{ m.sha256Hash.slice(0, 8) }}</span>
                            </li>
                        </ul>
                    </section>

                    <section v-if="selectedDetail" class="workspace-panel">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.vault.versionAudit') }}</h2>
                        <p class="mt-1 break-all font-mono text-xs text-[var(--gf-brand)]">{{ selectedDetail.asset.logicalPath }}</p>
                        <div v-if="previewLoading" class="mt-3 flex h-28 items-center justify-center rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] text-xs text-[var(--gf-text-muted)]">
                            {{ t('intelligence.vault.loadingPreview') }}
                        </div>
                        <div v-else-if="previewUrl" class="gf-checkerboard mt-3 flex flex-col items-center rounded-lg border border-[var(--gf-border)] p-3">
                            <img :src="previewUrl" :alt="selectedDetail.asset.displayName" class="max-h-[65dvh] max-w-full rounded object-contain" />
                            <span class="mt-2 rounded bg-[var(--gf-surface)]/90 px-2 py-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]">
                                {{ t('intelligence.vault.authorizedPreview', { mime: selectedDetail.asset.latestMimeType }) }}
                            </span>
                        </div>
                        <AssetAccessEditor v-if="project.status === 'active' && org.status === 'active'" :key="selectedDetail.asset.id" :detail="selectedDetail" :role="project.currentUserRole" @saved="selectAsset(selectedDetail.asset.id); loadVault()" />
                        <h3 class="mt-4 text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.vault.versionsHeading') }}</h3>
                        <ul class="mt-2 space-y-1.5 text-xs">
                            <li v-for="v in selectedDetail.versions" :key="v.id" class="flex justify-between rounded bg-[var(--gf-canvas)] px-2.5 py-1.5 font-mono">
                                <span>v{{ v.versionNumber }} ({{ formatStatusLabel(v.quarantineStatus) }})</span>
                                <span class="text-[var(--gf-text-muted)]">{{ v.sha256Hash.slice(0, 10) }}</span>
                            </li>
                        </ul>
                        <h3 class="mt-4 text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.vault.recentDownloads', { count: selectedDetail.recentDownloads.length }) }}</h3>
                        <ul class="mt-2 space-y-1.5 text-xs">
                            <li v-for="d in selectedDetail.recentDownloads" :key="d.id" class="flex justify-between rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                <GfBadge :tone="d.outcome === 'allowed' ? 'success' : 'danger'">{{ formatStatusLabel(d.outcome) }}</GfBadge>
                                <span class="text-[var(--gf-text-muted)]">{{ formatLocaleDate(d.createdAt, true) }}</span>
                            </li>
                        </ul>
                    </section>
                </aside>
            </div>
        </template>
    </ResourceState>
</template>
