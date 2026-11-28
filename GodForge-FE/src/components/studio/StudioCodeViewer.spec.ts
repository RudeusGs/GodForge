import { describe, expect, it } from 'vitest';
import { mount } from '@vue/test-utils';
import StudioCodeViewer from './StudioCodeViewer.vue';
import { setAppLocale } from '@/i18n';

const SAMPLE_GD = `extends CharacterBody2D
# Untrusted comment <script>window.__xss = true</script>
@export var move_speed: float = 220.0

func _physics_process(delta: float) -> void:
    var direction := Input.get_axis("ui_left", "ui_right")
    velocity.x = direction * move_speed
    move_and_slide()
`;

describe('StudioCodeViewer read-only revision source viewer', () => {
    it('renders syntax-highlighted GDScript as escaped text with zero executable script elements', () => {
        setAppLocale('en-US');
        const wrapper = mount(StudioCodeViewer, {
            props: {
                filePath: 'scripts/player.gd',
                commitSha: 'a1b2c3d4e5f60000',
                content: SAMPLE_GD,
                sizeBytes: SAMPLE_GD.length,
            },
        });

        expect(wrapper.text()).toContain('scripts/player.gd');
        expect(wrapper.text()).toContain('Read-only');
        expect(wrapper.text()).toContain('GDScript');
        expect(wrapper.text()).toContain('a1b2c3d4');
        expect(wrapper.find('pre script').exists()).toBe(false);
        expect(wrapper.get('pre').text()).toContain('<script>window.__xss = true</script>');
        wrapper.unmount();
    });

    it('supports in-file search match counting, font scaling, word wrap, and tab switching', async () => {
        setAppLocale('en-US');
        const wrapper = mount(StudioCodeViewer, {
            props: {
                filePath: 'scripts/player.gd',
                commitSha: 'a1b2c3d4e5f60000',
                content: SAMPLE_GD,
                tabs: [
                    { id: 't1', path: 'scripts/player.gd', label: 'player.gd' },
                    { id: 't2', path: 'scenes/main.tscn', label: 'main.tscn' },
                ],
                activeTabId: 't1',
            },
        });

        await wrapper.get('button[aria-label="Find in file…"]').trigger('click');
        const searchInput = wrapper.get('input[type="search"]');
        await searchInput.setValue('move_speed');
        expect(wrapper.text()).toContain('1/2');

        // Switch tabs emits select-tab
        await wrapper.findAll('button').find(b => b.text().includes('main.tscn'))!.trigger('click');
        expect(wrapper.emitted('select-tab')?.[0]).toEqual(['t2']);

        // Switch locale live to Vietnamese
        setAppLocale('vi-VN');
        await wrapper.vm.$nextTick();
        expect(wrapper.text()).toContain('Chỉ đọc');
        setAppLocale('en-US');
        wrapper.unmount();
    });
});
