import { performance } from 'node:perf_hooks';

if (process.argv.includes('--help')) {
  console.log('Set GF_PROJECT_ID, GF_COMMIT_SHA, GF_ACCESS_TOKEN (or GF_EMAIL + GF_PASSWORD). Optional: GF_API_BASE, GF_MODULE, GF_TARGET_MODULE, GF_FUNCTION_ID, GF_VARIABLE_ID, GF_RUNS.');
  process.exit(0);
}
const env = process.env;
const base = (env.GF_API_BASE || 'http://localhost:15072/api/v1').replace(/\/$/, '');
const project = env.GF_PROJECT_ID;
const commit = env.GF_COMMIT_SHA;
if (!project || !commit) throw new Error('GF_PROJECT_ID and GF_COMMIT_SHA are required (use an analyzed immutable commit).');
const runs = Math.min(100, Math.max(5, Number.parseInt(env.GF_RUNS || '20', 10) || 20));
let token = env.GF_ACCESS_TOKEN;
if (!token) {
  if (!env.GF_EMAIL || !env.GF_PASSWORD) throw new Error('Set GF_ACCESS_TOKEN or GF_EMAIL and GF_PASSWORD.');
  const response = await fetch(`${base}/auth/login`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email: env.GF_EMAIL, password: env.GF_PASSWORD, deviceName: 'Code Intelligence benchmark' }),
    signal: AbortSignal.timeout(30000),
  });
  if (!response.ok) throw new Error(`Login failed: HTTP ${response.status}`);
  token = (await response.json()).data?.accessToken;
  if (!token) throw new Error('Login response has no access token.');
}
const root = `${base}/projects/${encodeURIComponent(project)}/code-intelligence`;
async function request(path, params = {}) {
  const url = new URL(`${root}/${path}`);
  url.searchParams.set('commitSha', commit);
  for (const [key, value] of Object.entries(params)) if (value !== undefined && value !== null) url.searchParams.set(key, String(value));
  const start = performance.now();
  const response = await fetch(url, { headers: { Authorization: `Bearer ${token}` }, signal: AbortSignal.timeout(30000) });
  const text = await response.text();
  const elapsed = performance.now() - start;
  if (!response.ok) throw new Error(`${path}: HTTP ${response.status}`);
  const body = JSON.parse(text);
  return { body, ms: elapsed, bytes: Buffer.byteLength(text, 'utf8') };
}
const architecture = (await request('architecture')).body.data;
if (!architecture?.modules?.length) throw new Error('No indexed modules. Analyze this revision first.');
const functionSymbol = (await request('symbols', { kind: 'function,method,static_method', page: 1, pageSize: 1 })).body.data?.[0];
const variable = (await request('symbols', { kind: 'member_variable,local_variable,exported_property,parameter', page: 1, pageSize: 1 })).body.data?.[0];
const largest = [...architecture.modules].sort((a,b) => b.fileCount-a.fileCount)[0];
const edge = [...architecture.edges].sort((a,b) => b.referenceCount-a.referenceCount)[0];
const module = env.GF_MODULE || largest.moduleKey;
const endpoints = [['Feature', 'feature', { moduleKey: module, filePage: 1, relationshipPage: 1 }], ['Signals', 'signals', { page: 1 }]];
const functionId = env.GF_FUNCTION_ID || functionSymbol?.symbolId;
const variableId = env.GF_VARIABLE_ID || variable?.symbolId;
if (functionId) endpoints.push(['Call hierarchy', 'call-hierarchy', { symbolId: functionId, depth: 2 }]);
else console.log('SKIP Call hierarchy: no function in this revision.');
if (variableId) endpoints.push(['Variable usage', `variables/${encodeURIComponent(variableId)}/usage`, { page: 1 }]);
else console.log('SKIP Variable usage: no variable in this revision.');
if ((env.GF_MODULE && env.GF_TARGET_MODULE) || edge) endpoints.push(['Module relationship', 'relationships/modules', { sourceModuleKey: env.GF_MODULE && env.GF_TARGET_MODULE ? env.GF_MODULE : edge.sourceModuleKey, targetModuleKey: env.GF_TARGET_MODULE || edge.targetModuleKey, page: 1 }]);
else console.log('SKIP Module relationship: no cross-module edge.');
const percentile = (values, p) => [...values].sort((a,b) => a-b)[Math.ceil(values.length*p)-1];
const results = [];
console.log(`Revision: ${architecture.commitSha}; returned modules: ${architecture.modules.length}; symbols: ${architecture.symbolCount}; references: ${architecture.referenceCount}; ${runs} measured requests/endpoint.`);
for (const [name, path, params] of endpoints) {
  await request(path, params); // warmup, excluded
  const samples = [];
  for (let i = 0; i < runs; i++) samples.push(await request(path, params));
  const times = samples.map(s => s.ms);
  results.push({ endpoint: name, requests: runs, p50_ms: +percentile(times,.5).toFixed(2), p95_ms: +percentile(times,.95).toFixed(2), max_ms: +Math.max(...times).toFixed(2), max_response_bytes: Math.max(...samples.map(s=>s.bytes)) });
}
console.table(results);
console.log('Measured client-side HTTP latency (including response download), sequential requests, one excluded warmup per endpoint. No server memory measurement. Compare on identical hardware/data; choose high-fan-out symbols via GF_FUNCTION_ID/GF_VARIABLE_ID for stress tests.');
