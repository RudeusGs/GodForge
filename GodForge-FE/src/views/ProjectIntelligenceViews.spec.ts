import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { intelligenceApi } from '@/api/intelligence.api';
import { vaultApi } from '@/api/vault.api';
import { collaborationApi } from '@/api/collaboration.api';
import ProjectHealthView from './ProjectHealthView.vue';
import ProjectAssetVaultView from './ProjectAssetVaultView.vue';
import ProjectReportsView from './ProjectReportsView.vue';
import ProjectAiAdvisoryView from './ProjectAiAdvisoryView.vue';
import ProjectRevisionsView from './ProjectRevisionsView.vue';

vi.mock('@/api/workspace/organizations.api', () => ({ organizationsApi: { get: vi.fn() } }));
vi.mock('@/api/workspace/projects.api', () => ({ projectsApi: { get: vi.fn() } }));
vi.mock('@/api/intelligence.api', () => ({
    intelligenceApi: {
        listRevisions: vi.fn(),
        getHealth: vi.fn(),
        suppressFinding: vi.fn(),
        getAiAdvisory: vi.fn(),
        triggerAiAdvisory: vi.fn(),
        compareRevisions: vi.fn(),
        getValidation: vi.fn(),
    },
}));
vi.mock('@/api/vault.api', () => ({
    vaultApi: {
        list: vi.fn(),
        getManifest: vi.fn(),
        validateManifest: vi.fn(),
    },
}));
vi.mock('@/api/collaboration.api', () => ({
    collaborationApi: {
        listReports: vi.fn(),
        getReport: vi.fn(),
        createReport: vi.fn(),
        requestReportDownload: vi.fn(),
    },
}));

const org = { id: 'o1', name: 'Demo Studio', slug: 'demo', currentUserRole: 'organizationOwner', status: 'active', createdAt: '2026-06-01', updatedAt: '2026-06-01', version: 1 };
const project = { id: 'p1', organizationId: 'o1', name: 'Emberfall RPG', slug: 'emberfall', description: 'RPG', visibility: 'private', currentUserRole: 'projectOwner', status: 'active', createdAt: '2026-06-01', updatedAt: '2026-06-01', version: 1 };

async function mountView(component: object, path: string) {
    const router = createRouter({
        history: createMemoryHistory(),
        routes: [
            { path: '/organizations/:organizationId/projects/:projectId', name: 'projectDetail', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/repository', name: 'projectRepository', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/members', name: 'projectMembers', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/settings', name: 'projectSettings', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/findings', name: 'projectFindings', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/assets', name: 'projectAssets', component: { template: '<div />' } },
            { path: '/organizations/:organizationId/projects/:projectId/health', name: 'projectHealth', component },
            { path: '/organizations/:organizationId/projects/:projectId/ai-advisory', name: 'projectAiAdvisory', component },
            { path: '/organizations/:organizationId/projects/:projectId/vault', name: 'projectAssetVault', component },
            { path: '/organizations/:organizationId/projects/:projectId/reports', name: 'projectReports', component },
            { path: '/organizations/:organizationId/projects/:projectId/revisions', name: 'projectRevisions', component },
        ],
    });
    await router.push(path);
    const wrapper = mount(component, { global: { plugins: [router] } });
    await flushPromises();
    return wrapper;
}

describe('Project Intelligence Views (M4–M9)', () => {
    beforeEach(() => {
        vi.resetAllMocks();
        vi.mocked(organizationsApi.get).mockResolvedValue({ data: org });
        vi.mocked(projectsApi.get).mockResolvedValue({ data: project });
        vi.mocked(intelligenceApi.listRevisions).mockResolvedValue({
            data: [{
                snapshotId: 's1', commitSha: 'abcdef1234567890', shortSha: 'abcdef12', branch: 'main',
                status: 'Ready', validationStatus: 'warning', godotVersion: '4.3', overallHealthScore: 88,
                sceneCount: 3, scriptCount: 4, assetCount: 5, findingCount: 1, createdAt: '2026-06-01T00:00:00Z',
            }],
        });
    });

    it('renders deterministic health scores and findings', async () => {
        vi.mocked(intelligenceApi.getHealth).mockResolvedValue({
            data: {
                reportId: 'r1', commitSha: 'abcdef1234567890', overallScore: 88,
                structureScore: 95, dependencyScore: 80, assetScore: 90, securityScore: 100, maintainabilityScore: 85,
                totalIssues: 1, criticalCount: 1, warningCount: 0, infoCount: 0,
                parserVersion: '1.0.0', ruleSetVersion: '1.0.0', analysisProfileKey: 'current-default-v1', executionMode: 'full',
                createdAt: '2026-06-01T00:00:00Z',
                findings: [{
                    id: 'f1', stableFindingKey: 'k1', ruleCode: 'GODOT_RESOURCE_MISSING', category: 'Dependency',
                    severity: 'critical', filePath: 'scenes/overworld.tscn', nodePath: null,
                    message: 'Missing res://missing.tres', recommendation: 'Restore file',
                    isSuppressed: false, collaborationStatus: 'open', priority: 'high',
                    assigneeUserId: null, dueDate: null, createdAt: '2026-06-01T00:00:00Z',
                }],
            },
        });
        const wrapper = await mountView(ProjectHealthView, '/organizations/o1/projects/p1/health');
        expect(wrapper.text()).toContain('88');
        expect(wrapper.text()).toContain('GODOT_RESOURCE_MISSING');
        expect(wrapper.text()).toContain('scenes/overworld.tscn');
        wrapper.unmount();
    });

    it('shows the localized issue name as the primary finding text and keeps the rule code secondary', async () => {
        vi.mocked(intelligenceApi.getHealth).mockResolvedValue({
            data: {
                reportId: 'r1', commitSha: 'abcdef1234567890', overallScore: 88,
                structureScore: 95, dependencyScore: 80, assetScore: 90, securityScore: 100, maintainabilityScore: 85,
                totalIssues: 1, criticalCount: 1, warningCount: 0, infoCount: 0,
                parserVersion: '1.0.0', ruleSetVersion: '1.0.0', analysisProfileKey: 'current-default-v1', executionMode: 'full',
                createdAt: '2026-06-01T00:00:00Z',
                findings: [{
                    id: 'f1', stableFindingKey: 'k1', ruleCode: 'GODOT_RESOURCE_MISSING', category: 'Dependency',
                    severity: 'critical', filePath: 'scenes/overworld.tscn', nodePath: null,
                    message: 'Missing res://missing.tres', recommendation: 'Restore file',
                    isSuppressed: false, collaborationStatus: 'open', priority: 'high',
                    assigneeUserId: null, dueDate: null, createdAt: '2026-06-01T00:00:00Z',
                }],
            },
        });
        const wrapper = await mountView(ProjectHealthView, '/organizations/o1/projects/p1/health');
        const issueCell = wrapper.get('.health-findings-table tbody tr td:nth-child(2)');
        const issueText = issueCell.text();
        // The natural localized issue name leads the cell.
        expect(issueText).toContain('Missing Resource Reference');
        // The technical rule code is present but demoted to the secondary line.
        expect(issueText).toContain('GODOT_RESOURCE_MISSING');
        const paragraphs = issueCell.findAll('p');
        expect(paragraphs[0]!.text()).toBe('Missing Resource Reference');
        expect(paragraphs[1]!.text()).toBe('GODOT_RESOURCE_MISSING');
        wrapper.unmount();
    });

    it('renders a compact summary strip with the severity breakdown instead of oversized score cards', async () => {
        vi.mocked(intelligenceApi.getHealth).mockResolvedValue({
            data: {
                reportId: 'r1', commitSha: 'abcdef1234567890', overallScore: 88,
                structureScore: 95, dependencyScore: 80, assetScore: 90, securityScore: 100, maintainabilityScore: 85,
                totalIssues: 5, criticalCount: 2, warningCount: 2, infoCount: 1,
                parserVersion: '1.0.0', ruleSetVersion: '1.0.0', analysisProfileKey: 'current-default-v1', executionMode: 'full',
                createdAt: '2026-06-01T00:00:00Z',
                findings: [],
            },
        });
        const wrapper = await mountView(ProjectHealthView, '/organizations/o1/projects/p1/health');
        const summary = wrapper.get('.health-summary');
        expect(summary.text()).toContain('88');
        // The severity breakdown is a compact definition list, not a grid of large cards.
        expect(summary.findAll('dt').length).toBe(3);
        expect(summary.text()).toContain('2');
        // Category scores are inline meters, not blocks with oversized headings.
        expect(wrapper.findAll('.health-category').length).toBe(5);
        expect(wrapper.find('.health-metrics').exists()).toBe(false);
        wrapper.unmount();
    });

    it('renders Asset Vault items and validates manifest', async () => {
        vi.mocked(vaultApi.list).mockResolvedValue({
            data: [{
                id: 'v1', projectId: 'p1', logicalPath: 'res://assets/hero.png', displayName: 'hero.png',
                visibility: 'owner', ownerUserId: 'u1', currentVersionNumber: 1, status: 'Active',
                latestMimeType: 'image/png', latestSha256: 'deadbeef12345678', latestQuarantineStatus: 'Clean',
                version: 1, createdAt: '2026-06-01T00:00:00Z', updatedAt: '2026-06-01T00:00:00Z',
            }],
        });
        vi.mocked(vaultApi.getManifest).mockResolvedValue({ data: [] });
        vi.mocked(vaultApi.validateManifest).mockResolvedValue({ data: { isValid: true, totalEntries: 1, errors: [] } });

        const wrapper = await mountView(ProjectAssetVaultView, '/organizations/o1/projects/p1/vault');
        expect(wrapper.text()).toContain('res://assets/hero.png');
        expect(wrapper.text()).toContain('owner');
        await wrapper.findAll('button').find(b => b.text().includes('Validate checksums'))!.trigger('click');
        await flushPromises();
        expect(wrapper.text()).toContain('Manifest valid');
        wrapper.unmount();
    });

    it('queues async technical reports in PDF/JSON/CSV formats', async () => {
        vi.mocked(collaborationApi.listReports).mockResolvedValue({ data: [] });
        vi.mocked(collaborationApi.createReport).mockResolvedValue({
            data: { id: 'rep1', format: 'pdf', status: 'Processing', headCommitSha: 'abcdef1234567890', createdAt: '2026-06-01T00:00:00Z' },
        });
        vi.mocked(collaborationApi.getReport).mockResolvedValue({
            data: { id: 'rep1', format: 'pdf', status: 'Ready', headCommitSha: 'abcdef1234567890', sha256Checksum: 'abc1234567890', createdAt: '2026-06-01T00:00:00Z' },
        });

        const wrapper = await mountView(ProjectReportsView, '/organizations/o1/projects/p1/reports');
        await wrapper.find('form').trigger('submit');
        await flushPromises();
        expect(collaborationApi.createReport).toHaveBeenCalledWith('p1', expect.objectContaining({ format: 'pdf' }), expect.any(String));
        expect(wrapper.text()).toContain('Queued PDF report export job');
        wrapper.unmount();
    });

    it('renders structured Gemini AI advisory summary, findings, and evidence refs', async () => {
        vi.mocked(intelligenceApi.getAiAdvisory).mockResolvedValue({
            data: {
                advisory: {
                    id: 'ai1',
                    projectId: 'p1',
                    repositoryId: 'r1',
                    commitSha: 'abcdef1234567890',
                    status: 'Completed',
                    provider: 'Gemini',
                    model: 'gemini-flash-lite-latest',
                    promptVersion: 'v1.0',
                    summary: 'Emberfall RPG architecture is modular with one duplicate texture asset to consolidate.',
                    inputTokenCount: 420,
                    outputTokenCount: 180,
                    startedAt: '2026-06-01T00:00:00Z',
                    completedAt: '2026-06-01T00:00:01Z',
                },
                findings: [{
                    id: 'af1',
                    category: 'Asset Hygiene',
                    severity: 'warning',
                    title: 'Duplicate icon texture detected',
                    description: 'Consolidate ember_icon_copy.png into ember_icon.png.',
                    recommendation: 'Remove duplicate texture.',
                    confidence: 0.92,
                    evidenceRefsJson: JSON.stringify(['assets/textures/ember_icon_copy.png']),
                    status: 'open',
                    createdAt: '2026-06-01T00:00:01Z',
                }],
            },
        });

        const wrapper = await mountView(ProjectAiAdvisoryView, '/organizations/o1/projects/p1/ai-advisory');
        expect(wrapper.text()).toContain('gemini-flash-lite-latest');
        expect(wrapper.text()).toContain('Duplicate icon texture detected');
        expect(wrapper.text()).toContain('assets/textures/ember_icon_copy.png');
        wrapper.unmount();
    });

    it('compares the HEAD revision against the OLDEST other revision, not an adjacent one', async () => {
        // Three analyzed revisions. The comparison must span the whole history:
        // HEAD (c3) against the oldest non-HEAD revision (c1). Selecting the
        // adjacent middle commit (c2) silently produces a meaningless comparison
        // that looks like a healthy, empty diff.
        const revision = (sha: string, score: number) => ({
            snapshotId: `s-${sha}`, commitSha: sha, shortSha: sha.slice(0, 8), branch: 'main',
            status: 'Ready', validationStatus: 'valid', godotVersion: '4.3', overallHealthScore: score,
            sceneCount: 3, scriptCount: 4, assetCount: 5, findingCount: 1, createdAt: '2026-06-01T00:00:00Z',
        });
        vi.mocked(intelligenceApi.listRevisions).mockResolvedValue({
            data: [revision('c3commit', 98), revision('c2commit', 92), revision('c1commit', 88)],
        });
        vi.mocked(intelligenceApi.compareRevisions).mockResolvedValue({
            data: {
                baseCommitSha: 'c1commit', headCommitSha: 'c3commit',
                baseHealthScore: 88, headHealthScore: 98, healthScoreDelta: 10,
                newFindings: [], resolvedFindings: [], sceneChanges: [],
            },
        } as never);

        const wrapper = await mountView(ProjectRevisionsView, '/organizations/o1/projects/p1/revisions');
        await flushPromises();

        const compareBtn = wrapper.findAll('button').find(b => b.text().includes('Compare revisions'));
        expect(compareBtn).toBeDefined();
        expect((compareBtn!.element as HTMLButtonElement).disabled).toBe(false);

        await compareBtn!.trigger('click');
        await flushPromises();

        expect(intelligenceApi.compareRevisions).toHaveBeenCalledWith('p1', 'c1commit', 'c3commit');
        wrapper.unmount();
    });
});
