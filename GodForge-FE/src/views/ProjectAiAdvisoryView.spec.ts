import { beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { ref } from 'vue';
import { AxiosError } from 'axios';
import type { AxiosResponse, InternalAxiosRequestConfig } from 'axios';
import ProjectAiAdvisoryView from './ProjectAiAdvisoryView.vue';
import { intelligenceApi, type AiAdvisoryResponse } from '@/api/intelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { i18n, setAppLocale } from '@/i18n';

const mockOrg = ref({ id: 'org-1', name: 'Demo Studio', slug: 'demo-studio', status: 'active', currentUserRole: 'organizationOwner', version: 1, createdAt: '' });
const mockProject = ref({ id: 'proj-1', organizationId: 'org-1', name: 'Emberfall RPG', slug: 'emberfall-rpg', status: 'active', visibility: 'private', currentUserRole: 'projectOwner', version: 1, createdAt: '' });
const mockRevisions = ref([{ snapshotId: 'snap-1', commitSha: 'aaaa1111bbbb2222cccc3333dddd4444eeee5555', shortSha: 'aaaa1111', branch: 'main', status: 'completed', sceneCount: 4, scriptCount: 4, assetCount: 3, findingCount: 2, createdAt: '2026-11-27T10:00:00Z' }]);
const mockSelectedCommit = ref('aaaa1111bbbb2222cccc3333dddd4444eeee5555');

vi.mock('@/features/intelligence/useProjectContext', () => ({
    useProjectIntelligenceContext: () => ({
        org: mockOrg,
        canAnalyze: ref(true),
        project: mockProject,
        revisions: mockRevisions,
        selectedCommit: mockSelectedCommit,
        loading: ref(false),
        error: ref(''),
        loadContext: vi.fn().mockResolvedValue({
            org: mockOrg.value,
            project: mockProject.value,
            revisions: mockRevisions.value,
            commitSha: mockSelectedCommit.value,
        }),
    }),
}));

describe('ProjectAiAdvisoryView language-aware behavior', () => {
    const enAdvisory: AiAdvisoryResponse = {
        advisory: {
            id: 'run-en',
            projectId: 'proj-1',
            repositoryId: 'repo-1',
            commitSha: 'aaaa1111bbbb2222cccc3333dddd4444eeee5555',
            provider: 'gemini',
            model: 'gemini-3.8-flash',
            status: 'completed',
            summary: 'English architecture overview for Emberfall RPG.',
            startedAt: '2026-11-27T10:00:00Z',
            completedAt: '2026-11-27T10:00:05Z',
            promptVersion: 'health-overview-v2',
            outputLocale: 'en-US',
            isLegacyLocale: false,
        },
        findings: [],
        requestedLocale: 'en-US',
        matchedRequestedLocale: true,
        availableLocales: ['en-US'],
    };

    const viMissingWithEnAlternate: AiAdvisoryResponse = {
        advisory: null,
        findings: [],
        requestedLocale: 'vi-VN',
        matchedRequestedLocale: false,
        availableLocales: ['en-US'],
        alternateAdvisory: enAdvisory.advisory,
        alternateFindings: [],
    };

    beforeEach(() => {
        vi.restoreAllMocks();
        setAppLocale('en-US');
    });

    async function mountView() {
        const router = createRouter({
            history: createMemoryHistory(),
            routes: [
                { path: '/organizations/:organizationId/projects/:projectId/ai-advisory', name: 'projectAi', component: ProjectAiAdvisoryView },
                { path: '/organizations/:organizationId/projects/:projectId/repository', name: 'projectRepository', component: { template: '<div />' } },
            ],
        });
        await router.push('/organizations/org-1/projects/proj-1/ai-advisory');
        await router.isReady();
        const wrapper = mount(ProjectAiAdvisoryView, { global: { plugins: [router, i18n] } });
        await flushPromises();
        return wrapper;
    }

    it('switches app locale without calling Gemini automatically, shows missing Vietnamese banner, and reveals labeled English alternate', async () => {
        const getSpy = vi.spyOn(intelligenceApi, 'getAiAdvisory').mockImplementation(async (_pid, _sha, loc) => ({
            data: loc === 'vi-VN' ? viMissingWithEnAlternate : enAdvisory,
            meta: { correlationId: 'c1' },
        }));
        const triggerSpy = vi.spyOn(intelligenceApi, 'triggerAiAdvisory').mockResolvedValue({
            data: { jobId: 'job-vi-12345678' },
            meta: { correlationId: 'c2' },
        });

        const wrapper = await mountView();
        expect(getSpy).toHaveBeenCalledWith('proj-1', mockSelectedCommit.value, 'en-US');
        expect(wrapper.text()).toContain('English architecture overview');
        expect(wrapper.find('[data-testid="ai-output-locale-badge"]').text()).toContain('English (en-US)');
        expect(triggerSpy).not.toHaveBeenCalled();

        // Switch global app language to Vietnamese
        setAppLocale('vi-VN');
        await flushPromises();

        expect(getSpy).toHaveBeenCalledWith('proj-1', mockSelectedCommit.value, 'vi-VN');
        expect(triggerSpy).not.toHaveBeenCalled(); // Zero automatic paid Gemini calls!
        expect(wrapper.find('[data-testid="ai-missing-locale-banner"]').exists()).toBe(true);
        expect(wrapper.text()).toContain('Kết quả phân tích bằng tiếng Việt chưa có');

        // Reveal alternate English result — must display explicit alternate-language warning
        const viewAltBtn = wrapper.findAll('button').find(b => b.text().includes('Xem kết quả Tiếng Anh hiện có'));
        expect(viewAltBtn).toBeDefined();
        await viewAltBtn!.trigger('click');
        await flushPromises();

        expect(wrapper.find('[data-testid="ai-alternate-banner"]').exists()).toBe(true);
        expect(wrapper.text()).toContain('English architecture overview');

        // Clicking generate explicitly passes outputLocale: 'vi-VN'
        const genBtn = wrapper.findAll('button').find(b => b.text().includes('Tạo tư vấn bằng Tiếng Việt'));
        expect(genBtn).toBeDefined();
        await genBtn!.trigger('click');
        await flushPromises();

        expect(triggerSpy).toHaveBeenCalledWith('proj-1', mockSelectedCommit.value, {
            analysisProfile: 'health_overview',
            outputLocale: 'vi-VN',
        });

        // Switching app language back to EN while the Vietnamese job is in flight keeps the running job notice bound to vi-VN
        setAppLocale('en-US');
        await flushPromises();
        expect(wrapper.text()).toContain('Vietnamese (vi-VN)');
        expect(wrapper.text()).toContain('job-vi-1');
    });

    it('allows independent advisory output language override without changing global app locale', async () => {
        const getSpy = vi.spyOn(intelligenceApi, 'getAiAdvisory').mockImplementation(async (_pid, _sha, loc) => ({
            data: loc === 'vi-VN' ? viMissingWithEnAlternate : enAdvisory,
            meta: { correlationId: 'c1' },
        }));

        const wrapper = await mountView();
        const selects = wrapper.findAll('select');
        const localeSelect = selects[selects.length - 1]!;
        await localeSelect.setValue('vi-VN');
        await flushPromises();

        expect(i18n.global.locale.value).toBe('en-US'); // Global app language unchanged!
        expect(getSpy).toHaveBeenCalledWith('proj-1', mockSelectedCommit.value, 'vi-VN');
        expect(wrapper.find('[data-testid="ai-missing-locale-banner"]').exists()).toBe(true);
    });

    it('polls the EXACT job id returned by the trigger', async () => {
        vi.useFakeTimers();
        try {
            vi.spyOn(intelligenceApi, 'getAiAdvisory').mockImplementation(async (_pid, _sha, loc) => ({
                data: loc === 'vi-VN' ? viMissingWithEnAlternate : enAdvisory,
                meta: { correlationId: 'c1' },
            }));
            vi.spyOn(intelligenceApi, 'triggerAiAdvisory').mockResolvedValue({
                data: { jobId: 'job-exact-0001' },
                meta: { correlationId: 'c2' },
            });
            const operationSpy = vi.spyOn(repositoryApi, 'operation').mockResolvedValue({
                data: { status: 'Running' },
                meta: { correlationId: 'c3' },
            });

            const wrapper = await mountView();
            const genBtn = wrapper.findAll('button').find(b => b.text().includes('Generate advisory') || b.text().includes('Tạo tư vấn'));
            expect(genBtn).toBeDefined();
            await genBtn!.trigger('click');
            await vi.advanceTimersByTimeAsync(3000);

            // The job must be polled by the EXACT id the server returned, never by a
            // guessed or "latest" identifier.
            expect(operationSpy).toHaveBeenCalled();
            expect(operationSpy.mock.calls.every(call => call[1] === 'job-exact-0001')).toBe(true);
        } finally {
            vi.useRealTimers();
        }
    });

    it('clears the running notice and reloads the advisory when the tracked job completes', async () => {
        vi.useFakeTimers();
        try {
            const getSpy = vi.spyOn(intelligenceApi, 'getAiAdvisory').mockImplementation(async (_pid, _sha, loc) => ({
                data: loc === 'vi-VN' ? viMissingWithEnAlternate : enAdvisory,
                meta: { correlationId: 'c1' },
            }));
            vi.spyOn(intelligenceApi, 'triggerAiAdvisory').mockResolvedValue({
                data: { jobId: 'job-done-00001' },
                meta: { correlationId: 'c2' },
            });
            vi.spyOn(repositoryApi, 'operation').mockResolvedValue({
                data: { status: 'Completed' },
                meta: { correlationId: 'c3' },
            });

            const wrapper = await mountView();
            const before = getSpy.mock.calls.length;
            const genBtn = wrapper.findAll('button').find(b => b.text().includes('Generate advisory') || b.text().includes('Tạo tư vấn'));
            await genBtn!.trigger('click');
            await vi.advanceTimersByTimeAsync(3000);

            // The job completed: the "in flight" notice must be gone (the job is no
            // longer running) and the advisory must have been reloaded.
            expect(wrapper.text()).not.toContain('An AI advisory job (');
            expect(getSpy.mock.calls.length).toBeGreaterThan(before);
        } finally {
            vi.useRealTimers();
        }
    });

    it('keeps the running job notice bound to the job locale when the interface language changes', async () => {
        vi.spyOn(intelligenceApi, 'getAiAdvisory').mockImplementation(async (_pid, _sha, loc) => ({
            data: loc === 'vi-VN' ? viMissingWithEnAlternate : enAdvisory,
            meta: { correlationId: 'c1' },
        }));
        vi.spyOn(intelligenceApi, 'triggerAiAdvisory').mockResolvedValue({
            data: { jobId: 'job-vi-abcdefgh' },
            meta: { correlationId: 'c2' },
        });
        // The job never completes during this test: it stays "Running".
        vi.spyOn(repositoryApi, 'operation').mockResolvedValue({
            data: { status: 'Running' },
            meta: { correlationId: 'c3' },
        });

        const wrapper = await mountView();
        const genBtn = wrapper.findAll('button').find(b => b.text().includes('Generate advisory') || b.text().includes('Tạo tư vấn'));
        await genBtn!.trigger('click');
        await flushPromises();

        expect(wrapper.text()).toContain('job-vi-a');

        // Switch the interface language. The running job notice must survive, still
        // bound to the job's own output locale.
        setAppLocale('vi-VN');
        await flushPromises();
        expect(wrapper.text()).toContain('job-vi-a');
    });

    it('does not blank the advisory panel while a reload is in flight', async () => {
        let release: (() => void) | undefined;
        const gate = new Promise<void>(resolve => { release = resolve; });
        vi.spyOn(intelligenceApi, 'getAiAdvisory').mockImplementation(async (_pid, _sha, loc) => {
            if (!release) {
                await gate;
            }
            return { data: loc === 'vi-VN' ? viMissingWithEnAlternate : enAdvisory, meta: { correlationId: 'c1' } };
        });

        const wrapper = await mountView();
        expect(wrapper.text()).toContain('English architecture overview');
        release?.();
        await flushPromises();
    });

    it('renders a proper empty state (not a broken-resource error) when the revision has no advisory yet', async () => {
        // The backend answers ADVISORY_NOT_FOUND (404) when a revision simply has no
        // advisory. That is a normal empty state and must not surface as an error panel.
        vi.spyOn(intelligenceApi, 'getAiAdvisory').mockRejectedValue(
            new AxiosError(
                'Request failed with status code 404',
                'ERR_BAD_REQUEST',
                {} as InternalAxiosRequestConfig,
                undefined,
                {
                    status: 404,
                    data: { error: { code: 'ADVISORY_NOT_FOUND', message: 'No AI advisory found for this project.' } },
                } as AxiosResponse,
            ),
        );

        const wrapper = await mountView();

        const emptyState = wrapper.find('[data-testid="ai-advisory-empty-state"]');
        expect(emptyState.exists()).toBe(true);
        // The resource-level error panel must NOT be rendered.
        expect(wrapper.text()).not.toContain('The requested resource does not exist');
        // The empty state still offers the explicit generation action.
        const genBtn = emptyState.findAll('button').find(b => b.text().includes('Generate advisory'));
        expect(genBtn).toBeDefined();
    });
});
