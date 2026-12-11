import { onBeforeUnmount, ref, watch, type Ref } from 'vue';
import axios from 'axios';
import {
    mediaApi,
    type MediaBlobResponse,
    type MediaThumbnailSize,
} from '@/api/media.api';
import { normalizeRepoPath } from '@/utils/codeTokenizer';

export type MediaLoadState =
    | 'idle'
    | 'loading'
    | 'ready'
    | 'forbidden'
    | 'quarantined'
    | 'unsupported'
    | 'unavailable'
    | 'error';

interface ThumbnailCacheEntry {
    url: string;
    width: number | null;
    height: number | null;
    source: string | null;
}

const MAX_CACHE_ENTRIES = 120;
const MAX_CONCURRENT_THUMBNAILS = 6;

const thumbnailCache = new Map<string, ThumbnailCacheEntry>();
let activeRequests = 0;
const waitQueue: (() => void)[] = [];

function acquireSlot(): Promise<void> {
    if (activeRequests < MAX_CONCURRENT_THUMBNAILS) {
        activeRequests++;
        return Promise.resolve();
    }
    return new Promise(resolve => {
        waitQueue.push(() => {
            activeRequests++;
            resolve();
        });
    });
}

function releaseSlot() {
    activeRequests = Math.max(0, activeRequests - 1);
    const next = waitQueue.shift();
    if (next) next();
}

function touchCache(key: string, entry: ThumbnailCacheEntry) {
    if (thumbnailCache.has(key)) {
        thumbnailCache.delete(key);
    } else if (thumbnailCache.size >= MAX_CACHE_ENTRIES) {
        const oldestKey = thumbnailCache.keys().next().value;
        if (oldestKey !== undefined) {
            const oldest = thumbnailCache.get(oldestKey);
            if (oldest?.url.startsWith('blob:')) URL.revokeObjectURL(oldest.url);
            thumbnailCache.delete(oldestKey);
        }
    }
    thumbnailCache.set(key, entry);
}

/**
 * Revokes all cached thumbnail Object URLs (call on logout or workspace teardown).
 */
export function clearMediaPreviewCache(): void {
    for (const entry of thumbnailCache.values()) {
        if (entry.url.startsWith('blob:')) URL.revokeObjectURL(entry.url);
    }
    thumbnailCache.clear();
}

export function classifyMediaError(cause: unknown): MediaLoadState {
    if (!axios.isAxiosError(cause)) return 'error';
    const status = cause.response?.status;
    const code = (cause.response?.data as { error?: { code?: string } } | undefined)?.error?.code ?? '';
    if (code === 'ASSET_QUARANTINED') return 'quarantined';
    if (code === 'MEDIA_PREVIEW_UNSUPPORTED' || code === 'MEDIA_INVALID_IMAGE' || code === 'MEDIA_IMAGE_TOO_LARGE' || code === 'MEDIA_FILE_TOO_LARGE') {
        return 'unsupported';
    }
    if (status === 403 || code === 'ASSET_ACCESS_DENIED') return 'forbidden';
    if (status === 404 || code === 'MEDIA_NOT_FOUND' || code === 'REPOSITORY_SYNC_REQUIRED') return 'unavailable';
    if (status === 409) return 'unavailable';
    return 'error';
}

/**
 * Loads an authorized thumbnail with bounded client concurrency, LRU Object URL caching,
 * AbortController cancellation, and stale-response protection.
 */
export function useAuthorizedThumbnail(
    projectId: Ref<string>,
    commitSha: Ref<string>,
    path: Ref<string>,
    size: Ref<MediaThumbnailSize>,
    pixelArt: Ref<boolean>,
    enabled: Ref<boolean>,
) {
    const objectUrl = ref<string | null>(null);
    const state = ref<MediaLoadState>('idle');
    const width = ref<number | null>(null);
    const height = ref<number | null>(null);
    const source = ref<string | null>(null);

    let generation = 0;
    let controller: AbortController | null = null;

    async function load() {
        const pid = projectId.value;
        const sha = commitSha.value;
        const cleanPath = normalizeRepoPath(path.value);

        if (!enabled.value || !pid || !sha || !cleanPath) {
            state.value = 'idle';
            objectUrl.value = null;
            return;
        }

        const cacheKey = `${pid}:${sha}:${cleanPath}:${size.value}:${pixelArt.value ? 'nn' : 'sm'}`;
        const cached = thumbnailCache.get(cacheKey);
        if (cached) {
            touchCache(cacheKey, cached);
            objectUrl.value = cached.url;
            width.value = cached.width;
            height.value = cached.height;
            source.value = cached.source;
            state.value = 'ready';
            return;
        }

        controller?.abort();
        controller = new AbortController();
        const myGen = ++generation;
        state.value = 'loading';

        await acquireSlot();
        try {
            if (myGen !== generation || controller.signal.aborted) return;
            const res = await mediaApi.fetchThumbnailBlob(pid, sha, cleanPath, size.value, pixelArt.value, controller.signal);
            if (myGen !== generation) return;

            const url = URL.createObjectURL(res.blob);
            touchCache(cacheKey, { url, width: res.width, height: res.height, source: res.source });
            objectUrl.value = url;
            width.value = res.width;
            height.value = res.height;
            source.value = res.source;
            state.value = 'ready';
        } catch (cause) {
            if (myGen !== generation || axios.isCancel(cause)) return;
            objectUrl.value = null;
            state.value = classifyMediaError(cause);
        } finally {
            releaseSlot();
        }
    }

    watch([projectId, commitSha, path, size, pixelArt, enabled], () => {
        void load();
    }, { immediate: true });

    onBeforeUnmount(() => {
        generation++;
        controller?.abort();
    });

    return {
        objectUrl,
        state,
        width,
        height,
        source,
        reload: load,
    };
}

/**
 * Loads an authorized original binary media asset (image, sanitized SVG, or audio)
 * with guaranteed Object URL revocation on change or unmount and stale-request protection.
 */
export function useAuthorizedOriginalMedia(
    projectId: Ref<string>,
    commitSha: Ref<string>,
    path: Ref<string>,
    enabled: Ref<boolean>,
) {
    const objectUrl = ref<string | null>(null);
    const state = ref<MediaLoadState>('idle');
    const response = ref<MediaBlobResponse | null>(null);

    let generation = 0;
    let controller: AbortController | null = null;

    function revokeCurrent() {
        if (objectUrl.value && objectUrl.value.startsWith('blob:')) {
            URL.revokeObjectURL(objectUrl.value);
        }
        objectUrl.value = null;
    }

    async function load() {
        const pid = projectId.value;
        const sha = commitSha.value;
        const cleanPath = normalizeRepoPath(path.value);

        controller?.abort();
        revokeCurrent();
        response.value = null;

        if (!enabled.value || !pid || !sha || !cleanPath) {
            state.value = 'idle';
            return;
        }

        controller = new AbortController();
        const myGen = ++generation;
        state.value = 'loading';

        try {
            const res = await mediaApi.fetchOriginalBlob(pid, sha, cleanPath, controller.signal);
            if (myGen !== generation) return;
            response.value = res;
            objectUrl.value = URL.createObjectURL(res.blob);
            state.value = 'ready';
        } catch (cause) {
            if (myGen !== generation || axios.isCancel(cause)) return;
            state.value = classifyMediaError(cause);
        }
    }

    watch([projectId, commitSha, path, enabled], () => {
        void load();
    }, { immediate: true });

    onBeforeUnmount(() => {
        generation++;
        controller?.abort();
        revokeCurrent();
    });

    return {
        objectUrl,
        state,
        response,
        reload: load,
    };
}
