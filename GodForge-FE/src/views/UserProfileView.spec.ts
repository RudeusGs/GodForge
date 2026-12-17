import { describe, expect, it, vi, beforeEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { createPinia, setActivePinia } from 'pinia';
import UserProfileView from './UserProfileView.vue';
import { i18n } from '@/i18n';
import { profileApi, type ContributionCalendar, type UserProfile } from '@/api/profile.api';
import { useAuthStore } from '@/stores/auth.store';

function makeProfile(username: string, displayName: string): UserProfile {
    return {
        userId: `uid-${username}`,
        username,
        displayName,
        email: null,
        avatarUrl: null,
        bio: 'Godot developer',
        companyName: 'Studio',
        location: 'Vietnam',
        websiteUrl: 'https://godotengine.org',
        socialLinks: [],
        statusEmoji: '🎮',
        statusMessage: 'Building',
        timezone: 'Asia/Ho_Chi_Minh',
        locale: 'vi-VN',
        profileVisibility: 'public',
        showPrivateContributions: false,
        createdAt: '2025-01-01T00:00:00Z',
        followersCount: 2,
        followingCount: 1,
        starredProjectsCount: 1,
        projectsCount: 1,
        repositoriesCount: 1,
        isFollowedByViewer: false,
        isOwner: false,
        readmeMarkdown: '| Area | Stack |\n| --- | --- |\n| Engine | Godot 4 |',
        readmeVersion: 1,
        pinnedItems: [],
        pinnedProjects: [],
        projects: [],
        organizations: [],
    };
}

function makeCalendar(year: number | null, total: number): ContributionCalendar {
    return {
        rangeMode: year ? 'year' : 'last_12_months',
        year,
        startDate: `${year ?? 2025}-01-01`,
        endDate: `${year ?? 2025}-12-31`,
        timezone: 'Asia/Ho_Chi_Minh',
        availableYears: [2026, 2025, 2024],
        totalContributions: total,
        currentStreak: 3,
        longestStreak: 5,
        days: [
            { date: `${year ?? 2025}-01-01`, count: total, level: total > 0 ? 4 : 0 },
            { date: `${year ?? 2025}-01-02`, count: 0, level: 0 },
        ],
        statistics: {
            activeDays: total > 0 ? 1 : 0,
            currentStreak: 3,
            longestStreak: 5,
            monthlyContributions: [{ month: `${year ?? 2025}-01`, count: total }],
            weekdayDistribution: [0, 1, 2, 3, 4, 5, 6].map(d => ({ dayOfWeek: d, count: d === 1 ? total : 0 })),
            mostActiveMonth: `${year ?? 2025}-01`,
            contributedRepositoriesCount: 1,
            contributedProjectsCount: 1,
        },
        activityOverview: {
            repositories: [],
            totalAuthorizedRepositories: 0,
            privateContributionsCount: 0,
            radarAxes: [
                { key: 'commits', supported: true, count: total, percentage: 100 },
                { key: 'pull_requests', supported: false, count: null, percentage: null },
                { key: 'issues', supported: false, count: null, percentage: null },
                { key: 'code_reviews', supported: false, count: null, percentage: null },
            ],
        },
        developerInsights: {
            totalUserInitiatedActions: 4,
            analysesTriggered: 2,
            findingsResolved: 1,
            reviewCommentsCreated: 1,
            reportsExported: 0,
            assetsUploaded: 0,
            projectsCreated: 0,
        },
        historySync: { totalRepositories: 1, completedRepositories: 1, partialRepositories: 0, pendingRepositories: 0 },
        recentActivity: [],
    };
}

describe('UserProfileView resilience, race conditions, and error handling', () => {
    beforeEach(() => {
        setActivePinia(createPinia());
        vi.restoreAllMocks();
        i18n.global.locale.value = 'en-US';
    });

    it('displays an actionable error banner when contributions API fails instead of silently showing 0', async () => {
        vi.spyOn(profileApi, 'getProfileByUsername').mockResolvedValue({ data: makeProfile('rudeus', 'Rudeus') });
        vi.spyOn(profileApi, 'getContributionsByUsername').mockRejectedValue(new Error('Network down'));
        vi.spyOn(profileApi, 'getTimelineByUsername').mockResolvedValue({ data: { groups: [], totalItems: 0, hasMore: false } });

        const router = createRouter({
            history: createMemoryHistory(),
            routes: [{ path: '/u/:username', name: 'userProfile', component: UserProfileView }],
        });
        await router.push('/u/rudeus');
        await router.isReady();

        const wrapper = mount(UserProfileView, { global: { plugins: [router, i18n] } });
        await flushPromises();

        expect(wrapper.text()).toContain('Rudeus');
        expect(wrapper.text()).toContain('Godot 4'); // README table still renders cleanly
        expect(wrapper.find('[role="alert"]').exists()).toBe(true);
    });

    it('ignores stale year-switch responses (Scenario 25) and stale user-switch responses (Scenario 26)', async () => {
        let resolveSlow2024!: (v: { data: ContributionCalendar }) => void;
        const slow2024 = new Promise<{ data: ContributionCalendar }>((res) => { resolveSlow2024 = res; });

        vi.spyOn(profileApi, 'getProfileByUsername').mockImplementation(async (uname) => ({
            data: makeProfile(uname, uname === 'alice' ? 'Alice Dev' : 'Bob Dev'),
        }));
        vi.spyOn(profileApi, 'getTimelineByUsername').mockResolvedValue({ data: { groups: [], totalItems: 0, hasMore: false } });
        vi.spyOn(profileApi, 'getContributionsByUsername').mockImplementation((_uname, opts) => {
            if (opts?.year === 2024) return slow2024;
            if (opts?.year === 2025) return Promise.resolve({ data: makeCalendar(2025, 42) });
            return Promise.resolve({ data: makeCalendar(null, 12) });
        });

        const router = createRouter({
            history: createMemoryHistory(),
            routes: [{ path: '/u/:username', name: 'userProfile', component: UserProfileView }],
        });
        await router.push('/u/alice');
        await router.isReady();

        const auth = useAuthStore();
        auth.initialized = true;

        const wrapper = mount(UserProfileView, { global: { plugins: [router, i18n] } });
        await flushPromises();

        // Click 2024 (slow), immediately click 2025 (fast), then resolve 2024 late -> 2025 MUST win!
        const btn2024 = wrapper.findAll('button').find(b => b.text() === '2024')!;
        const btn2025 = wrapper.findAll('button').find(b => b.text() === '2025')!;
        await btn2024.trigger('click');
        await btn2025.trigger('click');
        await flushPromises();

        resolveSlow2024({ data: makeCalendar(2024, 999) });
        await flushPromises();

        expect(wrapper.text()).toContain('42 Git contributions in 2025');
        expect(wrapper.text()).not.toContain('999');

        // Navigate rapidly to /u/bob -> Bob must render cleanly
        await router.push('/u/bob');
        await flushPromises();
        expect(wrapper.text()).toContain('Bob Dev');
    });
});
