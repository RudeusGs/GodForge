<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { isPreviewableMediaPath } from '@/api/media.api';
import AssetImageViewer, { type MediaRevisionOption } from './AssetImageViewer.vue';

const props = withDefaults(
    defineProps<{
        projectId: string;
        commitSha: string;
        path: string;
        canDownload?: boolean;
        compact?: boolean;
        revisions?: MediaRevisionOption[];
    }>(),
    {
        canDownload: true,
        compact: false,
        revisions: () => [],
    },
);

const { t } = useI18n();
const supported = computed(() => isPreviewableMediaPath(props.path));
</script>

<template>
    <AssetImageViewer
        v-if="supported"
        :project-id="projectId"
        :commit-sha="commitSha"
        :path="path"
        :can-download="canDownload"
        :compact="compact"
        :revisions="revisions"
    />
    <div
        v-else
        class="flex flex-col items-center justify-center gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-6 text-center"
    >
        <i class="bi bi-file-earmark-binary text-2xl text-[var(--gf-text-muted)]" aria-hidden="true" />
        <p class="font-mono text-xs font-semibold text-[var(--gf-text)]">{{ path }}</p>
        <p class="max-w-md text-xs text-[var(--gf-text-secondary)]">
            {{ t('intelligence.media.binaryNotPreviewable') }}
        </p>
    </div>
</template>
