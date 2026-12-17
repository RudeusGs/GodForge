import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import LandingView from './LandingView.vue';
import { setAppLocale } from '@/i18n';

const authState = vi.hoisted(() => ({ isAuthenticated: false }));

vi.mock('@/stores/auth.store', () => ({
    useAuthStore: () => authState,
}));

const mountLanding = () => mount(LandingView, {
    global: {
        stubs: {
            RouterLink: {
                props: ['to'],
                template: '<a :data-to="to"><slot /></a>',
            },
        },
    },
});

describe('LandingView (Digital Blueprint Studio)', () => {
    beforeEach(() => {
        authState.isAuthenticated = false;
        setAppLocale('en-US');
    });

    it('presents Digital Blueprint Studio positioning, interactive sample preview, and bilingual switching', async () => {
        const wrapper = mountLanding();

        expect(wrapper.text()).toContain('See your Godot project');
        expect(wrapper.text()).toContain('A specialized Git and project-intelligence platform');
        expect(wrapper.find('a[data-to="/login"]').exists()).toBe(true);
        expect(wrapper.find('a[data-to="/register"]').exists()).toBe(true);
        expect(wrapper.text()).toContain('See how everything connects.');
        expect(wrapper.text()).toContain('Share the project. Protect the art.');

        // Click illustrative scene node to switch sample source preview
        const overworldBtn = wrapper.findAll('button').find(b => b.text().includes('overworld.tscn'))!;
        await overworldBtn.trigger('click');
        expect(wrapper.text()).toContain('scenes/world/overworld.tscn');

        // Switch language live to Vietnamese without reload
        const viBtn = wrapper.findAll('button').find(b => b.text().trim() === 'VI')!;
        await viBtn.trigger('click');
        expect(wrapper.text()).toContain('Hiểu dự án Godot của bạn');
        expect(wrapper.text()).toContain('Kết nối. Phân tích. Thấu hiểu. Cải thiện.');
        setAppLocale('en-US');
        wrapper.unmount();
    });

    it('offers the dashboard action to an authenticated user', () => {
        authState.isAuthenticated = true;
        const wrapper = mountLanding();

        expect(wrapper.text()).toContain('Open dashboard');
        expect(wrapper.find('a[data-to="/dashboard"]').exists()).toBe(true);
        wrapper.unmount();
    });
});
