// Live probe: enable protected-asset management through the GodForge API and prove
// that the server-side guard is physically installed into the Forgejo repository and
// that a real direct Git push containing a protected asset is declined by the server.
//
// Usage: node scripts/probe-godforge-guard-e2e.mjs
//
// Requires the demo stack (`npm run demo:start` + `npm run demo:seed`) and the
// GodForge API to have the Forgejo repository volume mounted.

import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const API = process.env.PROBE_API_URL || 'http://127.0.0.1:15072';
const FORGEJO = process.env.PROBE_FORGEJO_URL || 'http://localhost:13000';
const CONTAINER = process.env.PROBE_FORGEJO_CONTAINER || 'godforge-demo-forgejo-1';

const results = [];
function check(name, ok, detail = '') {
    results.push({ name, ok });
    console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? ' :: ' + detail : ''}`);
}

function sh(cmd, args, opts = {}) {
    return execFileSync(cmd, args, { encoding: 'utf8', maxBuffer: 32 * 1024 * 1024, ...opts });
}
function inContainer(args) { return sh('docker', ['exec', CONTAINER, ...args]); }

// --- authenticate as the seeded demo owner -------------------------------
const statePath = path.resolve(import.meta.dirname, '..', '.demo-state.json');
if (!fs.existsSync(statePath)) {
    console.log('Missing .demo-state.json. Run `npm run demo:start` and `npm run demo:seed` first.');
    process.exit(1);
}
const state = JSON.parse(fs.readFileSync(statePath, 'utf8'));
const forgejoToken = state.forgejoTokens?.lead;
if (!forgejoToken) { console.log('No Forgejo personal token for the demo owner in .demo-state.json.'); process.exit(1); }
const gitAuth = ['-c', `http.extraHeader=Authorization: Basic ${Buffer.from(`demo-lead:${forgejoToken}`).toString('base64')}`];

const login = await fetch(`${API}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
        email: 'lead@godforge-demo.local',
        password: state.demoPassword,
        deviceName: 'GodForge Guard Probe',
    }),
});
if (!login.ok) {
    console.log('Login failed:', login.status, await login.text());
    process.exit(1);
}
const token = (await login.json()).data?.accessToken;
if (!token) { console.log('No token returned by login.'); process.exit(1); }
const auth = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

const api = async (method, route, body) => {
    const response = await fetch(`${API}/api/v1${route}`, {
        method, headers: auth, body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await response.text();
    let json = null;
    try { json = text ? JSON.parse(text) : null; } catch { /* non-JSON */ }
    return { status: response.status, json, text };
};

// --- find the seeded project + repository --------------------------------
const projects = await api('GET', '/projects');
const projectList = projects.json?.data ?? [];
if (!projectList.length) { console.log('No demo projects visible.'); process.exit(1); }
const project = projectList[0];
console.log(`[probe] project ${project.id} (${project.name})`);

// --- enable protected-asset management ----------------------------------
const policy = await api('PUT', `/projects/${project.id}/repository/asset-policy`, {
    enabled: true,
    defaultVisibility: 'owner',
    protectedPatterns: ['assets/**'],
    protectedExtensions: ['png', 'wav'],
    excludedPatterns: ['docs/**'],
});
check('API accepts the protected-asset policy', policy.status === 200 || policy.status === 204,
    `status=${policy.status} ${policy.text.slice(0, 300)}`);

const readBack = await api('GET', `/projects/${project.id}/repository/asset-policy`);
const dto = readBack.json?.data;
check('API reports server-side enforcement as VERIFIED',
    dto?.serverEnforcementEnabled === true && dto?.serverEnforcementVerified === true,
    JSON.stringify({ serverEnforcementEnabled: dto?.serverEnforcementEnabled, serverEnforcementVerified: dto?.serverEnforcementVerified, error: dto?.enforcementErrorCode }));

// --- prove the guard file physically exists in the Forgejo container ----
let hookFound = null;
try {
    const listing = inContainer(['find', '/var/lib/gitea/git/repositories', '-name', 'godforge-protected-assets.sh']);
    hookFound = listing.split('\n').filter(Boolean);
} catch (error) {
    hookFound = [];
}
check('the guard hook file physically exists in the Forgejo repository directory',
    hookFound.length > 0, hookFound.join(', ') || 'not found');

if (hookFound.length) {
    const content = inContainer(['cat', hookFound[0]]);
    check('the installed guard is the generated GodForge guard',
        content.includes('GodForge protected-asset server-side guard') && content.includes('git rev-list --objects'),
        `${hookFound[0]} (${content.length} bytes)`);
    const mode = inContainer(['stat', '-c', '%a', hookFound[0]]).trim();
    check('the installed guard is executable by the Git server', mode === '755' || mode === '775' || mode === '777', `mode=${mode}`);
}

// --- a real direct Git push must be declined by the server ---------------
const repoPath = hookFound.length
    ? path.posix.dirname(path.posix.dirname(path.posix.dirname(hookFound[0])))
    : null;
if (repoPath) {
    const repoName = path.posix.basename(repoPath).replace(/\.git$/, '');
    const owner = path.posix.basename(path.posix.dirname(repoPath));
    const cloneUrl = `${FORGEJO}/${owner}/${repoName}.git`;
    const work = fs.mkdtempSync(path.join(os.tmpdir(), 'gf-e2e-'));
    const clone = path.join(work, 'clone');
    const git = (cwd, args) => sh('git', args, { cwd, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024 });
    const gitAllow = (cwd, args) => {
        try { return { ok: true, out: git(cwd, args) }; }
        catch (error) { return { ok: false, out: (error.stdout || '') + (error.stderr || '') }; }
    };
    const cloned = gitAllow(work, [...gitAuth, 'clone', '-q', '-b', 'main', cloneUrl, clone]);
    check('the managed repository can be cloned', cloned.ok, cloned.out.slice(0, 200));
    if (cloned.ok) {
        git(clone, ['config', 'user.email', 'probe@godforge.local']);
        git(clone, ['config', 'user.name', 'GodForge Probe']);
        fs.mkdirSync(path.join(clone, 'assets'), { recursive: true });
        fs.writeFileSync(path.join(clone, 'assets', 'leak.png'), Buffer.from(
            'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==',
            'base64'));
        git(clone, ['add', '-A']);
        git(clone, ['commit', '-q', '-m', 'probe: push raw protected asset']);
        const pushed = gitAllow(clone, [...gitAuth, 'push', cloneUrl, 'main:main']);
        check('a DIRECT Git push of a protected asset is DECLINED by the server',
            pushed.ok === false && /protected asset|declined|GodForge/i.test(pushed.out),
            pushed.out.replace(/\s+/g, ' ').slice(0, 300));

        // The remote must not have stored the protected bytes.
        const mirror = path.join(work, 'mirror');
        const mirrored = gitAllow(work, [...gitAuth, 'clone', '-q', '--mirror', cloneUrl, mirror]);
        let leaked = false;
        if (mirrored.ok) {
            const objects = gitAllow(mirror, ['rev-list', '--objects', '--all']);
            if (objects.ok && /assets\/leak\.png/.test(objects.out)) leaked = true;
        }
        check('the remote never stored the protected asset object', leaked === false,
            leaked ? 'LEAKED into the remote' : 'no protected blob reachable in the remote');
    }
    fs.rmSync(work, { recursive: true, force: true });
}

const failed = results.filter(r => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} assertions passed.`);
if (failed.length) console.log(`FAILED: ${failed.map(f => f.name).join(' | ')}`);
process.exit(failed.length ? 1 : 0);
