# 1. Scope

## 1.1 Core release — Must

- Public product landing and secure entry into authentication/workspace routes.
- Identity, secure sessions, organizations, projects, members and RBAC.
- External linked repository and Forgejo-hosted repository.
- Clone/push/pull through Git engine; branch, commit, tree and text-blob browsing.
- Signed webhook and manual synchronization.
- Durable job system, outbox/inbox, retry, cancellation, timeout, DLQ and repository locks.
- Godot validation gateway.
- Deterministic parser and normalized metadata.
- Scene/asset explorers, dependency graph and health analysis.
- Incremental analysis with safe full-analysis fallback.
- Gemini advisory with redaction, limits, evidence and degraded mode.
- Finding collaboration, branch-aware remediation, activity, notifications and dashboard.
- Collaborative work management: project plans, approved baselines, milestones, optional sprints, typed work items with project-local keys, dependencies, state machine, explainable progress, historical snapshots, team workload and delivery acceptance workflows.
- Branch-aware development, real Forgejo pull requests, code review workflows and configurable merge/review policies.
- Unified contextual discussions and inline source/diff review threads with deterministic Git-diff anchor evolution.
- Asset Vault with independent visibility and signed download.
- Revision comparison and report export.
- Production deployment, observability, backup/restore and security/performance testing.

## 1.2 Advanced release — Should

- Protected-branch policy based on critical validation/health findings.
- Godot Editor plugin or CLI for Asset Vault hydration and local validation.
- Organization policies and quotas.
- Malware scanning and asset preview generation.
- Scheduled analysis and retention jobs.

## 1.3 Extensions — Could

- Repository chat over approved context.
- More advanced GDScript semantic analysis.
- Multi-provider AI abstraction.
- Pull-request-like review focused on scene/health changes.
- Self-hosted AI provider.

## 1.4 Explicit non-goals

- Custom Git Smart HTTP or SSH protocol implementation.
- Full GitHub clone: CI/CD Actions runner, Packages registry, Wiki and Marketplace.
- Web IDE or in-browser merge-conflict editor.
- Running, building or exporting untrusted Godot projects in the standard API/worker environment.
- Automatic AI code changes or automatic pushes.
- Automated developer productivity rankings or equating LOC/commit counts with employee performance.
- Claiming absolute security or zero vulnerability.

## 1.5 Constraints

- Initial worker deployment may be one host with logical workers.
- Production-ready status requires outbox/inbox, permission reconciliation, backups and observability.
- AI may be disabled per organization and cannot be required for deterministic reports.
- Asset Vault hydration requires a client integration because Git clone alone cannot retrieve protected objects.
