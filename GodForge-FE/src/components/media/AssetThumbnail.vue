<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, toRef } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    isPreviewableAudioPath,
    isPreviewableImagePath,
    type MediaThumbnailSize,
} from '@/api/media.api';
import { useAuthorizedThumbnail } from '@/features/media/useMediaPreview';

const props = withDefaults(
    defineProps<{
        projectId: string;
        commitSha: string;
        path: string;
        size?: MediaThumbnailSize;
        pixelArt?: boolean;
        assetType?: string;
        eager?: boolean;
        alt?: string;
        checkerboard?: boolean;
        roundedClass?: string;
    }>(),
    {
        size: 256,
        pixelArt: false,
        assetType: '',
        eager: false,
        alt: '',
        checkerboard: true,
        roundedClass: 'rounded-md',
    },
);

const { t } = useI18n();
const containerRef = ref<HTMLElement | null>(null);
const isVisible = ref(props.eager);
let observer: IntersectionObserver | null = null;

const canPreviewImage = computed(() => isPreviewableImagePath(props.path));
const isAudio = computed(() => isPreviewableAudioPath(props.path));
const loadEnabled = computed(() => isVisible.value && canPreviewImage.value);

const { objectUrl, state } = useAuthorizedThumbnail(
    toRef(props, 'projectId'),
    toRef(props, 'commitSha'),
    toRef(props, 'path'),
    toRef(props, 'size'),
    toRef(props, 'pixelArt'),
    loadEnabled,
);

const fallbackIcon = computed(() => {
    if (state.value === 'forbidden') return 'bi-shield-lock text-amber-500';
    if (state.value === 'quarantined') return 'bi-exclamation-octagon text-rose-500';
    if (isAudio.value || props.assetType.toLowerCase().includes('audio')) return 'bi-volume-up text-[var(--gf-node-audio)]';
    const lower = props.assetType.toLowerCase();
    if (lower.includes('shader')) return 'bi-stars text-[var(--gf-node-shader)]';
    if (lower.includes('model')) return 'bi-box text-[var(--gf-node-resource)]';
    if (lower.includes('font')) return 'bi-fonts text-[var(--gf-brand)]';
    if (canPreviewImage.value) return 'bi-image text-[var(--gf-text-muted)]';
    return 'bi-file-earmark text-[var(--gf-text-muted)]';
});

const fallbackLabel = computed(() => {
    if (state.value === 'forbidden') return t('intelligence.media.stateForbidden');
    if (state.value === 'quarantined') return t('intelligence.media.stateQuarantined');
    if (state.value === 'unsupported') return t('intelligence.media.stateUnsupported');
    if (state.value === 'unavailable') return t('intelligence.media.stateUnavailable');
    if (state.value === 'error') return t('intelligence.media.stateError');
    if (isAudio.value) return t('intelligence.assets.audio');
    return '';
});

onMounted(() => {
    if (props.eager || typeof IntersectionObserver === 'undefined') {
        isVisible.value = true;
        return;
    }
    observer = new IntersectionObserver(
        entries => {
            if (entries.some(e => e.isIntersecting)) {
                isVisible.value = true;
                observer?.disconnect();
                observer = null;
            }
        },
        { rootMargin: '120px' },
    );
    if (containerRef.value) {
        observer.observe(containerRef.value);
    }
});

onBeforeUnmount(() => {
    observer?.disconnect();
    observer = null;
});
</script>

<template>
    <div
        ref="containerRef"
        class="relative flex h-full w-full items-center justify-center overflow-hidden border border-[var(--gf-border)]"
        :class="[roundedClass, checkerboard ? 'gf-checkerboard' : 'bg-[var(--gf-canvas)]']"
    >
        <img
            v-if="state === 'ready' && objectUrl"
            :src="objectUrl"
            :alt="alt || path"
            class="max-h-full max-w-full object-contain select-none"
            :style="pixelArt ? { imageRendering: 'pixelated' } : undefined"
            loading="lazy"
            draggable="false"
        />
        <div
            v-else-if="canPreviewImage && (state === 'loading' || state === 'idle')"
            class="h-full w-full animate-pulse bg-[var(--gf-surface-hover)]/60"
            :aria-label="t('intelligence.media.loading')"
        />
        <div v-else class="flex flex-col items-center justify-center gap-1 px-2 text-center">
            <i class="bi text-lg" :class="fallbackIcon" aria-hidden="true" />
            <span v-if="fallbackLabel && size >= 128" class="line-clamp-2 text-[10px] font-medium text-[var(--gf-text-muted)]">
                {{ fallbackLabel }}
            </span>
        </div>
    </div>
</template>
