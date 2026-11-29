import fs from 'node:fs';
import path from 'node:path';
import { test, expect, type Page } from '@playwright/test';

const ROOT = path.resolve(__dirname, '../..');
const STATE_PATH = path.join(ROOT, '.demo-state.json');
const SCREENSHOT_DIR = path.join(ROOT, 'artifacts', 'visual-qa-studio');

// Minimal valid 1x1 PNG binary (67 bytes) for live Vault upload verification
const SAMPLE_PNG_BYTES = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==',
  'base64',
);

function loadDemoPassword(): string {
  if (!fs.existsSync(STATE_PATH)) {
    throw new Error('Missing .demo-state.json — run `npm run demo:start && npm run demo:seed` first.');
  }
  const state = JSON.parse(fs.readFileSync(STATE_PATH, 'utf8'));
  if (!state.demoPassword) throw new Error('Missing demoPassword in .demo-state.json');
  return state.demoPassword;
}

async function signIn(page: Page, email: string, password: string) {
  await page.goto('/login');
  await expect(page.getByRole('textbox', { name: /email/i })).toBeVisible({ timeout: 15_000 });
  await page.getByRole('textbox', { name: /email/i }).fill(email);
  await page.getByRole('textbox', { name: /password|mật khẩu/i }).fill(password);
  await page.getByRole('button', { name: /sign in|log in|đăng nhập/i }).click();
  await page.waitForURL(/\/dashboard/, { timeout: 20_000 });
}

async function signOutIfAuthenticated(page: Page) {
  try {
    const accountMenu = page.locator('header details summary').first();
    if (await accountMenu.isVisible({ timeout: 2_000 })) {
      await accountMenu.click();
      const logoutBtn = page.getByRole('button', { name: /Logout|Đăng xuất/i });
      if (await logoutBtn.isVisible({ timeout: 2_000 })) {
        await logoutBtn.click();
        await page.waitForURL(/\/login/, { timeout: 10_000 }).catch(() => {});
      }
    }
  } catch {
    // Ignore cleanup errors if already signed out
  }
}

async function snap(page: Page, name: string) {
  fs.mkdirSync(SCREENSHOT_DIR, { recursive: true });
  await page.screenshot({ path: path.join(SCREENSHOT_DIR, `${name}.png`), fullPage: false });
}

async function assertNoHorizontalOverflow(page: Page, label: string) {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow, `Horizontal overflow detected on ${label}`).toBeLessThanOrEqual(4);
}

async function switchLocale(page: Page, target: 'VI' | 'EN') {
  let btn = page.getByRole('button', { name: target, exact: true }).first();
  if (!(await btn.isVisible().catch(() => false))) {
    const accountTrigger = page.locator('header .account-trigger').first();
    if (await accountTrigger.isVisible().catch(() => false)) {
      await accountTrigger.click();
    }
    btn = page.getByRole('button', { name: target, exact: true }).filter({ visible: true }).first();
  }
  await expect(btn).toBeVisible({ timeout: 10_000 });
  await btn.click();
  await expect(page.locator('html')).toHaveAttribute('lang', target === 'VI' ? 'vi' : 'en');
  await page.waitForTimeout(150);
}

async function setThemeMode(page: Page, desired: 'light' | 'dark') {
  const current = await page.evaluate(() => document.documentElement.dataset.theme || 'light');
  if (current === desired) return;
  const toggleBtn = page.getByRole('button', { name: /theme|giao diện/i }).first();
  await expect(toggleBtn).toBeVisible({ timeout: 10_000 });
  await toggleBtn.click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', desired);
  await page.waitForTimeout(200);
}

test.describe('GodForge Studio Live End-to-End Acceptance (M1–M10, Interactive Canvas, Source Inspector & Bilingual EN/VI)', () => {
  test('full live developer workflow: Digital Blueprint Studio, real Forgejo, Interactive Dependency Canvas + Source Code, Bilingual EN/VI, Gemini AI, MinIO Vault & async reports', async ({ page }) => {
    const demoPassword = loadDemoPassword();

    // 1. Public Landing (Light EN, Light VI, Dark EN) + Auth Views
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible({ timeout: 15_000 });
    await setThemeMode(page, 'light');
    await switchLocale(page, 'EN');
    await expect(page.getByText(/Connect\. Analyze\. Understand\. Improve\./i)).toBeVisible();
    await snap(page, '01a-landing-en-light');
    await assertNoHorizontalOverflow(page, 'landing-en-light');

    // Switch Landing to Vietnamese live without reload
    await switchLocale(page, 'VI');
    await expect(page.getByText(/Kết nối\. Phân tích\. Thấu hiểu\. Cải thiện\./i)).toBeVisible();
    await snap(page, '01b-landing-vi-light');
    await assertNoHorizontalOverflow(page, 'landing-vi-light');

    // Switch Landing to Dark theme
    await setThemeMode(page, 'dark');
    await switchLocale(page, 'EN');
    await snap(page, '01c-landing-en-dark');

    // Restore Light theme for Auth visual QA
    await setThemeMode(page, 'light');
    await page.goto('/register');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible({ timeout: 15_000 });
    await snap(page, '02a-register-en-light');
    await assertNoHorizontalOverflow(page, 'register-en-light');

    await page.goto('/forgot-password');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible({ timeout: 15_000 });
    await snap(page, '02b-forgot-en-light');

    await page.goto('/login');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible({ timeout: 15_000 });
    await snap(page, '02c-login-en-light');
    await switchLocale(page, 'VI');
    await expect(page.getByRole('button', { name: /Đăng nhập/i })).toBeVisible();
    await snap(page, '02d-login-vi-light');
    await switchLocale(page, 'EN');

    // 2. Authenticate as Studio Lead (Owner) against real API + Postgres + HttpOnly cookies
    await signIn(page, 'lead@godforge-demo.local', demoPassword);
    try {
    await expect(page.getByRole('link', { name: 'GodForge Demo Studio' })).toBeVisible({ timeout: 15_000 });
    await expect(page.getByRole('link', { name: /Emberfall RPG/i }).first()).toBeVisible({ timeout: 15_000 });

    // Light EN, Light VI, Dark EN Dashboard captures
    await setThemeMode(page, 'light');
    await switchLocale(page, 'EN');
    await snap(page, '03a-dashboard-en-light');
    await assertNoHorizontalOverflow(page, 'dashboard-en-light');

    await switchLocale(page, 'VI');
    await expect(page.getByText(/Tổ chức của bạn/i)).toBeVisible();
    await snap(page, '03b-dashboard-vi-light');
    await assertNoHorizontalOverflow(page, 'dashboard-vi-light');

    await switchLocale(page, 'EN');
    await setThemeMode(page, 'dark');
    await snap(page, '03c-dashboard-en-dark');
    await setThemeMode(page, 'light');

    // 3. Open Emberfall RPG Project Overview (verify SVG trend chart & Blueprint quick entry)
    await page.getByRole('link', { name: /Emberfall RPG/i }).first().click();
    await page.waitForURL(/\/organizations\/[^/]+\/projects\/[^/]+/, { timeout: 15_000 });
    const projectBaseUrl = page.url().replace(/\/(repository|revisions|health|graph|scenes|assets|ai-advisory|findings|vault|jobs|reports|members|settings).*$/, '');
    await expect(page.getByRole('heading', { name: /Emberfall RPG/i }).first()).toBeVisible();
    await expect(page.getByRole('img', { name: /Health score trend chart/i })).toBeVisible({ timeout: 15_000 });
    await snap(page, '04a-project-overview-en-light');

    // 4. FLAGSHIP INTERACTIVE DEPENDENCY CANVAS + DIRECT REAL SOURCE CODE INSPECTION + EN/VI + LIGHT/DARK
    await page.goto(`${projectBaseUrl}/graph`);
    await expect(page.getByRole('heading', { name: /Dependency Canvas/i })).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText(/\d+ nodes/).first()).toBeVisible({ timeout: 15_000 });
    // Verify zero duplicate navigation bars and Inspector closed by default until node click
    await expect(page.getByRole('navigation', { name: 'Project sections' })).toHaveCount(0);
    await expect(page.locator('aside[aria-label="Toggle inspector"]')).toHaveCount(0);

    // Verify real Vue Flow nodes mounted on the 2D canvas
    const flowNodes = page.locator('.vue-flow__node');
    await expect(flowNodes.first()).toBeVisible({ timeout: 15_000 });
    const nodeCount = await flowNodes.count();
    expect(nodeCount).toBeGreaterThanOrEqual(3);

    // Drag a real Vue Flow node on the canvas and verify its bounding box position actually moves!
    const draggableNode = flowNodes.first();
    const beforeBox = await draggableNode.boundingBox();
    expect(beforeBox).not.toBeNull();
    const startX = beforeBox!.x + beforeBox!.width / 2;
    const startY = beforeBox!.y + beforeBox!.height / 2;
    await page.mouse.move(startX, startY);
    await page.mouse.down();
    await page.mouse.move(startX + 110, startY + 75, { steps: 10 });
    await page.mouse.up();
    await page.waitForTimeout(200);
    const afterBox = await draggableNode.boundingBox();
    expect(afterBox).not.toBeNull();
    const movedDistance = Math.hypot(afterBox!.x - beforeBox!.x, afterBox!.y - beforeBox!.y);
    expect(movedDistance, 'Dragging a Vue Flow canvas node must move its position').toBeGreaterThan(20);

    // Zoom in & Fit to View toolbar verification
    await page.getByRole('button', { name: 'Zoom In' }).first().click();
    await page.waitForTimeout(150);
    await page.getByRole('button', { name: 'Fit to View' }).first().click();
    await page.waitForTimeout(250);

    // Click a REAL Godot script node (.gd) from the Graph Navigator and verify REAL GDScript code loads immediately in StudioInspector!
    const scriptNodeBtn = page.locator('aside button').filter({ hasText: /\.gd/i }).first();
    await expect(scriptNodeBtn).toBeVisible({ timeout: 15_000 });
    await scriptNodeBtn.click();
    const codePre = page.locator('pre').first();
    await expect(codePre).toBeVisible({ timeout: 15_000 });
    await expect(codePre).toContainText(/extends\s+\w+/i, { timeout: 15_000 });
    await expect(page.getByText('Read-only').first()).toBeVisible();
    await snap(page, '05a-dependency-canvas-source-en-light');
    await assertNoHorizontalOverflow(page, 'dependency-canvas-en-light');

    // Switch language EN -> VI INSIDE the Dependency Canvas and assert Vietnamese UI + PRESERVED loaded GDScript source!
    await switchLocale(page, 'VI');
    await expect(page.getByRole('heading', { name: /Bản đồ phụ thuộc/i })).toBeVisible();
    await expect(page.getByText('Chỉ đọc').first()).toBeVisible();
    await expect(codePre).toContainText(/extends\s+\w+/i);
    await snap(page, '05b-dependency-canvas-source-vi-light');

    // Capture Dark mode of Dependency Canvas + Real Source Code in both VI and EN!
    await setThemeMode(page, 'dark');
    await snap(page, '05c-dependency-canvas-source-vi-dark');
    await switchLocale(page, 'EN');
    await snap(page, '05d-dependency-canvas-source-en-dark');

    // Reverse Impact Analysis mode (on Overview tab) + Accessible Table view
    await page.getByRole('tab', { name: 'Overview' }).click();
    const reverseImpactBtn = page.getByRole('button', { name: /Reverse impact analysis/i });
    await expect(reverseImpactBtn).toBeVisible({ timeout: 10_000 });
    await reverseImpactBtn.click();
    await expect(page.getByText(/Impact Mode:/i)).toBeVisible({ timeout: 10_000 });
    await snap(page, '05e-dependency-canvas-impact-dark');

    await page.getByRole('button', { name: 'Table', exact: true }).click();
    await expect(page.locator('table')).toBeVisible({ timeout: 10_000 });
    await expect(page.locator('table tbody tr').first()).toBeVisible({ timeout: 10_000 });
    await setThemeMode(page, 'light');

    // 5. Repository Browser (real Forgejo 15 branches, tree, StudioCodeViewer with tabs)
    await page.goto(`${projectBaseUrl}/repository`);
    // The connected-repository toolbar labels an internally hosted repository as
    // "Private repository" (EN). Assert on the badge that is actually rendered
    // instead of a stale copy of the previous heading wording.
    await expect(page.getByRole('heading', { name: 'Private repository' })).toBeVisible({ timeout: 15_000 });
    const projectGodotBtn = page.getByRole('button', { name: /project\.godot/i });
    await expect(projectGodotBtn).toBeVisible({ timeout: 15_000 });
    await projectGodotBtn.click();
    await expect(page.locator('pre')).toContainText('Emberfall RPG', { timeout: 15_000 });
    await snap(page, '06-repository-en-light');
    await assertNoHorizontalOverflow(page, 'repository-en-light');

    // 6. Revisions & Multi-Commit Comparison (unconditional real comparison of Commit 1 vs HEAD)
    await page.goto(`${projectBaseUrl}/revisions`);
    await expect(page.getByRole('heading', { name: /Revisions/i }).first()).toBeVisible({ timeout: 15_000 });
    const compareBtn = page.getByRole('button', { name: /Compare revisions/i });
    await expect(compareBtn).toBeVisible({ timeout: 15_000 });
    await expect(compareBtn).toBeEnabled({ timeout: 15_000 });
    await compareBtn.click();
    await expect(page.getByText(/Score Delta:\s*\+6/i)).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText(/Resolved Findings \(1\)/i)).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText(/GODOT_RESOURCE_MISSING/i).first()).toBeVisible({ timeout: 15_000 });
    await snap(page, '07-revisions-en-light');

    // 7. Health & Diagnostics (verify real execution mode badge + parsed/reused files + findings)
    await page.goto(`${projectBaseUrl}/health`);
    await expect(page.getByRole('heading', { name: /Deterministic Health/i })).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText(/incremental|full/i).first()).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText(/reused/i).first()).toBeVisible({ timeout: 15_000 });
    await snap(page, '08-health-en-light');

    // 8. Scene & Script Explorer (inspect scene hierarchy, click node, verify Node Inspector & Scripts tab)
    await page.goto(`${projectBaseUrl}/scenes`);
    await expect(page.getByRole('heading', { name: /Scene & Script Explorer/i })).toBeVisible({ timeout: 15_000 });
    const overworldBtn = page.getByRole('button', { name: /overworld\.tscn/i }).first();
    await expect(overworldBtn).toBeVisible({ timeout: 15_000 });
    await overworldBtn.click();
    await page.getByRole('button', {name:'Details',exact:true}).click();
    await expect(page.getByRole('heading', { name: 'Node Inspector' })).toBeVisible({ timeout: 10_000 });
    await snap(page, '09-scenes-en-light');
    await page.getByRole('button', { name: /^Scripts \(\d+\)$/ }).click();
    await expect(page.getByText(/\.gd/i).first()).toBeVisible({ timeout: 10_000 });

    // 9. Asset Explorer (verify catalog + real Orphans/Duplicates filter checkboxes)
    await page.goto(`${projectBaseUrl}/assets`);
    await expect(page.getByRole('heading', { name: /Asset Explorer/i })).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText(/ember_icon/i).first()).toBeVisible({ timeout: 15_000 });
    await snap(page, '10-assets-en-light');
    const duplicatesToggle = page.getByLabel('Duplicates only');
    await expect(duplicatesToggle).toBeVisible();
    await duplicatesToggle.check();
    await expect(page.getByText('Duplicate').first()).toBeVisible({ timeout: 10_000 });
    await duplicatesToggle.uncheck();

    // 10. Live Gemini AI Advisory (verify advisory boundary + persisted model provenance or graceful degraded state on external 429/503)
    await page.goto(`${projectBaseUrl}/ai-advisory`);
    await expect(page.getByRole('heading', { name: /AI Advisory/i }).first()).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('Advisory Boundary Guarantee')).toBeVisible({ timeout: 10_000 });
    await expect(
      page.getByText(/gemini · gemini-|No AI advisory review recorded for this project yet/i).first(),
    ).toBeVisible({ timeout: 15_000 });
    await snap(page, '11-ai-advisory-en-light');

    // 11. Findings Collaboration (post real comment + verify persistence)
    await page.goto(`${projectBaseUrl}/findings`);
    await expect(page.getByRole('heading', { name: /Findings Collaboration/i })).toBeVisible({ timeout: 15_000 });
    const commentInput = page.getByPlaceholder(/Add a remediation note/i);
    await expect(commentInput).toBeVisible({ timeout: 15_000 });
    const uniqueNote = `Live E2E Studio verification note ${Date.now()}`;
    await commentInput.fill(uniqueNote);
    await page.getByRole('button', { name: 'Comment', exact: true }).click();
    await expect(page.getByText(uniqueNote)).toBeVisible({ timeout: 15_000 });
    await snap(page, '12-findings-en-light');

    // 12. Asset Vault (MinIO): upload real PNG in-browser, validate checksums, inspect checkerboard preview & verify PNG magic bytes!
    await page.goto(`${projectBaseUrl}/vault`);
    await expect(page.getByText('res://assets/concepts/boss_arena_confidential.png').first()).toBeVisible({ timeout: 15_000 });

    await page.getByText('Upload asset', {exact:true}).first().click();
    const uploadedPath = `res://assets/e2e/live_probe_${Date.now()}.png`;
    await page.getByLabel('Asset file').setInputFiles({
      name: 'live_probe.png',
      mimeType: 'image/png',
      buffer: SAMPLE_PNG_BYTES,
    });
    await page.getByPlaceholder('res://assets/sprites/hero.png').fill(uploadedPath);
    await page.getByRole('button', { name: 'Upload to Vault' }).click();
    await expect(page.getByText(uploadedPath).first()).toBeVisible({ timeout: 15_000 });

    await page.getByRole('button', { name: /Validate checksums/i }).click();
    await expect(page.getByText(/Manifest valid/i).first()).toBeVisible({ timeout: 15_000 });
    await page.getByRole('button', { name: 'Inspect' }).first().click();
    await expect(page.getByText(/Authorized short-lived preview/i)).toBeVisible({ timeout: 15_000 });
    const previewImg = page.locator('aside img').first();
    await expect(previewImg).toBeVisible({ timeout: 15_000 });
    await expect.poll(async () => previewImg.evaluate((el: HTMLImageElement) => el.complete && el.naturalWidth > 0), { timeout: 15_000 }).toBe(true);
    await snap(page, '13-vault-en-light');

    const [vaultDownload] = await Promise.all([
      page.waitForEvent('download', { timeout: 20_000 }),
      page.getByRole('button', { name: 'Signed Download' }).first().click(),
    ]);
    const vaultDlPath = await vaultDownload.path();
    expect(vaultDlPath).toBeTruthy();
    const vaultBytes = fs.readFileSync(vaultDlPath!);
    expect(vaultBytes.length).toBeGreaterThan(50);
    expect(vaultBytes[0]).toBe(0x89);
    expect(vaultBytes[1]).toBe(0x50);
    expect(vaultBytes[2]).toBe(0x4e);
    expect(vaultBytes[3]).toBe(0x47);

    // 13. Technical Reports (Async Worker): verify PDF (%PDF-1.4 + Page 1 of), JSON (provenance), AND CSV headers!
    await page.goto(`${projectBaseUrl}/reports`);
    await expect(page.getByRole('heading', { name: /Technical Reports/i })).toBeVisible({ timeout: 15_000 });
    // Reports are rendered in the locale they were generated for. The report list can
    // therefore contain a Vietnamese PDF whose footer reads "Trang 1 / N" instead of
    // "Page 1 of N". Scope the PDF assertion to the English (en-US) report so the
    // check verifies the intended document instead of whichever one happens to be
    // listed first.
    const englishPdfRow = page.locator('article').filter({ hasText: 'English (en-US)' }).filter({ hasText: 'PDF' }).first();
    await expect(englishPdfRow).toBeVisible({ timeout: 15_000 });
    const pdfBtn = englishPdfRow.getByRole('button', { name: 'Download PDF' });
    const jsonBtn = page.getByRole('button', { name: 'Download JSON' }).first();
    const csvBtn = page.getByRole('button', { name: 'Download CSV' }).first();
    await expect(pdfBtn).toBeVisible({ timeout: 15_000 });
    await expect(jsonBtn).toBeVisible({ timeout: 15_000 });
    await expect(csvBtn).toBeVisible({ timeout: 15_000 });
    await snap(page, '14-reports-en-light');

    const [pdfDownload] = await Promise.all([
      page.waitForEvent('download', { timeout: 20_000 }),
      pdfBtn.click(),
    ]);
    const pdfBytes = fs.readFileSync((await pdfDownload.path())!);
    const pdfText = pdfBytes.toString('latin1');
    expect(pdfBytes.length).toBeGreaterThan(1000);
    expect(pdfText.startsWith('%PDF-1.4')).toBeTruthy();
    expect(pdfText).toContain('Page 1 of');
    expect(pdfText).toContain('%%EOF');

    const [jsonDownload] = await Promise.all([
      page.waitForEvent('download', { timeout: 20_000 }),
      jsonBtn.click(),
    ]);
    const jsonParsed = JSON.parse(fs.readFileSync((await jsonDownload.path())!, 'utf8'));
    expect(jsonParsed.provenance?.commitSha).toMatch(/^[a-f0-9]{40}$/i);
    expect(jsonParsed.health?.overallScore ?? jsonParsed.health?.OverallScore).toBeGreaterThan(0);

    const [csvDownload] = await Promise.all([
      page.waitForEvent('download', { timeout: 20_000 }),
      csvBtn.click(),
    ]);
    const csvText = fs.readFileSync((await csvDownload.path())!, 'utf8');
    expect(csvText).toContain('StableKey,RuleCode,Category,Severity');

    // 14. Jobs & Activity + Account Preferences
    await page.goto(`${projectBaseUrl}/jobs`);
    await expect(page.getByRole('heading', { name: /Jobs & Activity/i })).toBeVisible({ timeout: 15_000 });
    const timelineBtn = page.getByRole('button', { name: 'Timeline' }).first();
    await expect(timelineBtn).toBeVisible({ timeout: 15_000 });
    await timelineBtn.click();
    await expect(page.getByText(/Events \(\d+\)/i)).toBeVisible({ timeout: 15_000 });
    await snap(page, '15-jobs-en-light');

    await page.goto('/account/preferences');
    await expect(page.getByRole('heading', { name: /Account preferences/i })).toBeVisible({ timeout: 15_000 });
    await snap(page, '16a-preferences-en-light');
    await switchLocale(page, 'VI');
    await expect(page.getByRole('heading', { name: /Tùy chọn tài khoản/i })).toBeVisible({ timeout: 10_000 });
    await snap(page, '16b-preferences-vi-light');

    // Additional Vietnamese Visual QA captures across key project screens (Repository, Health, Findings, Vault)
    await page.goto(`${projectBaseUrl}/repository`);
    await expect(page.getByRole('button', { name: /project\.godot/i })).toBeVisible({ timeout: 15_000 });
    await page.getByRole('button', { name: /project\.godot/i }).click();
    await expect(page.locator('pre')).toContainText('Emberfall RPG', { timeout: 15_000 });
    await snap(page, '06b-repository-vi-light');

    await page.goto(`${projectBaseUrl}/health`);
    await expect(page.getByRole('heading', { level: 1, name: /Sức khỏe|Điểm chất lượng/i })).toBeVisible({ timeout: 15_000 });
    await snap(page, '08b-health-vi-light');

    await page.goto(`${projectBaseUrl}/findings`);
    await expect(page.getByRole('heading', { level: 1, name: /Vấn đề|Cộng tác/i })).toBeVisible({ timeout: 15_000 });
    await page.waitForTimeout(350);
    await snap(page, '12b-findings-vi-light');

    await switchLocale(page, 'EN');

    // 15. Responsive Visual QA (Tablet 768x1024 & Mobile 390x844 in EN and VI)
    await page.setViewportSize({ width: 768, height: 1024 });
    await page.goto(`${projectBaseUrl}/graph`);
    await expect(page.getByRole('heading', { name: /Dependency Canvas/i })).toBeVisible({ timeout: 15_000 });
    await page.waitForTimeout(250);
    await snap(page, '17a-canvas-tablet-light');
    await assertNoHorizontalOverflow(page, 'canvas-tablet');

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto('/dashboard');
    await expect(page.getByRole('link', { name: /Emberfall RPG/i }).first()).toBeVisible({ timeout: 15_000 });
    await page.waitForTimeout(250);
    await snap(page, '18a-dashboard-mobile-en-light');
    await assertNoHorizontalOverflow(page, 'dashboard-mobile-en');

    await switchLocale(page, 'VI');
    await snap(page, '18b-dashboard-mobile-vi-light');
    await assertNoHorizontalOverflow(page, 'dashboard-mobile-vi');

    // 16. Reload persistence check (Vietnamese locale + HttpOnly session both persist across full page reload!)
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.reload();
    await expect(page.locator('html')).toHaveAttribute('lang', 'vi');
    await expect(page.getByRole('link', { name: /Emberfall RPG/i }).first()).toBeVisible({ timeout: 15_000 });
    await switchLocale(page, 'EN');
    } finally {
      await signOutIfAuthenticated(page);
    }
  });

  test('viewer role enforcement: cannot see owner-only MinIO Vault asset, manifest entry, or manage project settings', async ({ page }) => {
    const demoPassword = loadDemoPassword();
    await page.setViewportSize({ width: 1440, height: 900 });
    await signIn(page, 'viewer@godforge-demo.local', demoPassword);
    try {
      await expect(page.getByRole('link', { name: /Emberfall RPG/i }).first()).toBeVisible({ timeout: 15_000 });
      await page.getByRole('link', { name: /Emberfall RPG/i }).first().click();
      await page.waitForURL(/\/organizations\/[^/]+\/projects\/[^/]+/, { timeout: 15_000 });
      const projectBaseUrl = page.url().replace(/\/(repository|revisions|health|graph|scenes|assets|ai-advisory|findings|vault|jobs|reports|members|settings).*$/, '');

      await page.goto(`${projectBaseUrl}/vault`);
      await expect(page.getByText('res://assets/characters/ember_knight_portrait.png').first()).toBeVisible({ timeout: 15_000 });
      await expect(page.getByText('res://assets/concepts/boss_arena_confidential.png')).toHaveCount(0);

      await page.goto(`${projectBaseUrl}/settings`);
      await expect(page.getByRole('alert')).toContainText(/permission/i, { timeout: 15_000 });
    } finally {
      await signOutIfAuthenticated(page);
    }
  });
});
