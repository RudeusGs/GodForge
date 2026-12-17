import { chromium } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const BASE = process.env.AUDIT_BASE ?? 'http://localhost:5173';
const OUT = process.env.AUDIT_OUT ?? path.resolve('../artifacts/ui-audit');
const fixture = JSON.parse(fs.readFileSync(new URL('./audit-fixture.json', import.meta.url), 'utf8'));
const EMAIL = process.env.AUDIT_EMAIL ?? fixture.EMAIL;
const PASSWORD = process.env.AUDIT_PASSWORD ?? fixture.PASSWORD;

const ORG = fixture.ORG;
const PROJECT = fixture.PROJECT;

const ROUTES = [
  { name: 'landing', path: '/' },
  { name: 'login', path: '/login' },
  { name: 'register', path: '/register' },
  { name: 'forgot-password', path: '/forgot-password' },
  { name: 'dashboard', path: '/dashboard' },
  { name: 'my-projects', path: '/my-projects' },
  { name: 'organizations', path: '/organizations' },
  { name: 'org-overview', path: `/organizations/${ORG}` },
  { name: 'org-projects', path: `/organizations/${ORG}/projects` },
  { name: 'org-members', path: `/organizations/${ORG}/members` },
  { name: 'org-invitations', path: `/organizations/${ORG}/invitations` },
  { name: 'org-settings', path: `/organizations/${ORG}/settings` },
  { name: 'project-overview', path: `/organizations/${ORG}/projects/${PROJECT}` },
  { name: 'repository', path: `/organizations/${ORG}/projects/${PROJECT}/repository` },
  { name: 'dependency-canvas', path: `/organizations/${ORG}/projects/${PROJECT}/graph` },
  { name: 'scene-explorer', path: `/organizations/${ORG}/projects/${PROJECT}/scenes` },
  { name: 'asset-explorer', path: `/organizations/${ORG}/projects/${PROJECT}/assets` },
  { name: 'health', path: `/organizations/${ORG}/projects/${PROJECT}/health` },
  { name: 'findings', path: `/organizations/${ORG}/projects/${PROJECT}/findings` },
  { name: 'revisions', path: `/organizations/${ORG}/projects/${PROJECT}/revisions` },
  { name: 'ai-advisory', path: `/organizations/${ORG}/projects/${PROJECT}/ai-advisory` },
  { name: 'reports', path: `/organizations/${ORG}/projects/${PROJECT}/reports` },
  { name: 'jobs', path: `/organizations/${ORG}/projects/${PROJECT}/jobs` },
  { name: 'vault', path: `/organizations/${ORG}/projects/${PROJECT}/vault` },
  { name: 'project-members', path: `/organizations/${ORG}/projects/${PROJECT}/members` },
  { name: 'project-settings', path: `/organizations/${ORG}/projects/${PROJECT}/settings` },
  { name: 'profile', path: '/profile' },
  { name: 'account-preferences', path: '/account/preferences' },
  { name: 'account-sessions', path: '/account/sessions' },
];

const VIEWPORTS = [
  { name: '1280x720', width: 1280, height: 720 },
  { name: '1440x900', width: 1440, height: 900 },
  { name: '1920x1080', width: 1920, height: 1080 },
  { name: 'tablet-768', width: 768, height: 1024 },
  { name: 'mobile-390', width: 390, height: 844 },
];

async function overflowReport(page) {
  return page.evaluate(() => {
    const de = document.documentElement;
    const offenders = [];
    const limit = de.clientWidth;
    document.querySelectorAll('body *').forEach(el => {
      const r = el.getBoundingClientRect();
      if (r.width === 0 && r.height === 0) return;
      if (r.right > limit + 2) {
        const id = el.id ? '#' + el.id : '';
        const cls = el.className && typeof el.className === 'string' ? '.' + el.className.trim().split(/\s+/).slice(0, 3).join('.') : '';
        offenders.push(el.tagName.toLowerCase() + id + cls + ' right=' + Math.round(r.right));
      }
    });
    return { docScrollW: de.scrollWidth, clientW: de.clientWidth, offenders: offenders.slice(0, 12) };
  });
}

async function main() {
  fs.mkdirSync(OUT, { recursive: true });
  const browser = await chromium.launch();
  const rows = [];
  const only = process.env.AUDIT_VIEWPORTS ? process.env.AUDIT_VIEWPORTS.split(',') : null;
  const themes = process.env.AUDIT_THEMES ? process.env.AUDIT_THEMES.split(',') : ['light', 'dark'];

  // ONE authenticated browser context is used for the whole audit and the viewport is
  // resized in place.
  //
  // Two backend invariants make a context-per-viewport sweep incorrect:
  //   1. Refresh tokens ROTATE on every use. Replaying one captured cookie into a
  //      second context presents an already-rotated token, so the server answers
  //      AUTH_TOKEN_REVOKED and the context is logged out.
  //   2. The distributed auth rate limiter permits 30 refreshes/minute per IP. A
  //      full page reload per route blows straight through that budget, which
  //      surfaces as RATE_LIMIT_EXCEEDED (429) and silently degrades the audit.
  //
  // The audit therefore navigates through the SPA router (no document reload, so no
  // refresh call) and resizes the single live viewport in place. The authenticated
  // session stays valid for the entire run.
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await ctx.newPage();

  await page.goto(BASE + '/login', { waitUntil: 'networkidle' });
  const emailInput = page.locator('input[type="email"]').first();
  if (await emailInput.count()) {
    await emailInput.fill(EMAIL);
    await page.locator('input[type="password"]').first().fill(PASSWORD);
    await page.locator('button[type="submit"]').first().click();
    await page.waitForTimeout(3000);
  }
  console.log('login ->', page.url());
  if (page.url().includes('/login')) {
    console.error('AUTHENTICATION FAILED - audit aborted (backend login rate limit?)');
    await browser.close();
    process.exit(2);
  }

  const netFailures = [];
  page.on('response', r => {
    if (r.status() >= 400) netFailures.push(`${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`);
  });

  // Navigate through the SPA router so the in-memory access token survives and no
  // /auth/refresh round trip is triggered by a document reload.
  async function spaNavigate(pathname) {
    await page.evaluate((p) => {
      if (window.location.pathname === p) return;
      window.history.pushState({}, '', p);
      window.dispatchEvent(new PopStateEvent('popstate', { state: {} }));
    }, pathname);
    await page.waitForTimeout(900);
  }

  for (const vp of VIEWPORTS) {
    if (only && !only.includes(vp.name)) continue;
    await page.setViewportSize({ width: vp.width, height: vp.height });
    for (const theme of themes) {
      for (const route of ROUTES) {
        const errors = [];
        const onConsole = m => { if (m.type() === 'error') errors.push(m.text().slice(0, 200)); };
        const onPageError = e => errors.push('pageerror: ' + e.message.slice(0, 200));
        page.on('console', onConsole);
        page.on('pageerror', onPageError);
        netFailures.length = 0;

        await spaNavigate(route.path);
        await page.evaluate((th) => {
          document.documentElement.setAttribute('data-theme', th);
          document.documentElement.style.colorScheme = th;
        }, theme);
        await page.waitForTimeout(250);

        const rep = await overflowReport(page);
        const bodyText = await page.locator('body').innerText().catch(() => '');
        rows.push({
          route: route.name, viewport: vp.name, theme,
          docScrollW: rep.docScrollW, clientW: rep.clientW,
          overflow: rep.docScrollW > rep.clientW + 2,
          unauthenticated: bodyText.includes('Welcome back') || bodyText.includes('Chào mừng trở lại'),
          offenders: rep.offenders,
          errors: [...errors],
          netFailures: [...new Set(netFailures)],
        });
        await page.screenshot({ path: path.join(OUT, route.name + '--' + vp.name + '--' + theme + '.png') });

        page.off('console', onConsole);
        page.off('pageerror', onPageError);
      }
    }
  }
  await browser.close();
  fs.writeFileSync(path.join(OUT, 'audit.json'), JSON.stringify(rows, null, 2));
  const unauth = rows.filter(r => r.unauthenticated);
  const bad = rows.filter(r => r.overflow || r.errors.length || r.netFailures.length);
  console.log(JSON.stringify({
    total: rows.length,
    overflow: rows.filter(r => r.overflow).length,
    consoleErrors: rows.filter(r => r.errors.length).length,
    netFailures: rows.filter(r => r.netFailures.length).length,
    unauthenticated: unauth.length,
  }, null, 2));
  if (unauth.length) {
    console.log('\nUNAUTHENTICATED SAMPLES (excluded from layout conclusions):');
    [...new Set(unauth.map(r => r.route))].forEach(r => console.log('   ' + r));
  }
  for (const r of bad) {
    console.log('\n[' + r.viewport + '/' + r.theme + '] ' + r.route + ' scrollW=' + r.docScrollW + ' clientW=' + r.clientW);
    r.offenders.forEach(o => console.log('   overflow: ' + o));
    r.netFailures.forEach(o => console.log('   net: ' + o));
    r.errors.slice(0, 3).forEach(e => console.log('   error: ' + e));
  }
}

main().catch(e => { console.error(e); process.exit(1); });
