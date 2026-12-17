import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createPinia, setActivePinia } from 'pinia';
import ProjectJobsView from './ProjectJobsView.vue';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { jobsOpsApi, type ProjectJobItem } from '@/api/jobs.api';
import { useAuthStore } from '@/stores/auth.store';

vi.mock('@/api/workspace/organizations.api', () => ({ organizationsApi: { get: vi.fn() } }));
vi.mock('@/api/workspace/projects.api', () => ({ projectsApi: { get: vi.fn() } }));
vi.mock('@/api/jobs.api', async (importOriginal) => {
    const actual = await importOriginal<typeof import('@/api/jobs.api')>();
    return {
        ...actual,
        jobsOpsApi: {
            ...actual.jobsOpsApi,
            listProjectJobs: vi.fn(),
            getTimeline: vi.fn(),
            cancel: vi.fn(),
            retry: vi.fn(),
        },
    };
});

const org = { id: 'o1', name: 'Demo Studio', slug: 'demo', currentUserRole: 'member', status: 'active', createdAt: '2026-12-01', updatedAt: '2026-12-01', version: 1 };

function makeJob(overrides: Partial<ProjectJobItem> = {}): ProjectJobItem {
    return {
        id: 'job-11111111',
        projectId: 'p1',
        type: 'AnalyzeProject',
        status: 'Running',
        progress: 25,
        attemptCount: 1,
        maxAttempts: 3,
        triggeredBy: 'dev-1',
        createdAt: '2026-12-04T00:00:00Z',
        ...overrides,
    };
}

async function mountJobsView(role = 'developer', userId = 'dev-1') {
    const pinia = createPinia();
    setActivePinia(pinia);
    const auth = useAuthStore();
    auth.user = {
        id: userId,
        email: 'dev@demo.test',
        displayName: 'Dev',
        status: 'active',
        systemRole: 'user',
        emailVerified: true,
        preferredLocale: 'en',
        preferredTheme: 'system',
        createdAt: '2026-12-01',
    } as never;

    vi.mocked(projectsApi.get).mockResolvedValue({
        data: { id: 'p1', organizationId: 'o1', name: 'Emberfall', slug: 'emberfall', description: '', visibility: 'private', currentUserRole: role, status: 'active', createdAt: '2026-12-01', updatedAt: '2026-12-01', version: 1 },
    });

    const router = createRouter({
        history: createMemoryHistory(),
        routes: [
            { path: '/organizations/:organizationId/projects/:projectId/jobs', name: 'projectJobs', component: ProjectJobsView },
        ],
    });
    await router.push('/organizations/o1/projects/p1/jobs');
    const wrapper = mount(ProjectJobsView, { global: { plugins: [router, pinia] } });
    await flushPromises();
    return wrapper;
}

describe('ProjectJobsView', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        vi.resetAllMocks();
        vi.mocked(organizationsApi.get).mockResolvedValue({ data: org });
    });

    afterEach(() => {
        vi.useRealTimers();
    });

    it('enforces developer own-job cancel and supported per-type retry permissions', async () => {
        const ownRunning = makeJob({ id: 'own-run-1', status: 'Running', triggeredBy: 'dev-1' });
        const otherRunning = makeJob({ id: 'oth-run-2', status: 'Running', triggeredBy: 'other-user' });
        const failedAnalyze = makeJob({ id: 'fail-an-3', type: 'AnalyzeProject', status: 'Failed', triggeredBy: 'other-user' });
        const failedReconcile = makeJob({ id: 'fail-rec-4', type: 'ReconcileHostedRepository', status: 'Failed', triggeredBy: 'dev-1' });
        const failedUnsupported = makeJob({ id: 'fail-unk-5', type: 'CleanupStorage', status: 'Failed', triggeredBy: 'dev-1' });

        vi.mocked(jobsOpsApi.listProjectJobs).mockResolvedValue({
            data: [ownRunning, otherRunning, failedAnalyze, failedReconcile, failedUnsupported],
            meta: { page: 1, pageSize: 20, totalCount: 5 },
        });

        const wrapper = await mountJobsView('developer', 'dev-1');
        const articles = wrapper.findAll('article');
        expect(articles).toHaveLength(5);

        // Own running job -> Cancel visible
        expect(articles[0]!.text()).toContain('Cancel');
        // Another user's running job -> Cancel hidden for Developer
        expect(articles[1]!.text()).not.toContain('Cancel');
        // Failed AnalyzeProject -> Developer has analysisTrigger -> Retry visible
        expect(articles[2]!.text()).toContain('Retry');
        // Failed ReconcileHostedRepository -> Developer lacks repositoryManage -> Retry hidden
        expect(articles[3]!.text()).not.toContain('Retry');
        // Unsupported job type -> Retry hidden
        expect(articles[4]!.text()).not.toContain('Retry');

        wrapper.unmount();
    });

    it('supports bounded pagination (20/page), keeps one polling timer, ignores stale responses after unmount, and distinguishes load error from empty', async () => {
        let resolveStale!: (v: { data: ProjectJobItem[]; meta: { page: number; pageSize: number; totalCount: number } }) => void;

        vi.mocked(jobsOpsApi.listProjectJobs)
            .mockResolvedValueOnce({
                data: [makeJob({ id: 'active-1', status: 'Running' })],
                meta: { page: 1, pageSize: 20, totalCount: 35 },
            })
            .mockResolvedValueOnce({
                data: [makeJob({ id: 'page2-job', status: 'Completed' })],
                meta: { page: 2, pageSize: 20, totalCount: 35 },
            })
            .mockRejectedValueOnce(new Error('Jobs query failed'))
            .mockImplementationOnce(() => new Promise(r => { resolveStale = r; }));

        const wrapper = await mountJobsView('projectOwner', 'owner-1');
        expect(wrapper.text()).toContain('35');

        // Switch to page 2 -> cancels active poll timer cleanly (page 2 job is Completed)
        const nextBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('next') || b.text().toLowerCase().includes('sau'))!;
        await nextBtn.trigger('click');
        await flushPromises();
        expect(jobsOpsApi.listProjectJobs).toHaveBeenCalledWith('p1', { page: 2, pageSize: 20 });
        expect(wrapper.text()).toContain('page2-jo');

        // Advance timers -> no duplicate timer fired for completed page
        vi.advanceTimersByTime(5000);
        await flushPromises();
        expect(jobsOpsApi.listProjectJobs).toHaveBeenCalledTimes(2);

        // Refresh triggers load error -> shows alert, NOT empty state
        const refreshBtn = wrapper.findAll('button').find(b => b.text().toLowerCase().includes('refresh') || b.text().toLowerCase().includes('làm mới'))!;
        await refreshBtn.trigger('click');
        await flushPromises();
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);

        // Trigger slow request, then unmount before it resolves -> must not throw or schedule timers
        await refreshBtn.trigger('click');
        wrapper.unmount();
        resolveStale({
            data: [makeJob({ id: 'late-active', status: 'Running' })],
            meta: { page: 2, pageSize: 20, totalCount: 35 },
        });
        await flushPromises();
        vi.advanceTimersByTime(5000);
        expect(jobsOpsApi.listProjectJobs).toHaveBeenCalledTimes(4);
    });
});
