<script setup lang="ts">
import { onMounted, onScopeDispose, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { vaultApi, type VaultManifestEntry } from '@/api/vault.api';
import { workspaceError } from '@/features/workspace/workspaceState';
import { downloadAuthorizedFile } from '@/utils/fileDownload';

const props = defineProps<{ projectId: string; commitSha: string }>();
const { t } = useI18n();
const entries = ref<VaultManifestEntry[]>([]);
const loading = ref(false);
const error = ref('');
const downloading = ref('');
let disposed = false;
onScopeDispose(() => { disposed = true; });

async function load() {
    if (!props.commitSha) return;
    loading.value = true;
    error.value = '';
    try {
        entries.value = (await vaultApi.getRevisionManifest(props.projectId, props.commitSha)).data;
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function download(entry: VaultManifestEntry) {
    if (downloading.value) return;
    downloading.value = entry.logicalPath;
    error.value = '';
    try {
        const grant = (await vaultApi.requestDownload(props.projectId, entry.vaultAssetId, entry.versionNumber)).data;
        if (disposed) return;
        await downloadAuthorizedFile({ ...grant, fileName: entry.logicalPath.split('/').pop()! });
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        downloading.value = '';
    }
}
onMounted(load);
</script>

<template>
    <section class="workspace-panel space-y-3">
        <h2 class="text-sm font-semibold">{{ t('workspace.repository.protectedAssets') }} <code>{{ commitSha.slice(0, 12) }}</code></h2>
        <p class="text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.repository.assetHistoryWarning') }}</p>
        <p v-if="error" role="alert">{{ error }} <button class="workspace-button" @click="load">{{ t('common.actions.refresh') }}</button></p>
        <p v-if="loading" role="status">…</p>
        <ul v-else-if="entries.length" class="divide-y divide-[var(--gf-border)]">
            <li v-for="entry in entries" :key="entry.logicalPath" class="flex flex-wrap items-center justify-between gap-3 py-2 text-xs">
                <code class="break-all">{{ entry.logicalPath }}</code>
                <button class="workspace-button text-xs" :disabled="!!downloading" @click="download(entry)">
                    {{ t('intelligence.vault.signedDownload') }} · v{{ entry.versionNumber }}
                </button>
            </li>
        </ul>
        <p v-else-if="!error" class="text-sm">{{ t('workspace.repository.noRevisionAssets') }}</p>
    </section>
</template>
