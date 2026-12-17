import { test, expect, type BrowserContext } from '@playwright/test';

const stamp = '2026-10-01T00:00:00Z';
const COMMIT_SHA = '1111111111111111111111111111111111111111';

async function setupStudioContract(context: BrowserContext) {
  const counts = {
    orgGet: 0,
    notificationsGet: 0,
    blobGet: 0,
    aiGetLocales: [] as string[],
    aiPostPayloads: [] as Record<string, unknown>[],
    reportPostPayloads: [] as Record<string, unknown>[],
  };

  await context.route('**/api/v1/**', async (route) => {
    const url = new URL(route.request().url());
    const path = url.pathname.replace('/api/v1', '');
    const reply = (data: unknown, status = 200, meta?: unknown) =>
      route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ data, meta }) });
    const page = (data: unknown[]) => reply(data, 200, { page: 1, pageSize: 20, totalCount: data.length });

    if (path === '/auth/refresh') {
      return reply({
        user: { id: 'u-arch', email: 'arch@example.test', displayName: 'Architect User', status: 'active', emailVerifiedAt: stamp, createdAt: stamp, version: 1 },
        accessToken: 'memory-token',
        accessTokenExpiresAt: '2099-01-01T00:00:00Z',
        refreshTokenExpiresAt: '2099-01-01T00:00:00Z',
        session: { id: 's1', expiresAt: '2099-01-01T00:00:00Z', createdAt: stamp, current: true },
      });
    }
    if (path === '/users/me/settings') {
      return reply({ theme: 'light', notificationInApp: true, notificationEmail: true, notificationDigest: 'off', version: 1, createdAt: stamp, updatedAt: stamp });
    }
    if (path === '/notifications') {
      counts.notificationsGet++;
      return reply([]);
    }
    if (path === '/organizations') {
      return page([{ id: 'org-1', name: 'Blueprint Studio', slug: 'blueprint', currentUserRole: 'organizationOwner', status: 'active', createdAt: stamp, updatedAt: stamp, version: 1 }]);
    }
    if (path === '/organizations/org-1') {
      counts.orgGet++;
      return reply({ id: 'org-1', name: 'Blueprint Studio', slug: 'blueprint', currentUserRole: 'organizationOwner', status: 'active', createdAt: stamp, updatedAt: stamp, version: 1 });
    }
    if (path === '/projects') {
      return page([{ id: 'proj-1', organizationId: 'org-1', name: 'Emberfall', slug: 'emberfall', description: 'Godot RPG', visibility: 'private', currentUserRole: 'projectOwner', status: 'active', createdAt: stamp, updatedAt: stamp, version: 1 }]);
    }
    if (path === '/projects/proj-1') {
      return reply({ id: 'proj-1', organizationId: 'org-1', name: 'Emberfall', slug: 'emberfall', description: 'Godot RPG', visibility: 'private', currentUserRole: 'projectOwner', status: 'active', createdAt: stamp, updatedAt: stamp, version: 1 });
    }
    if (path === '/projects/proj-1/dashboard') {
      return reply({
        projectId: 'proj-1', godotVersion: '4.3', repositoryStatus: 'Ready', latestCommitSha: COMMIT_SHA,
        latestHealthScore: 94, structureScore: 95, dependencyScore: 92, assetScore: 94, securityScore: 100, maintainabilityScore: 89,
        sceneCount: 6, scriptCount: 12, assetCount: 18, cycleCount: 0, vaultAssetCount: 2,
        openFindings: 1, criticalFindings: 0, warningFindings: 1, resolvedFindings: 4,
        healthTrend: [{ commitSha: COMMIT_SHA, shortSha: '11111111', score: 94, createdAt: stamp }],
        recentJobs: [{ id: 'j1', type: 'Analysis', status: 'Completed', progress: 100, createdAt: stamp }],
        recentActivity: Array.from({ length: 12 }, (_, i) => ({ id: `a${i}`, action: `analysis.completed.${i}`, createdAt: stamp })),
      });
    }
    if (path === '/projects/proj-1/revisions') {
      return reply([{ snapshotId: 'snap-1', commitSha: COMMIT_SHA, shortSha: '11111111', branch: 'main', status: 'Ready', validationStatus: 'valid', godotVersion: '4.3', overallHealthScore: 94, sceneCount: 6, scriptCount: 12, assetCount: 18, findingCount: 1, createdAt: stamp }]);
    }
    if (path.startsWith(`/projects/proj-1/revisions/${COMMIT_SHA}/graph`)) {
      return reply({
        graphSnapshotId: 'g1', commitSha: COMMIT_SHA, graphHash: 'h1',
        totalNodes: 3, totalEdges: 2, cycleCount: 0, isTruncated: false, focusNodeKey: null, impactMode: false, impactedNodeKeys: [],
        nodes: [
          { nodeKey: 'res://scenes/main.tscn', nodeType: 'scene', filePath: 'res://scenes/main.tscn', label: 'main.tscn', inDegree: 0, outDegree: 2, isMissing: false, inCycle: false },
          { nodeKey: 'res://scripts/player.gd', nodeType: 'script', filePath: 'res://scripts/player.gd', label: 'player.gd', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false },
          { nodeKey: 'res://scripts/enemy.gd', nodeType: 'script', filePath: 'res://scripts/enemy.gd', label: 'enemy.gd', inDegree: 1, outDegree: 0, isMissing: false, inCycle: false },
        ],
        edges: [
          { sourceNodeKey: 'res://scenes/main.tscn', targetNodeKey: 'res://scripts/player.gd', relation: 'script', weight: 1 },
          { sourceNodeKey: 'res://scenes/main.tscn', targetNodeKey: 'res://scripts/enemy.gd', relation: 'script', weight: 1 },
        ],
      });
    }
    if (path === '/projects/proj-1/repository') {
      return reply({ id: 'r1', projectId: 'proj-1', mode: 'InternalHosted', provider: 'Forgejo', cloneUrl: 'http://localhost:13000/org/emberfall.git', defaultBranch: 'main', status: 'Ready', autoAnalyzeEnabled: true });
    }
    if (path === '/projects/proj-1/repository/branches') {
      return reply([{ name: 'main', commitSha: COMMIT_SHA, isDefault: true, isProtected: false }]);
    }
    if (path === '/projects/proj-1/repository/tree') {
      return reply({
        commitSha: COMMIT_SHA,
        entries: [
          { name: 'project.godot', path: 'project.godot', type: 'blob', size: 120, sha: 'a'.repeat(40) },
          { name: 'scripts/player.gd', path: 'scripts/player.gd', type: 'blob', size: 220, sha: 'b'.repeat(40) },
        ],
      });
    }
    if (path === '/projects/proj-1/repository/blob') {
      counts.blobGet++;
      const filePath = url.searchParams.get('path') ?? 'scripts/player.gd';
      return reply({
        commitSha: COMMIT_SHA,
        path: filePath,
        content: 'extends CharacterBody2D\nconst SPEED := 240.0\nfunc _physics_process(delta: float) -> void:\n\tpass\n',
        size: 98,
      });
    }
    if (path.endsWith('/ai-advisory')) {
      if (route.request().method() === 'POST') {
        const body = route.request().postDataJSON() as Record<string, unknown>;
        counts.aiPostPayloads.push(body);
        return reply({ jobId: 'job-ai-vi-12345678' }, 202);
      }
      const reqLocale = url.searchParams.get('locale') ?? 'en-US';
      counts.aiGetLocales.push(reqLocale);
      const enRun = {
        id: 'ai-en-1', projectId: 'proj-1', repositoryId: 'r1', commitSha: COMMIT_SHA,
        provider: 'gemini', model: 'gemini-3.8-flash', status: 'completed',
        summary: 'English architecture overview for Emberfall.',
        startedAt: stamp, completedAt: stamp, promptVersion: 'health-overview-v2',
        inputTokenCount: 240, outputTokenCount: 90, outputLocale: 'en-US', isLegacyLocale: false,
      };
      if (reqLocale === 'vi-VN') {
        return reply({
          advisory: null,
          findings: [],
          requestedLocale: 'vi-VN',
          matchedRequestedLocale: false,
          availableLocales: ['en-US'],
          hasLegacyAdvisory: false,
          alternateAdvisory: enRun,
          alternateFindings: [],
        });
      }
      return reply({
        advisory: enRun,
        findings: [],
        requestedLocale: 'en-US',
        matchedRequestedLocale: true,
        availableLocales: ['en-US'],
        hasLegacyAdvisory: false,
      });
    }
    if (path === '/projects/proj-1/reports' && route.request().method() === 'POST') {
      const body = route.request().postDataJSON() as Record<string, unknown>;
      counts.reportPostPayloads.push(body);
      return reply({
        id: 'rep-vi-1', format: body.format ?? 'pdf', status: 'Processing',
        headCommitSha: COMMIT_SHA, outputLocale: body.outputLocale ?? 'en-US',
        includeAiAdvisory: body.includeAiAdvisory ?? true, createdAt: stamp,
      }, 202);
    }
    if (path.includes('/scripts') || path.includes('/scenes') || path.includes('/findings') || path.includes('/jobs') || path.includes('/reports') || path.includes('/vault')) {
      return reply([]);
    }
    return reply({});
  });

  return counts;
}

test.describe('Frontend Architecture Invariants (Shell Persistence, Scroll Isolation, Zero Duplicate Nav, SplitPane, State Preservation)', () => {
  test('ARCH-001: persistent shell never remounts header/sidebar, never duplicates nav bars, and deduplicates org/notification requests', async ({ page, context }) => {
    const counts = await setupStudioContract(context);
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/organizations/org-1/projects/proj-1');
    await expect(page.getByRole('heading', { name: 'Emberfall', exact: true })).toBeVisible();

    // Mark DOM identity of header and primary navigation rail
    await page.evaluate(() => {
      (window as unknown as Record<string, unknown>).__headerRef = document.querySelector('header.workspace-topbar');
      (window as unknown as Record<string, unknown>).__railRef = document.querySelector('#workspace-navigation');
    });

    // Zero duplicate horizontal section nav bars
    await expect(page.getByRole('navigation', { name: 'Project sections' })).toHaveCount(0);
    await expect(page.getByRole('navigation', { name: 'Organization sections' })).toHaveCount(0);

    const initialNotifications = counts.notificationsGet;
    const initialOrgGet = counts.orgGet;

    // Navigate across multiple project tools via unified sidebar
    const nav = page.getByRole('navigation', { name: 'Navigation', exact: true });
    await page.getByRole('main').getByRole('link', { name: 'Open Dependency Canvas', exact: true }).click();
    await expect(page).toHaveURL(/\/graph$/);
    // Default Architecture mode collapses the 3 fixture files (scenes/main.tscn, scripts/player.gd, scripts/enemy.gd) into 2 module nodes.
    await expect(page.locator('.vue-flow__node')).toHaveCount(2);

    await nav.getByRole('link', { name: 'Repository', exact: true }).click();
    await expect(page).toHaveURL(/\/repository$/);
    await expect(page.getByRole('button', { name: /player\.gd/ })).toBeVisible();

    // Assert exact same DOM nodes remained mounted (zero shell remount!)
    const shellPersisted = await page.evaluate(() => {
      const w = window as unknown as Record<string, unknown>;
      return (
        w.__headerRef === document.querySelector('header.workspace-topbar') &&
        w.__railRef === document.querySelector('#workspace-navigation')
      );
    });
    expect(shellPersisted).toBe(true);

    // Zero duplicate notifications or organization refetches during internal project navigation
    expect(counts.notificationsGet).toBe(initialNotifications);
    expect(counts.orgGet).toBe(initialOrgGet);
  });

  test('ARCH-002: scroll ownership isolation — document does not scroll, topbar stays pinned, sidebar & main scroll independently', async ({ page, context }) => {
    await setupStudioContract(context);
    await page.setViewportSize({ width: 1280, height: 640 });
    await page.goto('/organizations/org-1/projects/proj-1');
    await expect(page.getByRole('heading', { name: 'Emberfall', exact: true })).toBeVisible();

    const scrollMetrics = await page.evaluate(() => {
      const shell = document.querySelector('.app-shell') as HTMLElement;
      const main = document.querySelector('#workspace-main') as HTMLElement;
      const rail = document.querySelector('#workspace-navigation') as HTMLElement;
      const topbarBefore = document.querySelector('header.workspace-topbar')!.getBoundingClientRect().top;

      // Scroll #workspace-main independently
      main.scrollTop = 260;
      const mainScrolled = main.scrollTop;
      const railScrollAfterMain = rail.scrollTop;
      const docScrollAfterMain = document.documentElement.scrollTop;
      const topbarAfter = document.querySelector('header.workspace-topbar')!.getBoundingClientRect().top;

      return {
        shellHeight: shell.clientHeight,
        viewportHeight: window.innerHeight,
        mainScrolled,
        railScrollAfterMain,
        docScrollAfterMain,
        topbarBefore,
        topbarAfter,
      };
    });

    expect(scrollMetrics.shellHeight).toBeLessThanOrEqual(scrollMetrics.viewportHeight + 1);
    expect(scrollMetrics.docScrollAfterMain).toBe(0);
    expect(scrollMetrics.topbarBefore).toBe(0);
    expect(scrollMetrics.topbarAfter).toBe(0);
    expect(scrollMetrics.railScrollAfterMain).toBe(0);
  });

  test('ARCH-003: SplitPane keyboard resize, Inspector closed by default, and EN<->VI + Light<->Dark preserve selected node and loaded source without refetch', async ({ page, context }) => {
    const counts = await setupStudioContract(context);
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/organizations/org-1/projects/proj-1/graph');
    // Default Architecture mode collapses scenes/ and scripts/ into 2 module nodes.
    await expect(page.locator('.vue-flow__node')).toHaveCount(2);

    // Inspector MUST be closed by default when no node is selected
    await expect(page.locator('aside[aria-label="Toggle inspector"]')).toHaveCount(0);

    // Click player.gd in Graph Navigator -> opens Inspector with real source code
    await page.locator('aside button').filter({ hasText: 'player.gd' }).first().click();
    const codePre = page.locator('pre').first();
    await expect(codePre).toContainText('extends CharacterBody2D');
    const blobsAfterOpen = counts.blobGet;

    // Resize the right SplitPane via keyboard on its separator handle
    const separator = page.getByRole('separator', { name: 'Toggle inspector' });
    await expect(separator).toBeVisible();
    const beforeVal = Number(await separator.getAttribute('aria-valuenow'));
    await separator.focus();
    await page.keyboard.press('ArrowLeft');
    const afterVal = Number(await separator.getAttribute('aria-valuenow'));
    expect(afterVal).toBeGreaterThan(beforeVal);

    // Toggle EN -> VI and Light -> Dark: source code stays visible & NO duplicate blob fetch occurs!
    await page.getByRole('button', { name: 'VI', exact: true }).first().click();
    await expect(page.locator('html')).toHaveAttribute('lang', 'vi');
    await expect(codePre).toContainText('extends CharacterBody2D');
    await expect(page.getByText('Chỉ đọc').first()).toBeVisible();

    await page.getByRole('button', { name: /giao diện|theme/i }).first().click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
    await expect(codePre).toContainText('extends CharacterBody2D');
    expect(counts.blobGet).toBe(blobsAfterOpen);

    // Closing Inspector reclaims canvas width
    const canvasBefore = await page.locator('.vue-flow').boundingBox();
    await page.locator('aside[aria-label]').last().getByRole('button', { name: /^(Đóng|Close)$/ }).click();
    await page.waitForTimeout(100);
    const canvasAfter = await page.locator('.vue-flow').boundingBox();
    expect(canvasAfter!.width).toBeGreaterThan(canvasBefore!.width + 200);
  });

  test('ARCH-004: /reset-password resolves to resetPassword view and unknown routes resolve to 404 NotFoundView', async ({ page, context }) => {
    await setupStudioContract(context);
    await page.goto('/reset-password');
    await expect(page.getByRole('heading', { level: 1 })).not.toContainText(/not found|không tìm thấy/i);

    await page.goto('/totally-nonexistent-workspace-path');
    await expect(page.getByText('404')).toBeVisible();
    await expect(page.getByRole('link', { name: /Home|Trang chủ/i })).toBeVisible();
  });

  test('ARCH-005: language-aware AI Advisory & Reports avoid unnecessary Gemini calls on locale switch, show alternate-language notice, and propagate outputLocale', async ({ page, context }) => {
    const counts = await setupStudioContract(context);
    await page.setViewportSize({ width: 1440, height: 900 });

    // 1. Open AI Advisory in English — loads en-US advisory cleanly
    await page.goto('/organizations/org-1/projects/proj-1/ai-advisory');
    await expect(page.getByText('English architecture overview for Emberfall.')).toBeVisible({ timeout: 10_000 });
    await expect(page.getByTestId('ai-output-locale-badge')).toContainText('English (en-US)');
    expect(counts.aiPostPayloads).toHaveLength(0);

    // 2. Switch app language EN -> VI — MUST NOT auto-trigger POST /ai-advisory!
    await page.locator('header').getByRole('button', { name: 'VI', exact: true }).click();
    await expect(page.getByTestId('ai-missing-locale-banner')).toBeVisible({ timeout: 10_000 });
    await expect(page.getByTestId('ai-missing-locale-banner')).toContainText('Kết quả phân tích bằng tiếng Việt chưa có');
    expect(counts.aiPostPayloads).toHaveLength(0);
    expect(counts.aiGetLocales).toContain('vi-VN');

    // 3. Reveal clearly labeled alternate-language English advisory
    await page.getByRole('button', { name: /Xem kết quả Tiếng Anh hiện có/i }).click();
    await expect(page.getByTestId('ai-alternate-banner')).toBeVisible();
    await expect(page.getByText('English architecture overview for Emberfall.')).toBeVisible();

    // 4. Explicitly trigger Vietnamese AI advisory and verify outputLocale: 'vi-VN'
    await page.getByTestId('ai-missing-locale-banner').getByRole('button', { name: /Tạo tư vấn bằng Tiếng Việt/i }).click();
    await expect.poll(() => counts.aiPostPayloads.length).toBe(1);
    expect(counts.aiPostPayloads[0]).toMatchObject({ analysisProfile: 'health_overview', outputLocale: 'vi-VN' });

    // 5. Switch UI language back to EN while Vietnamese job is running — in-flight banner retains Vietnamese!
    await page.locator('header').getByRole('button', { name: 'EN', exact: true }).click();
    const statusBanner = page.getByRole('status').filter({ hasText: /job-ai-v/i });
    await expect(statusBanner).toBeVisible();
    await expect(statusBanner).toContainText(/Vietnamese \(vi-VN\)/i);

    // 6. Reports view: switch to Vietnamese, exclude missing AI, and verify outputLocale + includeAiAdvisory payload
    await page.goto('/organizations/org-1/projects/proj-1/reports');
    await expect(page.getByRole('heading', { name: /Technical Reports/i })).toBeVisible({ timeout: 10_000 });
    await page.getByLabel('Report language').selectOption('vi-VN');
    await expect(page.getByText(/No Vietnamese AI advisory exists for this revision yet/i)).toBeVisible({ timeout: 10_000 });
    await page.getByLabel('Include matching-language AI advisory section').uncheck();
    await page.getByRole('button', { name: 'Generate report', exact: true }).click();
    await expect.poll(() => counts.reportPostPayloads.length).toBe(1);
    expect(counts.reportPostPayloads[0]).toMatchObject({ format: 'pdf', outputLocale: 'vi-VN', includeAiAdvisory: false });
  });
});
