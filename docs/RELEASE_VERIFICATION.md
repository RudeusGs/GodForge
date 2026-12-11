# GodForge Release Verification Report

This report records the freshly executed automated verification suites, live container persistence checks, visual QA inspection, and security audits run against the release-candidate GodForge codebase across milestones **M0 through M10** and the **Collaborative Delivery Platform**.

> **Final Release Candidate Verification (2026-12-11):** Summary of freshly executed suites, security hardening, and performance benchmarks (detailed defense archives stored outside the public repository). See [docs/BENCHMARKS.md](BENCHMARKS.md), [docs/KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md), and [SECURITY.md](../SECURITY.md).
> - **Fresh Post-Remediation Totals:** Backend Unit **502/502**, Backend Integration **203/203** on live PostgreSQL 16 + Redis 7 (**2** `RealForgejoTests` gated on Forgejo tokens, verified **2/2** separately = **205/205** total, incl. **4/4** live SignalR multi-instance revocation tests, PR approval consistency, Forgejo 15 async mergeability retry, and native PostgreSQL JSONB `@>` `My Work` queries), Frontend Vitest **394/394**, Controlled Playwright E2E **29/29**, CLI **3/3**, Docker Scout **`0C / 0H / 0M / 0L`** across all 3 built images (`godforge-api`, `godforge-worker`, `godforge-frontend`), Live Zero-Mock Graduation E2E **19/19** positive + **15/15** negative checks (`Gemini__Enabled=false`), 25-route × 5-viewport Visual QA (**0** `pageErrors`, **0** `5xx`, **0** overflow), 3-tier Incremental Parser Benchmark (**57.42%–90.72%** speedup, **100%** Full==Incremental equivalence), Live API max p95 **`32.82 ms`**, 6/6 Fault-Injection Drills, and 3-tier Backup/Restore Drill (**RTO `3.72s`**).
> - **Dual Readiness Verdict:** **`GRADUATION READY = YES`** | **`PRODUCTION READY = NOT VERIFIED (NO)`**.

---

## 1. Environment & Toolchain

- **Runtime**: `.NET 10 SDK` (`10.0.400`, `net10.0` across all 7 projects)
- **Frontend**: `Node.js v26.5.0`, `Vue 3.5`, `TypeScript 6`, `Vite 8`, `Tailwind CSS 4`
- **Containers**: `Docker Desktop` (`PostgreSQL 16`, `Redis 7`, `RabbitMQ 3.13`, `MinIO`, `Forgejo 15.0.11`, `Mailpit 1.27`)

---

## 2. Executed Verification Gates

| Gate / Command | Result | Verified Scope & Exact Counts |
|---|---|---|
| `npm.cmd run docs:check` | **PASSED** | **105** Markdown files validated for broken relative file/directory links. |
| `dotnet restore GodForge-BE/GodForge.sln --locked-mode` | **PASSED** | All 7 `.NET 10` projects restored cleanly from `packages.lock.json`. |
| `dotnet format GodForge-BE/GodForge.sln --verify-no-changes --no-restore` | **PASSED** | Zero formatting violations across all backend projects. |
| `dotnet build GodForge-BE/GodForge.sln -c Release --no-restore` | **PASSED** | **0 Warnings, 0 Errors** across Domain, Application, Infrastructure, Worker, Api, UnitTests, IntegrationTests. |
| `dotnet test GodForge.UnitTests -c Release --no-build` | **PASSED** | **502 passed, 0 failed, 0 skipped** — includes M0–M10, Code Intelligence, Media Preview, Collaborative Delivery governance, CSV formula neutralization, pre-checkout Git size/file limits, Protected Asset Push Guard duplicate-blob/rename bypass regression, 3-tier incremental parser equivalence/speedup, and `ProductionSecurityGuard`. |
| `dotnet test GodForge.IntegrationTests -c Release --no-build` (PostgreSQL 16 + Redis 7) | **PASSED** | **203 passed, 0 failed, 2 skipped** (`RealForgejoTests` runs **2/2** when Forgejo tokens are provided = **205/205** total). Includes `HasPendingModelChanges() == false` across all 28 migrations, **4/4** `SignalRRevocationIntegrationTests` (multi-tab, expired JWT, session revocation, 2-instance Redis revocation), **13/13** `DeliveryPlatformIntegrationTests` (incl. native PostgreSQL JSONB `@>` `My Work`), and `AutomatedGitOnboardingIntegrationTests`. |
| `node scripts/check-dotnet-vulnerabilities.mjs` | **PASSED** | **0 High / Critical** NuGet vulnerabilities across all 7 projects. |
| `docker scout cves` (`godforge-api`, `godforge-worker`, `godforge-frontend`) | **PASSED** | **`0C / 0H / 0M / 0L`** across all 3 built application images after patching base packages and removing unused Alpine `curl`/`libcurl` from `GodForge-FE/Dockerfile`. |
| `npm.cmd run graduation:prepare` / `graduation:start` / `graduation:check` | **PASSED** | Offline-safe (`--no-build --pull never`, `Gemini__Enabled=false`) repeat stop/start verified: all **10** containers `(healthy)` and **6/6** HTTP endpoints `200 OK`. |
| `npm.cmd run test:onboarding:live` | **PASSED** | Live real-infrastructure Forgejo 15.0.11 acceptance: **215** real HTTP/Git/Forgejo assertions covering zero-token automatic non-admin identity provisioning, instant `auto_init` repository readiness, one-click HTTPS Git credentials, SSH push, multi-user collaborator grant/revocation, non-blocking registration during Forgejo outage (`434ms`) with auto-recovery, and failed repository recovery. |
| `npm.cmd run test:m2:acceptance` | **PASSED** | Real Forgejo 15.0.11 acceptance: `RealForgejoTests` **2/2**, **169** HTTP/Git HTTPS/SSH/webhook/outage/reconciliation (`FR-27.2`) assertions, **3/3** live Chromium M2 browser tests. |
| `npm.cmd --prefix GodForge-FE run lint` | **PASSED** | ESLint clean (**0 errors, 0 warnings**). |
| `npm.cmd --prefix GodForge-FE run typecheck` | **PASSED** | `vue-tsc` + `tsc` strict mode clean (**0 errors**). |
| `npm.cmd --prefix GodForge-FE run test:unit` | **PASSED** | **50/50 test files, 394/394 Vitest unit tests passed** (incl. 100% EN/VI i18n key parity, `errors.spec.ts`, Studio Dependency Canvas, Media Preview, and Collaborative Delivery views). |
| `npm.cmd --prefix GodForge-FE run build` | **PASSED** | Production Vite bundle built cleanly (`dist/`). |
| `npm.cmd audit --audit-level=high` (Root, `GodForge-FE`, `GodForge-E2E`) | **PASSED** | **0 High / Critical** npm vulnerabilities across all 3 packages. |
| `npm.cmd --prefix GodForge-E2E test` | **PASSED** | **29/29 controlled Chromium Playwright E2E tests passed** (`25.9s`, `0` failed, `0` skipped). |
| `node --test tools/godforge/godforge.test.mjs` | **PASSED** | **3/3** `godforge` CLI tests passed. |
| `npm.cmd run test:workspace:live` | **PASSED** | **10/10 live containerized browser-to-API Playwright tests passed** (with `Gemini__Enabled=false` explicitly isolated in `docker-compose.workspace-test.yml` to prove the Gemini-disabled platform policy baseline) + **41/41** `backend-smoke.mjs` HTTP assertions. |
| `npm.cmd run demo:start` -> `demo:seed` -> `demo:verify` + live bilingual probe | **PASSED** | Verified real Forgejo 15 private push, Worker incremental execution (`mode=incremental, parsed=5, reused=11, score=98, resolved=1`), live MinIO Vault uploads & SigV4 SHA-256 download checks, live `400` rejection for unsupported `fr-FR`, live Worker Vietnamese Unicode PDF (`69,040 bytes`, `%PDF-1.4`, `/CIDFontType2`, `/BeVietnamPro-Regular`, `/ToUnicode`), and degraded-safe behavior when external Gemini returns HTTP 429/503. |
| `npm.cmd run test:demo:e2e` | **PASSED** | **2/2 live zero-mock Chromium Playwright acceptance tests passed** (59.1s) across M1–M10, EN/VI (including localized Vietnamese deterministic findings on Health & Findings views), Light/Dark, Tablet (`768px`), Mobile (`390px`), and Viewer RBAC isolation. |

---

## 3. Defects Caught & Remediated During Release Audit

1. **Cross-tenant existence masking (`GetAiAdvisoryQueryHandler` & M4–M9 write handlers)**: Non-members previously received `403 Forbidden` on `GET /revisions/{sha}/ai-advisory` and write endpoints; fixed to return `404 PROJECT_NOT_FOUND` for outsiders while preserving `403` for in-project Viewers.
2. **Manifest role disclosure (`GetAssetManifestQueryHandler` / `ValidateAssetManifestCommandHandler`)**: Filtered manifest entries through `VaultAccessPolicy.CanReadAssetAsync` so `Viewer` cannot enumerate `owner`- or `selected`-scoped asset paths.
3. **Worker report export authorization & retry hardening (`ReportExportWorkerHandler`, `RetryJobCommand`)**: Added pre-process and pre-publish `Permissions.ReportsExport` and cancellation revalidation, lease-contention stale-lease recovery, transient storage retry/DLQ, and manual retry reconstruction for `JobType.GenerateReport`.
4. **Live MinIO Vault image preview CORS (`ProjectAssetVaultView.vue`)**: Bound short-lived MinIO SigV4 URLs directly to `<img :src>` instead of cross-origin `fetch()`, preserving `axiosClient` Blob fallback for internal API downloads; verified real PNG decode (`naturalWidth > 0`) in live Chromium.
5. **Disposable test harness isolation (`docker-compose.workspace-test.yml`, `docker-compose.m2-test.yml`)**: Pinned `Gemini__Enabled="false"` so local developer `.env` Gemini keys never contaminate deterministic platform-disabled policy tests.
6. **Visual QA polish**: Fixed sticky-header focus scroll clipping (`WorkspaceLayout.vue`), empty `()` branch labels, `Godot unknown` badges (`DashboardView.vue`, `ProjectDetailView.vue`, `ProjectRevisionsView.vue`), `ProjectJobsView` status badge tones & Retry visibility, and upgraded `ProjectDetailView.vue` with an SVG health score area trend chart and delta badge.

---

## 4. Visual QA Evidence (`artifacts/visual-qa-studio/`)

Fresh bilingual (English & Vietnamese) and dual-theme (Light & Dark) screenshots captured by `npm.cmd run test:demo:e2e` and visually inspected across desktop (`1440x900`), tablet (`768x1024`), and mobile (`390x844`):
- Public & Auth: `01a-landing-en-light.png`, `01b-landing-vi-light.png`, `02-login-en-light.png`, `02a-register-en-light.png`, `02b-forgot-en-light.png`
- Workspace & Overview: `03a-dashboard-en-light.png`, `03b-dashboard-vi-light.png`, `04a-project-overview-en-light.png`, `04b-project-overview-en-dark.png`
- Flagship Dependency Canvas & Source Inspector: `05a-dependency-canvas-source-en-light.png`, `05b-dependency-canvas-source-vi-light.png`, `05c-dependency-canvas-source-vi-dark.png`, `05d-dependency-canvas-source-en-dark.png`, `05e-dependency-canvas-impact-dark.png`
- Repository, Intelligence, Vault, Reports & Preferences: `06-repository-en-light.png`, `06b-repository-vi-light.png`, `07-revisions-en-light.png`, `08-health-en-light.png`, `08b-health-vi-light.png`, `09-scenes-en-light.png`, `10-assets-en-light.png`, `11-ai-advisory-en-light.png`, `12-findings-en-light.png`, `12b-findings-vi-light.png`, `13-vault-en-light.png`, `14-reports-en-light.png`, `15-jobs-en-light.png`, `16a-preferences-en-light.png`, `16b-preferences-vi-light.png`
- Responsive: `17a-canvas-tablet-light.png` (`768x1024`), `18a-dashboard-mobile-en-light.png` & `18b-dashboard-mobile-vi-light.png` (`390x844`) — zero horizontal overflow verified programmatically (`<= 4px`) and visually.

---

## 5. Honest Local-vs-Production Boundaries

1. **Gemini External Availability (M7)**: Default model is `gemini-3.8-flash` (configured via gitignored `.env`). Live external Gemini invocations depend on operator API key quota and Google endpoint availability; transient HTTP 503/429 responses retry up to 3 times with backoff, and persistent upstream outages degrade cleanly without affecting deterministic health scores or blocking reports.
2. **Containerized Local vs Cloud Production (M10)**: All services (PostgreSQL 16, Redis 7, RabbitMQ 3.13, MinIO, Forgejo 15, Mailpit, API, Worker, Vite FE) are verified end-to-end in isolated local Docker Compose; cloud Kubernetes deployment, external KMS, TLS certificates, and managed Prometheus/Grafana hosting remain post-graduation operational steps.
