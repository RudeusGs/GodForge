import { flushPromises, mount } from '@vue/test-utils';
import { describe, expect, it, vi } from 'vitest';
import CreateWorkspaceForm from './CreateWorkspaceForm.vue';

async function fill(wrapper: ReturnType<typeof mount>, name = 'Game') {
    await wrapper.find('#workspace-name').setValue(name);
    await wrapper.find('#workspace-slug').setValue('game');
}
describe('workspace creation forms', () => {
    it('suggests a Vietnamese slug and preserves an explicitly edited slug', async () => {
        const wrapper = mount(CreateWorkspaceForm, { props: { kind: 'project', submit: vi.fn() } });
        await wrapper.find('#workspace-name').setValue('Đồ án Sơn Hà');
        const slug = wrapper.find<HTMLInputElement>('#workspace-slug');
        expect(slug.element.value).toBe('do-an-son-ha');
        await slug.setValue('custom');
        await wrapper.find('#workspace-name').setValue('New name');
        expect(slug.element.value).toBe('custom');
        expect(wrapper.find('option[value="public"]').exists()).toBe(false);
    });
    it('regenerates the slug from the name on request', async () => {
        const wrapper = mount(CreateWorkspaceForm, { props: { kind: 'project', submit: vi.fn() } });
        await wrapper.find('#workspace-name').setValue('Neon Dash');
        await wrapper.find('#workspace-slug').setValue('custom-slug');
        await wrapper.findAll('button[type="button"]')[0]!.trigger('click');
        expect(wrapper.find<HTMLInputElement>('#workspace-slug').element.value).toBe('neon-dash');
    });
    it('validates names/slugs without sending an invalid request', async () => {
        const submit = vi.fn();
        const wrapper = mount(CreateWorkspaceForm, { props: { kind: 'organization', submit } });
        await wrapper.find('form').trigger('submit');
        expect(submit).not.toHaveBeenCalled();
        expect(wrapper.get('[role="alert"]').text()).toContain('Enter a name');
        expect(wrapper.find('textarea').exists()).toBe(false);
    });
    it('sends real project options, prevents duplicate submits and announces success', async () => {
        let resolve!: () => void;
        const submit = vi.fn(() => new Promise<void>(done => { resolve = done; }));
        const wrapper = mount(CreateWorkspaceForm, { props: { kind: 'project', submit } });
        await fill(wrapper);
        await wrapper.find('textarea').setValue('Godot game');
        await wrapper.find('select').setValue('internal');
        await wrapper.find('form').trigger('submit');
        await wrapper.find('form').trigger('submit');
        expect(submit).toHaveBeenCalledTimes(1);
        expect(submit.mock.calls[0]).toEqual([{ name: 'Game', slug: 'game', description: 'Godot game', visibility: 'internal' }, expect.any(String)]);
        expect(wrapper.get('fieldset').attributes('disabled')).toBeDefined();
        resolve(); await flushPromises();
        expect(wrapper.emitted('created')).toHaveLength(1);
    });
    it('keeps the idempotency key for uncertain retries and changes it for a changed payload', async () => {
        const submit = vi.fn().mockRejectedValue(new Error('offline'));
        const wrapper = mount(CreateWorkspaceForm, { props: { kind: 'project', submit } });
        await fill(wrapper);
        await wrapper.find('form').trigger('submit'); await flushPromises();
        expect(wrapper.get('[role="alert"]').text()).toContain('retry');
        await wrapper.find('form').trigger('submit'); await flushPromises();
        expect(submit.mock.calls[1]![1]).toBe(submit.mock.calls[0]![1]);
        await wrapper.find('#workspace-name').setValue('Changed');
        await wrapper.find('form').trigger('submit'); await flushPromises();
        expect(submit.mock.calls[2]![1]).not.toBe(submit.mock.calls[0]![1]);
    });
});
