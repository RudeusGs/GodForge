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
const activeControllers = new Set<AbortController>();
let cacheEpoch = 0;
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
 * Revokes all cached thumbnail Object URLs and invalidates any in-flight media loads
 * (call on logout or workspace teardown) so pending requests can never repopulate the cache.
 */
export function clearMediaPreviewCache(): void {
    cacheEpoch++;
    for (const ctrl of [...activeControllers]) {
        ctrl.abort();
    }
    activeControllers.clear();
    for (const entry of thumbnailCache.values()) {
        if (entry.url.startsWith('blob:')) URL.revokeObjectURL(entry.url);
    }
    thumbnailCache.clear();
}

function classifyMediaCodeAndStatus(status: number | undefined, code: string): MediaLoadState {
    if (code === 'ASSET_QUARANTINED') return 'quarantined';
    if (code === 'MEDIA_PREVIEW_UNSUPPORTED' || code === 'MEDIA_INVALID_IMAGE' || code === 'MEDIA_IMAGE_TOO_LARGE' || code === 'MEDIA_FILE_TOO_LARGE' || code === 'MEDIA_INPUT_TOO_LARGE') {
        return 'unsupported';
    }
    if (status === 403 || code === 'ASSET_ACCESS_DENIED' || code === 'ASSET_PERMISSION_DENIED') return 'forbidden';
    if (status === 404 || code === 'MEDIA_NOT_FOUND' || code === 'REPOSITORY_SYNC_REQUIRED') return 'unavailable';
    if (status === 409) return 'unavailable';
    return 'error';
}

export function classifyMediaError(cause: unknown): MediaLoadState {
    if (!axios.isAxiosError(cause)) return 'error';
    const status = cause.response?.status;
    const data = cause.response?.data;
    const code = data && typeof data === 'object' && !(data instanceof Blob)
        ? ((data as { error?: { code?: string } }).error?.code ?? '')
        : '';
    return classifyMediaCodeAndStatus(status, code);
}

export async function classifyMediaErrorAsync(cause: unknown): Promise<MediaLoadState> {
    if (!axios.isAxiosError(cause)) return 'error';
    const status = cause.response?.status;
    const data = cause.response?.data;
    if (data instanceof Blob && data.size > 0 && data.size <= 32768) {
        try {
            const text = await data.text();
            const parsed = JSON.parse(text) as { error?: { code?: string } };
            const code = parsed?.error?.code ?? '';
            if (code) return classifyMediaCodeAndStatus(status, code);
        } catch {
            // Fall back to HTTP status classification.
        }
    }
    return classifyMediaError(cause);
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

        controller?.abort();
        if (controller) activeControllers.delete(controller);
        controller = null;

        if (!enabled.value || !pid || !sha || !cleanPath) {
            generation++;
            state.value = 'idle';
            objectUrl.value = null;
            width.value = null;
            height.value = null;
            source.value = null;
            return;
        }

        const cacheKey = `${pid}:${sha}:${cleanPath}:${size.value}:${pixelArt.value ? 'nn' : 'sm'}`;
        const cached = thumbnailCache.get(cacheKey);
        if (cached) {
            // Invalidate any pending slower request before presenting the cached entry.
            generation++;
            touchCache(cacheKey, cached);
            objectUrl.value = cached.url;
            width.value = cached.width;
            height.value = cached.height;
            source.value = cached.source;
            state.value = 'ready';
            return;
        }

        const myController = new AbortController();
        controller = myController;
        activeControllers.add(myController);
        const myGen = ++generation;
        const myEpoch = cacheEpoch;
        state.value = 'loading';

        await acquireSlot();
        try {
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) return;
            const res = await mediaApi.fetchThumbnailBlob(pid, sha, cleanPath, size.value, pixelArt.value, myController.signal);
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) return;

            const url = URL.createObjectURL(res.blob);
            // Double-check cache epoch right after URL creation so a synchronous clear never leaks.
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) {
                URL.revokeObjectURL(url);
                return;
            }
            touchCache(cacheKey, { url, width: res.width, height: res.height, source: res.source });
            objectUrl.value = url;
            width.value = res.width;
            height.value = res.height;
            source.value = res.source;
            state.value = 'ready';
        } catch (cause) {
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted || axios.isCancel(cause)) return;
            objectUrl.value = null;
            const classified = await classifyMediaErrorAsync(cause);
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) return;
            state.value = classified;
        } finally {
            activeControllers.delete(myController);
            if (controller === myController) controller = null;
            releaseSlot();
        }
    }

    watch([projectId, commitSha, path, size, pixelArt, enabled], () => {
        void load();
    }, { immediate: true });

    onBeforeUnmount(() => {
        generation++;
        controller?.abort();
        if (controller) activeControllers.delete(controller);
        controller = null;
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
        if (controller) activeControllers.delete(controller);
        controller = null;
        revokeCurrent();
        response.value = null;

        if (!enabled.value || !pid || !sha || !cleanPath) {
            generation++;
            state.value = 'idle';
            return;
        }

        const myController = new AbortController();
        controller = myController;
        activeControllers.add(myController);
        const myGen = ++generation;
        const myEpoch = cacheEpoch;
        state.value = 'loading';

        try {
            const res = await mediaApi.fetchOriginalBlob(pid, sha, cleanPath, myController.signal);
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) return;
            const url = URL.createObjectURL(res.blob);
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) {
                URL.revokeObjectURL(url);
                return;
            }
            response.value = res;
            objectUrl.value = url;
            state.value = 'ready';
        } catch (cause) {
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted || axios.isCancel(cause)) return;
            const classified = await classifyMediaErrorAsync(cause);
            if (myGen !== generation || myEpoch !== cacheEpoch || myController.signal.aborted) return;
            state.value = classified;
        } finally {
            activeControllers.delete(myController);
            if (controller === myController) controller = null;
        }
    }

    watch([projectId, commitSha, path, enabled], () => {
        void load();
    }, { immediate: true });

    onBeforeUnmount(() => {
        generation++;
        controller?.abort();
        if (controller) activeControllers.delete(controller);
        controller = null;
        revokeCurrent();
    });

    return {
        objectUrl,
        state,
        response,
        reload: load,
    };
}
