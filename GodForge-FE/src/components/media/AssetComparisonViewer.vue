<script setup lang="ts">
import { computed, ref, toRef, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { mediaApi, type MediaComparison } from '@/api/media.api';
import { useAuthorizedOriginalMedia } from '@/features/media/useMediaPreview';
import { formatLocaleBytes } from '@/i18n';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    projectId: string;
    baseCommitSha: string;
    headCommitSha: string;
    path: string;
    basePath?: string | null;
}>();

const { t } = useI18n();
const mode = ref<'side-by-side' | 'toggle' | 'overlay'>('side-by-side');
const activeToggleSide = ref<'base' | 'head'>('head');
const overlayOpacity = ref(50);
const pixelArt = ref(false);
const showCheckerboard = ref(true);

const comparison = ref<MediaComparison | null>(null);
const loadingMeta = ref(false);
const metaError = ref<string | null>(null);

const effectiveBasePath = computed(() => props.basePath || props.path);
const baseEnabled = computed(() => Boolean(comparison.value?.base.exists));
const headEnabled = computed(() => Boolean(comparison.value?.head.exists));

const baseMedia = useAuthorizedOriginalMedia(
    toRef(props, 'projectId'),
    toRef(props, 'baseCommitSha'),
    effectiveBasePath,
    baseEnabled,
);

const headMedia = useAuthorizedOriginalMedia(
    toRef(props, 'projectId'),
    toRef(props, 'headCommitSha'),
    toRef(props, 'path'),
    headEnabled,
);

let generation = 0;
async function loadComparison() {
    const gen = ++generation;
    comparison.value = null;
    metaError.value = null;
    if (!props.projectId || !props.baseCommitSha || !props.headCommitSha || !props.path) return;
    loadingMeta.value = true;
    try {
        const res = await mediaApi.compareRevisions(
            props.projectId,
            props.baseCommitSha,
            props.headCommitSha,
            props.path,
            props.basePath,
        );
        if (gen !== generation) return;
        comparison.value = res.data;
    } catch {
        if (gen !== generation) return;
        metaError.value = t('intelligence.media.compareFailed');
    } finally {
        if (gen === generation) loadingMeta.value = false;
    }
}

watch(
    () => [props.projectId, props.baseCommitSha, props.headCommitSha, props.path, props.basePath],
    () => { void loadComparison(); },
    { immediate: true },
);

const statusTone = computed<'neutral' | 'brand' | 'success' | 'warning' | 'danger'>(() => {
    switch (comparison.value?.status) {
        case 'added': return 'success';
        case 'removed': return 'danger';
        case 'modified': return 'warning';
        case 'renamed': return 'brand';
        default: return 'neutral';
    }
});

const statusLabel = computed(() => {
    const st = comparison.value?.status ?? 'unchanged';
    return t(`intelligence.media.compareStatus.${st}`);
});

function formatDelta(val: number | null, suffix = ''): string {
    if (val === null || val === 0) return `0${suffix}`;
    return `${val > 0 ? '+' : ''}${val}${suffix}`;
}

function formatByteDelta(val: number | null): string {
    if (val === null || val === 0) return '0 B';
    const prefix = val > 0 ? '+' : '-';
    return `${prefix}${formatLocaleBytes(Math.abs(val))}`;
}
</script>

<template>
    <div class="space-y-3">
        <div class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2">
            <div class="flex flex-wrap items-center gap-1.5">
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                    :class="mode === 'side-by-side' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                    @click="mode = 'side-by-side'"
                >
                    {{ t('intelligence.media.compareSideBySide') }}
                </button>
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                    :class="mode === 'toggle' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                    @click="mode = 'toggle'"
                >
                    {{ t('intelligence.media.compareToggle') }}
                </button>
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                    :class="mode === 'overlay' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                    @click="mode = 'overlay'"
                >
                    {{ t('intelligence.media.compareOverlay') }}
                </button>
            </div>
            <div class="flex flex-wrap items-center gap-2">
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2 py-1 text-xs"
                    :class="pixelArt ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                    @click="pixelArt = !pixelArt"
                >
                    <i class="bi bi-grid-3x3" aria-hidden="true" />
                    {{ t('intelligence.media.pixelPerfect') }}
                </button>
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2 py-1 text-xs"
                    :class="showCheckerboard ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                    @click="showCheckerboard = !showCheckerboard"
                >
                    <i class="bi bi-checkerboard bi-grid" aria-hidden="true" />
                    {{ t('intelligence.media.checkerboard') }}
                </button>
            </div>
        </div>

        <div v-if="loadingMeta" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-6 text-center text-xs text-[var(--gf-text-muted)]">
            {{ t('intelligence.media.loading') }}
        </div>
        <div v-else-if="metaError" class="rounded-lg border border-rose-500/40 bg-rose-500/10 p-3 text-xs text-rose-600 dark:text-rose-300">
            {{ metaError }}
        </div>
        <template v-else-if="comparison">
            <!-- Honest diff summary strip -->
            <div class="flex flex-wrap items-center gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2 text-xs">
                <GfBadge :tone="statusTone">{{ statusLabel }}</GfBadge>
                <GfBadge v-if="comparison.pixelsIdentical === true && comparison.contentHashChanged" tone="success">
                    <i class="bi bi-check-circle mr-1" aria-hidden="true" />
                    {{ t('intelligence.media.pixelsIdenticalReencoded') }}
                </GfBadge>
                <GfBadge v-else-if="comparison.pixelsIdentical === true" tone="neutral">
                    {{ t('intelligence.media.pixelsIdentical') }}
                </GfBadge>
                <GfBadge v-else-if="comparison.pixelsIdentical === false" tone="warning">
                    {{ t('intelligence.media.pixelsChanged') }}
                </GfBadge>
                <span v-if="comparison.dimensionsChanged" class="font-mono text-[11px] text-[var(--gf-text-secondary)]">
                    {{ t('intelligence.media.dimensionDelta') }}: {{ formatDelta(comparison.widthDelta, 'px') }} × {{ formatDelta(comparison.heightDelta, 'px') }}
                </span>
                <span v-if="comparison.fileSizeDeltaBytes !== null" class="font-mono text-[11px] text-[var(--gf-text-secondary)]">
                    {{ t('intelligence.media.sizeDelta') }}: {{ formatByteDelta(comparison.fileSizeDeltaBytes) }}
                </span>
            </div>

            <!-- Side by side -->
            <div v-if="mode === 'side-by-side'" class="grid gap-3 md:grid-cols-2">
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-2.5">
                    <div class="mb-2 flex items-center justify-between text-[11px]">
                        <span class="font-semibold text-[var(--gf-text)]">{{ t('intelligence.media.compareBase') }}</span>
                        <span class="font-mono text-[var(--gf-text-muted)]">{{ baseCommitSha.slice(0, 8) }}</span>
                    </div>
                    <div
                        class="flex h-64 items-center justify-center overflow-hidden rounded border border-[var(--gf-border)]"
                        :class="showCheckerboard ? 'gf-checkerboard' : 'bg-[var(--gf-canvas)]'"
                    >
                        <img
                            v-if="comparison.base.exists && baseMedia.objectUrl.value"
                            :src="baseMedia.objectUrl.value"
                            :alt="effectiveBasePath"
                            class="max-h-full max-w-full object-contain"
                            :style="pixelArt ? { imageRendering: 'pixelated' } : undefined"
                        />
                        <span v-else class="text-xs text-[var(--gf-text-muted)]">
                            {{
                                !comparison.base.exists
                                    ? t('intelligence.media.notInRevision')
                                    : baseMedia.state.value === 'loading' || baseMedia.state.value === 'idle'
                                        ? t('intelligence.media.loading')
                                        : baseMedia.state.value === 'quarantined'
                                            ? t('intelligence.media.stateQuarantined')
                                            : baseMedia.state.value === 'forbidden'
                                                ? t('intelligence.media.stateForbidden')
                                                : t('intelligence.media.stateUnavailable')
                            }}
                        </span>
                    </div>
                    <div v-if="comparison.base.exists" class="mt-2 flex flex-wrap gap-x-3 gap-y-1 font-mono text-[11px] text-[var(--gf-text-secondary)]">
                        <span v-if="comparison.base.width && comparison.base.height">{{ comparison.base.width }} × {{ comparison.base.height }}</span>
                        <span v-if="comparison.base.fileSizeBytes !== null">{{ formatLocaleBytes(comparison.base.fileSizeBytes) }}</span>
                        <span v-if="comparison.base.contentSha256">{{ comparison.base.contentSha256.slice(0, 10) }}</span>
                    </div>
                </div>

                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-2.5">
                    <div class="mb-2 flex items-center justify-between text-[11px]">
                        <span class="font-semibold text-[var(--gf-text)]">{{ t('intelligence.media.compareHead') }}</span>
                        <span class="font-mono text-[var(--gf-text-muted)]">{{ headCommitSha.slice(0, 8) }}</span>
                    </div>
                    <div
                        class="flex h-64 items-center justify-center overflow-hidden rounded border border-[var(--gf-border)]"
                        :class="showCheckerboard ? 'gf-checkerboard' : 'bg-[var(--gf-canvas)]'"
                    >
                        <img
                            v-if="comparison.head.exists && headMedia.objectUrl.value"
                            :src="headMedia.objectUrl.value"
                            :alt="path"
                            class="max-h-full max-w-full object-contain"
                            :style="pixelArt ? { imageRendering: 'pixelated' } : undefined"
                        />
                        <span v-else class="text-xs text-[var(--gf-text-muted)]">
                            {{
                                !comparison.head.exists
                                    ? t('intelligence.media.notInRevision')
                                    : headMedia.state.value === 'loading' || headMedia.state.value === 'idle'
                                        ? t('intelligence.media.loading')
                                        : headMedia.state.value === 'quarantined'
                                            ? t('intelligence.media.stateQuarantined')
                                            : headMedia.state.value === 'forbidden'
                                                ? t('intelligence.media.stateForbidden')
                                                : t('intelligence.media.stateUnavailable')
                            }}
                        </span>
                    </div>
                    <div v-if="comparison.head.exists" class="mt-2 flex flex-wrap gap-x-3 gap-y-1 font-mono text-[11px] text-[var(--gf-text-secondary)]">
                        <span v-if="comparison.head.width && comparison.head.height">{{ comparison.head.width }} × {{ comparison.head.height }}</span>
                        <span v-if="comparison.head.fileSizeBytes !== null">{{ formatLocaleBytes(comparison.head.fileSizeBytes) }}</span>
                        <span v-if="comparison.head.contentSha256">{{ comparison.head.contentSha256.slice(0, 10) }}</span>
                    </div>
                </div>
            </div>

            <!-- Before / After Toggle -->
            <div v-else-if="mode === 'toggle'" class="space-y-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                <div class="flex items-center justify-between">
                    <div class="flex items-center gap-1.5">
                        <button
                            type="button"
                            class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                            :class="activeToggleSide === 'base' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                            @click="activeToggleSide = 'base'"
                        >
                            {{ t('intelligence.media.compareBase') }} ({{ baseCommitSha.slice(0, 7) }})
                        </button>
                        <button
                            type="button"
                            class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                            :class="activeToggleSide === 'head' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                            @click="activeToggleSide = 'head'"
                        >
                            {{ t('intelligence.media.compareHead') }} ({{ headCommitSha.slice(0, 7) }})
                        </button>
                    </div>
                </div>
                <div
                    class="flex h-72 items-center justify-center overflow-hidden rounded border border-[var(--gf-border)]"
                    :class="showCheckerboard ? 'gf-checkerboard' : 'bg-[var(--gf-canvas)]'"
                >
                    <img
                        v-if="activeToggleSide === 'base' && comparison.base.exists && baseMedia.objectUrl.value"
                        :src="baseMedia.objectUrl.value"
                        :alt="effectiveBasePath"
                        class="max-h-full max-w-full object-contain"
                        :style="pixelArt ? { imageRendering: 'pixelated' } : undefined"
                    />
                    <img
                        v-else-if="activeToggleSide === 'head' && comparison.head.exists && headMedia.objectUrl.value"
                        :src="headMedia.objectUrl.value"
                        :alt="path"
                        class="max-h-full max-w-full object-contain"
                        :style="pixelArt ? { imageRendering: 'pixelated' } : undefined"
                    />
                    <span v-else class="text-xs text-[var(--gf-text-muted)]">
                        {{
                            (activeToggleSide === 'base' ? !comparison.base.exists : !comparison.head.exists)
                                ? t('intelligence.media.notInRevision')
                                : (activeToggleSide === 'base' ? baseMedia.state.value : headMedia.state.value) === 'loading' ||
                                    (activeToggleSide === 'base' ? baseMedia.state.value : headMedia.state.value) === 'idle'
                                    ? t('intelligence.media.loading')
                                    : (activeToggleSide === 'base' ? baseMedia.state.value : headMedia.state.value) === 'quarantined'
                                        ? t('intelligence.media.stateQuarantined')
                                        : (activeToggleSide === 'base' ? baseMedia.state.value : headMedia.state.value) === 'forbidden'
                                            ? t('intelligence.media.stateForbidden')
                                            : t('intelligence.media.stateUnavailable')
                        }}
                    </span>
                </div>
            </div>

            <!-- Overlay Blend -->
            <div v-else class="space-y-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                <div class="flex items-center gap-3 text-xs">
                    <span class="font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.media.compareBase') }}</span>
                    <input
                        v-model.number="overlayOpacity"
                        type="range"
                        min="0"
                        max="100"
                        class="flex-1 accent-[var(--gf-brand)]"
                        :aria-label="t('intelligence.media.overlayOpacity')"
                    />
                    <span class="font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.media.compareHead') }} ({{ overlayOpacity }}%)</span>
                </div>
                <div
                    class="relative flex h-72 items-center justify-center overflow-hidden rounded border border-[var(--gf-border)]"
                    :class="showCheckerboard ? 'gf-checkerboard' : 'bg-[var(--gf-canvas)]'"
                >
                    <img
                        v-if="comparison.base.exists && baseMedia.objectUrl.value"
                        :src="baseMedia.objectUrl.value"
                        :alt="effectiveBasePath"
                        class="absolute max-h-full max-w-full object-contain"
                        :style="pixelArt ? { imageRendering: 'pixelated' } : undefined"
                    />
                    <img
                        v-if="comparison.head.exists && headMedia.objectUrl.value"
                        :src="headMedia.objectUrl.value"
                        :alt="path"
                        class="absolute max-h-full max-w-full object-contain"
                        :style="{
                            opacity: overlayOpacity / 100,
                            imageRendering: pixelArt ? 'pixelated' : undefined,
                        }"
                    />
                </div>
            </div>
        </template>
    </div>
</template>
