import { describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { ref } from 'vue';
import AssetComparisonViewer from './AssetComparisonViewer.vue';
import { mediaApi } from '@/api/media.api';

const baseState = ref<'ready' | 'quarantined' | 'forbidden' | 'unavailable' | 'idle' | 'loading' | 'error'>('quarantined');
const headState = ref<'ready' | 'quarantined' | 'forbidden' | 'unavailable' | 'idle' | 'loading' | 'error'>('forbidden');

vi.mock('@/api/media.api', () => ({
    mediaApi: {
        compareRevisions: vi.fn(),
    },
}));

vi.mock('@/features/media/useMediaPreview', () => ({
    useAuthorizedOriginalMedia: (_pid: unknown, sha: { value: string }) => ({
        objectUrl: ref(null),
        loading: ref(false),
        error: ref(false),
        state: sha.value === 'base-sha' ? baseState : headState,
    }),
}));

describe('AssetComparisonViewer localization keys', () => {
    it('renders localized stateQuarantined, stateForbidden, and stateUnavailable messages instead of raw keys', async () => {
        vi.mocked(mediaApi.compareRevisions).mockResolvedValue({
            data: {
                status: 'modified',
                path: 'art/hero.png',
                base: { exists: true, sizeBytes: 1024, sha256: 'a'.repeat(64), contentType: 'image/png', width: 64, height: 64 },
                head: { exists: true, sizeBytes: 2048, sha256: 'b'.repeat(64), contentType: 'image/png', width: 64, height: 64 },
            } as never,
        });

        baseState.value = 'quarantined';
        headState.value = 'forbidden';

        const wrapper = mount(AssetComparisonViewer, {
            props: {
                projectId: 'p1',
                baseCommitSha: 'base-sha',
                headCommitSha: 'head-sha',
                path: 'art/hero.png',
            },
        });
        await flushPromises();

        const text1 = wrapper.text();
        expect(text1).not.toContain('quarantinedState');
        expect(text1).not.toContain('forbiddenState');
        expect(text1).not.toContain('unavailableState');
        expect(text1).not.toContain('intelligence.media.');

        headState.value = 'unavailable';
        await flushPromises();
        const text2 = wrapper.text();
        expect(text2).not.toContain('unavailableState');
        expect(text2).not.toContain('intelligence.media.');
        wrapper.unmount();
    });
});
