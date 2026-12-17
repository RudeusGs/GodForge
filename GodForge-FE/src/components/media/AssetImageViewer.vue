<script setup lang="ts">
import { computed, onBeforeUnmount, ref, toRef, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    isPreviewableAudioPath,
    mediaApi,
    type MediaMetadata,
    type SpriteFrameRegion,
} from '@/api/media.api';
import { useAuthorizedOriginalMedia } from '@/features/media/useMediaPreview';
import { formatLocaleBytes } from '@/i18n';
import GfBadge from '@/components/ui/GfBadge.vue';
import AssetComparisonViewer from './AssetComparisonViewer.vue';

export interface MediaRevisionOption {
    commitSha: string;
    shortSha: string;
    branch?: string | null;
}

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

const activeTab = ref<'image' | 'sprite' | 'tileset' | 'compare'>('image');
const metadata = ref<MediaMetadata | null>(null);
const loadingMeta = ref(false);
const downloading = ref(false);

const zoomMode = ref<'fit' | 'custom'>('fit');
const zoomPercent = ref(100);
const showCheckerboard = ref(true);
const pixelArt = ref(false);
const isFullscreen = ref(false);

const panX = ref(0);
const panY = ref(0);
const dragging = ref(false);
let dragStartX = 0;
let dragStartY = 0;
let dragOrigX = 0;
let dragOrigY = 0;

// Revision comparison state
const compareBaseCommit = ref('');
const otherRevisions = computed(() => props.revisions.filter(r => r.commitSha !== props.commitSha));

// Sprite sheet & animation state
const selectedAnimIndex = ref<number>(-1); // -1 = grid slice mode, >=0 = Godot SpriteFrames animation
const gridCols = ref(4);
const gridRows = ref(1);
const animFps = ref(8);
const animLoop = ref(true);
const isPlaying = ref(false);
const currentFrameIndex = ref(0);
const spriteCanvasRef = ref<HTMLCanvasElement | null>(null);

// TileSet / Atlas state
const selectedAtlasIndex = ref(0);
const tileWidth = ref(16);
const tileHeight = ref(16);
const tileMarginX = ref(0);
const tileMarginY = ref(0);
const tileSepX = ref(0);
const tileSepY = ref(0);
const selectedTile = ref<{ col: number; row: number; x: number; y: number } | null>(null);
const tileCanvasRef = ref<HTMLCanvasElement | null>(null);

// Loaded HTMLImageElement for canvas rendering (sprite/tileset)
const loadedImage = ref<HTMLImageElement | null>(null);

const isAudio = computed(() =>
    metadata.value?.mediaKind === 'audio' || isPreviewableAudioPath(props.path),
);

const loadOriginalEnabled = computed(() => Boolean(props.projectId && props.commitSha && props.path));

const { objectUrl, state, reload } = useAuthorizedOriginalMedia(
    toRef(props, 'projectId'),
    toRef(props, 'commitSha'),
    toRef(props, 'path'),
    loadOriginalEnabled,
);

let metaGeneration = 0;
async function loadMetadata() {
    const gen = ++metaGeneration;
    metadata.value = null;
    if (!props.projectId || !props.commitSha || !props.path) return;
    loadingMeta.value = true;
    try {
        const res = await mediaApi.getMetadata(props.projectId, props.commitSha, props.path);
        if (gen !== metaGeneration) return;
        metadata.value = res.data;
        pixelArt.value = Boolean(res.data.godot?.isPixelArtSuggested);

        // Seed Sprite Sheet / Animation defaults from static Godot metadata
        const anims = res.data.godot?.animations ?? [];
        const hints = res.data.godot?.spriteSheetHints ?? [];
        if (anims.length > 0) {
            selectedAnimIndex.value = 0;
            animFps.value = Math.max(1, Math.round(anims[0]!.fps || 8));
            animLoop.value = anims[0]!.loop;
        } else {
            selectedAnimIndex.value = -1;
            if (hints.length > 0) {
                gridCols.value = Math.max(1, hints[0]!.hFrames || 1);
                gridRows.value = Math.max(1, hints[0]!.vFrames || 1);
            } else {
                gridCols.value = 4;
                gridRows.value = 1;
            }
        }

        // Seed TileSet Atlas defaults from static Godot metadata
        const atlases = res.data.godot?.tileSetAtlases ?? [];
        selectedAtlasIndex.value = 0;
        if (atlases.length > 0) {
            const first = atlases[0]!;
            tileWidth.value = Math.max(1, first.tileWidth);
            tileHeight.value = Math.max(1, first.tileHeight);
            tileMarginX.value = Math.max(0, first.marginX);
            tileMarginY.value = Math.max(0, first.marginY);
            tileSepX.value = Math.max(0, first.separationX);
            tileSepY.value = Math.max(0, first.separationY);
        } else {
            tileWidth.value = 16;
            tileHeight.value = 16;
            tileMarginX.value = 0;
            tileMarginY.value = 0;
            tileSepX.value = 0;
            tileSepY.value = 0;
        }
    } catch {
        // Metadata is supplementary; binary error state handles display
    } finally {
        if (gen === metaGeneration) loadingMeta.value = false;
    }
}

watch(
    () => [props.projectId, props.commitSha, props.path],
    () => {
        activeTab.value = 'image';
        zoomMode.value = 'fit';
        zoomPercent.value = 100;
        panX.value = 0;
        panY.value = 0;
        isPlaying.value = false;
        currentFrameIndex.value = 0;
        selectedTile.value = null;
        loadedImage.value = null;
        compareBaseCommit.value = otherRevisions.value[0]?.commitSha ?? '';
        void loadMetadata();
    },
    { immediate: true },
);

watch(otherRevisions, revs => {
    if (!compareBaseCommit.value && revs.length > 0) {
        compareBaseCommit.value = revs[0]!.commitSha;
    }
});

// Decode objectUrl into HTMLImageElement for Sprite Sheet and TileSet canvas views
watch(objectUrl, url => {
    loadedImage.value = null;
    if (!url || isAudio.value) return;
    const img = new Image();
    img.onload = () => {
        if (objectUrl.value === url) {
            loadedImage.value = img;
            drawSpriteFrame();
            drawTileAtlas();
        }
    };
    img.src = url;
});

const effectiveWidth = computed(() => metadata.value?.width ?? loadedImage.value?.naturalWidth ?? null);
const effectiveHeight = computed(() => metadata.value?.height ?? loadedImage.value?.naturalHeight ?? null);

const spriteFrames = computed<SpriteFrameRegion[]>(() => {
    const anims = metadata.value?.godot?.animations ?? [];
    if (selectedAnimIndex.value >= 0 && selectedAnimIndex.value < anims.length) {
        return anims[selectedAnimIndex.value]!.frames;
    }
    const imgW = effectiveWidth.value ?? 0;
    const imgH = effectiveHeight.value ?? 0;
    if (imgW <= 0 || imgH <= 0) return [];
    const cols = Math.max(1, Math.min(64, Math.floor(gridCols.value || 1)));
    const rows = Math.max(1, Math.min(64, Math.floor(gridRows.value || 1)));
    const fw = Math.floor(imgW / cols);
    const fh = Math.floor(imgH / rows);
    if (fw <= 0 || fh <= 0) return [];
    const frames: SpriteFrameRegion[] = [];
    for (let r = 0; r < rows; r++) {
        for (let c = 0; c < cols; c++) {
            frames.push({ x: c * fw, y: r * fh, width: fw, height: fh, duration: 1 });
        }
    }
    return frames;
});

function selectGodotAnimation(index: number) {
    selectedAnimIndex.value = index;
    currentFrameIndex.value = 0;
    const anims = metadata.value?.godot?.animations ?? [];
    if (index >= 0 && index < anims.length) {
        animFps.value = Math.max(1, Math.round(anims[index]!.fps || 8));
        animLoop.value = anims[index]!.loop;
    }
    drawSpriteFrame();
}

function drawSpriteFrame() {
    const canvas = spriteCanvasRef.value;
    const img = loadedImage.value;
    const frames = spriteFrames.value;
    if (!canvas || !img || frames.length === 0) return;

    const idx = Math.max(0, Math.min(currentFrameIndex.value, frames.length - 1));
    const frame = frames[idx]!;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    const displaySize = 240;
    canvas.width = displaySize;
    canvas.height = displaySize;
    ctx.clearRect(0, 0, displaySize, displaySize);
    ctx.imageSmoothingEnabled = !pixelArt.value;

    const scale = Math.min(displaySize / Math.max(1, frame.width), displaySize / Math.max(1, frame.height));
    const dw = Math.max(1, Math.round(frame.width * scale));
    const dh = Math.max(1, Math.round(frame.height * scale));
    const dx = Math.floor((displaySize - dw) / 2);
    const dy = Math.floor((displaySize - dh) / 2);

    ctx.drawImage(img, frame.x, frame.y, frame.width, frame.height, dx, dy, dw, dh);
}

let animTimer: ReturnType<typeof setInterval> | null = null;
function stopAnimTimer() {
    if (animTimer !== null) {
        clearInterval(animTimer);
        animTimer = null;
    }
}

watch([isPlaying, animFps, animLoop, spriteFrames], () => {
    stopAnimTimer();
    if (!isPlaying.value || spriteFrames.value.length <= 1) return;
    const intervalMs = Math.max(30, Math.round(1000 / Math.max(1, Math.min(60, animFps.value || 8))));
    animTimer = setInterval(() => {
        const count = spriteFrames.value.length;
        if (count <= 1) return;
        if (currentFrameIndex.value + 1 < count) {
            currentFrameIndex.value++;
        } else if (animLoop.value) {
            currentFrameIndex.value = 0;
        } else {
            isPlaying.value = false;
        }
    }, intervalMs);
});

watch([currentFrameIndex, spriteFrames, pixelArt, activeTab, spriteCanvasRef], () => {
    if (activeTab.value === 'sprite') {
        drawSpriteFrame();
    }
});

// TileSet / Atlas drawing
const knownTileCoordSet = computed(() => {
    const atlases = metadata.value?.godot?.tileSetAtlases ?? [];
    const current = atlases[selectedAtlasIndex.value];
    return new Set(current?.tileCoords ?? []);
});

function selectTileAtlas(index: number) {
    selectedAtlasIndex.value = index;
    const atlas = metadata.value?.godot?.tileSetAtlases?.[index];
    if (atlas) {
        tileWidth.value = Math.max(1, atlas.tileWidth);
        tileHeight.value = Math.max(1, atlas.tileHeight);
        tileMarginX.value = Math.max(0, atlas.marginX);
        tileMarginY.value = Math.max(0, atlas.marginY);
        tileSepX.value = Math.max(0, atlas.separationX);
        tileSepY.value = Math.max(0, atlas.separationY);
    }
    selectedTile.value = null;
    drawTileAtlas();
}

function drawTileAtlas() {
    const canvas = tileCanvasRef.value;
    const img = loadedImage.value;
    if (!canvas || !img) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    const maxW = 560;
    const maxH = 340;
    const scale = Math.min(maxW / img.naturalWidth, maxH / img.naturalHeight, 4);
    const dw = Math.max(1, Math.round(img.naturalWidth * scale));
    const dh = Math.max(1, Math.round(img.naturalHeight * scale));
    canvas.width = dw;
    canvas.height = dh;

    ctx.clearRect(0, 0, dw, dh);
    ctx.imageSmoothingEnabled = !pixelArt.value;
    ctx.drawImage(img, 0, 0, dw, dh);

    const tw = Math.max(1, Math.floor(tileWidth.value || 16));
    const th = Math.max(1, Math.floor(tileHeight.value || 16));
    const mx = Math.max(0, Math.floor(tileMarginX.value || 0));
    const my = Math.max(0, Math.floor(tileMarginY.value || 0));
    const sx = Math.max(0, Math.floor(tileSepX.value || 0));
    const sy = Math.max(0, Math.floor(tileSepY.value || 0));
    const stepX = tw + sx;
    const stepY = th + sy;

    const maxCols = Math.min(64, Math.floor((img.naturalWidth - mx + sx) / Math.max(1, stepX)));
    const maxRows = Math.min(64, Math.floor((img.naturalHeight - my + sy) / Math.max(1, stepY)));

    for (let r = 0; r < maxRows; r++) {
        for (let c = 0; c < maxCols; c++) {
            const px = (mx + c * stepX) * scale;
            const py = (my + r * stepY) * scale;
            const pw = tw * scale;
            const ph = th * scale;
            const isKnown = knownTileCoordSet.value.has(`${c}:${r}`);
            const isSel = selectedTile.value?.col === c && selectedTile.value?.row === r;

            if (isSel) {
                ctx.fillStyle = 'rgba(59, 130, 246, 0.28)';
                ctx.fillRect(px, py, pw, ph);
                ctx.strokeStyle = '#3b82f6';
                ctx.lineWidth = 2;
                ctx.strokeRect(px, py, pw, ph);
            } else if (isKnown) {
                ctx.strokeStyle = 'rgba(16, 185, 129, 0.85)';
                ctx.lineWidth = 1.5;
                ctx.strokeRect(px, py, pw, ph);
            } else {
                ctx.strokeStyle = 'rgba(148, 163, 184, 0.45)';
                ctx.lineWidth = 1;
                ctx.strokeRect(px, py, pw, ph);
            }
        }
    }
}

function onTileCanvasClick(event: MouseEvent) {
    const canvas = tileCanvasRef.value;
    const img = loadedImage.value;
    if (!canvas || !img) return;
    const rect = canvas.getBoundingClientRect();
    const imgX = ((event.clientX - rect.left) / rect.width) * img.naturalWidth;
    const imgY = ((event.clientY - rect.top) / rect.height) * img.naturalHeight;

    const tw = Math.max(1, Math.floor(tileWidth.value || 16));
    const th = Math.max(1, Math.floor(tileHeight.value || 16));
    const mx = Math.max(0, Math.floor(tileMarginX.value || 0));
    const my = Math.max(0, Math.floor(tileMarginY.value || 0));
    const sx = Math.max(0, Math.floor(tileSepX.value || 0));
    const sy = Math.max(0, Math.floor(tileSepY.value || 0));

    const col = Math.floor((imgX - mx) / Math.max(1, tw + sx));
    const row = Math.floor((imgY - my) / Math.max(1, th + sy));
    if (col >= 0 && row >= 0) {
        selectedTile.value = { col, row, x: mx + col * (tw + sx), y: my + row * (th + sy) };
        drawTileAtlas();
    }
}

watch([tileWidth, tileHeight, tileMarginX, tileMarginY, tileSepX, tileSepY, pixelArt, activeTab, tileCanvasRef], () => {
    if (activeTab.value === 'tileset') {
        drawTileAtlas();
    }
});

// Zoom & Pan helpers
function zoomIn() {
    zoomMode.value = 'custom';
    zoomPercent.value = Math.min(800, zoomPercent.value < 100 ? zoomPercent.value + 25 : zoomPercent.value + 50);
}

function zoomOut() {
    zoomMode.value = 'custom';
    zoomPercent.value = Math.max(25, zoomPercent.value <= 100 ? zoomPercent.value - 25 : zoomPercent.value - 50);
}

function setFit() {
    zoomMode.value = 'fit';
    zoomPercent.value = 100;
    panX.value = 0;
    panY.value = 0;
}

function setActualSize() {
    zoomMode.value = 'custom';
    zoomPercent.value = 100;
    panX.value = 0;
    panY.value = 0;
}

function onPointerDown(e: PointerEvent) {
    if (zoomMode.value === 'fit') return;
    dragging.value = true;
    dragStartX = e.clientX;
    dragStartY = e.clientY;
    dragOrigX = panX.value;
    dragOrigY = panY.value;
}

function onPointerMove(e: PointerEvent) {
    if (!dragging.value) return;
    panX.value = dragOrigX + (e.clientX - dragStartX);
    panY.value = dragOrigY + (e.clientY - dragStartY);
}

function onPointerUp() {
    dragging.value = false;
}

async function handleDownload() {
    if (downloading.value) return;
    downloading.value = true;
    try {
        await mediaApi.downloadOriginal(props.projectId, props.commitSha, props.path, metadata.value?.fileName);
    } finally {
        downloading.value = false;
    }
}

const imageStyle = computed(() => {
    const base: Record<string, string> = {};
    if (pixelArt.value) {
        base.imageRendering = 'pixelated';
    }
    if (zoomMode.value === 'custom') {
        base.transform = `translate(${panX.value}px, ${panY.value}px) scale(${zoomPercent.value / 100})`;
        base.transformOrigin = 'center center';
    }
    return base;
});

const importEntries = computed(() => Object.entries(metadata.value?.godot?.importInfo?.params ?? {}));

const errorBannerInfo = computed(() => {
    switch (state.value) {
        case 'forbidden':
            return { icon: 'bi-shield-lock', title: t('intelligence.media.stateForbidden'), desc: t('intelligence.media.stateForbiddenDesc') };
        case 'quarantined':
            return { icon: 'bi-exclamation-octagon', title: t('intelligence.media.stateQuarantined'), desc: t('intelligence.media.stateQuarantinedDesc') };
        case 'unsupported':
            return { icon: 'bi-file-earmark-x', title: t('intelligence.media.stateUnsupported'), desc: t('intelligence.media.stateUnsupportedDesc') };
        case 'unavailable':
            return { icon: 'bi-cloud-slash', title: t('intelligence.media.stateUnavailable'), desc: t('intelligence.media.stateUnavailableDesc') };
        default:
            return { icon: 'bi-exclamation-triangle', title: t('intelligence.media.stateError'), desc: t('intelligence.media.stateErrorDesc') };
    }
});

onBeforeUnmount(() => {
    stopAnimTimer();
});
</script>

<template>
    <div
        class="flex flex-col overflow-hidden rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]"
        :class="isFullscreen ? 'fixed inset-4 z-50 shadow-2xl' : ''"
    >
        <!-- Top mode + action toolbar -->
        <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2">
            <!-- Sub-view tabs for images -->
            <div class="flex flex-wrap items-center gap-1">
                <template v-if="!isAudio">
                    <button
                        type="button"
                        class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                        :class="activeTab === 'image' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        @click="activeTab = 'image'"
                    >
                        <i class="bi bi-image" aria-hidden="true" />
                        {{ t('intelligence.media.tabImage') }}
                    </button>
                    <button
                        v-if="!compact"
                        type="button"
                        class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                        :class="activeTab === 'sprite' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        @click="activeTab = 'sprite'"
                    >
                        <i class="bi bi-film" aria-hidden="true" />
                        {{ t('intelligence.media.tabSprite') }}
                        <span v-if="metadata?.godot?.animations?.length" class="ml-0.5 rounded bg-[var(--gf-brand)]/15 px-1 text-[10px]">
                            {{ metadata.godot.animations.length }}
                        </span>
                    </button>
                    <button
                        v-if="!compact"
                        type="button"
                        class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                        :class="activeTab === 'tileset' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        @click="activeTab = 'tileset'"
                    >
                        <i class="bi bi-grid-3x3" aria-hidden="true" />
                        {{ t('intelligence.media.tabTileset') }}
                    </button>
                    <button
                        v-if="otherRevisions.length > 0"
                        type="button"
                        class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                        :class="activeTab === 'compare' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        @click="activeTab = 'compare'"
                    >
                        <i class="bi bi-layout-split" aria-hidden="true" />
                        {{ t('intelligence.media.tabCompare') }}
                    </button>
                </template>
                <span v-else class="flex items-center gap-1.5 text-xs font-semibold text-[var(--gf-text)]">
                    <i class="bi bi-volume-up text-[var(--gf-node-audio)]" aria-hidden="true" />
                    {{ t('intelligence.media.audioPreview') }}
                </span>
            </div>

            <!-- Viewer controls -->
            <div class="flex flex-wrap items-center gap-1">
                <template v-if="!isAudio && activeTab === 'image'">
                    <button type="button" class="workspace-button min-h-7 px-2 py-1 text-xs" :title="t('intelligence.graph.zoomOut')" @click="zoomOut">
                        <i class="bi bi-zoom-out" aria-hidden="true" />
                    </button>
                    <span class="min-w-[3rem] text-center font-mono text-[11px] text-[var(--gf-text-secondary)]">
                        {{ zoomMode === 'fit' ? t('intelligence.media.zoomFit') : `${zoomPercent}%` }}
                    </span>
                    <button type="button" class="workspace-button min-h-7 px-2 py-1 text-xs" :title="t('intelligence.graph.zoomIn')" @click="zoomIn">
                        <i class="bi bi-zoom-in" aria-hidden="true" />
                    </button>
                    <button
                        type="button"
                        class="workspace-button min-h-7 px-2 py-1 text-xs"
                        :class="zoomMode === 'fit' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        @click="setFit"
                    >
                        {{ t('intelligence.media.zoomFit') }}
                    </button>
                    <button
                        type="button"
                        class="workspace-button min-h-7 px-2 py-1 text-xs"
                        :class="zoomMode === 'custom' && zoomPercent === 100 ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        @click="setActualSize"
                    >
                        100%
                    </button>
                    <button
                        type="button"
                        class="workspace-button min-h-7 px-2 py-1 text-xs"
                        :class="pixelArt ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        :title="t('intelligence.media.pixelPerfect')"
                        @click="pixelArt = !pixelArt"
                    >
                        <i class="bi bi-grid-3x3" aria-hidden="true" />
                    </button>
                    <button
                        type="button"
                        class="workspace-button min-h-7 px-2 py-1 text-xs"
                        :class="showCheckerboard ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                        :title="t('intelligence.media.checkerboard')"
                        @click="showCheckerboard = !showCheckerboard"
                    >
                        <i class="bi bi-grid" aria-hidden="true" />
                    </button>
                    <button
                        v-if="!compact"
                        type="button"
                        class="workspace-button min-h-7 px-2 py-1 text-xs"
                        :title="isFullscreen ? t('intelligence.media.exitFullscreen') : t('intelligence.media.fullscreen')"
                        @click="isFullscreen = !isFullscreen"
                    >
                        <i class="bi" :class="isFullscreen ? 'bi-fullscreen-exit' : 'bi-fullscreen'" aria-hidden="true" />
                    </button>
                </template>
                <button
                    v-if="canDownload && state === 'ready'"
                    type="button"
                    class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                    :disabled="downloading"
                    @click="handleDownload"
                >
                    <i class="bi bi-download" aria-hidden="true" />
                    {{ t('intelligence.media.downloadOriginal') }}
                </button>
            </div>
        </div>

        <!-- Main content area -->
        <div class="relative flex-1 overflow-auto">
            <!-- Loading -->
            <div v-if="state === 'loading' || state === 'idle'" class="flex min-h-[200px] items-center justify-center p-6 text-xs text-[var(--gf-text-muted)]">
                <i class="bi bi-arrow-repeat mr-2 animate-spin" aria-hidden="true" />
                {{ t('intelligence.media.loading') }}
            </div>

            <!-- Error / Forbidden / Quarantined / Unsupported -->
            <div v-else-if="state !== 'ready'" class="flex min-h-[200px] flex-col items-center justify-center gap-2 p-6 text-center">
                <i class="bi text-2xl text-[var(--gf-text-muted)]" :class="errorBannerInfo.icon" aria-hidden="true" />
                <p class="text-sm font-semibold text-[var(--gf-text)]">{{ errorBannerInfo.title }}</p>
                <p class="max-w-md text-xs text-[var(--gf-text-secondary)]">{{ errorBannerInfo.desc }}</p>
                <button
                    v-if="state === 'error' || state === 'unavailable'"
                    type="button"
                    class="workspace-button mt-1 min-h-7 px-3 py-1 text-xs"
                    @click="reload"
                >
                    {{ t('intelligence.media.retry') }}
                </button>
            </div>

            <!-- Audio Player -->
            <div v-else-if="isAudio && objectUrl" class="flex flex-col items-center justify-center gap-4 p-6">
                <div class="flex h-16 w-16 items-center justify-center rounded-full border border-[var(--gf-border)] bg-[var(--gf-canvas)]">
                    <i class="bi bi-music-note-beamed text-2xl text-[var(--gf-node-audio)]" aria-hidden="true" />
                </div>
                <p class="font-mono text-xs text-[var(--gf-text)]">{{ path }}</p>
                <audio controls :src="objectUrl" class="w-full max-w-md" preload="metadata" />
            </div>

            <!-- Interactive Image Canvas -->
            <div
                v-else-if="activeTab === 'image' && objectUrl"
                class="flex items-center justify-center overflow-hidden p-4 select-none"
                :class="[
                    showCheckerboard ? 'gf-checkerboard' : 'bg-[var(--gf-canvas)]',
                    isFullscreen ? 'h-[calc(100vh-11rem)]' : compact ? 'h-56' : 'min-h-[320px] max-h-[540px]',
                    zoomMode === 'custom' ? (dragging ? 'cursor-grabbing' : 'cursor-grab') : '',
                ]"
                @pointerdown="onPointerDown"
                @pointermove="onPointerMove"
                @pointerup="onPointerUp"
                @pointerleave="onPointerUp"
            >
                <img
                    :src="objectUrl"
                    :alt="path"
                    :class="zoomMode === 'fit' ? 'max-h-full max-w-full object-contain' : 'max-w-none'"
                    :style="imageStyle"
                    draggable="false"
                />
            </div>

            <!-- Sprite Sheet & Animation Inspector -->
            <div v-else-if="activeTab === 'sprite'" class="space-y-3 p-4">
                <div class="flex flex-wrap items-center gap-2 text-xs">
                    <label class="text-[var(--gf-text-secondary)]">{{ t('intelligence.media.spriteSource') }}:</label>
                    <select
                        :value="selectedAnimIndex"
                        class="workspace-input mt-0 h-8 w-52 py-1 text-xs"
                        @change="selectGodotAnimation(Number(($event.target as HTMLSelectElement).value))"
                    >
                        <option :value="-1">{{ t('intelligence.media.spriteGridManual') }}</option>
                        <option v-for="(anim, idx) in metadata?.godot?.animations ?? []" :key="`${anim.name}-${idx}`" :value="idx">
                            {{ anim.name }} ({{ anim.frames.length }}f · {{ anim.fps }}fps)
                        </option>
                    </select>
                    <template v-if="selectedAnimIndex === -1">
                        <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                            {{ t('intelligence.media.cols') }}
                            <input v-model.number="gridCols" type="number" min="1" max="64" class="workspace-input mt-0 h-8 w-16 py-1 font-mono text-xs" />
                        </label>
                        <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                            {{ t('intelligence.media.rows') }}
                            <input v-model.number="gridRows" type="number" min="1" max="64" class="workspace-input mt-0 h-8 w-16 py-1 font-mono text-xs" />
                        </label>
                    </template>
                    <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                        FPS
                        <input v-model.number="animFps" type="number" min="1" max="60" class="workspace-input mt-0 h-8 w-16 py-1 font-mono text-xs" />
                    </label>
                    <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                        <input v-model="animLoop" type="checkbox" />
                        {{ t('intelligence.media.loop') }}
                    </label>
                </div>

                <div class="flex flex-col items-center gap-3 sm:flex-row sm:items-start">
                    <div class="gf-checkerboard flex h-[256px] w-[256px] shrink-0 items-center justify-center rounded-lg border border-[var(--gf-border)] p-2">
                        <canvas ref="spriteCanvasRef" class="h-[240px] w-[240px]" />
                    </div>
                    <div class="flex-1 space-y-3">
                        <div class="flex flex-wrap items-center gap-1.5">
                            <button
                                type="button"
                                class="workspace-button min-h-8 px-3 text-xs"
                                :disabled="spriteFrames.length <= 1"
                                @click="isPlaying = !isPlaying"
                            >
                                <i class="bi" :class="isPlaying ? 'bi-pause-fill' : 'bi-play-fill'" aria-hidden="true" />
                                {{ isPlaying ? t('intelligence.media.pause') : t('intelligence.media.play') }}
                            </button>
                            <button
                                type="button"
                                class="workspace-button min-h-8 px-2.5 text-xs"
                                :disabled="spriteFrames.length <= 1"
                                @click="currentFrameIndex = (currentFrameIndex - 1 + spriteFrames.length) % spriteFrames.length"
                            >
                                <i class="bi bi-skip-backward-fill" aria-hidden="true" />
                            </button>
                            <button
                                type="button"
                                class="workspace-button min-h-8 px-2.5 text-xs"
                                :disabled="spriteFrames.length <= 1"
                                @click="currentFrameIndex = (currentFrameIndex + 1) % spriteFrames.length"
                            >
                                <i class="bi bi-skip-forward-fill" aria-hidden="true" />
                            </button>
                            <span class="font-mono text-xs text-[var(--gf-text-secondary)]">
                                {{ t('intelligence.media.frameCounter', { current: spriteFrames.length ? currentFrameIndex + 1 : 0, total: spriteFrames.length }) }}
                            </span>
                        </div>
                        <p v-if="spriteFrames[currentFrameIndex]" class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                            Rect2({{ spriteFrames[currentFrameIndex]!.x }}, {{ spriteFrames[currentFrameIndex]!.y }}, {{ spriteFrames[currentFrameIndex]!.width }}, {{ spriteFrames[currentFrameIndex]!.height }})
                        </p>
                        <p class="text-xs text-[var(--gf-text-secondary)]">
                            {{ t('intelligence.media.godotStaticNote') }}
                        </p>
                    </div>
                </div>
            </div>

            <!-- TileSet / Atlas & .import Inspector -->
            <div v-else-if="activeTab === 'tileset'" class="space-y-3 p-4">
                <div class="flex flex-wrap items-center gap-2 text-xs">
                    <select
                        v-if="(metadata?.godot?.tileSetAtlases?.length ?? 0) > 1"
                        :value="selectedAtlasIndex"
                        class="workspace-input mt-0 h-8 w-56 py-1 text-xs"
                        @change="selectTileAtlas(Number(($event.target as HTMLSelectElement).value))"
                    >
                        <option v-for="(atlas, idx) in metadata?.godot?.tileSetAtlases ?? []" :key="atlas.sourceResourcePath + idx" :value="idx">
                            {{ atlas.sourceResourcePath }} ({{ atlas.tileWidth }}×{{ atlas.tileHeight }})
                        </option>
                    </select>
                    <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                        W
                        <input v-model.number="tileWidth" type="number" min="1" max="512" class="workspace-input mt-0 h-8 w-16 py-1 font-mono text-xs" />
                    </label>
                    <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                        H
                        <input v-model.number="tileHeight" type="number" min="1" max="512" class="workspace-input mt-0 h-8 w-16 py-1 font-mono text-xs" />
                    </label>
                    <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                        {{ t('intelligence.media.margin') }}
                        <input v-model.number="tileMarginX" type="number" min="0" max="128" class="workspace-input mt-0 h-8 w-14 py-1 font-mono text-xs" />
                        <input v-model.number="tileMarginY" type="number" min="0" max="128" class="workspace-input mt-0 h-8 w-14 py-1 font-mono text-xs" />
                    </label>
                    <label class="flex items-center gap-1 text-[var(--gf-text-secondary)]">
                        {{ t('intelligence.media.separation') }}
                        <input v-model.number="tileSepX" type="number" min="0" max="128" class="workspace-input mt-0 h-8 w-14 py-1 font-mono text-xs" />
                        <input v-model.number="tileSepY" type="number" min="0" max="128" class="workspace-input mt-0 h-8 w-14 py-1 font-mono text-xs" />
                    </label>
                </div>

                <div class="gf-checkerboard flex max-h-[380px] items-center justify-center overflow-auto rounded-lg border border-[var(--gf-border)] p-3">
                    <canvas ref="tileCanvasRef" class="cursor-crosshair" @click="onTileCanvasClick" />
                </div>

                <div v-if="selectedTile" class="rounded-md border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)]/30 px-3 py-2 font-mono text-xs text-[var(--gf-text)]">
                    {{ t('intelligence.media.selectedTile', { col: selectedTile.col, row: selectedTile.row }) }} —
                    Rect2({{ selectedTile.x }}, {{ selectedTile.y }}, {{ tileWidth }}, {{ tileHeight }})
                </div>

                <!-- Godot .import metadata table -->
                <div v-if="metadata?.godot?.importInfo" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="mb-2 flex flex-wrap items-center justify-between gap-2 text-xs">
                        <span class="font-semibold text-[var(--gf-text)]">.import · {{ metadata.godot.importInfo.importer || 'texture' }}</span>
                        <span v-if="metadata.godot.importInfo.uid" class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ metadata.godot.importInfo.uid }}</span>
                    </div>
                    <div v-if="importEntries.length" class="grid gap-1 sm:grid-cols-2">
                        <div v-for="[k, v] in importEntries.slice(0, 12)" :key="k" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-surface)] px-2 py-1 font-mono text-[11px]">
                            <span class="truncate text-[var(--gf-text-secondary)]">{{ k }}</span>
                            <span class="truncate font-semibold text-[var(--gf-text)]">{{ v }}</span>
                        </div>
                    </div>
                </div>
            </div>

            <!-- Revision Comparison -->
            <div v-else-if="activeTab === 'compare'" class="space-y-3 p-4">
                <div class="flex flex-wrap items-center gap-2 text-xs">
                    <label class="font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.media.compareBase') }}:</label>
                    <select v-model="compareBaseCommit" class="workspace-input mt-0 h-8 w-56 py-1 font-mono text-xs">
                        <option v-for="r in otherRevisions" :key="r.commitSha" :value="r.commitSha">
                            {{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}
                        </option>
                    </select>
                    <span class="text-[var(--gf-text-muted)]">→</span>
                    <span class="font-mono text-[var(--gf-text)]">{{ t('intelligence.media.compareHead') }}: {{ commitSha.slice(0, 8) }}</span>
                </div>
                <AssetComparisonViewer
                    v-if="compareBaseCommit"
                    :project-id="projectId"
                    :base-commit-sha="compareBaseCommit"
                    :head-commit-sha="commitSha"
                    :path="path"
                />
            </div>
        </div>

        <!-- Metadata footer strip -->
        <div
            v-if="metadata || effectiveWidth"
            class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-1.5 text-[11px] text-[var(--gf-text-secondary)]"
        >
            <div class="flex flex-wrap items-center gap-2 font-mono">
                <span v-if="effectiveWidth && effectiveHeight">{{ effectiveWidth }} × {{ effectiveHeight }} px</span>
                <span v-if="metadata">{{ formatLocaleBytes(metadata.fileSizeBytes) }}</span>
                <span v-if="metadata?.verifiedMimeType">{{ metadata.verifiedMimeType }}</span>
                <span v-if="metadata?.contentSha256" class="text-[var(--gf-text-muted)]">SHA-256 {{ metadata.contentSha256.slice(0, 10) }}</span>
            </div>
            <div class="flex flex-wrap items-center gap-1.5">
                <GfBadge v-if="metadata?.source === 'vault'" tone="brand">
                    {{ t('intelligence.media.sourceVault', { version: metadata.vaultVersionNumber ?? 1 }) }}
                </GfBadge>
                <GfBadge v-else-if="metadata?.source === 'git'" tone="neutral">
                    {{ t('intelligence.media.sourceGit') }}
                </GfBadge>
                <GfBadge v-if="metadata?.hasAlpha" tone="neutral">Alpha</GfBadge>
                <span v-if="loadingMeta" class="text-[10px] text-[var(--gf-text-muted)]">…</span>
            </div>
        </div>
    </div>
</template>
