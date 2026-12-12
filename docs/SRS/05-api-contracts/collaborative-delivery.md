# Collaborative Delivery, Code Review & Work Management API Contracts

All routes are mounted under `/api/v1` and use standard `{ "data": ..., "meta": { "correlationId": ... } }` envelopes. Cross-tenant access returns masked `404`.

## 1. Branch-Aware Development & Diffs

- `GET /api/v1/projects/{projectId}/repository/branches` — enhanced branch metadata (`headSha`, `isDefault`, `isProtected`, `lastSyncedAt`, `latestAnalyzedCommitSha`, `analysisFreshness`, `aheadBy`, `behindBy`, `openPullRequestCount`, `unresolvedThreadCount`). Permission: `repositories.read`.
- `POST /api/v1/projects/{projectId}/repository/branches` — create real hosted Forgejo branch (`{ name, baseRevision }`). Permission: `branches.create`. Returns `409 HOSTED_WRITE_UNSUPPORTED` on external linked repositories.
- `GET /api/v1/projects/{projectId}/repository/diff?baseSha=&headSha=` — bounded parsed unified diff (`files`, `hunks`, rename detection). Permission: `revisions.read`.

## 2. Unified Discussions & Inline Source Review

- `GET /api/v1/projects/{projectId}/discussions` — filter by `contextType`, `branch`, `commitSha`, `filePath`, `pullRequestId`, `findingKey`, `workItemId`, `status`, `page`, `pageSize`. Permission: `discussions.read`.
- `GET /api/v1/projects/{projectId}/discussions/{threadId}` — thread detail with comments, edit histories, and latest anchor mappings. Permission: `discussions.read`.
- `POST /api/v1/projects/{projectId}/discussions` — create thread (server validates source anchors against real blob content at `commitSha`). Permission: `discussions.create`.
- `POST /api/v1/projects/{projectId}/discussions/{threadId}/comments` — add threaded reply (`content`, `parentCommentId?`). Permission: `discussions.create`.
- `PATCH /api/v1/projects/{projectId}/discussions/{threadId}/comments/{commentId}` — edit own comment (records `ReviewCommentEditHistory`). Permission: `discussions.create` (author) or `discussions.moderate`.
- `DELETE /api/v1/projects/{projectId}/discussions/{threadId}/comments/{commentId}` — tombstone delete (`reason?`). Permission: author or `discussions.moderate`.
- `POST /api/v1/projects/{projectId}/discussions/{threadId}/resolve` / `.../reopen` — resolve or reopen thread. Permission: `discussions.create` / `discussions.moderate`.
- `POST /api/v1/projects/{projectId}/discussions/{threadId}/evaluate-anchor` — map original anchor onto `targetCommitSha` deterministically. Permission: `discussions.read`.

## 3. Pull Requests & Code Review

- `GET /api/v1/projects/{projectId}/pull-requests` — list PR projections (`state`, `branch`, `authorId`, `page`, `pageSize`). Permission: `pullRequests.read`.
- `POST /api/v1/projects/{projectId}/pull-requests/sync` — reconcile PR projections from Forgejo. Permission: `repositories.sync`.
- `POST /api/v1/projects/{projectId}/pull-requests` — create real Forgejo PR (`title`, `description`, `sourceBranch`, `targetBranch`, `isDraft`, `reviewerUserIds`, `workItemKeys`, `findingKeys`). Permission: `pullRequests.create`.
- `GET /api/v1/projects/{projectId}/pull-requests/{pullRequestId}` — full PR detail (projection, reviewers, reviews with staleness, files, diff, commits, linked work items/findings, static analysis comparison & quality gate status, merge readiness & blocker reasons). Permission: `pullRequests.read`.
- `POST /api/v1/projects/{projectId}/pull-requests/{pullRequestId}/reviewers` — assign active eligible reviewers. Permission: `workItems.selectReviewer`.
- `POST /api/v1/projects/{projectId}/pull-requests/{pullRequestId}/reviews` — submit `comment`, `approve`, or `request_changes` bound to current `headCommitSha`. Permission: `reviews.create` (and `reviews.approve` for `approve`).
- `POST /api/v1/projects/{projectId}/pull-requests/{pullRequestId}/merge` — reconcile live Forgejo state, verify all merge gates (including active eligible approving reviewers and conservative handling of unknown mergeability), and execute conditional Forgejo merge pinned to `expectedHeadCommitSha` (`head_commit_id`). Returns `409 PULL_REQUEST_HEAD_MISMATCH` and invalidates stale approvals if head moved concurrently. Permission: `pullRequests.merge`.

## 4. Branch-Aware Findings & Remediation

- `GET /api/v1/projects/{projectId}/findings` — extended with `branch` filter returning branch-scoped `BranchFindingState` alongside `FindingState` and linked work items. Permission: `analysis.read`.
- `GET /api/v1/projects/{projectId}/findings/{findingKey}/branches` — per-branch finding remediation states and immutable occurrence history. Permission: `analysis.read`.
- `POST /api/v1/projects/{projectId}/findings/{findingKey}/convert-to-work-item` — create remediation work item (prevents duplicates per finding/branch scope). Permission: `workItems.create`.
- `POST /api/v1/projects/{projectId}/findings/{findingKey}/link-work-item` — link finding to existing work item. Permission: `workItems.update`.
- `POST /api/v1/projects/{projectId}/findings/{findingKey}/reanalyze` — enqueue exact-revision reanalysis job (`202 Accepted`). Permission: `analysis.trigger`.

## 5. Work Items, Dependencies, Git Links & Acceptance

- `GET /api/v1/projects/{projectId}/work-items` — filter by `status`, `type`, `priority`, `assigneeId`, `milestoneId`, `sprintId`, `blocked`, `needsReassignment`, `search`, `sort`, `page`, `pageSize`. Permission: `workItems.read`.
- `POST /api/v1/projects/{projectId}/work-items` — create work item with atomic `{PREFIX}-{NNN}` key. Permission: `workItems.create`.
- `GET /api/v1/projects/{projectId}/work-items/{key}` — full detail (work item, collaborators, checklist, dependencies, subtasks, effort logs, attachments, status history, git links, finding links, acceptance records). Permission: `workItems.read`.
- `PATCH /api/v1/projects/{projectId}/work-items/{key}` — optimistic-concurrency update with strict field-level authorization (`workItems.update` for execution fields; `workItems.assign`, `workItems.selectReviewer`, `workItems.selectAcceptanceOwner`, `workItems.manageEstimates`, `workItems.managePlanScope`, `workItems.manageGovernance` for governance/planning fields; `changeReason` required after baseline).
- `POST /api/v1/projects/{projectId}/work-items/{key}/transition` — validated state transition (`toStatus`, `reason?`, `expectedVersion`). Direct transitions to `done` are always rejected (`409 WORK_ITEM_ACCEPTANCE_REQUIRED`). Permission: `workItems.transition` (`workItems.cancel` for `cancelled`).
- `POST/DELETE /api/v1/projects/{projectId}/work-items/{key}/dependencies` — manage `blocks`/`relates_to`/`duplicates` with cycle validation. Permission: `workItems.update`.
- `POST/PATCH/DELETE /api/v1/projects/{projectId}/work-items/{key}/checklist` — manage checklist items. Permission: `workItems.update`.
- `POST /api/v1/projects/{projectId}/work-items/{key}/effort` — record actual effort. Permission: `workItems.update`.
- `POST/DELETE /api/v1/projects/{projectId}/work-items/{key}/git-links` — validated branch/commit/PR links with `isDeliveryEvidence` flag (rejects foreign-project PRs and nonexistent refs/commits). Permission: `workItems.update`.
- `GET /api/v1/projects/{projectId}/work-items/{key}/development` — contextual development panel projection. Permission: `workItems.read`.
- `POST /api/v1/projects/{projectId}/work-items/{key}/branches` — create real Forgejo branch linked to task (`baseBranch`, `branchName?`). Permission: `branches.create`.
- `POST /api/v1/projects/{projectId}/work-items/{key}/accept` / `.../reject` / `.../reopen` — canonical acceptance workflow supporting `expectedVersion` and `idempotencyKey`, enforcing coherent per-PR delivery chains, branch-aware target-branch findings, non-self-acceptance, and audited acceptance history. Permission: `workItems.accept` (or eligible assigned `acceptanceOwnerUserId`).
- `GET/POST/DELETE /api/v1/projects/{projectId}/work-items/saved-filters` — personal/shared saved filters. Permission: `workItems.read` / `workItems.create`.

## 6. Project Plans, Milestones, Sprints, Progress, Workload & Policy

- `GET/PUT /api/v1/projects/{projectId}/plan` — read or update project plan (requires `changeReason` when scope/dates change). Permission: `plans.read` / `plans.manage`.
- `POST /api/v1/projects/{projectId}/plan/baseline` — capture approved baseline snapshot. Permission: `plans.manage`.
- `GET /api/v1/projects/{projectId}/plan/versions` — list plan version & baseline history. Permission: `plans.read`.
- `GET/POST /api/v1/projects/{projectId}/milestones`, `PATCH /milestones/{id}`, `POST /milestones/{id}/accept|cancel|reopen`. Permission: `plans.read` / `milestones.manage` / `workItems.accept`.
- `GET/POST/PATCH /api/v1/projects/{projectId}/sprints`. Permission: `plans.read` / `milestones.manage`.
- `GET /api/v1/projects/{projectId}/progress` — explainable current progress breakdown (`not_planned` when no planned scope). Permission: `progress.read`.
- `GET /api/v1/projects/{projectId}/progress/history` & `POST /progress/snapshot` — historical progress snapshots for burnup/burndown charts. Permission: `progress.read` / `plans.manage`.
- `GET /api/v1/projects/{projectId}/workload` & `PUT /workload/capacity/{userId}` — manager team workload & capacity. Permission: `workload.read` / `plans.manage`.
- `GET /api/v1/my-work` & `GET /api/v1/projects/{projectId}/my-work` — personal work, due soon, overdue, blocked, requested reviews, mentions.
- `GET/PUT /api/v1/projects/{projectId}/delivery-policy` — review, acceptance, auto-analysis, timezone, key prefix, estimation policy. Permission: `projects.read` / `settings.update`.
- `GET/POST/DELETE /api/v1/projects/{projectId}/delegations` — auditable owner delegations. Permission: `projectMembers.read` / `projectMembers.updateRole` (`ProjectOwner`).
- `GET /api/v1/notifications` (`category`, `projectId`, `unreadOnly`, `includeArchived`, `page`, `pageSize`), `GET /api/v1/notifications/unread-count`, `GET /api/v1/notifications/action-required`, `POST /api/v1/notifications/{id}/read|unread|archive`, `POST /api/v1/notifications/read-all`, and `GET/PUT /api/v1/notifications/preferences` (legacy alias `/api/v1/users/me/notification-preferences`).
- `GET /api/v1/projects/{projectId}/work-items/dependency-graph` (O(V + E) DAG & CPM) and `POST /api/v1/projects/{projectId}/planning/schedule-impact-preview` (read-only What-If delay simulation).
- `GET /api/v1/projects/{projectId}/work-items/{key}/recommendations` (explainable zero-AI assignee & reviewer recommendations) and `POST /api/v1/projects/{projectId}/work-items/bulk-assign` (per-item optimistic concurrency).
- `GET /api/v1/projects/{projectId}/risks` (8 prioritized actionable project risks) and `GET /api/v1/projects/{projectId}/workload` (`windowMode`, `targetId`, `startDate`, `endDate`).
