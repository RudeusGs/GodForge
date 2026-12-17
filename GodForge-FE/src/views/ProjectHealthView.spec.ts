import { beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { ref } from 'vue';
import ProjectHealthView from './ProjectHealthView.vue';
import { i18n } from '@/i18n';
import type { HealthFindingItem, RevisionHealth } from '@/api/intelligence.api';

const { getHealthMock, loadContextMock, orgRef, projectRef, revisionsRef, selectedCommitRef } = vi.hoisted(() => ({
    getHealthMock: vi.fn(),
    loadContextMock: vi.fn(),
    orgRef: { current: null as unknown },
    projectRef: { current: null as unknown },
    revisionsRef: { current: null as unknown },
    selectedCommitRef: { current: null as unknown },
}));

vi.mock('@/api/intelligence.api', () => ({
    intelligenceApi: {
        getHealth: getHealthMock,
        suppressFinding: vi.fn(),
    },
}));

vi.mock('@/api/repository/repository.api', () => ({
    repositoryApi: {
        blob: vi.fn(),
    },
}));

vi.mock('@/features/intelligence/useProjectContext', () => ({
    useProjectIntelligenceContext: () => ({
        org: orgRef.current,
        project: projectRef.current,
        revisions: revisionsRef.current,
        selectedCommit: selectedCommitRef.current,
        loading: ref(false),
        error: ref(''),
        realtimeVersion: ref(0),
        loadContext: loadContextMock,
        canAnalyze: ref(true),
        canExport: ref(true),
    }),
}));

function makeFinding(index: number, severity: 'critical' | 'warning' | 'info' = 'warning'): HealthFindingItem {
    return {
        id: `finding-${index}`,
        stableFindingKey: `key-${index}`,
        category: 'Maintainability',
        severity,
        ruleCode: `GD-RULE-${String(index).padStart(2, '0')}`,
        filePath: `scripts/item_${index}.gd`,
        nodePath: null,
        message: `Finding message ${index}`,
        recommendation: `Fix item ${index}`,
        isSuppressed: false,
        collaborationStatus: 'open',
        priority: 'medium',
        createdAt: new Date().toISOString(),
    };
}

function makeHealth(findings: HealthFindingItem[]): RevisionHealth {
    return {
        reportId: 'report-1',
        commitSha: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa',
        overallScore: 76,
        structureScore: 80,
        dependencyScore: 75,
        assetScore: 78,
        securityScore: 90,
        maintainabilityScore: 68,
        totalIssues: findings.length,
        ruleSetVersion: '1.0',
        parserVersion: '1.0',
        analysisProfileKey: 'godot-standard',
        executionMode: 'full',
        criticalCount: findings.filter(f => f.severity === 'critical').length,
        warningCount: findings.filter(f => f.severity === 'warning').length,
        infoCount: findings.filter(f => f.severity === 'info').length,
        createdAt: new Date().toISOString(),
        findings,
    };
}

describe('ProjectHealthView pagination', () => {
    beforeEach(() => {
        i18n.global.locale.value = 'vi-VN';
        orgRef.current = ref({ id: 'org-1', name: 'Studio', status: 'active' });
        projectRef.current = ref({ id: 'proj-1', name: 'Demo RPG', status: 'active', currentUserRole: 'projectOwner' });
        revisionsRef.current = ref([{ commitSha: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', shortSha: 'aaaaaaaa', branch: 'main' }]);
        selectedCommitRef.current = ref('');
        loadContextMock.mockImplementation(async () => {
            (selectedCommitRef.current as { value: string }).value = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
            return { commitSha: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa' };
        });
        getHealthMock.mockReset();
    });

    it('paginates findings with default page size 10, switches pages, changes page size, and resets page on filter', async () => {
        const findings = Array.from({ length: 25 }, (_, i) => makeFinding(i + 1, i < 4 ? 'critical' : 'warning'));
        getHealthMock.mockResolvedValue({ data: makeHealth(findings) });

        const wrapper = mount(ProjectHealthView, {
            global: {
                plugins: [i18n],
                stubs: { StudioCodeViewer: true },
            },
        });
        await flushPromises();

        expect(wrapper.findAll('tbody tr')).toHaveLength(10);
        expect(wrapper.text()).toContain('GD-RULE-01');
        expect(wrapper.text()).toContain('GD-RULE-10');
        expect(wrapper.text()).not.toContain('GD-RULE-11');

        // Navigate to page 3 (last 5 rows)
        const pageButtons = wrapper.findAll('nav button');
        const page3Btn = pageButtons.find(b => b.text().trim() === '3');
        expect(page3Btn).toBeTruthy();
        await page3Btn!.trigger('click');

        expect(wrapper.findAll('tbody tr')).toHaveLength(5);
        expect(wrapper.text()).toContain('GD-RULE-21');
        expect(wrapper.text()).toContain('GD-RULE-25');

        // Filtering resets back to page 1
        const criticalBtn = wrapper.findAll('button').find(b => b.text().trim().toLowerCase().includes('nghiêm trọng'));
        expect(criticalBtn).toBeTruthy();
        await criticalBtn!.trigger('click');
        expect(wrapper.findAll('tbody tr')).toHaveLength(4);

        // Reset filter to all & switch page size to 20
        const allBtn = wrapper.findAll('button').find(b => b.text().trim().toLowerCase().includes('mọi mức độ'));
        await allBtn!.trigger('click');
        const sizeSelect = wrapper.find('nav select');
        await sizeSelect.setValue('20');
        expect(wrapper.findAll('tbody tr')).toHaveLength(20);
    });
});
