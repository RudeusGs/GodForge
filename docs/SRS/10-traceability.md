# 10. Traceability Matrix

This matrix maps stable requirements to acceptance criteria, API contracts, permissions, primary data and automated test families. Detailed endpoint/table definitions remain in module documents.

## 10.1 M1 implementation-ready traceability

| Requirement | Acceptance criteria | API contract | Primary permission | Primary data | Primary tests |
|---|---|---|---|---|---|
| `FR-01.1` | `AC-FR-01.1-01`, `AC-FR-01.1-02` | `05-api-contracts/auth.md`: registration OTP/register | anonymous with rate limit | users, auth_challenges, security/audit, outbox | `TC-AUTH-REG-*` |
| `FR-01.2` | `AC-FR-01.2-01`, `AC-FR-01.2-02` | login | anonymous with abuse controls | users, sessions, login_events | `TC-AUTH-LOGIN-*` |
| `FR-01.3` | `AC-FR-01.3-01`, `AC-FR-01.3-02` | refresh | active user/session/token family | refresh_tokens, sessions, security_events | `TC-AUTH-REFRESH-*` |
| `FR-01.4` | `AC-FR-01.4-01`, `AC-FR-01.4-02` | logout/session list/revoke | own active session | sessions, refresh_tokens, audit | `TC-AUTH-SESSION-*` |
| `FR-01.5` | `AC-FR-01.5-01`, `AC-FR-01.5-02` | forgot/reset password | valid challenge | auth_challenges, users, sessions, security_events | `TC-AUTH-RESET-*` |
| `FR-01.6` | `AC-FR-01.6-01` | future MFA extension in auth contract | privileged account policy | future MFA tables | `TC-AUTH-MFA-*` |
| `FR-01.7` | `AC-FR-01.7-01`, `AC-FR-01.7-02` | login/session list/revoke | authenticated account session policy | user_sessions | `TC-AUTH-LOGIN-*`, PostgreSQL concurrency tests |
| `FR-27` | `AC-FR-27-01`, `AC-FR-27-02` | `05-api-contracts/organizations.md` | organization membership/role | organizations, organization_members, invitations | `TC-ORG-*`, `TC-TENANT-*` |
| `FR-27.1` | `AC-FR-27.1-01`, `AC-FR-27.1-02` | project member add/update | `projectMembers.add/updateRole` | project_members composite tenant FKs | `TC-RBAC-MEMBERSHIP-*` |
| `FR-27.2` | `AC-FR-27.2-01`, `AC-FR-27.2-02` | organization member suspend/remove | `organizationMembers.remove/updateRole` | organization_members, project_members, audit, outbox | `TC-ORG-MEMBER-REMOVE-*` |
| `FR-27.3` | `AC-FR-27.3-01`, `AC-FR-27.3-02` | all organization/project routes | effective-permission evaluator | memberships/settings/policies | `TC-RBAC-*`, cross-tenant tests |
| `FR-03` | `AC-FR-03-01` to `AC-FR-03-04` | `05-api-contracts/projects.md`: project CRUD/archive/restore | organization create/admin plus project role | projects, project_settings, project_members, audit/outbox | `TC-PROJ-*` |
| `FR-03.1` | `AC-FR-03.1-01` to `AC-FR-03.1-03` | project membership/ownership | project membership permissions | project_members, audit, outbox | `TC-PROJ-MEMBER-*`, `TC-PROJ-OWNER-*` |
| `FR-17` | `AC-FR-17-01` and `AC-FR-17.*` | project settings route; settings module | settings permission by scope | user/org/project settings | `TC-SET-*` |

M1 physical schema: `04-database-m1-physical.md`.

Workspace and organization management evidence (`FR-27`, `FR-27.1`, `FR-27.2` internal revocation, `FR-27.3`, `FR-03`): `GodForge-FE/src/api/workspace/workspace.api.spec.ts`, workspace form/state/switcher specs, `views/WorkspaceViews.spec.ts`, `views/OrganizationManagementViews.spec.ts` and protected deep-link/invitation-scrubbing cases in `router/index.spec.ts` cover transport shapes, pagination, idempotent retries, domain-aligned validation boundaries (name 1–160, slug 1–80), server-authoritative last-owner conflict handling across multi-page member lists, searchable/paginated ownership-transfer candidate loading for >100-member organizations, generation-guarded tenant-switch race suppression, denied/masked reads, conflict presentation, role-gated settings/invitations/members workflows, and in-memory-only invitation token handling. `TC-WORKSPACE-BROWSER-001` covers organization/project creation and reload (`AC-FR-27-01`, `AC-FR-03-01` presentation); `002/005` cover organization selection and mobile behavior; `003` covers catalog/content separation (`AC-FR-27.3-02` presentation); `004` covers conflict/masked states; `006` covers member role management, removal, and section-preserving tenant switching; `007` covers invitation creation, revocation, URL token scrubbing, acceptance, and invalid/reused token handling; `008` covers general settings update (including 1-char boundary save), candidate search, ownership transfer, deletion request, and member permission gating. `TC-WORKSPACE-LIVE-001` and `TC-WORKSPACE-LIVE-002` execute real OTP registration, login, organization/project creation, Worker/Mailpit invitation email delivery, unauthenticated link redirect + token scrubbing, invitation acceptance, member promotion to admin, general settings update, candidate search + ownership transfer, server-enforced `LAST_OWNER_REQUIRED` on sole-owner self-leave, member removal with immediate access revocation, and organization deletion request on disposable local infrastructure. Server atomicity, uniqueness, RBAC matrix, 10 invitation security cases, 6 concurrency cases, validation boundaries, and >100-member scale/multi-owner removal are evidenced by PostgreSQL suites (`OrganizationManagementHttpTests`, `TenantProjectLifecycleHttpTests`, `TenantBoundaryAndRbacTests`) and unit tests (`OrganizationManagementUnitTests`). See [Testing Guide](../TESTING.md); M1 internal workspace, organization, and project tenancy foundation is verified, while external `FR-27.2` (`AC-FR-27.2-02`) provider reconciliation is an M2 acceptance requirement.

Browser evidence: `GodForge-E2E/tests/auth.spec.ts` maps `TC-AUTH-BROWSER-001/010` to login/return-path protection (`FR-01.2`), `002/006/011` to refresh restoration and outage/401 recovery (`FR-01.3`), `003` through `005` and `007/008` to logout, cross-tab invalidation and session revocation/retry (`FR-01.4`), and `009` to reset-link scrubbing and cross-tab password-reset invalidation (`FR-01.5`). These use controlled HTTP contracts and supplement the real PostgreSQL API tests; they do not establish live-provider release acceptance.

## 10.2 Remaining module traceability

Workspace gate regression (`FR-01.5`, `AC-FR-01.5-01`): `ResetPasswordCommandHandlerTests.Handle_RevocationConflict_RechecksSingleUseChallengeBeforeRetry` verifies refresh-conflict recovery and consumed-challenge rejection. Real PostgreSQL `AuthPostgresHttpTests.PasswordReset_RacingRefresh_LeavesNoActiveSessionOrTokenDescendant` and `PasswordReset_SameChallengeConsumedConcurrently_OnlyOneSucceeds` verify committed revocation and single-use consumption. The auth HTTP factory explicitly uses isolated Redis for revocation-cache barriers; no production cache/session policy is relaxed.

| Requirement | Module | Primary API group | Primary data | Primary tests |
|---|---|---|---|---|
| `FR-00.1` | Public landing experience | none; public Vue route | none | `TC-LANDING-*` |
| `FR-04` to `FR-07`, `FR-21` | Repository/Git | repository, branches, commits, webhooks | repo tables, Forgejo | `TC-REPO-*`, `TC-WEBHOOK-*` |
| `FR-20.*` | Validation | revision validation | validation runs/findings | `TC-VALID-*` |
| `FR-08.*` | Parser | analysis pipeline/read models | metadata tables | `TC-PARSER-*` |
| `FR-09.*` | Scene Explorer | revision scenes | scene metadata | `TC-SCENE-*` |
| `FR-10.*` | Asset Explorer | revision assets | asset metadata | `TC-ASSET-EXP-*` |
| `FR-11.*` | Dependency Graph | revision graph/impact | graph tables | `TC-GRAPH-*` |
| `FR-11.*` (Code Intelligence Studio) | Code Intelligence Studio | code-intelligence read models | `metadata.code_symbols`, `metadata.code_references`, `metadata.code_modules`, `metadata.code_module_edges` | `TC-CODE-INTEL-*` |
| `FR-12.*`, `FR-26` | Health/Incremental | health, analysis | analysis tables | `TC-HEALTH-*`, `TC-INCR-*` |
| `FR-22.*` | AI Advisory | AI trigger/report | AI run/finding | `TC-AI-*` |
| `FR-23.*` | Asset Vault | project assets/manifest/download | storage asset tables, MinIO | `TC-VAULT-*` |
| `FR-24.*` | Finding Collaboration | finding state/comments | collaboration tables | `TC-FIND-*` |
| `FR-13.*` | Diff | comparison endpoints | scene diff/artifact | `TC-DIFF-*` |
| `FR-19.*` | Jobs | jobs/cancel/retry | ops tables, RabbitMQ | `TC-JOB-*` |
| `FR-16`, `FR-18.*` | Notifications/Activity/Audit | notifications/activity/admin audit | collab/audit tables | `TC-NOTIF-*`, `TC-AUDIT-*` |
| `FR-14.*` | Dashboard | dashboard | read models/cache | `TC-DASH-*` |
| `FR-15.*` | Search | search | search tables | `TC-SEARCH-*` |
| `FR-25.*` | Report Export | reports | report/artifact | `TC-REPORT-*` |
| `FR-17.*` | Settings/Policies | settings/policies | settings/profile tables | `TC-SET-*` |
| `SEC-01` to `SEC-34` | Security | all | all | `TC-SEC-*` |
| `NFR-01` to `NFR-08` | Performance | read/analysis endpoints | query/metrics | `TC-PERF-*` |
| `NFR-20` to `NFR-26` | Reliability | worker/jobs/providers | ops/outbox/inbox | `TC-REL-*` |

## 10.3 Maintenance rules

Stabilization mappings: OrganizationPolicyPanel.spec.ts covers FR-17.3 error classification, uncertain-write reconciliation, deliberate retry, duplicate submission and stale tenant/disposal suppression. AnalysisConceptBoundaryTests and SettingsHttpTests reject advisory-mode/deterministic-key interchange (FR-17.4 foundation). QueuedAiPolicyTests covers cache-hit/miss revocation and provider-completion denial. SettingsHttpTests adds removed-admin denial, strict requests, actor-isolated preferences and fresh lifecycle checks. SettingsMigrationTests adds prior project preservation and organization-policy FK/unique/positive-version/stale-EF constraints. AuthPostgresHttpTests.RemoteRevoke_RefreshCommitsAfterRevocationRead_RevokesReplacementAndAuditsOnce maps FR-01.4 to deterministic race recovery. See [Testing Guide](../TESTING.md).

- Every new Must requirement has at least one objective `AC-*` and one automated `TC-*` mapping before implementation.
- Every new endpoint/table maps to a functional requirement and permission.
- A feature is not Complete in `../IMPLEMENTATION_STATUS.md` if traceability is incomplete.
- Existing IDs are not reused. See `../REQUIREMENT_REGISTRY.md`.


## Project verification mapping — 2026-10-30

| Requirement / acceptance | Executable coverage |
|---|---|
| FR-03; AC-FR-03-03/04/05 | ProjectLifecycleHttpTests lifecycle/role/state/version tests; ProjectManagementViews.spec.ts; TC-PROJECT-BROWSER-002; TC-PROJECT-LIVE-004/005 |
| FR-03.1; AC-FR-03.1-01/02/03/04 | ProjectServicesTests grant boundaries; ProjectLifecycleHttpTests active eligibility, competing ownership/removal/role mutations, separate-page owners; TC-PROJECT-BROWSER-001; TC-PROJECT-LIVE-001/002/003 |
| FR-27.1; AC-FR-27.1-01; internal FR-27.2 | ProjectLifecycleHttpTests target/actor observed-lock revocation races; existing OrganizationManagementHttpTests; TC-PROJECT-LIVE-006 |
| FR-27.3; AC-FR-27.3-02 | TenantRoleMatrixIntegrationTests; backend role-negative cases; route mismatch/stale/unmount tests; TC-PROJECT-LIVE-006 |
| FR-17.2 stored settings; AC-FR-17.4-02 | PostgreSQL concurrent/archived settings; independent frontend versions; TC-PROJECT-LIVE-005 |
| FR-17.1 / AC-FR-17.1-01 | SettingsHttpTests, SettingsMigrationTests, AccountPreferencesView.spec, TC-SETTINGS-BROWSER-001, TC-SETTINGS-LIVE-001: own-user versioned preferences, migration, audit and reload |
| AC-FR-17.2-02 / bounded FR-17.3 | EffectiveSettingsPolicyTests, SettingsHttpTests, QueuedAiPolicyTests, OrganizationPolicyPanel.spec, TC-SETTINGS-LIVE-002: authoritative policy intersection, current state, source and rollback |
| FR-17.4 foundation / AC-FR-17.4-02 | Registry and profile validation tests; single immutable selection identity; stale-version conflicts. Full AC-FR-17.4-01 remains OPEN for M4–M6 execution integration |
| AC-FR-27.2-02 | OPEN: adapter and durable intent code exists; real provider revocation verification remains required |

Detailed test catalog and execution instructions: [Testing Guide](../TESTING.md).

## M2–M10 verified implementation evidence

| Requirements / acceptance | Executable evidence | Status |
|---|---|---|
| `FR-04`, `FR-05`, `FR-06`, `FR-07`, `FR-21`, `FR-27.2` (`AC-FR-21-01..03`, `AC-FR-07-01`, `AC-FR-27.2-02`) | `RealForgejoTests`, `HostedRepositoryPersistenceTests`, `HostedGitTests`, `GitWorkspaceServiceTests`, `npm.cmd run test:m2:acceptance` (169 live Forgejo HTTP/Git/SSH/webhook/outage/reconciliation assertions + 3/3 live Chromium M2 tests) | **Verified** |
| `FR-19.*` (M3 Durable Jobs) | `JobsController`, `AdminOperationsController`, `WorkerHeartbeatService`, `WorkspaceHub`, `JobOperationsTests`, `ReportExportWorkerHandlerTests` (6 tests), `M4ToM9IntegrationTests` (cancel/retry RBAC & transitions), `ProjectJobsView.vue` | **Verified** |
| `FR-08.*`, `FR-20.*` (M4 Validation & Parser) | `GodotParserEngine`, `RevisionsController`, `GodotParserAndHealthEngineTests`, `ProjectRevisionsView.vue`, live `godforge-demo` Worker parsing | **Verified** |
| `FR-09.*`, `FR-10.*`, `FR-11.*`, `FR-11.4`–`FR-11.8`, `FR-12.*` (M5 Health, Graph & Explorers) | `DeterministicHealthEngine`, `DependencyGraphBuilder` (Tarjan SCC), `ProjectHealthView.vue`, `ProjectDependencyGraphView.vue`, `ProjectSceneExplorerView.vue`, `ProjectAssetExplorerView.vue`, `ProjectIntelligenceViews.spec.ts`, **Visual Architecture Explorer** (`graphModes.ts`, `graphLayout.ts`, `nodeVisuals.ts`, `relationLabels.ts`, `zoomHysteresis.ts`, `modulePaths.ts`, `useGraphSource.ts`, `EnhancedDependencyNode.vue`, `EdgeLabel.vue`, `GraphModeSelector.vue`, `GraphModuleGroupNode.vue`, `GraphCanvasToolbar.vue`, `GraphInspectorContent.vue`, `GraphTableView.vue`, `GraphNavigator.vue`; 115 Vitest graph tests across 10 suites), `test:demo:e2e` | **Verified** |
| `FR-13.*`, `FR-15.*`, `FR-26.*` (`AC-FR-26-01`) (M6 Incremental, Comparison & Search) | `GitWorkspaceService.SyncHostedAsync`, `GodotParserEngine.ParseIncrementalAsync`, `IncrementalParserTests`, `M4ToM9IntegrationTests`, live `godforge-demo` (`mode=incremental, parsed=5, reused=11, resolved=1`), `SearchController`, `GfCommandPalette.vue`, `test:demo:e2e` | **Verified** |
| `FR-22.*` (M7 AI Advisory) | `GeminiAnalysisProvider` (`gemini-3.8-flash` + bounded 503 retry + evidence allow-list), `GeminiAnalysisProviderTests` (5 tests: disabled, missing key, enabled, 503 retry, persistent 503 degradation), `SecretRedactor`, `QueuedAiPolicyTests`, `test:workspace:live` (disabled baseline), live `godforge-demo` + `test:demo:e2e`, `ProjectAiAdvisoryView.vue` | **Verified (Live & Degraded-Safe)** |
| `FR-23.*` (M8 Asset Vault) | `AssetVaultController`, `VaultAssetStore`, `VaultAccessPolicy` (including role-filtered manifest), `MinioObjectStorageService` (AWS SigV4 live MinIO + fallback), `AssetVaultTests`, `M4ToM9IntegrationTests`, `ProjectAssetVaultView.vue`, live `godforge-demo` restart persistence & `test:demo:e2e` PNG upload/preview/download + Viewer isolation | **Verified** |
| `FR-14.*`, `FR-16`, `FR-18.*`, `FR-24.*`, `FR-25.*` (M9 Collaboration, Dashboard & Reports) | `FindingsController`, `NotificationsController`, `DashboardAndReportsController`, `ReportExportWorkerHandler` (dual-point permission/cancellation revalidation + retry/DLQ), `SimplePdfReportBuilder`, `CollaborationAndReportsTests`, `ReportExportWorkerHandlerTests`, `M4ToM9IntegrationTests` (12-route cross-tenant `404` masking + real PDF), `test:demo:e2e` PDF/JSON/CSV byte checks | **Verified** |
| `NFR-15..26` (M10 Observability, Retention & Demo) | `GodForgeMetrics`, `RetentionMaintenanceService`, `demo/fixtures/`, `docker-compose.demo.yml`, `scripts/demo-env.mjs`, `scripts/seed-demo.mjs`, `docs/DEMO_GUIDE.md`, `docs/RELEASE_VERIFICATION.md`, `artifacts/visual-qa/` | **Verified (Local Release)** |
| Code Intelligence Studio (deterministic code intelligence over an analyzed revision) | `CodeIntelligenceController` (9 read-only endpoints), `CodeIntelligenceRequests` (9 MediatR handlers, each gated by `Permissions.AnalysisRead`), `ProjectIntelligenceStore.CodeIntelligence`, `GdscriptCodeIntelligencePipeline` (lexical tokenizer, scoped symbol declarations, deterministic resolver), `CodeModuleProjection` (reversible module aggregation), `codeIntelligence.api.ts`, `sourceRanges.ts` (UTF-16 exact ranges), `architectureProjection.ts`, `architectureLayout.ts`, `useCodeIntelligence.ts`, `ProjectCodeIntelligenceView.vue`, `ArchitectureModuleNode.vue`, `CodeEvidenceViewer.vue`, `CodeRelationshipInspector.vue`, `CallHierarchyPanel.vue`, `VariableUsagePanel.vue`, `SignalExplorerPanel.vue`, `sourceRanges.spec.ts` + `architectureProjection.spec.ts` (57 Vitest assertions), 100% EN/VI i18n key parity | **Verified** |
| `FR-29.*`–`FR-35.*` (`AC-FR-29-01`..`AC-FR-35-02`) Collaborative Development, Code Review, Work Management, Governance Hardening & Project Delivery | `DeliveryDiscussionsController`, `PullRequestsController`, `WorkItemsController`, `PlanningController`, `RepositoriesController` (enriched branches/create/diff), `FindingsController` (branch states & work-item conversion), `NotificationsController` (unread count & category preferences), `DeliveryPlatformService` (`Core`, `BranchesAndDiffs`, `Discussions`, `PullRequests`, `WorkItems`, `Planning` with field-level governance auth, coherent per-PR acceptance chains, idempotency, conditional Forgejo merge, and 7-context discussion validation), `ReviewAnchorEvolutionEngine`, `ProjectProgressCalculator`, `GitWorkItemKeyParser`, `DeliveryReminderHostedService`, `ForgejoHostedGitService` (`head_commit_id` conditional merge, `enable_push = false` branch protection, empty-body `200 OK` merge handling), `GitWorkspaceService` (multi-branch explicit refspec fetch), `HostedWebhookStore` (branch + commit auto-linking), migrations `20261204044126_AddCollaborativeDeliveryPlatform` & `20261204072438_HardenCollaborativeDeliveryGovernance`, `ProjectWorkItemsView.vue`, `ProjectPullRequestsView.vue`, `ProjectPlanningView.vue`, `ProjectWorkloadView.vue`, `ProjectDetailView.vue` (Owner Delivery Summary), `MyWorkView.vue`, `DiscussionThreadPanel.vue`, `DiffViewer.vue`, `DeliveryPlatformUnitTests` + `HostedGitTests` (**493/493** unit tests), `DeliveryPlatformIntegrationTests` + `HostedRepositoryMigrationTests` (**8/8** real PostgreSQL 16 HTTP tests covering all 20 mandatory regression scenarios), live full-stack Docker + Forgejo 15 + RabbitMQ + Worker + Git CLI E2E (**133/133** assertions) + Playwright Chromium UI verification (**4/4** live pages, 0 page/5xx errors), `DiffViewer.spec.ts`, `ProjectWorkItemsView.spec.ts`, `i18n.spec.ts` (**394/394** FE Vitest tests, 100% EN/VI parity) | **Verified** |
