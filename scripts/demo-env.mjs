#!/usr/bin/env node
/**
 * Reproducible local demo environment manager for GodForge.
 * Commands:
 *   node scripts/demo-env.mjs start   -> Starts Postgres, Redis, RabbitMQ, MinIO, Forgejo 15, Mailpit, API, Worker
 *   node scripts/demo-env.mjs verify  -> Verifies all live services, real analysis metadata, Vault & Report downloads
 *   node scripts/demo-env.mjs stop    -> Stops demo containers without destroying volumes or developer data
 */

import { execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import assert from 'node:assert/strict';

const ROOT = path.resolve(import.meta.dirname, '..');
const STATE_PATH = path.join(ROOT, '.demo-state.json');
const DEMO_PROJECT = 'godforge-demo';
const COMPOSE_BASE = [
  'compose', '-p', DEMO_PROJECT,
  '-f', 'docker-compose.backend.yml',
  '-f', 'docker-compose.hosted-git.yml',
  '-f', 'docker-compose.demo.yml',
];

const API_URL = 'http://127.0.0.1:15072';
const FORGEJO_URL = 'http://localhost:13000';
const MINIO_URL = 'http://127.0.0.1:19000';

function parseDotEnv() {
  const envPath = path.join(ROOT, '.env');
  const vars = {};
  if (!fs.existsSync(envPath)) return vars;
  for (const raw of fs.readFileSync(envPath, 'utf8').split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    const eq = line.indexOf('=');
    if (eq <= 0) continue;
    const k = line.slice(0, eq).trim();
    const v = line.slice(eq + 1).trim().replace(/^"(.*)"$/, '$1');
    vars[k] = v;
  }
  return vars;
}

function loadOrCreateState() {
  if (fs.existsSync(STATE_PATH)) {
    return JSON.parse(fs.readFileSync(STATE_PATH, 'utf8'));
  }
  const state = {
    forgejoDbPassword: randomBytes(24).toString('hex'),
    forgejoInstanceSecret: randomBytes(32).toString('hex'),
    forgejoWebhookSecret: randomBytes(32).toString('hex'),
    forgejoTokens: {},
    demoPassword: `GodForgeDemo!${randomBytes(6).toString('hex')}`,
  };
  fs.writeFileSync(STATE_PATH, JSON.stringify(state, null, 2), { mode: 0o600 });
  return state;
}

function saveState(state) {
  fs.writeFileSync(STATE_PATH, JSON.stringify(state, null, 2), { mode: 0o600 });
}

function composeEnv(state) {
  const dotEnv = parseDotEnv();
  return {
    ...process.env,
    FORGEJO_DB_PASSWORD: state.forgejoDbPassword,
    DEMO_FORGEJO_INSTANCE_SECRET: state.forgejoInstanceSecret,
    DEMO_FORGEJO_WEBHOOK_SECRET: state.forgejoWebhookSecret,
    DEMO_FORGEJO_API_TOKEN: state.forgejoTokens.service || '',
    DEMO_FORGEJO_PROVISIONER_TOKEN: state.forgejoTokens.provisioner || '',
    Gemini__Enabled: process.env.Gemini__Enabled || dotEnv.Gemini__Enabled || 'false',
    Gemini__ApiKey: process.env.Gemini__ApiKey || dotEnv.Gemini__ApiKey || '',
    Gemini__Model: process.env.Gemini__Model || dotEnv.Gemini__Model || 'gemini-3.8-flash',
    Gemini__Endpoint: process.env.Gemini__Endpoint || dotEnv.Gemini__Endpoint || 'https://generativelanguage.googleapis.com',
  };
}

function dockerCompose(args, state, opts = {}) {
  return execFileSync('docker', [...COMPOSE_BASE, ...args], {
    cwd: ROOT,
    env: composeEnv(state),
    encoding: 'utf8',
    maxBuffer: 16 * 1024 * 1024,
    ...opts,
  });
}

async function waitHealthy(label, url, timeoutMs = 90000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const r = await fetch(url, { signal: AbortSignal.timeout(4000) });
      if (r.ok) return;
    } catch { /* retry */ }
    await new Promise((r) => setTimeout(r, 1000));
  }
  throw new Error(`Timed out waiting for ${label} at ${url}`);
}

function ensureForgejoUserAndToken(state, role) {
  if (state.forgejoTokens[role] && /^[a-f0-9]{40}$/.test(state.forgejoTokens[role])) {
    return;
  }
  const username = `demo-${role}`;
  const isProvisioner = role === 'provisioner';
  try {
    dockerCompose([
      'exec', '-T', 'forgejo', 'forgejo', 'admin', 'user', 'create',
      '--username', username,
      '--password', `Fg!${randomBytes(16).toString('hex')}`,
      '--email', `${username}@godforge-demo.local`,
      '--must-change-password=false',
      ...(isProvisioner ? ['--admin'] : []),
    ], state, { stdio: 'pipe' });
  } catch {
    // User already exists in persisted Forgejo volume
  }

  const tokenName = `godforge-demo-${randomBytes(4).toString('hex')}`;
  const scopes = isProvisioner
    ? 'write:admin,write:user'
    : role === 'service'
      ? 'write:user,write:repository'
      : 'read:user,write:repository';
  const out = dockerCompose([
    'exec', '-T', 'forgejo', 'forgejo', 'admin', 'user', 'generate-access-token',
    '--username', username, '--token-name', tokenName, '--scopes', scopes, '--raw',
  ], state, { stdio: 'pipe' });
  const token = out.trim().split(/\s+/).at(-1);
  if (!/^[a-f0-9]{40}$/.test(token)) {
    throw new Error(`Forgejo token bootstrap failed for role '${role}'.`);
  }
  state.forgejoTokens[role] = token;
  saveState(state);
}

async function startDemo() {
  const state = loadOrCreateState();
  console.log('[demo:start] Starting infrastructure services (Postgres, Redis, RabbitMQ, MinIO, Mailpit, Forgejo 15)...');
  dockerCompose(['up', '-d', '--wait', 'postgres', 'redis', 'rabbitmq', 'minio', 'mailpit', 'forgejo-db', 'forgejo'], state, { stdio: 'inherit' });

  await waitHealthy('MinIO', `${MINIO_URL}/minio/health/live`);
  await waitHealthy('Forgejo', `${FORGEJO_URL}/api/v1/version`);

  for (const role of ['service', 'provisioner', 'lead', 'dev', 'viewer']) {
    ensureForgejoUserAndToken(state, role);
  }

  console.log('[demo:start] Starting GodForge API and Worker containers...');
  dockerCompose(['up', '-d', '--build', '--wait', 'api', 'worker'], state, { stdio: 'inherit' });
  await waitHealthy('GodForge API', `${API_URL}/health/ready`);

  const envVars = composeEnv(state);
  console.log('');
  console.log('===============================================================');
  console.log(' GodForge Demo Stack Ready (isolated project: godforge-demo)');
  console.log(` API       : ${API_URL}/swagger`);
  console.log(` Forgejo   : ${FORGEJO_URL}`);
  console.log(` MinIO API : ${MINIO_URL} (Console: http://127.0.0.1:19001)`);
  console.log(' Mailpit   : http://127.0.0.1:18025');
  console.log(` Gemini AI : ${envVars.Gemini__Enabled === 'true' && envVars.Gemini__ApiKey ? `ENABLED (${envVars.Gemini__Model})` : 'disabled (degraded-safe)'}`);
  console.log(' Next step : npm run demo:seed');
  console.log('===============================================================');
}

function stopDemo() {
  const state = loadOrCreateState();
  console.log('[demo:stop] Stopping godforge-demo containers (preserving persistent Postgres, MinIO, and Forgejo volumes)...');
  dockerCompose(['stop'], state, { stdio: 'inherit' });
  console.log('[demo:stop] Stopped cleanly.');
}

async function verifyDemo() {
  const state = loadOrCreateState();
  await waitHealthy('GodForge API', `${API_URL}/health/ready`, 15000);
  await waitHealthy('MinIO', `${MINIO_URL}/minio/health/live`, 15000);
  await waitHealthy('Forgejo', `${FORGEJO_URL}/api/v1/version`, 15000);

  const loginRes = await fetch(`${API_URL}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email: 'lead@godforge-demo.local', password: state.demoPassword, deviceName: 'Demo Verifier' }),
  });
  assert.equal(loginRes.status, 200, 'Demo owner login failed — run `npm run demo:seed` first.');
  const { data: auth } = await loginRes.json();
  const headers = { Authorization: `Bearer ${auth.accessToken}` };
  try {

  const orgs = (await (await fetch(`${API_URL}/api/v1/organizations`, { headers })).json()).data || [];
  const org = orgs.find((o) => o.name === 'GodForge Demo Studio');
  assert.ok(org, 'Organization "GodForge Demo Studio" missing.');

  const projects = (await (await fetch(`${API_URL}/api/v1/organizations/${org.id}/projects`, { headers })).json()).data || [];
  const emberfall = projects.find((p) => p.name === 'Emberfall RPG');
  assert.ok(emberfall, 'Project "Emberfall RPG" missing.');

  const revisions = (await (await fetch(`${API_URL}/api/v1/projects/${emberfall.id}/revisions`, { headers })).json()).data || [];
  assert.ok(revisions.length >= 2, `Expected >= 2 analyzed revisions on Emberfall RPG, found ${revisions.length}.`);

  const latestSha = revisions[0].commitSha;
  const health = (await (await fetch(`${API_URL}/api/v1/projects/${emberfall.id}/revisions/${latestSha}/health`, { headers })).json()).data;
  assert.ok(health && typeof health.overallScore === 'number', 'Latest revision health report missing.');

  const scenes = (await (await fetch(`${API_URL}/api/v1/projects/${emberfall.id}/revisions/${latestSha}/scenes`, { headers })).json()).data || [];
  assert.ok(scenes.length >= 3, `Expected >= 3 parsed scenes, found ${scenes.length}.`);

  const vault = (await (await fetch(`${API_URL}/api/v1/projects/${emberfall.id}/assets`, { headers })).json()).data || [];
  assert.ok(vault.length >= 3, `Expected >= 3 Asset Vault entries, found ${vault.length}.`);

  const reports = (await (await fetch(`${API_URL}/api/v1/projects/${emberfall.id}/reports`, { headers })).json()).data || [];
  const readyPdf = reports.find((r) => r.format === 'pdf' && r.status === 'Ready');
  assert.ok(readyPdf, 'Ready PDF technical report missing.');

  const dlGrant = (await (await fetch(`${API_URL}/api/v1/projects/${emberfall.id}/reports/${readyPdf.id}/download`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: '{}',
  })).json()).data;
  assert.ok(dlGrant?.downloadUrl, 'Report download URL missing.');
  const pdfRes = await fetch(dlGrant.isExternalSignedUrl ? dlGrant.downloadUrl : `${API_URL}${dlGrant.downloadUrl}`, {
    headers: dlGrant.isExternalSignedUrl ? {} : headers,
  });
  assert.equal(pdfRes.status, 200, `PDF download returned ${pdfRes.status}`);
  const pdfBytes = Buffer.from(await pdfRes.arrayBuffer());
  assert.ok(pdfBytes.subarray(0, 8).toString('ascii').startsWith('%PDF-1.4'), 'Downloaded report is not valid PDF 1.4.');

  console.log(`[demo:verify] PASS — Emberfall RPG: ${revisions.length} revisions, latest mode=${health.executionMode} (parsed=${health.reparsedFileCount}, reused=${health.reusedFileCount}), score=${health.overallScore}, scenes=${scenes.length}, vault=${vault.length}, PDF=${pdfBytes.length} bytes verified.`);
  } finally {
    await fetch(`${API_URL}/api/v1/auth/logout`, { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify({ allSessions: false }) }).catch(() => {});
  }
}

const cmd = process.argv[2] || 'start';
(async () => {
  if (cmd === 'start') await startDemo();
  else if (cmd === 'stop') stopDemo();
  else if (cmd === 'verify') await verifyDemo();
  else throw new Error(`Unknown command '${cmd}'. Use start | stop | verify.`);
})().catch((err) => {
  console.error(`[demo:${cmd}] FAILED:`, err.message);
  process.exit(1);
});
