import { mount } from '@vue/test-utils';
import { describe, expect, it } from 'vitest';
import { i18n, setAppLocale } from '@/i18n';
import GraphRelationEdge from './GraphRelationEdge.vue';

function mountEdge(data: Record<string, unknown>) {
    return mount(GraphRelationEdge, {
        props: {
            id: 'e-1',
            source: 'res://a.gd',
            target: 'res://b.gd',
            sourceX: 0,
            sourceY: 0,
            targetX: 200,
            targetY: 120,
            sourcePosition: 'right',
            targetPosition: 'left',
            markerEnd: undefined,
            selected: false,
            data,
        } as never,
        global: { plugins: [i18n] },
    });
}

describe('GraphRelationEdge — localized relation label', () => {
    it('renders the localized relation name for a canonical relation', () => {
        setAppLocale('en-US');
        const wrapper = mountEdge({ relation: 'attaches' });
        expect(wrapper.text()).toContain('Attaches');
        wrapper.unmount();
    });

    it('renders the Vietnamese relation name', () => {
        setAppLocale('vi-VN');
        const wrapper = mountEdge({ relation: 'attaches' });
        expect(wrapper.text()).toContain('Đính kèm');
        setAppLocale('en-US');
        wrapper.unmount();
    });

    it('falls back to a known relation for an unknown raw relation', () => {
        setAppLocale('en-US');
        const wrapper = mountEdge({ relation: 'totally-unknown' });
        // Unknown relations normalize to a known kind instead of rendering raw.
        expect(wrapper.text()).not.toContain('totally-unknown');
        expect(wrapper.text().trim().length).toBeGreaterThan(0);
        wrapper.unmount();
    });

    it('renders an empty relation without throwing', () => {
        setAppLocale('en-US');
        const wrapper = mountEdge({});
        expect(wrapper.text().trim().length).toBeGreaterThan(0);
        wrapper.unmount();
    });

    it('hides edge labels by default when showLabel is false and reveals them on selection', () => {
        setAppLocale('en-US');
        const hidden = mountEdge({ relation: 'attaches', showLabel: false, zoomTier: 'normal', selected: false });
        expect(hidden.find('[data-edge-label="full"]').exists()).toBe(false);
        hidden.unmount();

        const selected = mountEdge({ relation: 'attaches', showLabel: false, zoomTier: 'low', selected: true, totalCount: 3 });
        expect(selected.find('[data-edge-label="full"]').exists()).toBe(true);
        expect(selected.text()).toContain('Attaches');
        expect(selected.text()).toContain('3');
        selected.unmount();
    });
});
