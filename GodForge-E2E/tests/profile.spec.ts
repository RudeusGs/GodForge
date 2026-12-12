import { test, expect } from '@playwright/test';

const stamp = '2026-10-01T00:00:00Z';

const sampleReadme = `# Hi there, I'm RudeusGs 👋

## 🛠️ Technologies & tools

| Area | Technologies |
| --- | --- |
| Languages | C#, TypeScript, GDScript |
| Backend | ASP.NET Core, Entity Framework Core |
| Databases | PostgreSQL, SQL Server |

- [x] Shipped GodForge Profile Audit
- [ ] More Godot tools
`;

const publicProfile = {
  userId: 'u-rudeus',
  username: 'rudeus',
  displayName: 'RudeusGs',
  email: null,
  avatarUrl: null,
  bio: 'Backend & Godot developer',
  companyName: 'GodForge',
  location: 'Vietnam',
  websiteUrl: 'https://godotengine.org',
  socialLinks: [{ label: 'GitHub', url: 'https://github.com/RudeusGs' }],
  statusEmoji: '🎮',
  statusMessage: 'Building GodForge',
  timezone: 'Asia/Ho_Chi_Minh',
  locale: 'vi-VN',
  profileVisibility: 'public',
  showPrivateContributions: true,
  createdAt: stamp,
  followersCount: 5,
  followingCount: 3,
  starredProjectsCount: 2,
  projectsCount: 2,
  repositoriesCount: 1,
  isFollowedByViewer: false,
  isOwner: false,
  readmeMarkdown: sampleReadme,
  readmeVersion: 2,
  pinnedItems: [],
  pinnedProjects: [],
  projects: [],
  organizations: [],
};

const sampleCalendar = {
  rangeMode: 'last_12_months',
  year: null,
  startDate: '2025-11-29',
  endDate: '2026-11-28',
  timezone: 'Asia/Ho_Chi_Minh',
  availableYears: [2026, 2025, 2024],
  totalContributions: 18,
  currentStreak: 4,
  longestStreak: 7,
  days: [
    { date: '2026-11-25', count: 3, level: 2 },
    { date: '2026-11-26', count: 6, level: 4 },
    { date: '2026-11-27', count: 4, level: 3 },
    { date: '2026-11-28', count: 5, level: 3 },
  ],
  statistics: {
    activeDays: 4,
    currentStreak: 4,
    longestStreak: 7,
    monthlyContributions: [{ month: '2026-11', count: 18 }],
    weekdayDistribution: [0, 1, 2, 3, 4, 5, 6].map((d) => ({ dayOfWeek: d, count: d === 4 ? 6 : 2 })),
    mostActiveMonth: '2026-11',
    contributedRepositoriesCount: 1,
    contributedProjectsCount: 1,
  },
  activityOverview: {
    repositories: [],
    totalAuthorizedRepositories: 0,
    privateContributionsCount: 18,
    radarAxes: [
      { key: 'commits', supported: true, count: 18, percentage: 100 },
      { key: 'pull_requests', supported: false, count: null, percentage: null },
      { key: 'issues', supported: false, count: null, percentage: null },
      { key: 'code_reviews', supported: false, count: null, percentage: null },
    ],
  },
  developerInsights: {
    totalUserInitiatedActions: 5,
    analysesTriggered: 3,
    findingsResolved: 2,
    reviewCommentsCreated: 0,
    reportsExported: 0,
    assetsUploaded: 0,
    projectsCreated: 0,
  },
  historySync: { totalRepositories: 1, completedRepositories: 1, partialRepositories: 0, pendingRepositories: 0 },
  recentActivity: [],
};

test.describe('User Profile System E2E (Public Routing, GFM Tables, Tabs, i18n, Resilience)', () => {
  test('PROFILE-E2E-001: anonymous visitor can view public /u/:username without login redirect, renders GFM technology table, contribution history, and tabs', async ({ page, context }) => {
    await context.route('**/api/v1/**', async (route) => {
      const url = new URL(route.request().url());
      const path = url.pathname.replace('/api/v1', '');
      const reply = (data: unknown, status = 200) =>
        route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ data }) });

      if (path === '/auth/refresh') return route.fulfill({ status: 401, contentType: 'application/json', body: JSON.stringify({ error: { code: 'UNAUTHORIZED' } }) });
      if (path === '/profiles/rudeus') return reply(publicProfile);
      if (path === '/profiles/rudeus/contributions') return reply(sampleCalendar);
      if (path === '/profiles/rudeus/timeline') {
        return reply({
          groups: [
            {
              month: '2026-11',
              totalCount: 18,
              items: [
                {
                  date: '2026-11-28',
                  month: '2026-11',
                  category: 'git',
                  contributionType: 'commit_created',
                  count: 18,
                  projectId: null,
                  organizationId: null,
                  repositoryId: null,
                  projectName: null,
                  repositoryName: null,
                  isPrivateAnonymous: true,
                },
              ],
            },
          ],
          totalItems: 1,
          nextCursor: null,
          hasMore: false,
        });
      }
      if (path === '/profiles/rudeus/followers') return reply({ items: [], page: 1, pageSize: 20, totalCount: 0, hasMore: false });
      return reply({});
    });

    await page.goto('/u/rudeus');

    // Must stay on /u/rudeus (NOT redirected to /login!) and render public header with Sign In
    await expect(page).toHaveURL(/\/u\/rudeus$/);
    await expect(page.getByRole('heading', { name: 'RudeusGs', exact: true })).toBeVisible();
    await expect(page.getByText('@rudeus')).toBeVisible();

    // Verify GFM technology table rendered as real HTML table (not raw pipe characters)
    await expect(page.locator('.gf-markdown table')).toBeVisible();
    await expect(page.locator('.gf-markdown td', { hasText: 'PostgreSQL, SQL Server' })).toBeVisible();

    // Only the commits axis has provider data; no misleading radar polygon or social follow CTA.
    await expect(page.locator('svg[role="img"] polygon')).toHaveCount(0);
    await expect(page.getByRole('button', { name: /^(Follow|Theo dõi)$/i })).toHaveCount(0);

    // Switch tab to Activity and verify URL query persists
    await page.getByRole('button', { name: /Activity|Hoạt động/i }).first().click();
    await expect(page).toHaveURL(/\/u\/rudeus\?tab=activity/);

    // Switch language toggle EN <-> VI cleanly
    const langBtn = page.getByRole('button', { name: /EN|VI/i }).first();
    if (await langBtn.isVisible()) {
      await langBtn.click();
    }
  });

  test('PROFILE-E2E-002: contribution API failure renders actionable error banner and recovers on retry', async ({ page, context }) => {
    let failContrib = true;
    await context.route('**/api/v1/**', async (route) => {
      const url = new URL(route.request().url());
      const path = url.pathname.replace('/api/v1', '');
      const reply = (data: unknown, status = 200) =>
        route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ data }) });

      if (path === '/auth/refresh') return route.fulfill({ status: 401, contentType: 'application/json', body: JSON.stringify({ error: { code: 'UNAUTHORIZED' } }) });
      if (path === '/profiles/rudeus') return reply(publicProfile);
      if (path === '/profiles/rudeus/contributions') {
        if (failContrib) {
          failContrib = false;
          return route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: { code: 'HOSTED_GIT_UNAVAILABLE' } }) });
        }
        return reply(sampleCalendar);
      }
      if (path === '/profiles/rudeus/timeline') return reply({ groups: [], totalItems: 0, hasMore: false });
      return reply({});
    });

    await page.goto('/u/rudeus');
    await expect(page.getByRole('heading', { name: 'RudeusGs', exact: true })).toBeVisible();
    await expect(page.locator('[role="alert"]').first()).toBeVisible();

    // Click Retry -> recovers and displays 18 contributions
    await page.getByRole('button', { name: /Retry|Thử lại/i }).first().click();
    await expect(page.getByRole('heading', { name: /18/ })).toBeVisible();
  });
});
