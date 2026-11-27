import { flushPromises, mount } from '@vue/test-utils';
import { AxiosError } from 'axios';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { i18n, setAppLocale } from '@/i18n';
import ProjectRepositoryView from './ProjectRepositoryView.vue';

const { mockRepositoryApi } = vi.hoisted(() => ({
    mockRepositoryApi: {
        get: vi.fn(),
        provision: vi.fn(),
        reconfigureHosted: vi.fn(),
        abandonFailedHosted: vi.fn(),
        recoverHosted: vi.fn(),
        operation: vi.fn(),
        synchronize: vi.fn(),
        link: vi.fn(),
        gitIdentity: vi.fn(),
        provisionGitIdentity: vi.fn(),
        listSshKeys: vi.fn(),
        addSshKey: vi.fn(),
        deleteSshKey: vi.fn(),
        generateGitCredentials: vi.fn(),
        bindIdentity: vi.fn(),
        protection: vi.fn(),
        protect: vi.fn(),
        branches: vi.fn(),
        commits: vi.fn(),
        tree: vi.fn(),
        blob: vi.fn(),
    },
}));

vi.mock('@/api/repository/repository.api', () => ({ repositoryApi: mockRepositoryApi }));
vi.mock('@/features/workspace/projectWorkspace', async () => {
    const { computed, ref } = await import('vue');
    return {
        useProjectWorkspace: () => ({
            data: ref({
                org: { id: 'org-1', name: 'Studio', slug: 'studio', status: 'active', currentUserRole: 'organizationOwner' },
                project: { id: 'proj-1', organizationId: 'org-1', name: 'Emberfall', slug: 'emberfall', status: 'active', visibility: 'private', currentUserRole: 'projectOwner' },
            }),
            loading: ref(false),
            error: ref(''),
            load: vi.fn(),
            mutable: computed(() => true),
            manager: computed(() => true),
        }),
    };
});
vi.mock('vue-router', () => ({
    useRoute: () => ({
        params: { organizationId: 'org-1', projectId: 'proj-1' },
        query: {},
        path: '/organizations/org-1/projects/proj-1/repository',
    }),
    useRouter: () => ({ push: vi.fn() }),
}));

function notConnectedError() {
    return new AxiosError('Not Found', undefined, undefined, undefined, {
        status: 404,
        statusText: 'Not Found',
        headers: {},
        config: {} as never,
        data: { error: { code: 'REPOSITORY_NOT_CONNECTED', message: 'Not connected' } },
    });
}

describe('ProjectRepositoryView onboarding and failure recovery UX', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        setAppLocale('vi-VN');
        mockRepositoryApi.gitIdentity.mockResolvedValue({
            data: {
                automaticProvisioningEnabled: true,
                status: 'Ready',
                source: 'Automatic',
                username: 'gf-studio-12345678',
                providerUrl: 'http://localhost:13000',
                canRetryProvisioning: false,
            },
        });
        mockRepositoryApi.listSshKeys.mockResolvedValue({ data: [] });
    });

    it('renders clean 2-option setup without manual Forgejo token prompt', async () => {
        mockRepositoryApi.get.mockRejectedValue(notConnectedError());

        const wrapper = mount(ProjectRepositoryView, {
            global: {
                plugins: [i18n],
                stubs: {
                    ResourceState: { template: '<div><slot /></div>' },
                    StudioCodeViewer: true,
                    SplitPane: true,
                },
            },
        });
        await flushPromises();

        const text = wrapper.text();
        expect(text).toContain('Tạo kho mã nguồn mới');
        expect(text).toContain('Kết nối kho mã nguồn có sẵn');
        expect(text).not.toContain('PersonalVerificationToken');
        expect(wrapper.find('input[type="password"]').exists()).toBe(false);
    });

    it('renders recoverable Vietnamese failure workspace without raw error codes or enums', async () => {
        mockRepositoryApi.get.mockResolvedValue({
            data: {
                id: 'repo-1',
                projectId: 'proj-1',
                mode: 'InternalHosted',
                provider: 'Forgejo',
                cloneUrl: '',
                hostedName: 'emberfall',
                defaultBranch: 'main',
                status: 'ProvisioningFailed',
                autoAnalyzeEnabled: false,
                lastErrorCode: 'FORGEJO_UNAVAILABLE',
            },
        });

        const wrapper = mount(ProjectRepositoryView, {
            global: {
                plugins: [i18n],
                stubs: {
                    ResourceState: { template: '<div><slot /></div>' },
                    StudioCodeViewer: true,
                    SplitPane: true,
                },
            },
        });
        await flushPromises();

        const text = wrapper.text();
        expect(text).toContain('Chưa thể tạo kho mã nguồn');
        expect(text).toContain('Thử lại');
        expect(text).toContain('Chỉnh sửa thông tin');
        expect(text).toContain('Kết nối kho mã nguồn khác');
        expect(text).toContain('Hủy thiết lập lỗi');
        // Zero raw backend error codes or raw enum values
        expect(text).not.toContain('FORGEJO_UNAVAILABLE');
        expect(text).not.toContain('ProvisioningFailed');
    });

    it('renders explicit state-checking workspace when RecoveryRequired', async () => {
        mockRepositoryApi.get.mockResolvedValue({
            data: {
                id: 'repo-1',
                projectId: 'proj-1',
                mode: 'InternalHosted',
                provider: 'Forgejo',
                cloneUrl: '',
                hostedName: 'emberfall',
                defaultBranch: 'main',
                status: 'RecoveryRequired',
                autoAnalyzeEnabled: false,
                lastErrorCode: 'REPOSITORY_RECOVERY_REQUIRED',
            },
        });

        const wrapper = mount(ProjectRepositoryView, {
            global: {
                plugins: [i18n],
                stubs: {
                    ResourceState: { template: '<div><slot /></div>' },
                    StudioCodeViewer: true,
                    SplitPane: true,
                },
            },
        });
        await flushPromises();

        const text = wrapper.text();
        expect(text).toContain('Đang kiểm tra trạng thái kho mã nguồn trước khi tiếp tục');
        expect(text).toContain('Kiểm tra & khôi phục kho');
        expect(text).not.toContain('REPOSITORY_RECOVERY_REQUIRED');
        expect(text).not.toContain('RecoveryRequired');
    });
});
