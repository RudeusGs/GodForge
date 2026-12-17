import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { defineComponent, nextTick, ref } from 'vue';
import { mount } from '@vue/test-utils';
import axios from 'axios';
import {
    isPreviewableAudioPath,
    isPreviewableImagePath,
    isPreviewableMediaPath,
    mediaApi,
    type MediaBlobResponse,
} from '@/api/media.api';
import {
    classifyMediaError,
    clearMediaPreviewCache,
    useAuthorizedOriginalMedia,
    useAuthorizedThumbnail,
} from './useMediaPreview';

describe('media path helpers & error classification', () => {
    it('classifies previewable images and audio accurately', () => {
        expect(isPreviewableImagePath('assets/sprites/hero.png')).toBe(true);
        expect(isPreviewableImagePath('res://ui/icon.SVG')).toBe(true);
        expect(isPreviewableImagePath('textures/floor.webp')).toBe(true);
        expect(isPreviewableImagePath('scripts/player.gd')).toBe(false);

        expect(isPreviewableAudioPath('audio/jump.wav')).toBe(true);
        expect(isPreviewableAudioPath('audio/bgm.ogg')).toBe(true);
        expect(isPreviewableAudioPath('audio/sfx.mp3')).toBe(true);
        expect(isPreviewableAudioPath('assets/hero.png')).toBe(false);

        expect(isPreviewableMediaPath('assets/hero.png')).toBe(true);
        expect(isPreviewableMediaPath('audio/jump.wav')).toBe(true);
        expect(isPreviewableMediaPath('models/hero.glb')).toBe(false);
    });

    it('maps backend media error codes cleanly', () => {
        const makeAxiosErr = (status: number, code?: string) => {
            const err = new axios.AxiosError('err');
            err.response = {
                status,
                statusText: '',
                headers: {},
                config: {} as never,
                data: code ? { error: { code } } : {},
            };
            return err;
        };

        expect(classifyMediaError(makeAxiosErr(403, 'ASSET_ACCESS_DENIED'))).toBe('forbidden');
        expect(classifyMediaError(makeAxiosErr(403, 'ASSET_QUARANTINED'))).toBe('quarantined');
        expect(classifyMediaError(makeAxiosErr(415, 'MEDIA_PREVIEW_UNSUPPORTED'))).toBe('unsupported');
        expect(classifyMediaError(makeAxiosErr(404, 'MEDIA_NOT_FOUND'))).toBe('unavailable');
        expect(classifyMediaError(new Error('network'))).toBe('error');
    });
});

describe('useAuthorizedOriginalMedia & useAuthorizedThumbnail', () => {
    const createdUrls: string[] = [];
    const revokedUrls: string[] = [];
    let urlSeq = 0;

    beforeEach(() => {
        createdUrls.length = 0;
        revokedUrls.length = 0;
        urlSeq = 0;
        clearMediaPreviewCache();
        vi.spyOn(URL, 'createObjectURL').mockImplementation(() => {
            const url = `blob:test-${++urlSeq}`;
            createdUrls.push(url);
            return url;
        });
        vi.spyOn(URL, 'revokeObjectURL').mockImplementation(url => {
            revokedUrls.push(url);
        });
    });

    afterEach(() => {
        clearMediaPreviewCache();
        vi.restoreAllMocks();
    });

    it('revokes Object URL on change and unmount and drops stale slow responses', async () => {
        let resolveSlow!: (res: MediaBlobResponse) => void;
        let resolveFast!: (res: MediaBlobResponse) => void;

        const spy = vi.spyOn(mediaApi, 'fetchOriginalBlob')
            .mockImplementationOnce(() => new Promise(res => { resolveSlow = res; }))
            .mockImplementationOnce(() => new Promise(res => { resolveFast = res; }));

        const pathRef = ref('assets/first.png');
        let exposed!: ReturnType<typeof useAuthorizedOriginalMedia>;

        const Wrapper = defineComponent({
            setup() {
                exposed = useAuthorizedOriginalMedia(
                    ref('proj-1'),
                    ref('abc12345'),
                    pathRef,
                    ref(true),
                );
                return () => null;
            },
        });

        const wrapper = mount(Wrapper);
        expect(spy).toHaveBeenCalledTimes(1);

        // Switch quickly to second path before first resolves
        pathRef.value = 'assets/second.png';
        await nextTick();
        expect(spy).toHaveBeenCalledTimes(2);

        // Resolve the newer fast request first
        resolveFast({
            blob: new Blob(['new-png'], { type: 'image/png' }),
            contentType: 'image/png',
            width: 32,
            height: 32,
            source: 'git',
            contentSha256: 'hash2',
            cacheHit: false,
        });
        await Promise.resolve();
        await nextTick();
        expect(exposed.state.value).toBe('ready');
        expect(exposed.objectUrl.value).toBe('blob:test-1');

        // Now resolve the older slow request — must NOT overwrite state!
        resolveSlow({
            blob: new Blob(['old-png'], { type: 'image/png' }),
            contentType: 'image/png',
            width: 16,
            height: 16,
            source: 'git',
            contentSha256: 'hash1',
            cacheHit: false,
        });
        await Promise.resolve();
        await nextTick();
        expect(exposed.objectUrl.value).toBe('blob:test-1');

        // Unmount revokes active Object URL
        wrapper.unmount();
        expect(revokedUrls).toContain('blob:test-1');
    });

    it('caches thumbnails across mounts and revokes all on clearMediaPreviewCache', async () => {
        const spy = vi.spyOn(mediaApi, 'fetchThumbnailBlob').mockResolvedValue({
            blob: new Blob(['thumb'], { type: 'image/png' }),
            contentType: 'image/png',
            width: 64,
            height: 64,
            source: 'git',
            contentSha256: 'hash-thumb',
            cacheHit: false,
        });

        const makeComp = () => defineComponent({
            setup() {
                const state = useAuthorizedThumbnail(
                    ref('proj-1'),
                    ref('commit-1'),
                    ref('sprites/icon.png'),
                    ref(128 as const),
                    ref(false),
                    ref(true),
                );
                return { state };
            },
            template: '<div />',
        });

        const w1 = mount(makeComp());
        await new Promise(r => setTimeout(r, 0));
        expect(spy).toHaveBeenCalledTimes(1);
        expect(w1.vm.state.state.value).toBe('ready');
        const firstUrl = w1.vm.state.objectUrl.value;
        w1.unmount();

        // Second mount hits in-memory LRU cache without re-fetching
        const w2 = mount(makeComp());
        await new Promise(r => setTimeout(r, 0));
        expect(spy).toHaveBeenCalledTimes(1);
        expect(w2.vm.state.objectUrl.value).toBe(firstUrl);
        w2.unmount();

        // Logout / clear cache revokes cached Object URL
        clearMediaPreviewCache();
        expect(revokedUrls).toContain(firstUrl);
    });

    it('invalidates slow thumbnail B when returning to cached A (resolve or fail) and blocks repopulating cleared cache', async () => {
        let resolveB!: (res: MediaBlobResponse) => void;
        let rejectC!: (err: unknown) => void;
        let resolveLogout!: (res: MediaBlobResponse) => void;

        const thumbA: MediaBlobResponse = {
            blob: new Blob(['A'], { type: 'image/png' }),
            contentType: 'image/png',
            width: 64,
            height: 64,
            source: 'git',
            contentSha256: 'hash-a',
            cacheHit: false,
        };
        const thumbB: MediaBlobResponse = {
            blob: new Blob(['B'], { type: 'image/png' }),
            contentType: 'image/png',
            width: 32,
            height: 32,
            source: 'git',
            contentSha256: 'hash-b',
            cacheHit: false,
        };

        const spy = vi.spyOn(mediaApi, 'fetchThumbnailBlob')
            .mockResolvedValueOnce(thumbA)
            .mockImplementationOnce(() => new Promise(res => { resolveB = res; }))
            .mockImplementationOnce(() => new Promise((_res, rej) => { rejectC = rej; }))
            .mockImplementationOnce(() => new Promise(res => { resolveLogout = res; }));

        const pathRef = ref('sprites/a.png');
        const enabledRef = ref(true);
        let exposed!: ReturnType<typeof useAuthorizedThumbnail>;

        const Wrapper = defineComponent({
            setup() {
                exposed = useAuthorizedThumbnail(
                    ref('proj-1'),
                    ref('commit-1'),
                    pathRef,
                    ref(128 as const),
                    ref(false),
                    enabledRef,
                );
                return () => null;
            },
        });

        const wrapper = mount(Wrapper);
        await new Promise(r => setTimeout(r, 0));
        expect(exposed.state.value).toBe('ready');
        const urlA = exposed.objectUrl.value;
        expect(urlA).toBe('blob:test-1');

        // Switch to slow B, then back to cached A -> B resolves late -> MUST NOT overwrite A or leak URL!
        pathRef.value = 'sprites/b.png';
        await nextTick();
        await new Promise(r => setTimeout(r, 0));
        pathRef.value = 'sprites/a.png';
        await nextTick();
        expect(exposed.objectUrl.value).toBe(urlA);
        expect(exposed.state.value).toBe('ready');

        resolveB(thumbB);
        await new Promise(r => setTimeout(r, 0));
        expect(exposed.objectUrl.value).toBe(urlA);
        expect(exposed.state.value).toBe('ready');
        expect(createdUrls).toEqual(['blob:test-1']);

        // Switch to slow C, then back to cached A -> C fails late -> MUST NOT set error state!
        pathRef.value = 'sprites/c.png';
        await nextTick();
        await new Promise(r => setTimeout(r, 0));
        pathRef.value = 'sprites/a.png';
        await nextTick();
        rejectC(new Error('network fail'));
        await new Promise(r => setTimeout(r, 0));
        expect(exposed.objectUrl.value).toBe(urlA);
        expect(exposed.state.value).toBe('ready');

        // Switch to D, then clearMediaPreviewCache (logout) while D is pending -> late resolve MUST NOT repopulate cache!
        pathRef.value = 'sprites/d.png';
        await nextTick();
        await new Promise(r => setTimeout(r, 0));
        clearMediaPreviewCache();
        expect(revokedUrls).toContain(urlA);

        resolveLogout(thumbB);
        await new Promise(r => setTimeout(r, 0));
        expect(createdUrls).toEqual(['blob:test-1']); // Zero new URLs created after cache clear!

        // Disabled state cancels pending requests cleanly
        enabledRef.value = false;
        await nextTick();
        expect(exposed.state.value).toBe('idle');
        expect(exposed.objectUrl.value).toBeNull();
        expect(spy).toHaveBeenCalledTimes(4);
        wrapper.unmount();
    });
});
