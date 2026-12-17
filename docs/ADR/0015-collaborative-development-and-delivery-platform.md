# ADR 0015: Collaborative Development, Git-Native Code Review & Project Delivery Platform

- Status: Accepted
- Date: 2026-12-04

## Context

GodForge initially scoped collaboration to lightweight finding assignment and comments while excluding work items, project planning, pull requests, and inline code review. Enterprise Godot game-development teams need an integrated delivery loop connecting project plans, milestones, work items, branches, commits, pull requests, inline code review, branch-aware static analysis, and explicit acceptance gates without creating disconnected tools or compromising Git/PostgreSQL source-of-truth boundaries.

## Decision

1. **Canonical Domain Separation**:
   - **Finding**: deterministic observation produced by static analysis (immutable `FindingOccurrence` per revision + branch-scoped `BranchFindingState`, preserving legacy `FindingState` history).
   - **Work Item**: actionable project responsibility (code or non-code: Epic, Feature, Task, Bug, Improvement, Refactoring, Asset, Documentation) with project-local human-readable key (`{PREFIX}-{NNN}`). Distinct from infrastructure `ops.jobs`.
   - **Review Thread**: single unified contextual discussion model (`collab.review_threads` + `collab.review_thread_comments`) supporting Branch, Commit, File, Source Range, Pull Request, Finding, and Work Item contexts.
   - **Pull Request**: real Forgejo pull request projected in `delivery.pull_requests`, synchronized via authenticated webhooks and explicit reconciliation. Merges execute exclusively against Forgejo; GodForge never fakes a merge in PostgreSQL.
   - **Project Plan & Milestone**: owner-managed delivery objectives with versioned baseline snapshots (`delivery.project_plan_versions`) and milestone acceptance history.

2. **Source-of-Truth & Provider Consistency**:
   - PostgreSQL owns all GodForge business state (plans, baselines, milestones, work items, dependencies, acceptance records, review threads/anchors, branch finding states, delivery policies, progress snapshots).
   - Forgejo owns hosted Git objects, refs, pull requests, and actual merges. No distributed transaction is simulated between PostgreSQL and Forgejo; sync states (`synced`, `pending`, `failed`, `reconciliation_required`) are tracked explicitly.
   - External linked repositories without provider write support expose truthful read-only capabilities and never advertise unavailable branch creation or merge buttons.

3. **Immutable Revision Identity & Anchor Evolution**:
   - All source anchors reference immutable 40-char commit SHAs and server-validated canonical file paths and line bounds.
   - Original anchors on `ReviewThread` are immutable. Deterministic Git diff mapping stores target mappings separately in `collab.review_anchor_mappings` with explicit states (`current`, `mapped`, `outdated`, `ambiguous`, `original_unavailable`).

4. **Explainable Progress Calculation**:
   - Official progress = `AcceptedPlannedEffort / TotalCurrentPlannedEffort * 100` using owner-configured estimation units (or documented task-count fallback).
   - Parent and child work items representing the same scope are never double-counted.
   - Projects with zero measurable planned scope report `not_planned` rather than fabricated percentages.
   - Delivery progress is strictly separated from technical quality (health score) and commit/LOC volume.

5. **Branch-Aware Findings & Review Policies**:
   - Fixing a finding on a feature branch marks `BranchFindingState` for that branch only (`verified_fixed`), never marking `main` resolved until `main` is analyzed under compatible rules.
   - Review approvals bind to the exact `ReviewedHeadSha` and invalidate automatically on head push when policy requires it.
   - Closing keywords in commits/PRs link provenance but never bypass required review, analysis, or acceptance gates.

6. **Authorization & Membership Revocation**:
   - Explicit granular permissions extend `ProjectOwner`, `Maintainer`, `Developer`, `Reviewer`, and `Viewer`, plus auditable `ProjectMemberDelegation` grants.
   - Removing or suspending a member immediately revokes access, flags unfinished assigned work (`NeedsReassignment`), marks pending review requests (`needs_reassignment`), notifies managers, and preserves all historical attribution.

## Consequences

- Forward-only EF Core migration extends `collab.review_threads` and `collab.review_thread_comments` and introduces normalized `delivery.*` and `collab.*` tables without discarding existing rows.
- All core work management, planning, code review, and static quality gates operate cleanly with AI providers disabled.
