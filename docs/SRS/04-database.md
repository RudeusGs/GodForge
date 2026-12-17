# 4. Database Model

The executable M1 user/organization settings extension and safe version backfill are specified in [M1 physical settings design](04-database-m1-physical.md) and [typed settings contracts](05-api-contracts/settings.md). It uses typed columns, unique scope ownership, restricted foreign keys and independent positive concurrency versions; no policy JSON or credentials.

PostgreSQL is the durable source of GodForge business state. This document defines the target logical model; exact EF names may differ only with documented mapping. The implementation-ready M1 physical schema is defined in `04-database-m1-physical.md`.

## 4.1 Global rules

- UUID primary keys generated server-side.
- UTC timestamps: `created_at`, `updated_at`; soft-deletable rows include `deleted_at`.
- Tenant-owned rows carry `organization_id` and/or `project_id` where appropriate.
- Every project belongs to one organization. Every active project member must have an active organization membership in the same organization. `project_members.organization_id` is retained to support composite tenant foreign keys and safe query scope.
- Organization roles and project roles are separate. Organization administrative membership does not imply project-content membership.
- Foreign keys use restrictive deletion by default; explicit cascade only for safe dependent data.
- Sensitive credentials are encrypted or reference a secret vault; never stored in clear text.
- Large binaries/source payloads are not stored in PostgreSQL.
- JSONB is allowed for versioned provider/evidence payloads with documented schema and size limits, not as a substitute for core relational constraints.

## 4.2 Schemas and tables

### `identity`

| Table | Key fields and constraints | Important indexes/retention |
|---|---|---|
| `users` | email normalized unique, password hash, status, verified timestamp | normalized email unique; retain account/audit references after deactivation |
| `refresh_tokens` | user, token hash, family ID, expiry, revoked/replaced | token hash unique; expire/purge by policy |
| `user_sessions` | user, device metadata, last seen, revoked | user + active; short retention after revocation |
| `login_events` | user/email hash, outcome, IP hash, user agent | time/user; security retention |
| `security_events` | actor, subject, type, safe metadata | append-oriented |
| `user_settings` | user unique, preferences/version | user unique |

### `core`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `organizations` | slug unique, owner, status, plan/quota ref | slug unique, status |
| `organization_members` | organization + user unique, role, status | active membership by user/org |
| `organization_invites` | org, email, token hash unique, expiry | active email/org |
| `organization_settings` | organization unique, effective-policy version | organization unique |
| `projects` | organization, slug unique per org, name, visibility, status | org+slug unique, status, owner |
| `project_members` | project + user unique, role, removed_at | active project membership |
| `project_member_history` | project, user, role/action/actor | project+time |
| `project_invites` | optional later-milestone project invitation; M1 adds only active organization members directly | project+email active |
| `project_settings` | project unique, analysis/AI/asset policy refs | project unique |

### `repo`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `repositories` | project unique active, mode, provider, sanitized URL, provider ID, default branch, status | project unique active, provider ID |
| `repository_credentials` | repository, encrypted payload/vault ref, key version | repository active version |
| `repository_credential_versions` | credential, version, rotated/revoked | credential+version unique |
| `git_refs` | repository, ref name, commit SHA | repository+ref unique |
| `git_commits` | repository, SHA, parent JSON/ref, author, time, message summary | repository+SHA unique, time |
| `repository_snapshots` | repository, commit SHA, inventory hash, status | repository+SHA unique |
| `repository_files` | snapshot, normalized path, type, size, content hash | snapshot+path unique, hash |
| `file_versions` | repository, path, commit SHA, hash | repository+path+SHA unique |
| `repository_sync_runs` | repository, job, result, refs/size summary | repository+time |
| `webhook_events` | provider, event ID, repository, signature state, payload hash | provider+event ID unique; retention |
| `workspace_states` | repository, last job, cleanup state | repository unique |
| `protected_branches` | repository, pattern, policy version | repository+pattern unique |

### `metadata`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `metadata_runs` | repository/snapshot, parser version, input hash, status | unique analysis identity |
| `scenes` | run, normalized path, root metadata | run+path unique |
| `scene_nodes` | scene, stable path/ID, type, parent | scene+stable path unique |
| `scene_node_properties` | node, key, normalized value/type | node+key |
| `scene_connections` | scene, source, signal, target, method | scene/source/target |
| `scene_node_references` | node, target path/type | run+target path |
| `scripts` | run, path, class/extends, hash, metrics | run+path unique |
| `script_symbols` | script, name, kind, line range | script+name/kind |
| `resources` | run, path, type, hash | run+path unique |
| `assets` | run, path, media type, size, hash, dimensions/duration | run+path, hash |
| `dependencies` | run, source ID/path, target ID/path, edge type | run+source+target+type unique |
| `parser_diagnostics` | run, rule/code, severity, path, location, evidence | run+severity/path |
| `code_symbols` | snapshot, metadata run, stable symbol ID, file path, name, qualified name, parent symbol, scope path, kind, declared type, signature, declaration range, identifier range, module key | snapshot+stable ID unique; snapshot+file, snapshot+name, snapshot+qualified name, snapshot+kind, snapshot+module, snapshot+parent |
| `code_references` | snapshot, metadata run, reference ID, source file/symbol, target symbol/name/file, kind, resolution status, evidence JSON, candidate count, range, identifier range, module key | snapshot+reference ID unique; snapshot+source file, snapshot+target symbol, snapshot+source symbol, snapshot+kind, snapshot+status, snapshot+module, snapshot+target name |
| `code_modules` | snapshot, metadata run, module key, label, detection basis, file/scene/script/resource/asset/symbol/reference counts | snapshot+module key unique; snapshot+label |
| `code_module_edges` | snapshot, metadata run, source/target module key, relation kind, reference count, file edge count | snapshot+source+target+kind unique; snapshot+source, snapshot+target |

All four code-intelligence tables are **revision-bound**: every row carries both `snapshot_id` and `metadata_run_id`. A snapshot is immutable, so the code-intelligence model of a revision is reproducible and never mixes revisions. `code_symbols.stable_symbol_id` and `code_references.reference_id` are deterministic identities derived from the source content, so re-analyzing the same commit yields the same identifiers. The `code_module_edges` row is a *projection* of `code_references` — it stores the aggregated counts only, and the underlying file relationships are always re-derivable from `code_references`. The module edge aggregation is therefore reversible and never becomes a second source of truth.

### `analysis`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `validation_runs` | snapshot, validator version, profile, input hash, status | identity unique |
| `validation_findings` | run, rule, path, severity, evidence | run+rule/path |
| `analysis_runs` | snapshot, metadata run, rule/profile versions, mode full/incremental, status | deterministic identity unique |
| `health_reports` | analysis run unique, score/category scores, completeness | analysis run unique |
| `health_findings` | report, stable finding key, rule version, severity, path/location, evidence | report+finding key unique; severity/path |
| `health_rules` | stable rule key, category, default severity | rule key unique |
| `health_rule_versions` | rule, version, config/hash, active range | rule+version unique |
| `health_issue_suppressions` | project/rule/finding scope, reason, expiry, actor | active suppression lookup |
| `dependency_graph_snapshots` | metadata/analysis run, graph version, checksum | run unique |
| `dependency_graph_nodes` | snapshot, stable node key, type, label/ref | snapshot+key unique |
| `dependency_graph_edges` | snapshot, source, target, type | snapshot+source+target+type unique |
| `ai_analysis_runs` | deterministic analysis, provider/model/prompt/**`output_locale`** (nullable for legacy runs)/input hash, status, usage | `ix_ai_analysis_runs_cache` (includes `output_locale`), `ix_ai_analysis_runs_project_commit_locale` |
| `ai_findings` | AI run, category, summary, evidence refs, confidence | AI run/category |

### `storage`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `artifacts` | project, object key, type, checksum, size, status, retention | object key unique, project/type/time |
| `artifact_versions` | artifact, version, object key/checksum | artifact+version unique |
| `artifact_access_logs` | artifact, actor, outcome, time | artifact/time, actor/time |
| `asset_objects` | project, logical asset ID, owner, current version, status | project+ID unique |
| `asset_versions` | asset, version, object key, hash, media/size, quarantine | asset+version unique, hash |
| `asset_permissions` | asset/version optional, subject type/ID, permission, expiry | asset+subject unique active |
| `asset_manifests` | repository/snapshot or project manifest version, path, asset/version, checksum | manifest+path unique |
| `asset_download_audits` | asset/version, actor, result, time | asset/time, actor/time |
| `asset_licenses` | asset/version, SPDX/custom metadata | asset/version |
| `report_exports` | project, revisions, format, **`output_locale`**, **`include_ai_advisory`**, job, artifact, status | project+time, idempotency key |
| `scene_diffs` | base/head revisions, versions, artifact/summary | diff identity unique |

### `collab`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `finding_assignments` | finding identity/project, assignee, priority/due | active assignee/status |
| `finding_comments` | finding identity, author, body, edited | finding+time |
| `finding_status_history` | finding identity, from/to, actor, revision ref | finding+time |
| `finding_occurrences` | immutable revision observation (`analysis_run_id + stable_finding_key` unique, `commit_sha`, `branch_name`, rule/evidence) | project+key, snapshot+key |
| `branch_finding_states` | branch-scoped remediation (`project_id + branch_name + stable_finding_key` unique, status, first/last/verified commit, version) | project+branch+status |
| `review_threads` | unified contextual threads (`context_type`, `branch_name`, `commit_sha`, `file_path`, line/column range, `diff_side`, `context_fingerprint`, `pull_request_id`, `anchor_status`, `version`) | project+context, repo+commit+path, pr_id |
| `review_thread_comments` | threaded replies (`parent_comment_id`, edit count/metadata, tombstone `is_deleted`, mentions JSON, `version`) | thread+time |
| `review_comment_edit_history` | append-only edit audit trail (`comment_id`, `previous_content`, `edited_by`, `edited_at`) | comment+time |
| `review_anchor_mappings` | deterministic mapped anchors per target commit (`thread_id + target_commit_sha` unique, mapped path/lines, status) | thread+target_commit |
| `notifications` | recipient, type, project, read/status, dedupe key | recipient+unread, dedupe unique |
| `notification_preferences` | user unique, channels/types | user unique |
| `activities` | project, actor, action, target, status, correlation | project+time, actor+time |

### `delivery`

| Table | Key fields and constraints | Important indexes |
|---|---|---|
| `project_delivery_policies` | project unique, review/acceptance/auto-analyze policy, timezone, estimation unit, key prefix, `version` | project unique |
| `project_member_delegations` | explicit audited owner delegations (`project_id`, `user_id`, `permission_key`, active/revoked) | project+user+permission |
| `pull_requests` | real Forgejo PR projections (`repository_id + provider_pr_number` unique, branches, head/base/merge SHAs, sync state, `version`) | project+state, repo+pr_number |
| `pull_request_reviewers` | assigned active reviewers (`pull_request_id + user_id` unique, status incl. `needs_reassignment`) | pr_id, user_id+status |
| `pull_request_reviews` | review decisions bound to exact `reviewed_head_sha`, `is_stale`, `invalidated_by_commit_sha` | pr_id+created_at |
| `project_plans` | project unique plan objectives, dates, timezone, phases, criteria, current & baseline version numbers, `version` | project unique |
| `project_plan_versions` | immutable versioned plan & baseline snapshots (`project_plan_id + version_number` unique, change reason, actor) | plan+version |
| `milestones` | delivery objectives, dates, owner, status, criteria, acceptance/cancel metadata, `version` | project+status+target_date |
| `milestone_acceptance_records` | immutable milestone acceptance/reopen/cancel audit trail | milestone+time |
| `sprints` | optional planning groupings linked to project/milestone, dates, capacity, `version` | project+status |
| `project_work_item_sequences` | concurrency-safe project-local work item key generator (`project_id` PK, `prefix`, `next_number`) | project PK |
| `work_items` | project-scoped items (`project_id + key` unique, type, status, workflow mode, priority, assignee/reviewer/acceptance owner, effort, milestone/sprint/parent, `is_blocked`, `needs_reassignment`, `version`) | project+status, project+assignee, project+milestone |
| `work_item_collaborators` | additional collaborators/watchers (`work_item_id + user_id` unique) | work_item_id, user_id |
| `work_item_effort_logs` | optional actual effort records per work item & actor | work_item_id+date |
| `work_item_checklist_items` | ordered acceptance checklist entries | work_item_id+sort_order |
| `work_item_dependencies` | typed links (`blocks`, `relates_to`, `duplicates`; unique triple, cycle-checked in Application) | source, target |
| `work_item_status_history` | append-only workflow state transitions with actor & reason | work_item_id+time |
| `work_item_git_links` | manual/auto links to branches, commits, PRs with `link_method` & provenance | work_item_id, repo+commit, pr_id |
| `work_item_finding_links` | many-to-many finding <-> work item remediation links (`work_item_id + stable_finding_key` unique) | work_item_id, project+finding_key |
| `work_item_attachments` | authorized project/Vault deliverable attachments | work_item_id |
| `work_item_acceptances` | immutable acceptance/rejection/reopen evidence records | work_item_id+time |
| `work_item_saved_filters` | personal or shared project work item filter views | project+owner |
| `project_progress_snapshots` | daily timezone-anchored progress & scope snapshots (`project_id + snapshot_date` unique) | project+snapshot_date |
| `project_member_capacities` | optional manager-configured team member effort capacity (`project_id + user_id` unique) | project+user |

### `ops`, `audit`, `governance`, `search`

- `ops.jobs`, `job_attempts`, `job_events`, `job_cancellations`, `job_leases`, `job_dependencies`, `outbox_messages`, `inbox_messages`, `dead_letter_messages`.
- `audit.audit_logs`, `audit.audit_log_hashes`, `audit.security_audit_events`, `audit.data_access_logs`.
- `governance.retention_policies`, `retention_runs`, `retention_run_items`, `purge_requests`, `legal_holds`, `archive_records`.
- `search.search_documents`, `search_index_runs`, `saved_searches`.

## 4.3 Query/index requirements

- All project-scoped high-volume tables index `project_id` plus primary filter/time.
- Commit feeds index `(repository_id, committed_at desc, sha)`.
- Job feeds index `(project_id, status, created_at desc)` and `(status, heartbeat_at)`.
- Findings index report, severity, category, path and stable key.
- Avoid unbounded text search without dedicated index/read model.

## 4.4 Migration rules

- Forward migrations only; never delete applied production migrations.
- Migration includes constraints/indexes and data backfill strategy.
- Destructive change requires backup, compatibility window and ADR when architectural.
- Fresh database and upgrade-from-prior-release are both tested.
- Production migrations run as a controlled release step. API replicas do not independently auto-migrate on startup.

## 4.5 M1 implementation gate

Before M1 code or migrations are written, use `04-database-m1-physical.md` as the authoritative column/constraint/index design for identity, organization, project, membership, invitation, audit and outbox tables. Any deviation requires the physical document and traceability matrix to be updated first.

## 4.6 M2 hosted repository additions

`AddHostedRepositoryLifecycle` adds nullable `hosted_name` (60 characters),
`provision_identity` (32-character random ownership marker), `access_requested_at`,
`access_reconciled_at` and `access_error_code` (100 characters) to
`repo.repositories`. Pending hosted rows retain empty remote/clone URL and null
provider ID. Existing linked/M1 rows require no backfill. Provider + hosted ID
has a unique partial index for non-null IDs.

`repo.forgejo_identities` contains UUID PK, user FK with restricted delete,
unique user_id, unique positive provider_user_id, verified login (100 characters)
and verified_at. It stores no token. Application verifies ownership before insert.
This schema assumes one configured Forgejo instance; switching instances requires
an explicit migration and identity/repository rebinding plan.

Existing `ops.jobs`, `ops.outbox_messages`, `repo.webhook_events`, `repo.git_refs`
and `repo.git_commits` supply durable operations and deduplication. Webhook payload
retention contains only sanitized reference/SHA metadata, not raw source or
credentials. Unique delivery and repository/commit/ref indexes are reused.
Reconciliation jobs and outbox rows are staged by the existing unit of work in
the same SaveChanges transaction as membership/lifecycle mutations. No startup
production migration was added.

`HardenM2ProviderOperations` adds non-negative access generation projections,
managed webhook ID and confirmation timestamp. `FenceRepositorySynchronization`
adds the sync generation. Generation columns default to zero for existing rows
and are EF concurrency tokens. Existing job `claim_token`, heartbeat and attempt
columns provide lease fencing; no second job table is introduced. Provider I/O
runs between claim and completion transactions. Existing M1 migrations remain
unchanged; fresh and prior-M1 upgrade tests include model snapshot consistency.

## 4.7 Collaborative Delivery & Governance Hardening additions

`20261204044126_AddCollaborativeDeliveryPlatform` adds 28 delivery, review, planning, milestone, sprint, workload, delegation, and branch-aware finding tables (`delivery.*`, `collab.branch_finding_states`, `collab.finding_occurrences`, `collab.review_comment_edit_histories`, `collab.review_anchor_mappings`) and extends existing `review_threads`, `review_thread_comments`, and `notifications` forward-only without destroying historical data.

`20261204072438_HardenCollaborativeDeliveryGovernance` adds 5 strictly additive columns and 1 unique filtered index with zero destructive operations:

- `delivery.work_items.is_in_approved_plan` (`boolean`, default `true`) — separates official approved plan scope from unapproved developer backlog.
- `delivery.work_item_git_links.is_delivery_evidence` (`boolean`, default `true`) — distinguishes required delivery evidence from informational links.
- `delivery.work_item_acceptances.idempotency_key` (`varchar(128)`, nullable) + unique filtered index `ux_work_item_acceptances_idempotency` on `(project_id, work_item_id, action, idempotency_key) WHERE idempotency_key IS NOT NULL` — prevents duplicate acceptance records on retried or concurrent requests.
- `delivery.project_delivery_policies.allow_single_member_self_acceptance` (`boolean`, default `false`) — explicit audited opt-in for single-member solo projects.
- `collab.branch_finding_states.last_evaluated_at` (`timestamptz`, nullable) — enforces monotonic revision ordering so older completed analysis runs never overwrite newer branch-head finding states.
