# GodForge Milestones

Milestone dependency order and verified delivery status from M0 through M10.

## M0 — Documentation and baseline stabilization — **Completed & Verified**

- Approved product scope, architecture, ADRs, SRS, threat model and traceability.
- Clean checkout locked-mode restore, formatting, build (0 warnings, 0 errors) and tests on `.NET 10 LTS`.
- Reproducible local Docker Compose environments (`docker-compose.yml`, `docker-compose.backend.yml`, `docker-compose.demo.yml`) and CI quality gates.

## M1 — Identity, organization, project and RBAC — **Completed & Verified**

- Registration OTP, login, refresh rotation, logout, reset password and multi-device session management with Redis rate limiting.
- Organization and project lifecycle, invitations, membership hierarchy, ownership transfer, settings and effective policy precedence (`Platform > Organization > Project`).
- Server-side permission checks, cross-tenant `404` masking across all project endpoints, and audit events.

## M2 — Repository foundation and hosted Git — **Completed & Verified**

- Linked HTTPS repository and Forgejo 15 hosted repository provisioning.
- Branch, commit, tree and text-blob views with immutable revision identity and syntax-highlighted safe text rendering.
- Signed webhooks, permission synchronization (including external Forgejo reconciliation for `FR-27.2` / `AC-FR-27.2-02`), protected branches, and outage recovery.
- **Exit gate passed**: `npm.cmd run test:m2:acceptance` verified real Forgejo 15 provisioning, HTTPS/SSH clone/push, webhook delivery, permission revocation, outage recovery, and 3/3 live Chromium M2 browser tests.

## M3 — Durable worker and secure workspace — **Completed & Verified**

- Durable job state, queue envelope, bounded exponential retry, timeout, cancellation, stage timeline/events, worker heartbeats, and DLQ admin operations (including manual retry for `AnalyzeProject`, `FetchRepository`, `ReconcileHostedRepository`, and `GenerateReport`).
- PostgreSQL advisory repository locks, workspace isolation, strict host pinning & env-var Git auth headers (`GitWorkspaceService`), quotas, cleanup and zero untrusted execution.
- SignalR `/hubs/workspace` hub and `ProjectJobsView.vue`.

## M4 — Godot validation and deterministic parser — **Completed & Verified**

- Validation of `project.godot`, Godot version, safe paths, symlinks, file count, size, secrets and dangerous binaries.
- Deterministic parsing of `project.godot`, `.tscn`, `.tres`, `.gd`, `.cs`, `.gdshader`, `.import` and asset metadata with canonical ordering and SHA-256 input hashing.

## M5 — Health engine, graph and explorers — **Completed & Verified**

- Bounded Dependency Graph with Tarjan SCC cycle detection, pan/zoom/Fit controls, accessible table view, and reverse Impact Analysis (`ProjectDependencyGraphView.vue`).
- 3-pane Scene & Script Explorer (`ProjectSceneExplorerView.vue`) with Node Inspector, signal connections, and related scene findings; Asset Explorer (`ProjectAssetExplorerView.vue`) with orphan and SHA-256 duplicate filters.
- Versioned 5-category deterministic Health Engine (`DeterministicHealthEngine`) and auditable finding suppression (`ProjectHealthView.vue`).

## M6 — Incremental analysis and revision comparison — **Completed & Verified**

- Real Git-diff incremental Worker execution (`SyncHostedAsync` -> `ParseIncrementalAsync`) with reverse-dependency expansion and safe fallback to full analysis; verified both by `IncrementalParserTests` (`AC-FR-26-01` canonical equivalence) and live `godforge-demo` multi-commit runs (`mode=incremental, parsed=5, reused=11, score=98`).
- MinIO-backed idempotent Revision Comparison API (`POST /revisions/compare`) & UI (`ProjectRevisionsView.vue`) showing score deltas (`+6`), resolved findings, and scene structural changes; tenant-authorized global search (`GET /api/v1/search`, `Ctrl+K` command palette).

## M7 — Gemini advisory — **Completed & Verified (Live & Degraded-Safe)**

- Server-side `GeminiAnalysisProvider` supporting `gemini-3.8-flash` with bounded transient HTTP 503/429 retry, `thought`-part filtering, evidence-path allow-list validation, bounded context selection, secret redaction, and effective policy enforcement (`Platform > Org > Project`).
- Verified in both **Gemini-disabled** mode (`GeminiAnalysisProviderTests`, `test:workspace:live` isolated platform baseline) and **Gemini-enabled** mode (`GeminiAnalysisProviderTests`, live `godforge-demo` + `test:demo:e2e`). Deterministic health scores remain 100% independent.

## M8 — Asset Vault — **Completed & Verified**

- Multipart upload, SHA-256 versioning, executable/magic-byte quarantine checks, 5 visibility scopes (`public`, `project`, `organization`, `selected`, `owner`), live MinIO AWS SigV4 signed downloads & authorized browser previews, download audits, and role-filtered manifest checksum validation (`ProjectAssetVaultView.vue`).
- Verified with container restart persistence (`demo:stop` -> `demo:start` -> `demo:verify`), live Playwright upload/preview/PNG-byte download, and Viewer isolation tests.

## M9 — Collaboration, dashboard and reporting — **Completed & Verified**

- Finding assignment, versioned status transitions (`open`, `in_progress`, `resolved`, `ignored`, `false_positive`, `reopened`), audit history, comments, in-app notifications, and Project Intelligence Dashboard with SVG score trend chart (`ProjectDetailView.vue`).
- Asynchronous Worker-rendered PDF 1.4 / JSON / CSV technical report exports (`ReportExportWorkerHandler`) with `202 Accepted`, `Idempotency-Key` deduplication, dual-point permission & cancellation revalidation, lease safety, transient retry/DLQ, and MinIO artifact storage (`ProjectReportsView.vue`).

## M10 — Production hardening and graduation release — **Completed for Local/Defense Readiness**

- OpenTelemetry-compatible `.NET Meter` metrics (`GodForgeMetrics`), governance retention worker (`RetentionMaintenanceService`) honoring `LegalHold`.
- Isolated reproducible live demo environment (`docker-compose.demo.yml`, `demo:start`, `demo:seed`, `demo:verify`, `demo:stop`, `test:demo:e2e`), Godot 4.3 fixtures (`demo/fixtures/`), design system documentation (`DESIGN_SYSTEM.md`), executive 10–15 minute demonstration & failure-recovery playbook (`DEMO_GUIDE.md`), visual QA screenshot set (`artifacts/visual-qa/`), and release verification report (`RELEASE_VERIFICATION.md`).

## Deferred after graduation release

- Full pull-request review engine and web IDE / merge-conflict editor.
- General-purpose CI/Actions platform and package marketplace.
- Executing or exporting untrusted Godot games on platform hosts (permanently prohibited by security model).
- Automatic AI code modification or automatic Git push.
