import { describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import DiffViewer from './DiffViewer.vue';
import { deliveryApi, type ParsedUnifiedDiff } from '@/api/delivery.api';

vi.mock('@/api/delivery.api', async (importOriginal) => {
    const actual = await importOriginal<typeof import('@/api/delivery.api')>();
    return {
        ...actual,
        deliveryApi: {
            ...actual.deliveryApi,
            listDiscussions: vi.fn().mockResolvedValue({ data: [], meta: { page: 1, pageSize: 50, totalCount: 0 } }),
            createDiscussion: vi.fn(),
        },
    };
});

const SAMPLE_DIFF: ParsedUnifiedDiff = {
    baseCommitSha: '1111111111111111111111111111111111111111',
    headCommitSha: '2222222222222222222222222222222222222222',
    truncated: false,
    files: [
        {
            filePath: 'scripts/player.gd',
            previousFilePath: null,
            status: 'modified',
            isBinary: false,
            additions: 1,
            deletions: 1,
            hunks: [
                {
                    header: '@@ -1,3 +1,3 @@',
                    oldStart: 1,
                    oldCount: 3,
                    newStart: 1,
                    newCount: 3,
                    lines: [
                        { kind: 'context', oldLineNumber: 1, newLineNumber: 1, content: 'extends CharacterBody2D' },
                        { kind: 'delete', oldLineNumber: 2, newLineNumber: null, content: 'var hp = 100' },
                        { kind: 'add', oldLineNumber: null, newLineNumber: 2, content: 'var hp = 250' },
                        { kind: 'context', oldLineNumber: 3, newLineNumber: 3, content: 'func _ready(): pass' },
                    ],
                },
            ],
        },
    ],
};

describe('DiffViewer', () => {
    it('renders unified and split diff modes and opens an inline review composer on line click', async () => {
        const wrapper = mount(DiffViewer, {
            props: {
                projectId: 'p1',
                diff: SAMPLE_DIFF,
                canComment: true,
                canModerate: false,
                currentUserId: 'u1',
            },
        });

        expect(wrapper.text()).toContain('scripts/player.gd');
        expect(wrapper.text()).toContain('var hp = 100');
        expect(wrapper.text()).toContain('var hp = 250');

        // Toggle to Split mode and verify split view renders both old & new lines
        const splitBtn = wrapper.findAll('button').find(b => b.text().trim() === 'Split');
        expect(splitBtn).toBeDefined();
        await splitBtn!.trigger('click');
        expect(wrapper.text()).toContain('var hp = 100');
        expect(wrapper.text()).toContain('var hp = 250');

        // Toggle back to Unified mode and click an inline comment button
        const unifiedBtn = wrapper.findAll('button').find(b => b.text().trim() === 'Unified');
        await unifiedBtn!.trigger('click');

        const lineCommentBtns = wrapper.findAll('button[title="Add inline review thread on this line"]');
        expect(lineCommentBtns.length).toBeGreaterThan(0);
        await lineCommentBtns[0]!.trigger('click');
        await flushPromises();

        expect(deliveryApi.listDiscussions).toHaveBeenCalled();
        wrapper.unmount();
    });
});
