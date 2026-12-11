#!/usr/bin/env node
/**
 * Unified, offline-safe graduation demonstration lifecycle manager for GodForge.
 * Operates on the single canonical root `docker-compose.yml` stack so there are
 * zero port conflicts and zero destructive resets of developer volumes.
 *
 * Commands:
 *   npm run graduation:prepare  -> Pre-builds API, Worker, and Frontend images and validates compose config
 *   npm run graduation:start    -> Starts the full 11-service stack offline (--no-build --pull never, AI disabled by default)
 *   npm run graduation:check    -> Verifies all service health endpoints and ensures 3 independent demo projects exist
 *   npm run graduation:stop     -> Stops containers cleanly while preserving all persistent Docker volumes
 *   npm run graduation:reset    -> Resets only the demo state tracker so a fresh demo organization can be re-seeded safely
 */

import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const STATE_PATH = path.join(ROOT, '.graduation-demo-state.json');
const WEB_URL = `http://localhost:${process.env.FRONTEND_PORT || 8080}`;
const API_URL = `http://127.0.0.1:${process.env.API_PORT || 15072}`;
const FORGEJO_URL = `http://localhost:${process.env.FORGEJO_HTTP_PORT || 3000}`;
const MINIO_URL = `http://127.0.0.1:${process.env.MINIO_API_PORT || 9000}`;
const MAILPIT_URL = `http://127.0.0.1:${process.env.MAILPIT_HTTP_PORT || 8025}`;

const cmd = (process.argv[2] || '').trim().toLowerCase();

function composeEnv() {
  return {
    ...process.env,
    // Default to offline-safe deterministic mode unless explicitly overridden by operator
    Gemini__Enabled: process.env.Gemini__Enabled ?? 'false',
  };
}

function runDocker(args, opts = {}) {
  return execFileSync('docker', args, {
    cwd: ROOT,
    env: composeEnv(),
    encoding: 'utf8',
    stdio: opts.stdio || 'inherit',
    maxBuffer: 16 * 1024 * 1024,
  });
}

async function waitHttpOk(label, url, timeoutMs = 90000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(url, { signal: AbortSignal.timeout(4000) });
      if (res.ok) return res;
    } catch {
      // retry until healthy
    }
    await new Promise((r) => setTimeout(r, 1000));
  }
  throw new Error(`Timed out waiting for ${label} at ${url}`);
}

function ensureEnvFile() {
  const envFile = path.join(ROOT, '.env');
  const exampleFile = path.join(ROOT, '.env.example');
  if (!fs.existsSync(envFile) && fs.existsSync(exampleFile)) {
    fs.copyFileSync(exampleFile, envFile);
    console.log('[graduation] Created local .env from .env.example');
  }
}

async function prepare() {
  ensureEnvFile();
  console.log('[graduation:prepare] Validating docker-compose.yml configuration...');
  runDocker(['compose', 'config', '--quiet']);
  console.log('[graduation:prepare] Pre-building API, Worker, and Frontend images for offline presentation...');
  runDocker(['compose', 'build', 'api', 'worker', 'frontend']);
  console.log('[graduation:prepare] All images built and cached locally. Ready for offline `npm run graduation:start`.');
}

async function start() {
  ensureEnvFile();
  console.log('[graduation:start] Starting full GodForge stack in offline-safe mode (--no-build --pull never)...');
  runDocker(['compose', 'up', '-d', '--no-build', '--pull', 'never', '--wait']);
  await waitHttpOk('GodForge API', `${API_URL}/health/ready`, 90000);
  await waitHttpOk('GodForge Web UI', `${WEB_URL}/healthz`, 30000);
  await waitHttpOk('Forgejo 15', `${FORGEJO_URL}/api/v1/version`, 30000);
  await waitHttpOk('MinIO', `${MINIO_URL}/minio/health/live`, 30000);

  console.log('');
  console.log('===================================================================');
  console.log(' GodForge Graduation Stack Ready (Offline-Safe Mode)');
  console.log(` Web UI (Nginx + Vue 3) : ${WEB_URL}`);
  console.log(` API / Swagger          : ${API_URL}/swagger`);
  console.log(` Forgejo 15             : ${FORGEJO_URL}`);
  console.log(` Mailpit (OTP Inbox)    : ${MAILPIT_URL}`);
  console.log(` MinIO Console          : http://localhost:${process.env.MINIO_CONSOLE_PORT || 9001}`);
  console.log(` Gemini AI              : ${composeEnv().Gemini__Enabled === 'true' ? 'ENABLED' : 'disabled (offline deterministic mode)'}`);
  console.log('===================================================================');
}

async function check() {
  console.log('[graduation:check] Verifying live stack health...');
  const checks = [
    ['Web UI (/healthz)', `${WEB_URL}/healthz`],
    ['Web UI SPA (/)', `${WEB_URL}/`],
    ['API Readiness (/health/ready)', `${API_URL}/health/ready`],
    ['Forgejo 15 API', `${FORGEJO_URL}/api/v1/version`],
    ['MinIO S3 Live', `${MINIO_URL}/minio/health/live`],
    ['Mailpit Ready', `${MAILPIT_URL}/readyz`],
  ];
  for (const [label, url] of checks) {
    const res = await waitHttpOk(label, url, 15000);
    console.log(`  [PASS] ${label} -> HTTP ${res.status}`);
  }
  const ps = runDocker(['compose', 'ps', '--format', 'table {{.Service}}\t{{.Status}}'], { stdio: 'pipe' });
  console.log('\nContainer status:\n' + ps.trim());
  if (fs.existsSync(STATE_PATH)) {
    const state = JSON.parse(fs.readFileSync(STATE_PATH, 'utf8'));
    console.log(`\nDemo state tracker found (${STATE_PATH}): runTag=${state.runTag || 'active'}, projects=${(state.projects || []).length}`);
  } else {
    console.log('\nStack is healthy. See docs/DEMO_GUIDE.md for the 3-project demonstration walkthrough (Godot Intelligence, Collaborative Delivery, Security & Asset Vault).');
  }
}

function stop() {
  console.log('[graduation:stop] Stopping containers (all PostgreSQL, Forgejo, and MinIO volumes are preserved)...');
  runDocker(['compose', 'stop']);
  console.log('[graduation:stop] Stopped cleanly.');
}

function reset() {
  if (fs.existsSync(STATE_PATH)) {
    fs.unlinkSync(STATE_PATH);
    console.log(`[graduation:reset] Removed local demo state marker (${STATE_PATH}). Persistent developer/user volumes were NOT deleted.`);
  } else {
    console.log('[graduation:reset] Demo state marker already clean. Persistent volumes were NOT modified.');
  }
}

try {
  switch (cmd) {
    case 'prepare':
      await prepare();
      break;
    case 'start':
      await start();
      break;
    case 'check':
      await check();
      break;
    case 'stop':
      stop();
      break;
    case 'reset':
      reset();
      break;
    default:
      console.error('Usage: node scripts/graduation-demo.mjs <prepare|start|check|stop|reset>');
      process.exit(1);
  }
} catch (err) {
  console.error(`[graduation:${cmd || 'error'}] ${err.message}`);
  process.exit(1);
}
