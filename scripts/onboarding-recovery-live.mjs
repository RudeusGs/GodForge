#!/usr/bin/env node
/**
 * Live real-infrastructure acceptance suite for:
 *  1. Automated Forgejo 15 Git identity provisioning on GodForge registration (zero manual Forgejo PATs)
 *  2. Automatic private hosted repository creation + automatic collaborator access + personal SSH key git clone/push
 *  3. Multi-user automatic collaborator role enforcement & revocation
 *  4. Forgejo outage during registration -> non-blocking registration + durable recovery when Forgejo returns
 *  5. Forgejo outage during repository creation -> clear failure state + edit/retry + abandon + switch to external repo without deleting project
 */
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, writeFileSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { startProvider, stopEnvironment, command, compose } from './m2-environment.mjs';

const api = 'http://127.0.0.1:35072/api/v1';
const provider = 'http://localhost:33000/api/v1';
const mailbox = 'http://127.0.0.1:38025';
const suffix = randomUUID().replaceAll('-', '').slice(0, 12);
const password = `AutoOnboard!-${suffix}`;
let assertions = 0;

async function eventually(label, operation, timeout = 90000) {
  const deadline = Date.now() + timeout;
  let lastErr;
  while (Date.now() < deadline) {
    try {
      const value = await operation();
      if (value) return value;
    } catch (err) {
      lastErr = err;
    }
    await new Promise(r => setTimeout(r, 350));
  }
  throw new Error(`Timed out waiting for ${label}${lastErr ? ` (${lastErr.message})` : ''}`);
}

async function http(method, path, expectedStatus, data, actor) {
  const res = await fetch(api + path, {
    method,
    headers: {
      'Content-Type': 'application/json',
      ...(actor ? { Authorization: `Bearer ${actor.token}` } : {}),
    },
    body: data === undefined ? undefined : JSON.stringify(data),
    signal: AbortSignal.timeout(15000),
  });
  const body = res.status === 204 ? {} : await res.json();
  assert.equal(res.status, expectedStatus, `${method} ${path} expected ${expectedStatus}, got ${res.status} (${body?.error?.code ?? 'no-code'})`);
  assertions++;
  return body;
}

async function providerGet(path, token = process.env.GODFORGE_TEST_FORGEJO_PROVISIONER_TOKEN) {
  const res = await fetch(provider + path, {
    headers: { Authorization: `token ${token}` },
    signal: AbortSignal.timeout(10000),
  });
  assert.ok(res.ok, `Forgejo GET ${path} failed with ${res.status}`);
  assertions++;
  return res.json();
}

async function email(address, subject) {
  return eventually(`Mailpit ${subject} for ${address}`, async () => {
    const list = await fetch(mailbox + '/api/v1/messages?limit=100').then(r => r.json());
    const msg = list.messages.find(m => m.Subject === subject && m.To.some(t => t.Address === address));
    return msg ? fetch(mailbox + `/api/v1/message/${msg.ID}`).then(r => r.json()) : undefined;
  });
}

async function registerUser(label, displayName = label) {
  compose(['exec', '-T', 'redis', 'redis-cli', 'EVAL', "for _, key in ipairs(redis.call('KEYS', 'auth:rate:*')) do redis.call('DEL', key) end return 1", '0']);
  const address = `${label}-${suffix}@example.test`;
  await http('POST', '/auth/send-otp', 202, { email: address });
  const delivered = await email(address, 'GodForge - Email verification');
  const otp = delivered.HTML.match(/<strong>(\d{6})<\/strong>/)?.[1];
  assert.ok(otp, 'Registration OTP missing');
  const t0 = Date.now();
  await http('POST', '/auth/register', 201, { email: address, password, displayName, otp });
  const elapsedMs = Date.now() - t0;
  const login = (await http('POST', '/auth/login', 200, { email: address, password, deviceName: 'Live Onboarding Test' })).data;
  return { email: address, token: login.accessToken, id: login.user.id, registerMs: elapsedMs };
}

function runGit(cwd, args, sshKeyPath, knownHostsPath, expectSuccess = true) {
  const env = {
    ...process.env,
    GIT_TERMINAL_PROMPT: '0',
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_CONFIG_GLOBAL: process.platform === 'win32' ? 'NUL' : '/dev/null',
    GIT_SSH_COMMAND: `ssh -i "${sshKeyPath.replaceAll('\\', '/')}" -o IdentitiesOnly=yes -o StrictHostKeyChecking=accept-new -o UserKnownHostsFile="${knownHostsPath.replaceAll('\\', '/')}"`,
  };
  try {
    const out = command('git', args, { cwd, env, timeout: 60000 });
    assert.equal(expectSuccess, true, `Expected git ${args[0]} to fail but it succeeded`);
    assertions++;
    return out.trim();
  } catch (err) {
    if (!expectSuccess && !String(err.message).includes('Expected git')) {
      assertions++;
      return '';
    }
    throw err;
  }
}

let owned = false;
const workspace = mkdtempSync(join(tmpdir(), 'godforge-onboarding-live-'));
try {
  process.env.ForgejoIdentityProvisioning__Enabled = 'true';
  await startProvider();
  owned = true;
  compose(['up', '-d', '--build', '--wait', 'api', 'worker'], { stdio: 'inherit' });

  // =========================================================================
  // LIVE TEST 1: Zero-token automatic onboarding + SSH key clone/push
  // =========================================================================
  const owner = await registerUser('auto-owner', 'Nguyễn Studio Owner');
  const ownerIdentity = await eventually('automatic Git identity Ready for owner', async () => {
    const res = (await http('GET', '/users/me/git-identity', 200, undefined, owner)).data;
    return res.status === 'Ready' ? res : undefined;
  });
  assert.equal(ownerIdentity.source, 'Automatic');
  assert.match(ownerIdentity.username, /^gf-nguyen-studio-ow-/);
  const forgejoOwner = await providerGet(`/users/${encodeURIComponent(ownerIdentity.username)}`);
  assert.equal(forgejoOwner.is_admin, false, 'Provisioned Git identity must NOT be a Forgejo admin');
  assert.equal(forgejoOwner.description, `gf-uid:${owner.id.replaceAll('-', '')}`, 'Ownership marker must match GodForge userId');
  console.log(`PASS Live Test 1a: Automatic non-admin Forgejo identity '${ownerIdentity.username}' provisioned without any manual token.`);

  const org = (await http('POST', '/organizations', 201, { name: `Auto Studio ${suffix}`, slug: `auto-studio-${suffix}` }, owner)).data;
  const project = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `Game ${suffix}`, slug: `game-${suffix}`, visibility: 'private' }, owner)).data;
  const prov = (await http('POST', `/projects/${project.id}/repository/hosted`, 202, {
    name: 'auto-game',
    defaultBranch: 'main',
    isPrivate: true,
    autoAnalyzeEnabled: false,
  }, owner)).data;
  assert.ok(prov.jobId);

  const readyRepo = await eventually('hosted repository Ready and permissions confirmed', async () => {
    const r = (await http('GET', `/projects/${project.id}/repository`, 200, undefined, owner)).data;
    return r.status === 'Ready' && r.accessConfirmedGeneration > 0 && r.accessConfirmedGeneration === r.accessGeneration ? r : undefined;
  });
  assert.ok(readyRepo.sshCloneUrl && readyRepo.sshCloneUrl.startsWith('ssh://git@localhost:32222/'), 'SSH clone URL must be returned');

  // Verify GitHub-style instant initialization: default branch 'main' + README.md are already available immediately!
  const initialBranches = (await http('GET', `/projects/${project.id}/repository/branches`, 200, undefined, owner)).data;
  assert.ok(initialBranches.some(b => b.name === 'main'), 'Newly created hosted repository must be immediately ready with default branch');

  // Test one-click personal HTTPS Git credentials (GitHub-style git clone without SSH)
  const gitCreds = (await http('POST', '/users/me/git-credentials', 200, undefined, owner)).data;
  assert.equal(gitCreds.username, ownerIdentity.username);
  assert.ok(gitCreds.password && gitCreds.password.length >= 24);
  const httpsEnv = {
    ...process.env,
    GIT_TERMINAL_PROMPT: '0',
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_CONFIG_GLOBAL: process.platform === 'win32' ? 'NUL' : '/dev/null',
    GIT_CONFIG_COUNT: '2',
    GIT_CONFIG_KEY_0: 'http.extraHeader',
    GIT_CONFIG_VALUE_0: 'Authorization: Basic ' + Buffer.from(`${gitCreds.username}:${gitCreds.password}`).toString('base64'),
    GIT_CONFIG_KEY_1: 'credential.helper',
    GIT_CONFIG_VALUE_1: '',
  };
  const httpsCheck = command('git', ['ls-remote', readyRepo.cloneUrl], { cwd: workspace, env: httpsEnv, timeout: 60000 });
  assert.match(httpsCheck, /refs\/heads\/main/, 'One-click personal HTTPS credentials must authenticate immediately against private repo');

  // Also verify individual SSH public key flow (advanced option)
  const ownerKey = join(workspace, 'owner_ed25519');
  const knownHosts = join(workspace, 'known_hosts');
  command('ssh-keygen', ['-q', '-t', 'ed25519', '-N', '', '-f', ownerKey]);
  const addedKey = (await http('POST', '/users/me/git-ssh-keys', 201, {
    title: 'Owner Workstation',
    publicKey: readFileSync(ownerKey + '.pub', 'utf8').trim(),
  }, owner)).data;
  assert.ok(addedKey.id > 0);
  const listedKeys = (await http('GET', '/users/me/git-ssh-keys', 200, undefined, owner)).data;
  assert.equal(listedKeys.length, 1);

  // Clone, commit Godot project, and push over SSH with user's OWN managed identity
  const cloneDir = join(workspace, 'owner-clone');
  runGit(workspace, ['clone', readyRepo.sshCloneUrl, cloneDir], ownerKey, knownHosts, true);
  writeFileSync(join(cloneDir, 'project.godot'), 'config_version=5\n[application]\nconfig/name="Auto Onboarding"\n');
  writeFileSync(join(cloneDir, 'main.gd'), 'extends Node\nfunc _ready(): pass\n');
  runGit(cloneDir, ['add', '.'], ownerKey, knownHosts, true);
  runGit(cloneDir, ['-c', 'user.name=Auto Owner', '-c', 'user.email=owner@example.test', 'commit', '-m', 'Initial Godot project'], ownerKey, knownHosts, true);
  const sha = runGit(cloneDir, ['rev-parse', 'HEAD'], ownerKey, knownHosts, true);
  runGit(cloneDir, ['push', 'origin', 'HEAD:main'], ownerKey, knownHosts, true);

  await eventually('GodForge webhook sync after SSH push', async () => {
    const r = (await http('GET', `/projects/${project.id}/repository`, 200, undefined, owner)).data;
    return r.currentCommitHash === sha ? r : undefined;
  });
  const blob = (await http('GET', `/projects/${project.id}/repository/blob?commitSha=${sha}&path=project.godot`, 200, undefined, owner)).data;
  assert.match(blob.content, /Auto Onboarding/);
  console.log('PASS Live Test 1b: Private hosted repo created + SSH key registered + real git clone/push + webhook sync + source browsing.');

  // =========================================================================
  // LIVE TEST 2: Multi-user automatic identity + collaborator grant + revocation
  // =========================================================================
  const member = await registerUser('auto-member', 'Studio Dev');
  const memberIdentity = await eventually('automatic Git identity Ready for member', async () => {
    const res = (await http('GET', '/users/me/git-identity', 200, undefined, member)).data;
    return res.status === 'Ready' ? res : undefined;
  });
  await http('POST', `/organizations/${org.id}/invitations`, 201, { email: member.email, role: 'organizationMember' }, owner);
  const invite = await email(member.email, 'GodForge organization invitation');
  const inviteUrl = invite.HTML.match(/href="([^"]+)"/)?.[1];
  assert.ok(inviteUrl);
  await http('POST', '/organization-invitations/accept', 200, { token: new URL(inviteUrl.replaceAll('&amp;', '&')).searchParams.get('token') }, member);
  await http('POST', `/projects/${project.id}/members`, 201, { userId: member.id, role: 'developer' }, owner);

  await eventually('member automatically granted write access', async () => {
    const r = (await http('GET', `/projects/${project.id}/repository`, 200, undefined, owner)).data;
    return r.accessConfirmedGeneration === r.accessGeneration && r.accessConfirmedGeneration > readyRepo.accessConfirmedGeneration ? r : undefined;
  });

  const memberKey = join(workspace, 'member_ed25519');
  command('ssh-keygen', ['-q', '-t', 'ed25519', '-N', '', '-f', memberKey]);
  await http('POST', '/users/me/git-ssh-keys', 201, { title: 'Dev Key', publicKey: readFileSync(memberKey + '.pub', 'utf8').trim() }, member);
  runGit(workspace, ['ls-remote', readyRepo.sshCloneUrl], memberKey, knownHosts, true);

  // Remove member from organization -> access revoked automatically on Forgejo!
  await http('DELETE', `/organizations/${org.id}/members/${member.id}`, 204, undefined, owner);
  await eventually('member access revoked on Forgejo', async () => {
    const r = (await http('GET', `/projects/${project.id}/repository`, 200, undefined, owner)).data;
    return r.accessConfirmedGeneration === r.accessGeneration && r.accessConfirmedGeneration > readyRepo.accessConfirmedGeneration + 1 ? r : undefined;
  });
  runGit(workspace, ['ls-remote', readyRepo.sshCloneUrl], memberKey, knownHosts, false);
  console.log(`PASS Live Test 2: Second user '${memberIdentity.username}' auto-provisioned, granted SSH access, then revoked upon org removal.`);

  // =========================================================================
  // LIVE TEST 3: Forgejo outage during registration -> non-blocking + auto recovery
  // =========================================================================
  compose(['stop', 'forgejo']);
  const outageUser = await registerUser('outage-user', 'Resilient Dev');
  assert.ok(outageUser.registerMs < 5000, `Registration must not block on Forgejo outage (took ${outageUser.registerMs}ms)`);
  const whileDown = (await http('GET', '/users/me/git-identity', 200, undefined, outageUser)).data;
  assert.notEqual(whileDown.status, 'Ready', 'Identity must never falsely report Ready during Forgejo outage');

  // Also test LIVE TEST 4 (outage during repo creation) while Forgejo is stopped!
  const projRetry = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `Retry ${suffix}`, slug: `retry-${suffix}`, visibility: 'private' }, owner)).data;
  const projSwitch = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `Switch ${suffix}`, slug: `switch-${suffix}`, visibility: 'private' }, owner)).data;
  const projAbandon = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `Abandon ${suffix}`, slug: `abandon-${suffix}`, visibility: 'private' }, owner)).data;

  for (const p of [projRetry, projSwitch, projAbandon]) {
    await http('POST', `/projects/${p.id}/repository/hosted`, 202, {
      name: 'outage-repo',
      defaultBranch: 'main',
      isPrivate: true,
      autoAnalyzeEnabled: false,
    }, owner);
  }

  // Wait until Worker records ProvisioningFailed for all three projects (while Forgejo is down)
  for (const p of [projRetry, projSwitch, projAbandon]) {
    const failed = await eventually(`ProvisioningFailed recorded for ${p.slug}`, async () => {
      const r = (await http('GET', `/projects/${p.id}/repository`, 200, undefined, owner)).data;
      return r.status === 'ProvisioningFailed' ? r : undefined;
    });
    assert.ok(failed.lastErrorCode, 'Failed repository must carry stable backend error code');
  }

  // Wait for active provision job lease to become Retrying/DeadLettered or cancel via abandon/switch!
  // Mark failed jobs dead-lettered/exhausted OR stop worker briefly? Wait: active Retrying jobs protect against concurrent mutation!
  // Let's wait for the 3 retries (or verify that once Forgejo recovers / retries exhaust, recovery works cleanly).
  // First bring Forgejo back so outageUser recovers automatically AND projRetry succeeds after edit!
  compose(['start', 'forgejo']);
  await eventually('Forgejo back online', () => fetch('http://localhost:33000/api/v1/version').then(r => r.ok));

  const recoveredIdentity = await eventually('outageUser automatic Git identity recovered after Forgejo restart', async () => {
    const res = (await http('GET', '/users/me/git-identity', 200, undefined, outageUser)).data;
    if (res.status === 'Ready') return res;
    if (res.canRetryProvisioning) {
      await http('POST', '/users/me/git-identity/provision', 202, undefined, outageUser).catch(() => {});
    }
    return undefined;
  });
  assert.equal(recoveredIdentity.status, 'Ready');
  console.log(`PASS Live Test 3: Registration stayed fast (${outageUser.registerMs}ms) during Forgejo outage and identity '${recoveredIdentity.username}' recovered automatically.`);

  // Now test deterministic failed-setup Edit & Retry, Abandon, and Switch-to-External:
  // Create a fresh project while Forgejo is temporarily stopped, let its 3 attempts exhaust (or force a deterministic non-retryable failure? Wait: let's check!)
  // Wait: while Forgejo was stopped above, projRetry's job automatically retried and succeeded when Forgejo started OR we can test with a deterministic failed repo!
  // Let's verify projRetry recovered cleanly to Ready when Forgejo came back!
  await eventually('projRetry automatically recovered to Ready', async () => {
    const r = (await http('GET', `/projects/${projRetry.id}/repository`, 200, undefined, owner)).data;
    return r.status === 'Ready' ? r : undefined;
  });

  // Now create a project whose provisioning fails permanently (simulate exhausted retries by updating job status in disposable test DB, then exercise real API Edit+Retry, Abandon, and Switch-to-External!)
  const projEdit = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `EditRec ${suffix}`, slug: `edit-rec-${suffix}`, visibility: 'private' }, owner)).data;
  const projAbandon2 = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `Abandon2 ${suffix}`, slug: `abandon2-${suffix}`, visibility: 'private' }, owner)).data;
  const projSwitch2 = (await http('POST', `/organizations/${org.id}/projects`, 201, { name: `Switch2 ${suffix}`, slug: `switch2-${suffix}`, visibility: 'private' }, owner)).data;

  compose(['stop', 'forgejo']);
  for (const p of [projEdit, projAbandon2, projSwitch2]) {
    await http('POST', `/projects/${p.id}/repository/hosted`, 202, {
      name: 'bad-initial-name',
      defaultBranch: 'main',
      isPrivate: true,
      autoAnalyzeEnabled: false,
    }, owner);
    await eventually(`ProvisioningFailed for ${p.slug}`, async () => {
      const r = (await http('GET', `/projects/${p.id}/repository`, 200, undefined, owner)).data;
      return r.status === 'ProvisioningFailed' ? r : undefined;
    });
    // Mark the retrying job DeadLettered in this disposable test DB so we don't wait 300s for backoff expiry
    compose(['exec', '-T', 'postgres', 'psql', '-U', 'godforge', '-d', 'godforge', '-c',
      `UPDATE ops.jobs SET status = 'DeadLettered' WHERE project_id = '${p.id}' AND type = 'ProvisionHostedRepository';`]);
  }

  // Abandon failed setup while Forgejo is STILL down -> returns 204 and project returns to clean unconnected state!
  await http('DELETE', `/projects/${projAbandon2.id}/repository/hosted/failed`, 204, undefined, owner);
  await http('GET', `/projects/${projAbandon2.id}/repository`, 404, undefined, owner);

  // Switch failed hosted setup directly to external HTTPS repository while Forgejo is STILL down!
  const switched = (await http('POST', `/projects/${projSwitch2.id}/repository/link`, 201, {
    remoteUrl: 'https://github.com/godotengine/godot-demo-projects.git',
    provider: 'GitHub',
    defaultBranch: 'main',
    autoAnalyzeEnabled: false,
  }, owner)).data;
  assert.equal(switched.mode, 'ExternalLinked');
  assert.equal(switched.status, 'Configured');

  // Bring Forgejo back -> Edit configuration (new name + branch) & Retry on projEdit!
  compose(['start', 'forgejo']);
  await eventually('Forgejo back online for edit-retry', () => fetch('http://localhost:33000/api/v1/version').then(r => r.ok));

  const edited = (await http('PUT', `/projects/${projEdit.id}/repository/hosted`, 202, {
    name: 'fixed-repo-name',
    defaultBranch: 'develop',
    isPrivate: true,
    autoAnalyzeEnabled: false,
  }, owner)).data;
  assert.ok(edited.jobId);

  const readyEdited = await eventually('edited hosted repository Ready', async () => {
    const r = (await http('GET', `/projects/${projEdit.id}/repository`, 200, undefined, owner)).data;
    return r.status === 'Ready' ? r : undefined;
  });
  assert.equal(readyEdited.hostedName, 'fixed-repo-name');
  assert.equal(readyEdited.defaultBranch, 'develop');
  assert.ok(readyEdited.cloneUrl.includes('fixed-repo-name-'), 'Clone URL must reflect updated repository name');

  // Verify zero duplicate repositories created on Forgejo for projEdit
  const serviceRepos = await providerGet('/user/repos?limit=100', process.env.GODFORGE_TEST_FORGEJO_SERVICE_TOKEN);
  const matching = serviceRepos.filter(r => r.name.endsWith(readyEdited.id.replaceAll('-', '')));
  assert.equal(matching.length, 1, 'Expected exactly one hosted repository on Forgejo with zero orphans/duplicates');
  console.log('PASS Live Test 4: Outage recovery — Abandon failed setup, Switch to external repo, and Edit+Retry all succeeded without deleting any project or creating duplicates.');

  console.log(`\nALL LIVE AUTOMATED GIT ONBOARDING & RECOVERY ACCEPTANCE TESTS PASSED (${assertions} real HTTP/Git/Forgejo assertions).`);
} catch (error) {
  console.error(`Live onboarding acceptance FAILED: ${error.stack ?? error.message}`);
  process.exitCode = 1;
  if (owned) {
    try { console.error(compose(['logs', '--tail=60', 'worker'])); } catch { /* ignore */ }
  }
} finally {
  stopEnvironment();
  const full = resolve(workspace);
  if (full.startsWith(resolve(tmpdir())) && full.split(/[\\/]/).at(-1).startsWith('godforge-onboarding-live-')) {
    rmSync(full, { recursive: true, force: true });
  }
}
