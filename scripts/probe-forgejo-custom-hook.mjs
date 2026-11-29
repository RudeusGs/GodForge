// Probe: does Forgejo execute custom hooks placed in hooks/pre-receive.d/,
// and can such a hook inspect NEWLY INTRODUCED history (not just the tip tree)?
//
// Usage: node scripts/probe-forgejo-custom-hook.mjs

import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const FORGEJO = process.env.PROBE_FORGEJO_URL || 'http://localhost:13000';
const CONTAINER = process.env.PROBE_FORGEJO_CONTAINER || 'godforge-demo-forgejo-1';
const USER = process.env.PROBE_FORGEJO_USER || 'probe-enforcer';

function sh(cmd, args, opts = {}) {
    return execFileSync(cmd, args, { encoding: 'utf8', maxBuffer: 32 * 1024 * 1024, ...opts });
}
function inContainer(args) { return sh('docker', ['exec', CONTAINER, ...args]); }

let token = '';
try {
    const existing = inContainer(['forgejo', 'admin', 'user', 'list']);
    if (!existing.includes(USER)) {
        inContainer(['forgejo', 'admin', 'user', 'create', '--username', USER,
            '--email', `${USER}@godforge-demo.local`, '--password', 'Probe-Only-Password-123!',
            '--must-change-password=false']);
    }
    const raw = inContainer(['forgejo', 'admin', 'user', 'generate-access-token',
        '--username', USER, '--token-name', `probe-${Date.now()}`, '--scopes',
        'write:repository,write:user', '--raw']);
    token = raw.trim().split(/\s+/).at(-1) || '';
} catch { /* reported below */ }
if (!token) { console.log('Could not create a probe token.'); process.exit(1); }

const api = async (method, route, body) => {
    const response = await fetch(`${FORGEJO}/api/v1${route}`, {
        method,
        headers: { Authorization: `token ${token}`, 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await response.text();
    let json = null;
    try { json = text ? JSON.parse(text) : null; } catch { /* non-JSON */ }
    return { status: response.status, json, text };
};

const basic = Buffer.from(`${USER}:${token}`).toString('base64');
const auth = ['-c', `http.extraHeader=Authorization: Basic ${basic}`];
const git = (cwd, args) => sh('git', args, { cwd, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024 });
const gitAllow = (cwd, args) => {
    try { return { ok: true, out: git(cwd, args) }; }
    catch (error) { return { ok: false, out: (error.stdout || '') + (error.stderr || '') }; }
};
const png = Buffer.from(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==',
    'base64');

const results = [];
function check(name, ok, detail = '') {
    results.push({ name, ok });
    console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? ' :: ' + detail : ''}`);
}

// --- create a repo, install a custom pre-receive.d hook, then push ---------
const repoName = `hook-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
const created = await api('POST', '/user/repos', {
    name: repoName, description: 'custom hook probe', private: true,
    default_branch: 'main', auto_init: true,
});
if (created.status !== 201) { console.log('repo create failed', created.status, created.text); process.exitCode = 1; throw new Error('repo create failed'); }
const cloneUrl = created.json?.clone_url || '';

// Repo path on disk inside the container: /var/lib/gitea/git/repositories/<owner>/<name>.git
const repoPath = `/var/lib/gitea/git/repositories/${USER}/${repoName}.git`;
const hookPath = `${repoPath}/hooks/pre-receive.d/godforge-guard.sh`;

const hookScript = [
    '#!/usr/bin/env bash',
    '# GodForge protected-asset guard (probe)',
    'while read -r old new ref; do',
    '  if [ "$old" = "0000000000000000000000000000000000000000" ]; then',
    '    objects=$(git rev-list --objects "$new" --not --all 2>/dev/null)',
    '  else',
    '    objects=$(git rev-list --objects "$old..$new" 2>/dev/null)',
    '  fi',
    '  if printf "%s" "$objects" | grep -qiE "\\.(png|wav|ogg)$"; then',
    '    echo "GF-GUARD: protected asset blob detected in pushed objects"',
    '    exit 1',
    '  fi',
    'done',
    'exit 0',
    '',
].join('\n');

const hookTmp = path.join(os.tmpdir(), `gf-hook-${Date.now()}.sh`);
fs.writeFileSync(hookTmp, hookScript);

// The container is rootless: files copied in via `docker cp` are owned by root and
// the `git` user cannot chmod/chown them. Pipe the script through stdin so the
// container's own user creates it with correct ownership.
try {
    inContainer(['mkdir', '-p', `${repoPath}/hooks/pre-receive.d`]);
    const script = sh('docker', ['exec', '-i', CONTAINER, 'sh', '-c',
        `cat > "${hookPath}"`], { input: fs.readFileSync(hookTmp) });
    if (script === null) throw new Error('unexpected docker exec result');
    inContainer(['chmod', '755', hookPath]);
    console.log('installed hook at', hookPath);
} catch (error) {
    console.log('hook install failed:', error.message);
    await api('DELETE', `/repos/${USER}/${repoName}`);
    process.exit(1);
}
fs.rmSync(hookTmp, { force: true });

const work = fs.mkdtempSync(path.join(os.tmpdir(), 'gf-hook-'));
const clone = path.join(work, 'repo');
const cloned = gitAllow(work, [...auth, 'clone', '-q', '-b', 'main', cloneUrl, clone]);
if (!cloned.ok) { console.log('clone failed'); process.exitCode = 1; throw new Error('clone failed'); }
git(clone, ['config', 'user.email', 'probe@godforge.local']);
git(clone, ['config', 'user.name', 'GodForge Probe']);

const pushOf = (refspec = 'main:main') => {
    const push = gitAllow(clone, [...auth, 'push', cloneUrl, refspec]);
    return { ok: push.ok, out: (push.out || '').replace(/\s+/g, ' ') };
};

// --- 1. benign push must be ACCEPTED (hook must not block safe traffic) ----
fs.writeFileSync(path.join(clone, 'notes.txt'), 'safe\n');
git(clone, ['add', 'notes.txt']);
git(clone, ['commit', '-q', '-m', 'benign commit']);
const benign = pushOf();
check('custom hook: a benign push is ACCEPTED', benign.ok === true, benign.out.slice(0, 200));

// --- 2. protected blob present at the TIP must be REJECTED ---------------
fs.writeFileSync(path.join(clone, 'hero.png'), png);
git(clone, ['add', 'hero.png']);
git(clone, ['commit', '-q', '-m', 'protected asset at tip']);
const tipPush = pushOf();
check('custom hook: protected blob at the TIP is REJECTED',
    tipPush.ok === false && /GF-GUARD|hook declined|protected/i.test(tipPush.out),
    tipPush.out.slice(0, 260));

// --- 3. protected blob ONLY IN HISTORY (added then deleted) must be REJECTED
git(clone, ['reset', '-q', '--hard', 'HEAD~1']);
fs.writeFileSync(path.join(clone, 'secret.png'), png);
git(clone, ['add', 'secret.png']);
git(clone, ['commit', '-q', '-m', 'introduce protected asset']);
git(clone, ['rm', '-q', 'secret.png']);
fs.writeFileSync(path.join(clone, 'notes2.txt'), 'safe\n');
git(clone, ['add', 'notes2.txt']);
git(clone, ['commit', '-q', '-m', 'remove protected asset']);
const tip = git(clone, ['ls-tree', '-r', '--name-only', 'HEAD']);
const histPush = pushOf();
check('history case: protected blob absent from the branch tip',
    !tip.includes('secret.png'), `tip=${tip.replace(/\s+/g, ' ')}`);
check('custom hook: protected blob present only in HISTORY is REJECTED',
    histPush.ok === false && /GF-GUARD|hook declined|protected/i.test(histPush.out),
    histPush.out.slice(0, 260));

// --- 4. protected blob introduced on a NEW BRANCH must be REJECTED -------
git(clone, ['checkout', '-q', '-b', 'feature']);
fs.writeFileSync(path.join(clone, 'branch.png'), png);
git(clone, ['add', 'branch.png']);
git(clone, ['commit', '-q', '-m', 'protected asset on feature branch']);
const branchPush = pushOf('feature:feature');
check('custom hook: protected blob on a NEW BRANCH is REJECTED',
    branchPush.ok === false && /GF-GUARD|hook declined|protected/i.test(branchPush.out),
    branchPush.out.slice(0, 260));

// --- 5. verify the remote never received the protected bytes ------------
const verify = gitAllow(work, [...auth, 'clone', '-q', '--mirror', cloneUrl, path.join(work, 'mirror')]);
let leaked = false;
if (verify.ok) {
    const mirror = path.join(work, 'mirror');
    const objects = gitAllow(mirror, ['rev-list', '--objects', '--all']);
    if (objects.ok && /\.png/i.test(objects.out)) leaked = true;
    // deeper: list blob names actually reachable in the remote
    const names = gitAllow(mirror, ['cat-file', '--batch-all-objects', '--batch-check']);
    if (names.ok && names.out.split('\n').some(l => /\.png/i.test(l))) leaked = true;
}
check('custom hook: the remote never stored a protected .png object',
    leaked === false, leaked ? 'LEAKED' : 'no .png object reachable in the remote');

fs.rmSync(work, { recursive: true, force: true });
await api('DELETE', `/repos/${USER}/${repoName}`);

const failed = results.filter(r => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} assertions passed.`);
console.log(failed.length ? `FAILED: ${failed.map(f => f.name).join(' | ')}` : 'Custom pre-receive hook semantics confirmed.');
process.exit(failed.length ? 1 : 0);
