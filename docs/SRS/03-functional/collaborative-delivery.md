# Collaborative Development, Git-Native Code Review & Project Delivery

## Purpose

Transform GodForge into an integrated enterprise collaborative Godot development platform connecting Project Plans, Milestones, Work Items, Branches, Commits, Pull Requests, Inline Code Review, Branch-Aware Static Analysis, and Acceptance Workflows.

## Scope Classification

- **Core (Must)**: All requirements `FR-29` through `FR-35`.
- **Target vs Current**: Synchronized in [Implementation Status](../../IMPLEMENTATION_STATUS.md) after verification.

## Actors

`ProjectOwner`, `Maintainer`, `Developer`, `Reviewer`, `Viewer`, `Forgejo` (webhook/provider), and `Worker` (sync/analysis/reminder jobs).

## Requirements

| ID | Requirement | Priority |
|---|---|---|
| FR-29.1 | Branch-aware development metadata (head SHA, default, protected, sync, latest analyzed commit, freshness, ahead/behind) and real Forgejo branch creation | Must |
| FR-29.2 | Unified contextual discussions across Branch, Commit, File, Source Range, Pull Request, Finding, and Work Item with replies, mentions, resolve/reopen, edit audit history, tombstone moderation, permalinks, pagination | Must |
| FR-29.3 | Inline source review with server-validated anchors (commit SHA, canonical path, line/column range, diff side, context fingerprint) | Must |
| FR-29.4 | Deterministic comment anchor evolution across commits (`current`, `mapped`, `outdated`, `ambiguous`, `original_unavailable`) preserving immutable original anchors | Must |
| FR-30.1 | Real Forgejo pull request integration (create, draft, list, detail, files, unified/split diff, commits, reviewers, merge readiness, real merge, webhook sync & reconciliation) with truthful read-only fallback for external linked repositories | Must |
| FR-30.2 | Code review workflow (`comment`, `approve`, `request_changes`) bound to exact reviewed head SHA with stale approval invalidation and configurable project review policy | Must |
| FR-30.3 | Pull request static analysis comparison (new/resolved findings, changed dependencies, new cycles, added/removed resources, symbol changes, quality gates) operating with AI disabled | Must |
| FR-31.1 | Branch-aware static findings separating immutable revision `FindingOccurrence` from per-branch `BranchFindingState` (`open`, `in_progress`, `absent`, `verified_fixed`, `suppressed`, `ignored`, `false_positive`, `not_evaluated`, `reopened`) | Must |
| FR-31.2 | Finding remediation workflow (convert to work item without duplicates, link multiple findings to a work item, link branch/commit/PR, exact-revision reanalysis, verification) | Must |
| FR-32.1 | First-class Work Items (`epic`, `feature`, `task`, `bug`, `improvement`, `refactoring`, `asset`, `documentation`) with project-local keys (`{PREFIX}-{NNN}`), checklists, effort logs, attachments, saved filters, and optimistic concurrency | Must |
| FR-32.2 | Work item relationships (`parent/child`, `blocks`, `relates_to`, `duplicates`) with cycle prevention and automatic dependent readiness recalculation | Must |
| FR-32.3 | Explicit server-validated work item state machine (`backlog -> ready -> in_progress -> in_review -> changes_requested -> awaiting_acceptance -> done`, `cancelled`, authorized reopen) plus lightweight non-code workflow | Must |
| FR-32.4 | Manual and automatic Git-to-Task linking (validated project-local keys in branches, commits, PRs) with provenance, idempotent webhook handling, and no gate bypass on closing keywords | Must |
| FR-32.5 | Contextual Task Development Panel (branches + create branch from task, commits, PRs, changed files, findings, discussions, analysis, acceptance evidence) | Must |
| FR-33.1 | Project Plan management with versioned snapshots, approved baseline comparison, and auditable change reasons | Must |
| FR-33.2 | Milestone management with delivery criteria, acceptance history, cancellation preserving history, and optional Sprints | Must |
| FR-33.3 | Explainable Project Progress calculation (`AcceptedPlannedEffort / TotalCurrentPlannedEffort * 100`), parent/child deduplication, `not_planned` handling, schedule variance, scope growth, and timezone-anchored historical snapshots | Must |
| FR-33.4 | Configurable Acceptance Workflow for code and non-code deliverables preserving original acceptance records on reopen | Must |
| FR-34.1 | Extended Project Owner Dashboard separating delivery progress from technical quality, Kanban/Table/My Work UI, Roadmap/Gantt Timeline UI, and Manager Team Workload view | Must |
| FR-35.1 | Granular RBAC permissions, auditable delegations, membership revocation work/review reassignment flagging, and durable deadline/overdue reminder notifications respecting preferences | Must |

## Acceptance Criteria

- `AC-FR-29-01`: Creating an inline source review thread rejects out-of-range lines or unverified file paths; anchor evolution maps shifted/renamed lines cleanly without mutating the original anchor.
- `AC-FR-30-01`: Merging a PR fails with explicit blocker reasons when review approvals are stale (head SHA changed), self-approved under policy, discussions remain unresolved, or blocking quality gates fail; successful merge executes via Forgejo API.
- `AC-FR-31-01`: Fixing a finding on a feature branch updates `BranchFindingState` for that branch to `verified_fixed` without marking `main` fixed until `main` is analyzed.
- `AC-FR-32-01`: Work item keys are unique per project; cyclic parent-child or blocking dependencies are rejected; resolving a blocker updates dependent `IsBlocked` state automatically.
- `AC-FR-32-02`: Commits/PRs referencing `GF-024` auto-link only within the matching project/repository and never auto-transition a work item to `Done`.
- `AC-FR-33-01`: Progress calculation excludes duplicate parent/child effort weights, returns `not_planned` when no planned scope exists, and records historical snapshots in project timezone without fabricating prior dates.
- `AC-FR-35-01`: Removing a project or organization member immediately revokes access, marks unfinished assigned work as `NeedsReassignment`, flags pending review requests, and notifies managers while preserving historical records.
- `AC-FR-35-02`: Cross-tenant requests against any delivery, PR, thread, plan, milestone, or work item endpoint return masked `404`.

## FR-36 — Intelligent Project Management, CPM & Actionable Notification Center

- `FR-36.1` **Canonical Deep-Link & Deadline Policy:** All notifications, `My Work`, and Worker deadline reminders use a unified `CanonicalDeadlinePolicy` bound to each project's configured IANA timezone (`DueSoonWindowDays`) and typed allowlisted deep-link targets (`work_item`, `pull_request`, `finding`, `discussion`, `milestone`, `analysis_run`, `job`, `commit`, `branch`, `file`).
- `FR-36.2` **Actionable Notification Center & Obligation Separation:** `/notifications` separates live `Action Required` obligations (recomputed from live work item, review, and acceptance state) from notification read/unread/archive status so marking notifications read never dismisses active delivery obligations. All notification payloads are structured and localized (EN/VI), deduplicated atomically, delivered post-commit via SignalR, and immediately isolated upon project membership revocation.
- `FR-36.3` **Explainable Deterministic Assignment & Reviewer Recommendations:** Zero-AI weighted scoring (`Capacity 40% / Skills 25% / Module Familiarity 20% / Availability 15%`) restricted to eligible active project members, neutral on missing data, never ranking by LOC or raw commit counts, never auto-assigning without explicit authorized confirmation.
- `FR-36.4` **Work Item Dependency Graph, CPM & What-If Preview:** O(V + E) topological sort + forward/backward pass strictly over `Blocks` dependencies with explicit `EstimatedDurationDays` (never story points), cycle detection, multi-critical-path support, parent/subtask deduplication, and read-only What-If delay impact simulation against milestone target dates.
- `FR-36.5` **Prioritized Project Command Center & Time-Windowed Workload:** Surfacing 8 prioritized actionable project risks, Official Accepted Progress separated cleanly from Execution Activity Breakdown and Technical Health Score, and time-windowed Team Capacity Planning with optimistic concurrency.
