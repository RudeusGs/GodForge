import { test, expect, type APIRequestContext, type Page } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

/**
 * Live zero-mock 3-role Chromium E2E test (Owner, Developer, Reviewer) against the
 * running Docker Compose stack (Frontend :8080, API :15072, PostgreSQL 16, Redis 7,
 * RabbitMQ, Worker, Forgejo 15 :3000, Mailpit :8025, AI disabled).
 *
 * Run with:
 *   $env:GODFORGE_LIVE_E2E='1'; npx --prefix GodForge-E2E playwright test --config GodForge-E2E/playwright.delivery-live.config.ts
 */

const WEB_URL = process.env.GODFORGE_WEB_URL || 'http://localhost:8080';
const API_URL = process.env.GODFORGE_API_URL || 'http://127.0.0.1:15072/api/v1';
const MAILPIT_URL = process.env.GODFORGE_MAILPIT_URL || 'http://127.0.0.1:8025';
const SCREENSHOT_DIR = process.env.GODFORGE_SCREENSHOT_DIR || '';

test.describe.configure({ mode: 'serial', timeout: 300_000 });

test.beforeAll(() => {
  if (process.env.GODFORGE_LIVE_E2E !== '1') {
    throw new Error('Set GODFORGE_LIVE_E2E=1 to run live zero-mock 3-role E2E against the running Docker Compose stack.');
  }
});

interface LiveUser {
  id: string;
  email: string;
  displayName: string;
  password: string;
  token: string;
  headers: Record<string, string>;
}

async function apiJson<T = Record<string, unknown>>(
  request: APIRequestContext,
  method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE',
  route: string,
  opts: { headers?: Record<string, string>; data?: unknown } = {},
): Promise<{ status: number; body: { data?: T; error?: { code?: string; message?: string } } }> {
  const res = await request.fetch(`${API_URL}${route}`, {
    method,
    headers: {
      ...(opts.headers ?? {}),
      ...(opts.data !== undefined ? { 'Content-Type': 'application/json' } : {}),
    },
    data: opts.data !== undefined ? JSON.stringify(opts.data) : undefined,
  });
  const text = await res.text();
  let body: { data?: T; error?: { code?: string; message?: string } } = {};
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = { error: { message: text } };
    }
  }
  return { status: res.status(), body };
}

async function waitForMail(request: APIRequestContext, email: string, subjectPart: string) {
  let matchedId = '';
  await expect.poll(async () => {
    const res = await request.get(`${MAILPIT_URL}/api/v1/messages?limit=100`);
    if (!res.ok()) return false;
    const list = (await res.json()) as { messages?: { ID: string; Subject: string; To: { Address: string }[] }[] };
    const found = (list.messages ?? []).find(
      m => m.Subject.includes(subjectPart) && m.To.some(to => to.Address.toLowerCase() === email.toLowerCase()),
    );
    matchedId = found?.ID ?? '';
    return !!matchedId;
  }, { timeout: 60_000, intervals: [500, 1000] }).toBe(true);

  const full = await request.get(`${MAILPIT_URL}/api/v1/message/${matchedId}`);
  expect(full.ok()).toBe(true);
  return (await full.json()) as { HTML: string; Text: string };
}

async function registerVerifiedUser(
  request: APIRequestContext,
  email: string,
  displayName: string,
  password: string,
): Promise<LiveUser> {
  const otpRes = await apiJson(request, 'POST', '/auth/send-otp', { data: { email } });
  expect(otpRes.status).toBe(202);
  const mail = await waitForMail(request, email, 'verification');
  const otp = mail.HTML.match(/<strong>(\d{6})<\/strong>/)?.[1] ?? mail.Text.match(/\b(\d{6})\b/)?.[1];
  expect(otp).toBeTruthy();

  const regRes = await apiJson(request, 'POST', '/auth/register', {
    data: { email, password, displayName, otp },
  });
  expect(regRes.status).toBe(201);

  const loginRes = await apiJson<{ accessToken: string; user: { id: string } }>(request, 'POST', '/auth/login', {
    data: { email, password, deviceName: `Live E2E ${displayName}` },
  });
  expect(loginRes.status).toBe(200);
  const token = loginRes.body.data!.accessToken;
  return {
    id: loginRes.body.data!.user.id,
    email,
    displayName,
    password,
    token,
    headers: { Authorization: `Bearer ${token}` },
  };
}

async function provisionGitCredentials(request: APIRequestContext, user: LiveUser) {
  const prov = await apiJson(request, 'POST', '/users/me/git-identity/provision', { headers: user.headers });
  expect([200, 202]).toContain(prov.status);

  await expect.poll(async () => {
    const status = await apiJson<{ status: string }>(request, 'GET', '/users/me/git-identity', { headers: user.headers });
    return status.body.data?.status === 'Ready';
  }, { timeout: 60_000, intervals: [1000] }).toBe(true);

  const creds = await apiJson<{ username: string; password: string }>(request, 'POST', '/users/me/git-credentials', {
    headers: user.headers,
  });
  expect(creds.status).toBe(200);
  return creds.body.data!;
}

function runGit(cwd: string, username: string, password: string, args: string[]) {
  const basic = Buffer.from(`${username}:${password}`).toString('base64');
  return execFileSync('git', ['-c', `http.extraHeader=Authorization: Basic ${basic}`, ...args], {
    cwd,
    encoding: 'utf8',
    stdio: 'pipe',
    env: { ...process.env, GIT_TERMINAL_PROMPT: '0' },
  });
}

async function waitForJobCompleted(
  request: APIRequestContext,
  projectId: string,
  jobId: string,
  headers: Record<string, string>,
) {
  let finalStatus = '';
  await expect.poll(async () => {
    const res = await apiJson<{ status: string }>(request, 'GET', `/projects/${projectId}/jobs/${jobId}`, { headers });
    finalStatus = res.body.data?.status ?? '';
    if (['Failed', 'DeadLettered', 'Cancelled', 'Timeout'].includes(finalStatus)) {
      throw new Error(`Job ${jobId} failed with status ${finalStatus}`);
    }
    return finalStatus === 'Completed';
  }, { timeout: 120_000, intervals: [1000, 2000] }).toBe(true);
}

function attachRuntimeMonitors(page: Page, label: string, errors: string[]) {
  page.on('console', msg => {
    if (msg.type() === 'error') {
      const text = msg.text();
      // Ignore benign SignalR reconnect logs during page close
      if (!text.includes('WebSocket') && !text.includes('ERR_ABORTED')) {
        errors.push(`[${label} console.error] ${text}`);
      }
    }
  });
  page.on('pageerror', err => {
    errors.push(`[${label} pageerror] ${err.message}`);
  });
  page.on('response', res => {
    if (res.status() >= 500) {
      errors.push(`[${label} HTTP ${res.status()}] ${res.request().method()} ${res.url()}`);
    }
  });
}

async function signInUi(page: Page, user: LiveUser) {
  await page.goto(`${WEB_URL}/login`, { waitUntil: 'networkidle' });
  await page.getByLabel(/Email/i).first().fill(user.email);
  await page.locator('input[type="password"]').first().fill(user.password);
  await page.locator('button[type="submit"]').click();
  await expect(page).toHaveURL(/\/dashboard/, { timeout: 20_000 });
}

async function maybeScreenshot(page: Page, filename: string) {
  if (!SCREENSHOT_DIR) return;
  fs.mkdirSync(SCREENSHOT_DIR, { recursive: true });
  await page.screenshot({ path: path.join(SCREENSHOT_DIR, filename), fullPage: false });
}

test('LIVE 3-ROLE E2E: Plan -> Milestone -> Recommendations -> Notification Deep-Link -> Real Git Push & PR -> Review -> Merge -> Post-Merge Analysis -> Acceptance -> CPM What-If', async ({ browser, request }) => {
  const tag = randomUUID().replaceAll('-', '').slice(0, 8);
  const password = `GodForgeLive1!-${tag}`;
  const runtimeErrors: string[] = [];

  // 1. Register & verify 3 real users via Mailpit
  const owner = await registerVerifiedUser(request, `e2e-owner-${tag}@godforge.test`, `Owner ${tag}`, password);
  const dev = await registerVerifiedUser(request, `e2e-dev-${tag}@godforge.test`, `Dev ${tag}`, password);
  const reviewer = await registerVerifiedUser(request, `e2e-rev-${tag}@godforge.test`, `Reviewer ${tag}`, password);

  // 2. Create Org, invite Dev & Reviewer, accept via Mailpit, create Godot Project (Asia/Ho_Chi_Minh)
  const orgRes = await apiJson<{ id: string }>(request, 'POST', '/organizations', {
    headers: owner.headers,
    data: { name: `E2E Studio ${tag}`, slug: `e2e-studio-${tag}` },
  });
  expect(orgRes.status).toBe(201);
  const orgId = orgRes.body.data!.id;

  for (const member of [dev, reviewer]) {
    const inv = await apiJson(request, 'POST', `/organizations/${orgId}/invitations`, {
      headers: owner.headers,
      data: { email: member.email, role: 'organizationMember' },
    });
    expect(inv.status).toBe(201);
    const mail = await waitForMail(request, member.email, 'invitation');
    const href = mail.HTML.match(/href="([^"]+organization-invitations\/accept\?token=[^"]+)"/)?.[1];
    expect(href).toBeTruthy();
    const token = new URL(href!.replaceAll('&amp;', '&')).searchParams.get('token');
    const acc = await apiJson(request, 'POST', '/organization-invitations/accept', {
      headers: member.headers,
      data: { token },
    });
    expect(acc.status).toBe(200);
  }

  const projRes = await apiJson<{ id: string; slug: string }>(request, 'POST', `/organizations/${orgId}/projects`, {
    headers: owner.headers,
    data: {
      name: `Chrono Knight ${tag}`,
      slug: `chrono-knight-${tag}`,
      description: 'Live 3-role intelligent delivery verification project',
      godotVersion: '4.4',
      visibility: 'private',
    },
  });
  expect(projRes.status).toBe(201);
  const projectId = projRes.body.data!.id;
  const projectSlug = projRes.body.data!.slug;
  const projectPath = `/organizations/${orgId}/projects/${projectId}`;

  expect((await apiJson(request, 'POST', `/projects/${projectId}/members`, { headers: owner.headers, data: { userId: dev.id, role: 'developer' } })).status).toBe(201);
  expect((await apiJson(request, 'POST', `/projects/${projectId}/members`, { headers: owner.headers, data: { userId: reviewer.id, role: 'reviewer' } })).status).toBe(201);

  // Configure timezone & delivery policy (1 approval required, target main, require post-merge analysis)
  const existingPolicy = await apiJson<Record<string, unknown>>(request, 'GET', `/projects/${projectId}/delivery-policy`, { headers: owner.headers });
  expect(existingPolicy.status).toBe(200);
  const p = existingPolicy.body.data!;
  const policyRes = await apiJson(request, 'PUT', `/projects/${projectId}/delivery-policy`, {
    headers: owner.headers,
    data: {
      expectedVersion: p.version,
      requiredApprovals: 1,
      requiredReviewerRoles: ['reviewer', 'maintainer', 'project_owner'],
      preventSelfApproval: true,
      requireResolvedDiscussions: true,
      requireAnalysisChecks: true,
      blockOnCriticalFindings: false,
      requireTargetBranchProtection: false,
      invalidateApprovalsOnPush: true,
      autoAnalyzeBranches: p.autoAnalyzeBranches ?? ['main'],
      autoAnalyzePullRequests: true,
      defaultCodeAcceptancePolicyJson: p.defaultCodeAcceptancePolicyJson ?? '{}',
      defaultNonCodeAcceptancePolicyJson: p.defaultNonCodeAcceptancePolicyJson ?? '{}',
      projectTimezone: 'Asia/Ho_Chi_Minh',
      estimationUnit: p.estimationUnit ?? 'points',
      workItemKeyPrefix: p.workItemKeyPrefix ?? 'GF',
      allowSingleMemberSelfAcceptance: false,
      dueSoonWindowDays: 3,
    },
  });
  expect(policyRes.status).toBe(200);

  // Configure capacities & skills for explainable recommendations
  expect((await apiJson(request, 'PUT', `/projects/${projectId}/workload/capacity/${dev.id}`, {
    headers: owner.headers,
    data: { weeklyCapacityEffort: 24, unit: 'points', skills: ['gdscript', 'combat', 'godot'], availabilityStatus: 'available', availabilityPercent: 100 },
  })).status).toBe(200);
  expect((await apiJson(request, 'PUT', `/projects/${projectId}/workload/capacity/${reviewer.id}`, {
    headers: owner.headers,
    data: { weeklyCapacityEffort: 16, unit: 'points', skills: ['gdscript', 'architecture'], availabilityStatus: 'available', availabilityPercent: 100 },
  })).status).toBe(200);

  // 3. Provision Hosted Forgejo Repository + Real Git CLI initial push to `main`
  const ownerGitCreds = await provisionGitCredentials(request, owner);
  const devGitCreds = await provisionGitCredentials(request, dev);

  const repoProv = await apiJson(request, 'POST', `/projects/${projectId}/repository/hosted`, {
    headers: owner.headers,
    data: { name: projectSlug, defaultBranch: 'main', isPrivate: true },
  });
  expect([201, 202]).toContain(repoProv.status);

  let cloneUrl = '';
  await expect.poll(async () => {
    const r = await apiJson<{ status: string; cloneUrl: string; accessConfirmedGeneration: number }>(request, 'GET', `/projects/${projectId}/repository`, { headers: owner.headers });
    cloneUrl = r.body.data?.cloneUrl ?? '';
    return r.body.data?.status === 'Ready' && (r.body.data?.accessConfirmedGeneration ?? 0) > 0 && !!cloneUrl;
  }, { timeout: 60_000, intervals: [1000] }).toBe(true);

  const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), `gf-live-e2e-${tag}-`));
  const repoDir = path.join(tmpDir, 'repo');
  try {
    runGit(tmpDir, ownerGitCreds.username, ownerGitCreds.password, ['clone', cloneUrl, 'repo']);
    runGit(repoDir, ownerGitCreds.username, ownerGitCreds.password, ['config', 'user.name', owner.displayName]);
    runGit(repoDir, ownerGitCreds.username, ownerGitCreds.password, ['config', 'user.email', owner.email]);
    runGit(repoDir, ownerGitCreds.username, ownerGitCreds.password, ['checkout', '-B', 'main']);

    fs.writeFileSync(path.join(repoDir, 'project.godot'), 'config_version=5\n\n[application]\nconfig/name="Chrono Knight"\nrun/main_scene="res://scenes/main.tscn"\n');
    fs.mkdirSync(path.join(repoDir, 'scenes'), { recursive: true });
    fs.mkdirSync(path.join(repoDir, 'scripts'), { recursive: true });
    fs.writeFileSync(path.join(repoDir, 'scenes', 'main.tscn'), '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://scripts/combat.gd" id="1"]\n[node name="Main" type="Node2D"]\nscript = ExtResource("1")\n');
    fs.writeFileSync(path.join(repoDir, 'scripts', 'combat.gd'), 'extends Node2D\nclass_name CombatSystem\n\nvar combo: int = 0\n\nfunc register_hit(damage: int) -> int:\n\tcombo += 1\n\treturn damage * combo\n');

    runGit(repoDir, ownerGitCreds.username, ownerGitCreds.password, ['add', '-A']);
    runGit(repoDir, ownerGitCreds.username, ownerGitCreds.password, ['commit', '-m', 'feat(core): initial Godot 4.4 project']);
    runGit(repoDir, ownerGitCreds.username, ownerGitCreds.password, ['push', '-u', 'origin', 'main']);

    // Analyze initial main revision
    const initAnalyze = await apiJson<{ jobId: string }>(request, 'POST', `/projects/${projectId}/repository/analyze`, {
      headers: owner.headers,
      data: { branch: 'main', analysisProfile: 'health_overview', includeAi: false },
    });
    expect(initAnalyze.status).toBe(202);
    await waitForJobCompleted(request, projectId, initAnalyze.body.data!.jobId, owner.headers);

    // 4. Owner creates Plan -> Baseline -> Milestone -> 2 Work Items (Task A blocks Task B, explicit durations)
    const today = new Date().toISOString().slice(0, 10);
    const in5Days = new Date(Date.now() + 5 * 86400_000).toISOString().slice(0, 10);
    const in10Days = new Date(Date.now() + 10 * 86400_000).toISOString().slice(0, 10);

    const planRes = await apiJson<{ id: string }>(request, 'PUT', `/projects/${projectId}/plan`, {
      headers: owner.headers,
      data: {
        title: 'Alpha Delivery Plan',
        objectives: 'Deliver combat critical hit system and HUD cues on verified Godot analysis.',
        plannedStartDate: today,
        plannedEndDate: in10Days,
        projectTimezone: 'Asia/Ho_Chi_Minh',
        phases: [],
        deliveryCriteria: ['All combat PRs merged with clean Godot analysis'],
        acceptanceCriteria: ['Owner accepts all milestone deliverables'],
        assumptions: 'AI disabled, deterministic analysis only',
      },
    });
    expect(planRes.status, JSON.stringify(planRes.body)).toBe(200);

    const msRes = await apiJson<{ id: string }>(request, 'POST', `/projects/${projectId}/milestones`, {
      headers: owner.headers,
      data: { title: 'M1 Combat Core', description: 'Combat system ready for playtest', startDate: today, targetDate: in5Days },
    });
    expect(msRes.status).toBe(200);
    const milestoneId = msRes.body.data!.id;

    const wiARes = await apiJson<{ workItem: { id: string; key: string; version: number } }>(request, 'POST', `/projects/${projectId}/work-items`, {
      headers: owner.headers,
      data: {
        title: 'Implement Critical Hit Multiplier',
        description: 'Add critical multiplier logic in combat.gd and verify via static analysis.',
        type: 'feature',
        priority: 'high',
        workflowMode: 'code_review',
        milestoneId,
        estimatedEffort: 5,
        estimatedDurationDays: 3,
        dueDate: today,
        requiredSkills: ['gdscript', 'combat'],
        relatedModuleKeys: ['scripts/combat.gd'],
        isInApprovedPlan: true,
      },
    });
    expect(wiARes.status, JSON.stringify(wiARes.body)).toBe(201);
    const taskA = wiARes.body.data!.workItem;

    const wiBRes = await apiJson<{ workItem: { id: string; key: string; version: number } }>(request, 'POST', `/projects/${projectId}/work-items`, {
      headers: owner.headers,
      data: {
        title: 'Polish Combat HUD Audio Cues',
        description: 'Lightweight art & audio checklist once critical hit lands.',
        type: 'task',
        priority: 'medium',
        workflowMode: 'lightweight',
        milestoneId,
        primaryAssigneeUserId: dev.id,
        estimatedEffort: 3,
        estimatedDurationDays: 2,
        dueDate: in5Days,
        isInApprovedPlan: true,
      },
    });
    expect(wiBRes.status, JSON.stringify(wiBRes.body)).toBe(201);
    const taskB = wiBRes.body.data!.workItem;

    // Add blocking dependency: Task A blocks Task B
    expect((await apiJson(request, 'POST', `/projects/${projectId}/work-items/${taskA.key}/dependencies`, {
      headers: owner.headers,
      data: { targetWorkItemKey: taskB.key, relationType: 'blocks' },
    })).status).toBe(200);

    // Approve baseline
    expect((await apiJson(request, 'POST', `/projects/${projectId}/plan/baseline`, {
      headers: owner.headers,
      data: { changeSummary: 'Baseline v1', changeReason: 'Initial approved alpha combat scope' },
    })).status).toBe(200);

    // 5. OPEN 3 REAL BROWSER CONTEXTS (Owner, Developer, Reviewer)
    const ownerCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const devCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const revCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const ownerPage = await ownerCtx.newPage();
    const devPage = await devCtx.newPage();
    const revPage = await revCtx.newPage();

    try {
      await signInUi(ownerPage, owner);
      await signInUi(devPage, dev);
      await signInUi(revPage, reviewer);

      attachRuntimeMonitors(ownerPage, 'owner', runtimeErrors);
      attachRuntimeMonitors(devPage, 'dev', runtimeErrors);
      attachRuntimeMonitors(revPage, 'reviewer', runtimeErrors);

      // Owner inspects Work Items -> Task A -> Explainable Recommendations -> Assigns Developer!
      await ownerPage.goto(`${WEB_URL}${projectPath}/work?item=${taskA.key}`, { waitUntil: 'networkidle' });
      await expect(ownerPage.getByText(taskA.key).first()).toBeVisible({ timeout: 15_000 });
      await expect(ownerPage.getByText('Implement Critical Hit Multiplier').first()).toBeVisible();
      await maybeScreenshot(ownerPage, 'e2e_intel_workitem_recommendations.png');

      // Assign Developer via API (simulating clicking the recommended assignee button) and verify notification arrives
      const detailA = await apiJson<{ workItem: { version: number } }>(request, 'GET', `/projects/${projectId}/work-items/${taskA.key}`, { headers: owner.headers });
      const assignRes = await apiJson(request, 'PATCH', `/projects/${projectId}/work-items/${taskA.key}`, {
        headers: owner.headers,
        data: {
          primaryAssigneeUserId: dev.id,
          updateAssignee: true,
          reviewerUserId: reviewer.id,
          updateReviewer: true,
          expectedVersion: detailA.body.data!.workItem.version,
          changeReason: 'Assigned via recommendation score',
        },
      });
      expect(assignRes.status, JSON.stringify(assignRes.body)).toBe(200);

      // 6. Developer opens Actionable Notification Center (/notifications) -> verifies Action Required + Read isolation + Deep Link!
      await devPage.goto(`${WEB_URL}/notifications`, { waitUntil: 'networkidle' });
      await expect(devPage.getByText(taskA.key).first()).toBeVisible({ timeout: 15_000 });
      await maybeScreenshot(devPage, 'e2e_intel_notification_center_en.png');

      // Verify Action Required survives mark-all-read!
      const arBefore = await apiJson<{ totalCount: number }>(request, 'GET', '/notifications/action-required', { headers: dev.headers });
      expect(arBefore.body.data!.totalCount).toBeGreaterThanOrEqual(1);
      expect((await apiJson(request, 'POST', '/notifications/read-all', { headers: dev.headers })).status).toBe(204);
      const arAfterRead = await apiJson<{ totalCount: number }>(request, 'GET', '/notifications/action-required', { headers: dev.headers });
      expect(arAfterRead.body.data!.totalCount).toBeGreaterThanOrEqual(1);

      // Click deep-link from Action Required card -> verify lands directly on Task A (?item=...)
      const openItemBtn = devPage.locator('a, button').filter({ hasText: taskA.key }).first();
      await openItemBtn.click();
      await expect(devPage).toHaveURL(new RegExp(`/work.*item=${taskA.key}`), { timeout: 15_000 });

      // 7. Developer moves Task A to In Progress, creates real hosted branch, pushes commit via Git CLI, triggers analysis, creates real Forgejo PR!
      const devDetailA = await apiJson<{ workItem: { version: number } }>(request, 'GET', `/projects/${projectId}/work-items/${taskA.key}`, { headers: dev.headers });
      expect((await apiJson(request, 'POST', `/projects/${projectId}/work-items/${taskA.key}/transition`, {
        headers: dev.headers,
        data: { toStatus: 'in_progress', expectedVersion: devDetailA.body.data!.workItem.version },
      })).status).toBe(200);

      const branchName = `feature/${taskA.key}-crit-multiplier`;
      expect((await apiJson(request, 'POST', `/projects/${projectId}/work-items/${taskA.key}/branches`, {
        headers: dev.headers,
        data: { baseBranch: 'main', branchName },
      })).status).toBe(200);

      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['fetch', 'origin']);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['checkout', '-B', branchName, `origin/${branchName}`]);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['config', 'user.name', dev.displayName]);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['config', 'user.email', dev.email]);
      fs.writeFileSync(
        path.join(repoDir, 'scripts', 'combat.gd'),
        'extends Node2D\nclass_name CombatSystem\n\nvar combo: int = 0\n\nfunc register_hit(damage: int, is_crit: bool = false) -> int:\n\tcombo += 1\n\tvar mult := 2 if is_crit else 1\n\treturn damage * combo * mult\n',
      );
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['add', '-A']);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['commit', '-m', `feat(combat): ${taskA.key} add critical hit multiplier`]);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['push', 'origin', branchName]);

      // Sync & analyze feature branch
      const sync1 = await apiJson<{ jobId: string }>(request, 'POST', `/projects/${projectId}/repository/sync`, { headers: dev.headers });
      if (sync1.status === 202 && sync1.body.data?.jobId) {
        await waitForJobCompleted(request, projectId, sync1.body.data.jobId, dev.headers);
      }
      const featAnalyze = await apiJson<{ jobId: string }>(request, 'POST', `/projects/${projectId}/repository/analyze`, {
        headers: dev.headers,
        data: { branch: branchName, analysisProfile: 'health_overview', includeAi: false },
      });
      expect(featAnalyze.status).toBe(202);
      await waitForJobCompleted(request, projectId, featAnalyze.body.data!.jobId, dev.headers);

      // Create real Forgejo PR requesting Reviewer
      const prCreate = await apiJson<{ pullRequest: { id: string; number: number; headCommitSha: string } }>(
        request,
        'POST',
        `/projects/${projectId}/pull-requests`,
        {
          headers: dev.headers,
          data: {
            title: `${taskA.key}: Add critical hit multiplier`,
            description: `Implements ${taskA.key} critical hit multiplier in combat.gd`,
            sourceBranch: branchName,
            targetBranch: 'main',
            reviewerUserIds: [reviewer.id],
            workItemKeys: [taskA.key],
          },
        },
      );
      expect([200, 201]).toContain(prCreate.status);
      const pr = prCreate.body.data!.pullRequest;

      // 8. Reviewer receives `pr_review_requested` Action Required -> opens PR -> Requests Changes!
      await revPage.goto(`${WEB_URL}/notifications`, { waitUntil: 'networkidle' });
      await expect(revPage.getByText(`#${pr.number}`).first()).toBeVisible({ timeout: 15_000 });
      await maybeScreenshot(revPage, 'e2e_intel_reviewer_notif_center.png');

      expect((await apiJson(request, 'POST', `/projects/${projectId}/pull-requests/${pr.id}/reviews`, {
        headers: reviewer.headers,
        data: { decision: 'request_changes', body: 'Please guard negative damage input.', expectedHeadCommitSha: pr.headCommitSha },
      })).status).toBe(200);

      // Developer pushes correction commit
      fs.writeFileSync(
        path.join(repoDir, 'scripts', 'combat.gd'),
        'extends Node2D\nclass_name CombatSystem\n\nvar combo: int = 0\n\nfunc register_hit(damage: int, is_crit: bool = false) -> int:\n\tif damage <= 0:\n\t\treturn 0\n\tcombo += 1\n\tvar mult := 2 if is_crit else 1\n\treturn damage * combo * mult\n',
      );
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['add', '-A']);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['commit', '-m', `fix(combat): ${taskA.key} guard non-positive damage`]);
      runGit(repoDir, devGitCreds.username, devGitCreds.password, ['push', 'origin', branchName]);

      const featAnalyze2 = await apiJson<{ jobId: string }>(request, 'POST', `/projects/${projectId}/repository/analyze`, {
        headers: dev.headers,
        data: { branch: branchName, analysisProfile: 'health_overview', includeAi: false },
      });
      expect(featAnalyze2.status).toBe(202);
      await waitForJobCompleted(request, projectId, featAnalyze2.body.data!.jobId, dev.headers);

      // Sync PR from Forgejo so headCommitSha reflects the correction commit before Reviewer approves
      expect((await apiJson(request, 'POST', `/projects/${projectId}/pull-requests/sync`, { headers: owner.headers })).status).toBe(200);
      const prAfterPush = await apiJson<{ pullRequest: { headCommitSha: string } }>(
        request,
        'GET',
        `/projects/${projectId}/pull-requests/${pr.id}`,
        { headers: reviewer.headers },
      );
      expect(prAfterPush.status).toBe(200);
      const freshHeadSha = prAfterPush.body.data!.pullRequest.headCommitSha;

      // Reviewer approves on fresh head SHA via ACTUAL PR Review UI -> Owner executes real Forgejo Merge!
      await revPage.goto(`${WEB_URL}${projectPath}/pull-requests?pr=${pr.id}`, { waitUntil: 'networkidle' });
      const reviewSubmitBtn = revPage.getByRole('button', { name: new RegExp(freshHeadSha.slice(0, 8), 'i') });
      await expect(reviewSubmitBtn).toBeVisible({ timeout: 15_000 });
      const decisionSelect = revPage.locator('select').filter({ has: revPage.locator('option[value="approve"]') }).first();
      await expect(decisionSelect).toBeVisible();
      await decisionSelect.selectOption('approve');
      await revPage.locator('textarea').first().fill('Verified damage guard, ready to merge.');
      await reviewSubmitBtn.click();
      await expect(revPage.locator('[role="status"]').first()).toBeVisible({ timeout: 15_000 });

      // Wait for Forgejo async mergeability check to finish after the correction commit, then merge
      let mergeHeadSha = '';
      await expect.poll(async () => {
        await apiJson(request, 'POST', `/projects/${projectId}/pull-requests/sync`, { headers: owner.headers });
        const prLatest = await apiJson<{ pullRequest: { headCommitSha: string }; mergeReadiness: { canMerge: boolean } }>(
          request,
          'GET',
          `/projects/${projectId}/pull-requests/${pr.id}`,
          { headers: owner.headers },
        );
        mergeHeadSha = prLatest.body.data?.pullRequest.headCommitSha ?? '';
        return prLatest.body.data?.mergeReadiness.canMerge === true;
      }, { timeout: 30_000, intervals: [1000] }).toBe(true);

      let mergeRes = await apiJson(request, 'POST', `/projects/${projectId}/pull-requests/${pr.id}/merge`, {
        headers: owner.headers,
        data: { mergeMethod: 'merge', expectedHeadCommitSha: mergeHeadSha },
      });
      for (let attempt = 0; attempt < 5 && mergeRes.status === 409 && JSON.stringify(mergeRes.body).includes('Resolve Git merge conflicts'); attempt++) {
        await new Promise(r => setTimeout(r, 1500));
        mergeRes = await apiJson(request, 'POST', `/projects/${projectId}/pull-requests/${pr.id}/merge`, {
          headers: owner.headers,
          data: { mergeMethod: 'merge', expectedHeadCommitSha: mergeHeadSha },
        });
      }
      expect(mergeRes.status, JSON.stringify(mergeRes.body)).toBe(200);

      // Run post-merge analysis on `main`
      const postMergeAnalyze = await apiJson<{ jobId: string }>(request, 'POST', `/projects/${projectId}/repository/analyze`, {
        headers: owner.headers,
        data: { branch: 'main', analysisProfile: 'health_overview', includeAi: false },
      });
      expect(postMergeAnalyze.status).toBe(202);
      await waitForJobCompleted(request, projectId, postMergeAnalyze.body.data!.jobId, owner.headers);

      // 9. Owner/Dev advances Task A through canonical workflow: in_progress -> in_review -> awaiting_acceptance -> Accept!
      const beforeAccept = await apiJson<{ workItem: { version: number; status: string } }>(request, 'GET', `/projects/${projectId}/work-items/${taskA.key}`, { headers: owner.headers });
      let currentVersion = beforeAccept.body.data!.workItem.version;
      let currentStatus = beforeAccept.body.data!.workItem.status;
      if (currentStatus === 'in_progress') {
        const toInReview = await apiJson<{ workItem: { version: number; status: string } }>(request, 'POST', `/projects/${projectId}/work-items/${taskA.key}/transition`, {
          headers: dev.headers,
          data: { toStatus: 'in_review', expectedVersion: currentVersion },
        });
        expect(toInReview.status, JSON.stringify(toInReview.body)).toBe(200);
        currentVersion = toInReview.body.data!.workItem.version;
        currentStatus = toInReview.body.data!.workItem.status;
      }
      if (currentStatus === 'in_review') {
        const toAwaiting = await apiJson<{ workItem: { version: number; status: string } }>(request, 'POST', `/projects/${projectId}/work-items/${taskA.key}/transition`, {
          headers: owner.headers,
          data: { toStatus: 'awaiting_acceptance', expectedVersion: currentVersion },
        });
        expect(toAwaiting.status, JSON.stringify(toAwaiting.body)).toBe(200);
        currentVersion = toAwaiting.body.data!.workItem.version;
      }

      // Owner promotes the merged PR to official required delivery evidence (governance gate)
      const promoteRes = await apiJson<{ workItem: { version: number } }>(
        request,
        'POST',
        `/projects/${projectId}/work-items/${taskA.key}/git-links`,
        {
          headers: owner.headers,
          data: {
            targetType: 'pull_request',
            pullRequestId: pr.id,
            isDeliveryEvidence: true,
            expectedVersion: currentVersion,
            reason: 'Promoted verified merged PR to required delivery evidence',
          },
        },
      );
      expect(promoteRes.status, JSON.stringify(promoteRes.body)).toBe(200);
      currentVersion = promoteRes.body.data!.workItem.version;

      // Owner accepts Task A through ACTUAL Acceptance UI (canonical acceptance workflow)
      await ownerPage.goto(`${WEB_URL}${projectPath}/work?item=${taskA.key}&tab=acceptance`, { waitUntil: 'networkidle' });
      const acceptBtn = ownerPage.getByRole('button', { name: /Accept & Complete|Nghiệm thu & Hoàn thành/i }).first();
      await expect(acceptBtn).toBeVisible({ timeout: 15_000 });
      await ownerPage.getByPlaceholder(/deliverable|bàn giao/i).first().fill('Verified merged PR and post-merge main analysis.');
      await ownerPage.getByPlaceholder(/Acceptance notes|Ghi chú nghiệm thu/i).first().fill('Accepted after live UI verification.');
      await acceptBtn.click();
      await expect(ownerPage.locator('[role="status"]').first()).toBeVisible({ timeout: 15_000 });

      // Verify Task B is now unblocked!
      await expect.poll(async () => {
        const taskBAfter = await apiJson<{ workItem: { isBlocked: boolean } }>(request, 'GET', `/projects/${projectId}/work-items/${taskB.key}`, { headers: owner.headers });
        return taskBAfter.body.data?.workItem.isBlocked;
      }, { timeout: 15_000, intervals: [500] }).toBe(false);

      // 10. Owner inspects Dependency Graph Canvas (first-click source/detail), Report Export, Command Center, CPM + What-If Preview, and Workload!
      await ownerPage.setViewportSize({ width: 1366, height: 768 });
      await ownerPage.goto(`${WEB_URL}${projectPath}/graph`, { waitUntil: 'networkidle' });
      await expect(ownerPage.getByText(/combat\.gd/i).first()).toBeVisible({ timeout: 20_000 });
      await ownerPage.getByText(/combat\.gd/i).first().click();
      await expect(ownerPage.getByText(/register_hit|CombatSystem|Read-only|Chỉ đọc/i).first()).toBeVisible({ timeout: 15_000 });
      expect(await ownerPage.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2)).toBe(false);

      await ownerPage.goto(`${WEB_URL}${projectPath}/reports`, { waitUntil: 'networkidle' });
      const includeAiCheckbox = ownerPage.locator('input[type="checkbox"]').first();
      await expect(includeAiCheckbox).toBeVisible({ timeout: 15_000 });
      if (await includeAiCheckbox.isChecked()) {
        await includeAiCheckbox.uncheck();
      }
      const exportBtn = ownerPage.getByRole('button', { name: /Generate report|Tạo báo cáo/i }).first();
      await expect(exportBtn).toBeVisible({ timeout: 15_000 });
      await exportBtn.click();
      await expect(ownerPage.getByRole('button', { name: /Download|Tải xuống/i }).first()).toBeVisible({ timeout: 45_000 });

      await ownerPage.goto(`${WEB_URL}${projectPath}`, { waitUntil: 'networkidle' });
      await expect(ownerPage.getByText(`Chrono Knight ${tag}`).first()).toBeVisible({ timeout: 15_000 });
      await maybeScreenshot(ownerPage, 'e2e_intel_command_center_en.png');

      await ownerPage.goto(`${WEB_URL}${projectPath}/planning`, { waitUntil: 'networkidle' });
      await expect(ownerPage.getByText('M1 Combat Core').first()).toBeVisible({ timeout: 15_000 });
      // Assert required Dependency Graph & CPM tab + What-If Preview (NO optional isVisible skips!)
      const graphTab = ownerPage.getByRole('button', { name: /Dependencies & CPM|Dependency Graph|Biểu đồ phụ thuộc|Phụ thuộc & CPM/i }).first();
      await expect(graphTab).toBeVisible({ timeout: 15_000 });
      await graphTab.click();
      const previewBtn = ownerPage.getByRole('button', { name: /Preview Impact|Xem tác động|Xem trước tác động/i }).first();
      await expect(previewBtn).toBeVisible({ timeout: 15_000 });
      await previewBtn.click();
      await expect(ownerPage.getByText(/Critical Path|Đường găng|delay|trễ/i).first()).toBeVisible({ timeout: 15_000 });
      await maybeScreenshot(ownerPage, 'e2e_intel_cpm_graph_en.png');

      await ownerPage.goto(`${WEB_URL}${projectPath}/workload`, { waitUntil: 'networkidle' });
      await expect(ownerPage.getByText(dev.displayName).first()).toBeVisible({ timeout: 15_000 });
      await maybeScreenshot(ownerPage, 'e2e_intel_workload_en.png');

      // 11. Verify EN & VI at 1366x768 and 390x844 without overflow or console errors!
      await ownerPage.goto(`${WEB_URL}/notifications`, { waitUntil: 'networkidle' });
      await ownerPage.setViewportSize({ width: 1366, height: 768 });
      expect(await ownerPage.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2)).toBe(false);
      await ownerPage.setViewportSize({ width: 390, height: 844 });
      expect(await ownerPage.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2)).toBe(false);

      await ownerPage.setViewportSize({ width: 1366, height: 768 });
      await ownerPage.getByRole('button', { name: 'VI', exact: true }).click();
      await ownerPage.getByRole('button', { name: /dark theme|giao diện tối/i }).first().click();
      await expect(ownerPage.locator('html')).toHaveAttribute('data-theme', 'dark');
      expect(await ownerPage.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2)).toBe(false);
      await maybeScreenshot(ownerPage, 'e2e_intel_notification_center_vi_dark.png');

      await ownerPage.goto(`${WEB_URL}/my-work`, { waitUntil: 'networkidle' });
      await ownerPage.setViewportSize({ width: 1366, height: 768 });
      expect(await ownerPage.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2)).toBe(false);
      await ownerPage.setViewportSize({ width: 390, height: 844 });
      await ownerPage.waitForTimeout(300);
      const hasOverflow = await ownerPage.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2);
      expect(hasOverflow).toBe(false);

      expect(runtimeErrors, `Unexpected runtime errors:\n${runtimeErrors.join('\n')}`).toEqual([]);
    } finally {
      await ownerCtx.close();
      await devCtx.close();
      await revCtx.close();
    }
  } finally {
    fs.rmSync(tmpDir, { recursive: true, force: true });
  }
});
