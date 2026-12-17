# Implementation Plan and Roadmap

This document tracks the ordered delivery roadmap for GodForge across milestones [M0 through M10](MILESTONES.md) in alignment with the [Scope Specification](SRS/01-scope.md).

---

## 1. Milestone Dependency Order

```text
[M0: Foundation & Runtime] (Completed & Verified)
         |
         v
[M1: Identity, Tenancy & Settings] (Completed & Verified)
         |
         v
[M2: Hosted Git & Repository Foundation] (Completed & Verified — Real Forgejo 15 Acceptance Passed)
         |
         v
[M3: Durable Worker & Jobs] (Completed & Verified — Retry/Cancel/Lease/DLQ Hardened)
         |
         v
[M4–M6: Godot Validation, Parser, Graph, Health, Real Incremental & MinIO Diff] (Completed & Verified)
         |
         v
[M7–M8: Gemini AI Advisory (Live & Degraded-Safe) & Live MinIO Asset Vault] (Completed & Verified)
         |
         v
[M9: Finding Collaboration, Notifications, Dashboard & Async Worker Reports] (Completed & Verified)
         |
         v
[M10: Observability, Retention, Live Demo Stack & Release Candidate Verification] (Completed for Local Release)
```

---

## 2. Milestone Execution Summary

| Milestone | Scope | Current Status | Verified Evidence |
|---|---|---|---|
| **M0** | Clean Architecture, `.NET 10 LTS`, Docker Compose, locked restores, CI gates. | **Completed & Verified** | `npm.cmd run verify` (0 warnings, 0 errors, 0 High/Critical CVEs) |
| **M1** | Auth/sessions (`FR-01.*`), organizations (`FR-27`), projects (`FR-03`), RBAC, settings (`FR-17`). | **Completed & Verified** | 333 unit tests, 171 integration tests, 22 controlled E2E, 10 live E2E + 41 smoke assertions |
| **M2** | Forgejo 15 hosted Git, linked HTTPS Git, browsing, signed webhooks, external reconciliation (`FR-27.2`). | **Completed & Verified** | `npm.cmd run test:m2:acceptance` (`RealForgejoTests`, 169 HTTP/Git/SSH assertions + 3/3 live Chromium) |
| **M3** | Durable jobs, attempts/events timeline, cancel/retry (incl. reports), heartbeats, DLQ admin ops, SignalR hub. | **Completed & Verified** | `JobOperationsTests`, `ReportExportWorkerHandlerTests`, `M4ToM9IntegrationTests`, live Worker |
| **M4–M6** | Godot validation gateway, deterministic parser, Tarjan graph, 5-category health engine, real Git-diff incremental Worker execution, MinIO-backed revision comparison, global search. | **Completed & Verified** | `GodotParserAndHealthEngineTests`, `IncrementalParserTests`, `GitWorkspaceServiceTests`, `M4ToM9IntegrationTests` |
| **M7** | Server-side Gemini advisory (transient 503 retry, evidence-path allow-list), secret redaction, policy gating, live & degraded-safe UI. | **Completed & Verified** | `GeminiAnalysisProviderTests`, `QueuedAiPolicyTests`, `test:workspace:live` |
| **M8** | Live MinIO Asset Vault (`MinioObjectStorageService` SigV4), visibility scopes, role-filtered manifest validation, quarantine, authorized image preview, download audit. | **Completed & Verified** | `AssetVaultTests`, `M4ToM9IntegrationTests`, `MediaPreviewIntegrationTests` |
| **M9** | Finding collaboration workflow, notifications, intelligence dashboard with SVG trend chart, async Worker-rendered PDF 1.4 / JSON / CSV reports with dual-point permission revalidation. | **Completed & Verified** | `CollaborationAndReportsTests`, `ReportExportWorkerHandlerTests`, `M4ToM9IntegrationTests` |
| **M10** | `.NET Meter` metrics, `RetentionMaintenanceService` (`LegalHold`), observability & operational runbooks. | **Completed (Local Release)** | `OPERATIONS_RUNBOOK.md`, `BACKUP_RESTORE_RUNBOOK.md`, `BENCHMARKS.md` |

---

## 3. Future Operational Work

1. Production cloud deployment (Kubernetes/managed PostgreSQL, managed S3/MinIO cluster with KMS, TLS termination, external secrets manager, managed Prometheus/Grafana).
2. Optional MFA (`FR-01.6`) and external OAuth/SSO providers.
3. Multi-browser SignalR toast fan-out and per-user Forgejo OAuth review tokens.
