#!/usr/bin/env node
/**
 * Real, idempotent development-only demo dataset seeder for GodForge.
 * Requires `npm run demo:start` (PostgreSQL, Redis, RabbitMQ, MinIO, Forgejo 15, Mailpit, API, Worker).
 *
 * Seeds:
 * - 3 real demo accounts (OrganizationOwner/ProjectOwner, Developer, Viewer)
 * - "GodForge Demo Studio" with 3 Godot 4.3 projects (Emberfall RPG, Pixel Dungeon, Celestial Platformer)
 * - Real hosted Forgejo repositories + multi-revision Git history pushed via actual `git push`
 * - Commit 1 (intentional broken scene ref + duplicate & orphan textures) -> full Worker analysis
 * - Commit 2 (fixes broken ref, modifies 1 script) -> real Git-diff incremental Worker analysis + optional live Gemini AI advisory
 * - Distinct 64x64 procedural PNG assets uploaded to real MinIO Asset Vault across visibility scopes + download verification
 * - Finding assignment + review comment collaboration
 * - Async Worker-rendered PDF 1.4, JSON, and CSV technical reports verified via real byte downloads
 */

import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import zlib from 'node:zlib';

const ROOT = path.resolve(import.meta.dirname, '..');
const STATE_PATH = path.join(ROOT, '.demo-state.json');
const API_URL = (process.env.API_URL || 'http://127.0.0.1:15072').replace(/\/+$/, '');
const MAILPIT_URL = (process.env.MAILPIT_URL || 'http://127.0.0.1:18025').replace(/\/+$/, '');
const ORG_NAME = 'GodForge Demo Studio';

if (process.env.NODE_ENV === 'production') {
  console.error('[seed] Refusing to run development demo seeder when NODE_ENV=production.');
  process.exit(1);
}

// --- Distinct 64x64 procedural PNG generator (zero external dependencies) ---
const CRC_TABLE = (() => {
  const t = new Uint32Array(256);
  for (let n = 0; n < 256; n++) {
    let c = n;
    for (let k = 0; k < 8; k++) c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1);
    t[n] = c >>> 0;
  }
  return t;
})();

function crc32(buf) {
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) c = CRC_TABLE[(c ^ buf[i]) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}

function pngChunk(type, data) {
  const len = Buffer.alloc(4);
  len.writeUInt32BE(data.length, 0);
  const tag = Buffer.from(type, 'ascii');
  const crcBuf = Buffer.alloc(4);
  crcBuf.writeUInt32BE(crc32(Buffer.concat([tag, data])), 0);
  return Buffer.concat([len, tag, data, crcBuf]);
}

function createProceduralPng(width, height, pixelFn) {
  const raw = Buffer.alloc((width * 4 + 1) * height);
  for (let y = 0; y < height; y++) {
    const row = y * (width * 4 + 1);
    raw[row] = 0; // filter None
    for (let x = 0; x < width; x++) {
      const [r, g, b, a] = pixelFn(x, y, width, height);
      const idx = row + 1 + x * 4;
      raw[idx] = r; raw[idx + 1] = g; raw[idx + 2] = b; raw[idx + 3] = a;
    }
  }
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr[8] = 8; // bit depth
  ihdr[9] = 6; // RGBA
  const sig = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);
  return Buffer.concat([
    sig,
    pngChunk('IHDR', ihdr),
    pngChunk('IDAT', zlib.deflateSync(raw)),
    pngChunk('IEND', Buffer.alloc(0)),
  ]);
}

const ART_ASSETS = {
  emberIcon: createProceduralPng(64, 64, (x, y) => {
    const dx = x - 32, dy = y - 32;
    const dist = Math.hypot(dx, dy);
    if (dist < 18) return [255, 132, 42, 255];
    if (dist < 26) return [214, 69, 38, 255];
    return [18, 22, 32, 255];
  }),
  knightPortrait: createProceduralPng(64, 64, (x, y) => {
    const border = x < 4 || y < 4 || x > 59 || y > 59;
    if (border) return [71, 140, 191, 255];
    const visor = y >= 22 && y <= 30 && x >= 18 && x <= 46;
    if (visor) return [251, 191, 36, 255];
    const helm = x >= 14 && x <= 50 && y >= 12 && y <= 50;
    return helm ? [54, 66, 88, 255] : [17, 19, 24, 255];
  }),
  bossArena: createProceduralPng(64, 64, (x, y) => {
    const ring = Math.abs(Math.hypot(x - 32, y - 32) - 22) < 3.5;
    if (ring) return [248, 113, 113, 255];
    const cross = Math.abs(x - 32) < 3 || Math.abs(y - 32) < 3;
    return cross ? [129, 140, 248, 255] : [14, 15, 22, 255];
  }),
  studioEmblem: createProceduralPng(64, 64, (x, y) => {
    const hex = Math.abs(x - 32) + Math.abs(y - 32) < 24;
    if (hex) return [71, 140, 191, 255];
    return ((x + y) % 8 < 2) ? [28, 34, 48, 255] : [12, 14, 20, 255];
  }),
  orphanTile: createProceduralPng(64, 64, (x, y) => {
    const checker = ((x >> 3) + (y >> 3)) % 2 === 0;
    return checker ? [52, 211, 153, 255] : [20, 83, 65, 255];
  }),
};

function loadDemoState() {
  if (!fs.existsSync(STATE_PATH)) {
    throw new Error('Demo state file (.demo-state.json) not found. Run `npm run demo:start` first.');
  }
  return JSON.parse(fs.readFileSync(STATE_PATH, 'utf8'));
}

async function request(method, route, { token, body, formData, headers: extraHeaders } = {}) {
  const headers = { ...(extraHeaders || {}) };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body && !formData) headers['Content-Type'] = 'application/json';
  const res = await fetch(`${API_URL}${route}`, {
    method,
    headers,
    body: formData ? formData : body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(30000),
  });
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = { raw: text }; }
  return { status: res.status, ok: res.ok, json };
}

async function eventually(label, fn, timeoutMs = 90000) {
  const deadline = Date.now() + timeoutMs;
  let lastErr = null;
  while (Date.now() < deadline) {
    try {
      const val = await fn();
      if (val) return val;
    } catch (e) { lastErr = e; }
    await new Promise((r) => setTimeout(r, 600));
  }
  throw new Error(`Timed out waiting for ${label}${lastErr ? `: ${lastErr.message}` : ''}`);
}

async function waitForMail(email, subjectPart) {
  return eventually(`Mailpit email (${subjectPart})`, async () => {
    const res = await fetch(`${MAILPIT_URL}/api/v1/messages?limit=100`);
    if (!res.ok) return null;
    const list = await res.json();
    const msg = (list.messages || []).find((m) =>
      (!subjectPart || (m.Subject || '').includes(subjectPart)) &&
      (m.To || []).some((to) => (to.Address || '').toLowerCase() === email.toLowerCase())
    );
    if (!msg) return null;
    const full = await fetch(`${MAILPIT_URL}/api/v1/message/${msg.ID}`);
    return full.ok ? full.json() : null;
  }, 45000);
}

async function ensureUser(email, displayName, password, forgejoToken) {
  const login = await request('POST', '/api/v1/auth/login', {
    body: { email, password, deviceName: 'GodForge Demo Seeder' },
  });
  let token, userId;
  if (login.ok && login.json?.data?.accessToken) {
    token = login.json.data.accessToken;
    userId = login.json.data.user.id;
    console.log(`[seed] Signed in existing user: ${email}`);
  } else {
    const otpReq = await request('POST', '/api/v1/auth/send-otp', { body: { email } });
    assert.equal(otpReq.status, 202, `Send OTP failed for ${email}`);
    const mail = await waitForMail(email, 'Email verification');
    const otp = (mail.HTML || '').match(/<strong>(\d{6})<\/strong>/)?.[1] || (mail.Text || '').match(/\b(\d{6})\b/)?.[1];
    assert.ok(otp, `OTP missing in Mailpit for ${email}`);
    const reg = await request('POST', '/api/v1/auth/register', { body: { email, password, displayName, otp } });
    assert.ok(reg.status === 201 || reg.status === 409, `Register failed for ${email}: ${reg.status}`);
    const after = await request('POST', '/api/v1/auth/login', { body: { email, password, deviceName: 'GodForge Demo Seeder' } });
    assert.equal(after.status, 200, `Login after registration failed for ${email}`);
    token = after.json.data.accessToken;
    userId = after.json.data.user.id;
    console.log(`[seed] Registered user: ${email}`);
  }

  if (forgejoToken) {
    const link = await request('POST', '/api/v1/users/me/forgejo-identity', { token, body: { personalToken: forgejoToken } });
    assert.equal(link.status, 200, `Linking Forgejo identity failed for ${email} (${link.status})`);
  }
  return { email, displayName, token, id: userId };
}

async function ensureOrgMembership(orgId, owner, member, role) {
  const membersRes = await request('GET', `/api/v1/organizations/${orgId}/members?page=1&pageSize=50`, { token: owner.token });
  const existing = (membersRes.json?.data || []).find((m) => m.userId === member.id && m.status === 'active');
  if (existing) return;

  const inv = await request('POST', `/api/v1/organizations/${orgId}/invitations`, {
    token: owner.token,
    body: { email: member.email, role },
  });
  assert.ok(inv.status === 201 || inv.status === 409, `Invite failed for ${member.email}: ${inv.status}`);
  const mail = await waitForMail(member.email, 'invitation');
  const href = (mail.HTML || '').match(/href="([^"]+)"/)?.[1];
  assert.ok(href, `Invitation link missing for ${member.email}`);
  const inviteToken = new URL(href.replaceAll('&amp;', '&')).searchParams.get('token');
  const accept = await request('POST', '/api/v1/organization-invitations/accept', { token: member.token, body: { token: inviteToken } });
  assert.equal(accept.status, 200, `Accept invite failed for ${member.email}: ${accept.status}`);
}

async function ensureProjectMember(projectId, owner, member, role) {
  const res = await request('GET', `/api/v1/projects/${projectId}/members?page=1&pageSize=50`, { token: owner.token });
  if ((res.json?.data || []).some((m) => m.userId === member.id && m.status === 'active')) return;
  const add = await request('POST', `/api/v1/projects/${projectId}/members`, {
    token: owner.token,
    body: { userId: member.id, role },
  });
  assert.equal(add.status, 201, `Add project member failed (${add.status})`);
}

function runGit(cwd, forgejoUser, forgejoToken, args) {
  const env = {
    ...process.env,
    GIT_TERMINAL_PROMPT: '0',
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_CONFIG_GLOBAL: process.platform === 'win32' ? 'NUL' : '/dev/null',
    GIT_CONFIG_COUNT: '3',
    GIT_CONFIG_KEY_0: 'http.extraHeader',
    GIT_CONFIG_VALUE_0: 'Authorization: Basic ' + Buffer.from(`${forgejoUser}:${forgejoToken}`).toString('base64'),
    GIT_CONFIG_KEY_1: 'credential.helper',
    GIT_CONFIG_VALUE_1: '',
    GIT_CONFIG_KEY_2: 'http.followRedirects',
    GIT_CONFIG_VALUE_2: 'false',
  };
  return execFileSync('git', args, { cwd, env, encoding: 'utf8', timeout: 60000 }).trim();
}

function copyDir(src, dest) {
  fs.mkdirSync(dest, { recursive: true });
  for (const entry of fs.readdirSync(src, { withFileTypes: true })) {
    const s = path.join(src, entry.name);
    const d = path.join(dest, entry.name);
    if (entry.isDirectory()) copyDir(s, d);
    else fs.copyFileSync(s, d);
  }
}

async function waitJob(projectId, jobId, token, label) {
  return eventually(label, async () => {
    const res = await request('GET', `/api/v1/projects/${projectId}/jobs/${jobId}`, { token });
    if (!res.ok) return null;
    const job = res.json.data;
    if (['Failed', 'DeadLettered', 'Cancelled', 'Timeout'].includes(job.status)) {
      throw new Error(`Job ${jobId} terminated with ${job.status} (${job.errorCode || job.errorMessage || 'unknown'})`);
    }
    return job.status === 'Completed' ? job : null;
  }, 180000);
}

async function ensureHostedRepository(project, owner) {
  const existing = await request('GET', `/api/v1/projects/${project.id}/repository`, { token: owner.token });
  if (existing.ok && existing.json?.data && (existing.json.data.status === 'Ready' || (existing.json.data.status === 'Error' && existing.json.data.cloneUrl))) {
    return existing.json.data;
  }
  if (!existing.ok) {
    const prov = await request('POST', `/api/v1/projects/${project.id}/repository/hosted`, {
      token: owner.token,
      body: { name: project.slug, defaultBranch: 'main', isPrivate: true },
    });
    assert.ok(prov.status === 202 || prov.status === 201 || prov.status === 409, `Provision hosted repo failed: ${prov.status} ${JSON.stringify(prov.json)}`);
  }
  return eventually(`hosted repository Ready for ${project.name}`, async () => {
    const r = await request('GET', `/api/v1/projects/${project.id}/repository`, { token: owner.token });
    return r.ok && r.json?.data?.status === 'Ready' && r.json?.data?.accessConfirmedGeneration > 0 ? r.json.data : null;
  }, 60000);
}

async function pushAndAnalyzeEmberfall(project, repo, owner, forgejoToken, enableAi) {
  const revsBefore = (await request('GET', `/api/v1/projects/${project.id}/revisions`, { token: owner.token })).json?.data || [];
  if (revsBefore.length >= 2) {
    const headHealth = (await request('GET', `/api/v1/projects/${project.id}/revisions/${revsBefore[0].commitSha}/health`, { token: owner.token })).json?.data;
    if (headHealth?.executionMode === 'incremental' && (headHealth.reusedFileCount ?? 0) > 0) {
      console.log(`[seed] Emberfall RPG already has ${revsBefore.length} analyzed revisions (HEAD incremental, reused=${headHealth.reusedFileCount}); skipping Git push.`);
      return revsBefore;
    }
  }

  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'godforge-demo-emberfall-'));
  try {
    runGit(tmp, 'demo-lead', forgejoToken, ['clone', repo.cloneUrl, 'repo']);
    const repoDir = path.join(tmp, 'repo');
    runGit(repoDir, 'demo-lead', forgejoToken, ['config', 'user.name', 'Avery Chen']);
    runGit(repoDir, 'demo-lead', forgejoToken, ['config', 'user.email', 'lead@godforge-demo.local']);
    runGit(repoDir, 'demo-lead', forgejoToken, ['checkout', '-B', 'main']);

    if (revsBefore.length < 1) {
      copyDir(path.join(ROOT, 'demo', 'fixtures', 'emberfall-rpg'), repoDir);
      fs.mkdirSync(path.join(repoDir, 'assets', 'textures'), { recursive: true });
      fs.writeFileSync(path.join(repoDir, 'assets', 'textures', 'ember_icon.png'), ART_ASSETS.emberIcon);
      // Intentional duplicate SHA-256 texture & orphan texture for real deterministic Asset Hygiene findings
      fs.writeFileSync(path.join(repoDir, 'assets', 'textures', 'ember_icon_copy.png'), ART_ASSETS.emberIcon);
      fs.writeFileSync(path.join(repoDir, 'assets', 'textures', 'unused_tile_orphan.png'), ART_ASSETS.orphanTile);

      // Commit 1: includes a deliberate broken scene reference (res://scenes/dungeons/missing_crypt.tscn)
      const brokenScene = `[gd_scene load_steps=2 format=3 uid="uid://emberfall_portal"]\n\n[ext_resource type="PackedScene" path="res://scenes/dungeons/missing_crypt.tscn" id="1_crypt"]\n\n[node name="DungeonPortal" type="Node2D"]\ntarget_scene = ExtResource("1_crypt")\n`;
      fs.mkdirSync(path.join(repoDir, 'scenes', 'dungeons'), { recursive: true });
      fs.writeFileSync(path.join(repoDir, 'scenes', 'dungeons', 'portal.tscn'), brokenScene);

      runGit(repoDir, 'demo-lead', forgejoToken, ['add', '-A']);
      const status1 = runGit(repoDir, 'demo-lead', forgejoToken, ['status', '--porcelain']).trim();
      if (status1) {
        runGit(repoDir, 'demo-lead', forgejoToken, ['commit', '-m', 'feat(emberfall): initial world scenes with unlinked crypt portal']);
        runGit(repoDir, 'demo-lead', forgejoToken, ['push', '-u', 'origin', 'main']);
      }

      const trig1 = await request('POST', `/api/v1/projects/${project.id}/repository/analyze`, {
        token: owner.token,
        body: { branch: 'main', analysisProfile: 'health_overview', includeAi: false },
      });
      assert.equal(trig1.status, 202, `Commit 1 analyze trigger failed: ${trig1.status} ${JSON.stringify(trig1.json)}`);
      await waitJob(project.id, trig1.json.data.jobId, owner.token, 'Emberfall Commit 1 analysis');
      console.log('[seed] Emberfall RPG Commit 1 analyzed (full baseline with real findings).');
    }

    // Commit 2 (or incremental follow-up): add missing_crypt.tscn & update quest_tracker.gd (non-main_scene!) -> triggers REAL incremental analysis!
    fs.mkdirSync(path.join(repoDir, 'scenes', 'dungeons'), { recursive: true });
    const cryptScene = `[gd_scene load_steps=2 format=3 uid="uid://emberfall_crypt"]\n\n[ext_resource type="Script" path="res://scripts/systems/quest_tracker.gd" id="1_qt"]\n\n[node name="EmberCrypt" type="Node2D"]\nscript = ExtResource("1_qt")\n\n[node name="BossAltar" type="Area2D" parent="." groups=["boss"]]\n`;
    fs.writeFileSync(path.join(repoDir, 'scenes', 'dungeons', 'missing_crypt.tscn'), cryptScene);
    const questPath = path.join(repoDir, 'scripts', 'systems', 'quest_tracker.gd');
    const currentQuest = fs.readFileSync(questPath, 'utf8');
    if (!currentQuest.includes('complete_crypt_quest')) {
      fs.appendFileSync(questPath, '\nfunc complete_crypt_quest() -> void:\n\tactive_quests.erase("Enter the Ember Crypt")\n');
    } else if (!currentQuest.includes('get_active_quest_count')) {
      fs.appendFileSync(questPath, '\nfunc get_active_quest_count() -> int:\n\treturn active_quests.size()\n');
    }

    runGit(repoDir, 'demo-lead', forgejoToken, ['add', '-A']);
    const status2 = runGit(repoDir, 'demo-lead', forgejoToken, ['status', '--porcelain']).trim();
    if (status2) {
      runGit(repoDir, 'demo-lead', forgejoToken, ['commit', '-m', 'fix(emberfall): resolve crypt portal reference and track quest completion']);
      runGit(repoDir, 'demo-lead', forgejoToken, ['push', 'origin', 'main']);
    }

    const trig2 = await request('POST', `/api/v1/projects/${project.id}/repository/analyze`, {
      token: owner.token,
      body: { branch: 'main', analysisProfile: 'health_overview', includeAi: enableAi },
    });
    assert.equal(trig2.status, 202, `Commit 2 analyze trigger failed: ${trig2.status} ${JSON.stringify(trig2.json)}`);
    await waitJob(project.id, trig2.json.data.jobId, owner.token, 'Emberfall incremental analysis');
    console.log(`[seed] Emberfall RPG incremental revision analyzed (AI=${enableAi}).`);
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }

  return (await request('GET', `/api/v1/projects/${project.id}/revisions`, { token: owner.token })).json?.data || [];
}

async function pushAndAnalyzeSimpleProject(project, fixtureName, repo, owner, forgejoToken) {
  const revsBefore = (await request('GET', `/api/v1/projects/${project.id}/revisions`, { token: owner.token })).json?.data || [];
  if (revsBefore.length >= 1) return revsBefore;

  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), `godforge-demo-${fixtureName}-`));
  try {
    runGit(tmp, 'demo-lead', forgejoToken, ['clone', repo.cloneUrl, 'repo']);
    const repoDir = path.join(tmp, 'repo');
    runGit(repoDir, 'demo-lead', forgejoToken, ['config', 'user.name', 'Avery Chen']);
    runGit(repoDir, 'demo-lead', forgejoToken, ['config', 'user.email', 'lead@godforge-demo.local']);
    runGit(repoDir, 'demo-lead', forgejoToken, ['checkout', '-B', 'main']);
    copyDir(path.join(ROOT, 'demo', 'fixtures', fixtureName), repoDir);
    runGit(repoDir, 'demo-lead', forgejoToken, ['add', '-A']);
    const statusSimple = runGit(repoDir, 'demo-lead', forgejoToken, ['status', '--porcelain']).trim();
    if (statusSimple) {
      runGit(repoDir, 'demo-lead', forgejoToken, ['commit', '-m', `feat(${fixtureName}): initial Godot 4.3 workspace`]);
      runGit(repoDir, 'demo-lead', forgejoToken, ['push', '-u', 'origin', 'main']);
    }

    const trig = await request('POST', `/api/v1/projects/${project.id}/repository/analyze`, {
      token: owner.token,
      body: { branch: 'main', analysisProfile: 'health_overview', includeAi: false },
    });
    assert.equal(trig.status, 202, `Analyze trigger failed for ${project.name}`);
    await waitJob(project.id, trig.json.data.jobId, owner.token, `${project.name} analysis`);
    console.log(`[seed] ${project.name} analyzed.`);
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
  return (await request('GET', `/api/v1/projects/${project.id}/revisions`, { token: owner.token })).json?.data || [];
}

async function enableAiPolicyIfConfigured(orgId, projectId, owner) {
  // Enable org AI policy + project AI preference; if platform Gemini is disabled, org policy update still succeeds cleanly.
  const orgPol = await request('GET', `/api/v1/organizations/${orgId}/settings`, { token: owner.token });
  if (orgPol.ok && orgPol.json?.data && !orgPol.json.data.aiAdvisoryAllowed) {
    await request('PUT', `/api/v1/organizations/${orgId}/settings`, {
      token: owner.token,
      body: { aiAdvisoryAllowed: true, version: orgPol.json.data.version },
    });
  }
  const projSet = await request('GET', `/api/v1/projects/${projectId}/settings`, { token: owner.token });
  if (projSet.ok && projSet.json?.data) {
    const s = projSet.json.data;
    if (!s.aiAdvisoryEnabled) {
      await request('PUT', `/api/v1/projects/${projectId}/settings`, {
        token: owner.token,
        body: {
          analysisProfileKey: s.analysisProfileKey,
          aiAdvisoryEnabled: true,
          defaultAssetVisibility: s.defaultAssetVisibility,
          notificationPolicyVersion: s.notificationPolicyVersion,
          version: s.version,
        },
      });
    }
    const refreshed = await request('GET', `/api/v1/projects/${projectId}/settings`, { token: owner.token });
    return Boolean(refreshed.json?.data?.effectiveAiAdvisory?.value);
  }
  return false;
}

async function seedAndVerifyVault(projectId, owner, viewer) {
  const existing = (await request('GET', `/api/v1/projects/${projectId}/assets`, { token: owner.token })).json?.data || [];
  const byPath = new Map(existing.map((a) => [a.logicalPath, a]));

  const specs = [
    { logicalPath: 'res://assets/characters/ember_knight_portrait.png', visibility: 'project', fileName: 'ember_knight_portrait.png', bytes: ART_ASSETS.knightPortrait },
    { logicalPath: 'res://assets/concepts/boss_arena_confidential.png', visibility: 'owner', fileName: 'boss_arena_confidential.png', bytes: ART_ASSETS.bossArena },
    { logicalPath: 'res://assets/branding/studio_emblem.png', visibility: 'organization', fileName: 'studio_emblem.png', bytes: ART_ASSETS.studioEmblem },
  ];

  for (const spec of specs) {
    if (!byPath.has(spec.logicalPath)) {
      const fd = new FormData();
      fd.append('logicalPath', spec.logicalPath);
      fd.append('displayName', spec.fileName);
      fd.append('visibility', spec.visibility);
      fd.append('licenseSpdx', 'Proprietary');
      fd.append('file', new Blob([spec.bytes], { type: 'image/png' }), spec.fileName);
      const up = await request('POST', `/api/v1/projects/${projectId}/assets`, { token: owner.token, formData: fd });
      assert.equal(up.status, 201, `Vault upload failed for ${spec.logicalPath}: ${up.status} ${JSON.stringify(up.json)}`);
      byPath.set(spec.logicalPath, up.json.data);
      console.log(`[seed] Uploaded real 64x64 PNG to MinIO Vault: ${spec.logicalPath} (${spec.visibility})`);
    }
  }

  // Verify authorized signed download returns exact SHA-256 bytes!
  const ownerAsset = byPath.get('res://assets/concepts/boss_arena_confidential.png');
  const dlGrant = await request('POST', `/api/v1/projects/${projectId}/assets/${ownerAsset.id}/download`, { token: owner.token, body: {} });
  assert.equal(dlGrant.status, 200, 'Owner download grant failed');
  const grantData = dlGrant.json.data;
  const dlRes = await fetch(grantData.isExternalSignedUrl ? grantData.downloadUrl : `${API_URL}${grantData.downloadUrl}`, {
    headers: grantData.isExternalSignedUrl ? {} : { Authorization: `Bearer ${owner.token}` },
  });
  assert.equal(dlRes.status, 200, `Vault download HTTP ${dlRes.status}`);
  const downloadedBytes = Buffer.from(await dlRes.arrayBuffer());
  assert.equal(
    createHash('sha256').update(downloadedBytes).digest('hex'),
    createHash('sha256').update(ART_ASSETS.bossArena).digest('hex'),
    'Downloaded MinIO Vault asset SHA-256 mismatch!'
  );

  // Verify Viewer CANNOT read or download owner-scoped Vault asset!
  const viewerAttempt = await request('POST', `/api/v1/projects/${projectId}/assets/${ownerAsset.id}/download`, { token: viewer.token, body: {} });
  assert.ok(viewerAttempt.status === 404 || viewerAttempt.status === 403, `Expected unauthorized viewer denial, got ${viewerAttempt.status}`);

  const manifestVal = await request('POST', `/api/v1/projects/${projectId}/asset-manifest/validate`, { token: owner.token, body: {} });
  assert.equal(manifestVal.status, 200);
  assert.equal(manifestVal.json.data.isValid, true, 'Asset Vault manifest validation failed!');
}

async function seedAndVerifyReports(projectId, owner, baseSha, headSha) {
  const existing = (await request('GET', `/api/v1/projects/${projectId}/reports`, { token: owner.token })).json?.data || [];
  const readyFormats = new Set(existing.filter((r) => r.status === 'Ready').map((r) => r.format));

  for (const format of ['pdf', 'json', 'csv']) {
    if (readyFormats.has(format)) continue;
    const req = await request('POST', `/api/v1/projects/${projectId}/reports`, {
      token: owner.token,
      headers: { 'Idempotency-Key': `demo-${projectId}-${format}-${headSha.slice(0, 8)}` },
      body: { format, baseCommitSha: format === 'pdf' ? baseSha : null, headCommitSha: headSha },
    });
    assert.equal(req.status, 202, `Async report export (${format}) must return 202 Accepted, got ${req.status}: ${JSON.stringify(req.json)}`);
    const reportId = req.json.data.id;

    const ready = await eventually(`report ${format} Ready`, async () => {
      const r = await request('GET', `/api/v1/projects/${projectId}/reports/${reportId}`, { token: owner.token });
      if (!r.ok) return null;
      if (r.json.data.status === 'Failed') throw new Error(`Report ${reportId} failed in Worker.`);
      return r.json.data.status === 'Ready' ? r.json.data : null;
    }, 60000);

    const dl = await request('POST', `/api/v1/projects/${projectId}/reports/${ready.id}/download`, { token: owner.token, body: {} });
    assert.equal(dl.status, 200, `Report download grant (${format}) failed`);
    const grant = dl.json.data;
    const fileRes = await fetch(grant.isExternalSignedUrl ? grant.downloadUrl : `${API_URL}${grant.downloadUrl}`, {
      headers: grant.isExternalSignedUrl ? {} : { Authorization: `Bearer ${owner.token}` },
    });
    assert.equal(fileRes.status, 200, `Report byte fetch (${format}) returned ${fileRes.status}`);
    const buf = Buffer.from(await fileRes.arrayBuffer());
    if (format === 'pdf') {
      assert.ok(buf.subarray(0, 8).toString('ascii').startsWith('%PDF-1.4'), 'PDF header invalid');
      assert.ok(buf.toString('ascii').includes('Page 1 of'), 'PDF pagination footer missing');
    } else if (format === 'json') {
      const parsed = JSON.parse(buf.toString('utf8'));
      assert.ok(parsed.provenance?.commitSha, 'JSON report provenance missing');
    } else {
      assert.ok(buf.toString('utf8').includes('StableKey,RuleCode,Category,Severity'), 'CSV headers missing');
    }
    console.log(`[seed] Verified async Worker ${format.toUpperCase()} report (${buf.length} bytes).`);
  }
}

async function main() {
  const state = loadDemoState();
  const healthRes = await fetch(`${API_URL}/health/ready`, { signal: AbortSignal.timeout(10000) });
  assert.equal(healthRes.status, 200, `API not ready at ${API_URL}/health/ready — run \`npm run demo:start\` first.`);

  const signedInTokens = [];
  try {
  const lead = await ensureUser('lead@godforge-demo.local', 'Avery Chen (Studio Lead)', state.demoPassword, state.forgejoTokens.lead);
  signedInTokens.push(lead);
  const dev = await ensureUser('dev@godforge-demo.local', 'Mina Patel (Gameplay Dev)', state.demoPassword, state.forgejoTokens.dev);
  signedInTokens.push(dev);
  const viewer = await ensureUser('viewer@godforge-demo.local', 'Liam Brooks (QA Viewer)', state.demoPassword, state.forgejoTokens.viewer);
  signedInTokens.push(viewer);

  // Organization
  const orgList = (await request('GET', '/api/v1/organizations', { token: lead.token })).json?.data || [];
  let org = orgList.find((o) => o.name === ORG_NAME);
  if (!org) {
    const created = await request('POST', '/api/v1/organizations', {
      token: lead.token,
      body: { name: ORG_NAME, slug: 'godforge-demo-studio' },
    });
    assert.equal(created.status, 201, `Org create failed: ${created.status}`);
    org = created.json.data;
    console.log(`[seed] Created organization: ${org.name}`);
  }

  await ensureOrgMembership(org.id, lead, dev, 'organizationMember');
  await ensureOrgMembership(org.id, lead, viewer, 'organizationMember');

  // Projects
  const projSpecs = [
    { name: 'Emberfall RPG', slug: 'emberfall-rpg', fixture: 'emberfall-rpg', description: 'Flagship Godot 4.3 action RPG with multi-scene world graph, shaders, resources, incremental revisions, and MinIO Asset Vault policies.' },
    { name: 'Pixel Dungeon', slug: 'pixel-dungeon', fixture: 'pixel-dungeon', description: 'Procedural roguelike workspace demonstrating script dependencies and deterministic health checks.' },
    { name: 'Celestial Platformer', slug: 'celestial-platformer', fixture: 'celestial-platformer', description: 'Precision 2D platformer workspace highlighting clean scene hierarchy and zero critical findings.' },
  ];

  const existingProjs = (await request('GET', `/api/v1/organizations/${org.id}/projects`, { token: lead.token })).json?.data || [];
  const projectsBySlug = new Map(existingProjs.map((p) => [p.slug, p]));

  for (const spec of projSpecs) {
    let proj = projectsBySlug.get(spec.slug);
    if (!proj) {
      const created = await request('POST', `/api/v1/organizations/${org.id}/projects`, {
        token: lead.token,
        body: { name: spec.name, slug: spec.slug, description: spec.description, visibility: 'private' },
      });
      assert.equal(created.status, 201, `Create project ${spec.name} failed: ${created.status}`);
      proj = created.json.data;
      projectsBySlug.set(spec.slug, proj);
      console.log(`[seed] Created project: ${proj.name}`);
    }
    await ensureProjectMember(proj.id, lead, dev, 'developer');
    await ensureProjectMember(proj.id, lead, viewer, 'viewer');
  }

  // Emberfall RPG: full multi-revision hosted Git + incremental analysis + AI advisory + Vault + Collaboration + Async Reports
  const emberfall = projectsBySlug.get('emberfall-rpg');
  const aiAllowed = await enableAiPolicyIfConfigured(org.id, emberfall.id, lead);
  const emberRepo = await ensureHostedRepository(emberfall, lead);
  const emberRevs = await pushAndAnalyzeEmberfall(emberfall, emberRepo, lead, state.forgejoTokens.lead, aiAllowed);
  assert.ok(emberRevs.length >= 2, `Expected >= 2 analyzed revisions for Emberfall RPG, got ${emberRevs.length}`);

  const headSha = emberRevs[0].commitSha;
  const baseSha = emberRevs[emberRevs.length - 1].commitSha;
  const latestHealth = (await request('GET', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/health`, { token: lead.token })).json.data;
  const scenes = (await request('GET', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/scenes`, { token: lead.token })).json.data;
  const scripts = (await request('GET', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/scripts`, { token: lead.token })).json.data;
  const graph = (await request('GET', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/graph`, { token: lead.token })).json.data;
  const compare = (await request('POST', `/api/v1/projects/${emberfall.id}/revisions/compare`, {
    token: lead.token,
    body: { baseCommitSha: baseSha, headCommitSha: headSha },
  })).json.data;

  assert.ok(scenes.length >= 4, `Expected >= 4 parsed scenes on Emberfall RPG, found ${scenes.length}`);
  assert.ok(scripts.length >= 4, `Expected >= 4 parsed scripts on Emberfall RPG, found ${scripts.length}`);
  assert.ok(graph.totalNodes >= 5 && graph.totalEdges >= 4, 'Dependency graph missing real nodes/edges');
  assert.ok(compare.resolvedFindings.length >= 1, 'Expected Commit 2 to resolve the broken scene reference finding from Commit 1');
  console.log(`[seed] Verified Emberfall metadata: mode=${latestHealth.executionMode}, parsed=${latestHealth.reparsedFileCount}, reused=${latestHealth.reusedFileCount}, score=${latestHealth.overallScore}, resolved=${compare.resolvedFindings.length}`);

  if (aiAllowed) {
    let desiredModel = process.env.Gemini__Model || process.env.GEMINI_MODEL || '';
    if (!desiredModel && fs.existsSync(path.join(ROOT, '.env'))) {
      const m = fs.readFileSync(path.join(ROOT, '.env'), 'utf8').match(/^(?:Gemini__Model|GEMINI_MODEL)=(.+)$/m);
      if (m) desiredModel = m[1].trim().replace(/^["']|["']$/g, '');
    }
    let aiRes = await request('GET', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/ai-advisory`, { token: lead.token });
    const currentStatus = String(aiRes.json?.data?.advisory?.status || '').toLowerCase();
    const currentModel = String(aiRes.json?.data?.advisory?.model || '');
    const needsTrigger = !aiRes.ok || !aiRes.json?.data?.advisory || !['completed', 'degraded'].includes(currentStatus) || (desiredModel && currentModel !== desiredModel);
    if (needsTrigger) {
      const aiTrig = await request('POST', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/ai-advisory`, {
        token: lead.token,
        body: { branch: 'main', analysisProfile: 'health_overview' },
      });
      if (aiTrig.status === 202 && aiTrig.json?.data?.jobId) {
        await waitJob(emberfall.id, aiTrig.json.data.jobId, lead.token, `Emberfall live Gemini AI advisory (${desiredModel || 'default'})`);
        aiRes = await request('GET', `/api/v1/projects/${emberfall.id}/revisions/${headSha}/ai-advisory`, { token: lead.token });
      }
    }
    const adv = aiRes.json?.data?.advisory;
    if (aiRes.ok && adv) {
      const finalStatus = String(adv.status || '').toLowerCase();
      assert.ok(['completed', 'degraded', 'failed'].includes(finalStatus), `Unexpected AI advisory status: ${adv.status}`);
      if (finalStatus === 'completed') {
        console.log(`[seed] Verified live Gemini AI advisory: model=${adv.model}, findings=${aiRes.json.data.findings.length}, tokens=${adv.inputTokenCount ?? 0}/${adv.outputTokenCount ?? 0}`);
      } else {
        console.warn(`[seed] Gemini AI advisory recorded graceful degraded state: model=${adv.model}, status=${adv.status}, error=${adv.errorCode || 'upstream_unavailable'} (deterministic health unaffected).`);
      }
    } else {
      console.warn(`[seed] Gemini AI advisory unavailable after trigger (status=${aiRes.status}; upstream provider may be returning 503). Continuing with deterministic workspace seeding.`);
    }
  }

  // Finding collaboration (assign + comment on an actual deterministic finding)
  const findings = (await request('GET', `/api/v1/projects/${emberfall.id}/findings`, { token: lead.token })).json?.data || [];
  if (findings.length > 0 && !findings[0].assigneeUserId) {
    const f = findings[0];
    await request('POST', `/api/v1/projects/${emberfall.id}/findings/${encodeURIComponent(f.stableFindingKey)}/assignment`, {
      token: lead.token,
      body: { assigneeUserId: dev.id, priority: 'high' },
    });
    await request('POST', `/api/v1/projects/${emberfall.id}/findings/${encodeURIComponent(f.stableFindingKey)}/comments`, {
      token: dev.token,
      body: { content: 'Confirmed duplicate texture asset — consolidating into shared Ember icon resource in next sprint.' },
    });
    console.log(`[seed] Seeded real finding collaboration on ${f.ruleCode}.`);
  }

  await seedAndVerifyVault(emberfall.id, lead, viewer);
  await seedAndVerifyReports(emberfall.id, lead, baseSha, headSha);

  // Pixel Dungeon & Celestial Platformer
  for (const slug of ['pixel-dungeon', 'celestial-platformer']) {
    const proj = projectsBySlug.get(slug);
    const repo = await ensureHostedRepository(proj, lead);
    await pushAndAnalyzeSimpleProject(proj, slug, repo, lead, state.forgejoTokens.lead);
  }

  console.log('');
  console.log('===============================================================');
  console.log(' GodForge Demo Studio seeded and verified successfully!');
  console.log(' Accounts   : lead@godforge-demo.local (Owner), dev@godforge-demo.local (Dev), viewer@godforge-demo.local (Viewer)');
  console.log(' Credentials: stored locally in gitignored .demo-state.json (never logged)');
  console.log(' Projects   : Emberfall RPG (revisions + incremental + AI + Vault + Reports), Pixel Dungeon, Celestial Platformer');
  console.log('===============================================================');
  } finally {
    for (const u of signedInTokens) {
      await request('POST', '/api/v1/auth/logout', { token: u.token, body: { allSessions: true } }).catch(() => {});
    }
  }
}

main().catch((err) => {
  console.error('[seed] FAILED:', err.message);
  process.exit(1);
});
