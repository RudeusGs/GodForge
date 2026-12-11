# RBAC Matrix

Settings scope extension: authenticated active users read/write only their own `/users/me/settings`. Active OrganizationOwner/Admin may GET/PUT organization capability policy through `organizations.update`; OrganizationMember cannot. Project settings retain `projects.read`/`settings.update` and active membership intersection. Organization administration does not grant project settings access. Effective capability ceilings never grant a missing role permission. [Typed contracts](SRS/05-api-contracts/settings.md).

## 1. Role scopes

### Platform role

- **SystemAdmin**: platform operations and audited break-glass support. It is not a normal organization or project role.

### Organization roles

- **OrganizationOwner**: organization lifecycle, ownership, administrators, policy, quota and organization-wide administration.
- **OrganizationAdmin**: organization members, invitations, projects and allowed organization policies.
- **OrganizationMember**: active tenant membership without organization-administration authority.

### Project roles

- **ProjectOwner**: full project authority except organization-only actions.
- **Maintainer**: repository, analysis, member and operational management within the project.
- **Developer**: push/sync, trigger analysis and normal collaboration.
- **Reviewer**: read analysis and collaborate on findings without repository mutation.
- **Viewer**: read-only project access.

## 2. Membership invariants

1. Every project belongs to exactly one organization.
2. Every active project member must be an active member of that same organization.
3. A project role never survives suspension or removal of its organization membership.
4. Organization membership removal/suspension revokes affected project memberships in the same business transaction. External Forgejo permission reconciliation is an open M2 requirement and will be integrated via durable outbox events.
5. OrganizationOwner/OrganizationAdmin can administer organization and project metadata, but they do not automatically read repository source, protected assets or analysis content unless they also hold a project role.
6. ProjectOwner/Maintainer may add only active organization members to a project in M1. External users must first join the organization through an organization invitation.
7. At least one active OrganizationOwner and one active ProjectOwner must remain. Ownership transfer is atomic.
8. Worker and webhook identities never inherit user roles; they operate through narrowly scoped service permissions and durable project context.

## 3. Effective permission

```text
EffectivePermission =
  PlatformMinimum
  INTERSECT OrganizationPolicy
  INTERSECT ProjectRolePermission
  INTERSECT ResourcePolicy
```

A higher-level policy may reduce permissions. It must not silently increase a project role's permissions. Asset visibility and explicit grants are evaluated after project permission.

## 4. Organization permissions

| Permission | Org Owner | Org Admin | Org Member |
|---|:---:|:---:|:---:|
| `organizations.read` | ✓ | ✓ | ✓ |
| `organizations.update` | ✓ | ✓ |  |
| `organizations.delete` | ✓ |  |  |
| `organizations.transferOwnership` | ✓ |  |  |
| `organizationMembers.read` | ✓ | ✓ | ✓ |
| `organizationMembers.invite` | ✓ | ✓ |  |
| `organizationMembers.updateRole` | ✓ | limited |  |
| `organizationMembers.remove` | ✓ | limited |  |
| `organizationAdmins.manage` | ✓ |  |  |
| `organizationProjects.listMetadata` | ✓ | ✓ | assigned only |
| `organizationProjects.create` | ✓ | ✓ |  |
| `organizationProjects.archiveAny` | ✓ | ✓ |  |
| `organizationPolicies.read` | ✓ | ✓ | effective only |
| `organizationPolicies.manage` | ✓ | ✓ |  |
| `organizationAudit.read` | ✓ | ✓ |  |

`limited` means an OrganizationAdmin cannot promote to Owner, demote/remove an Owner or bypass last-owner rules.

## 5. Project permissions

| Permission | Owner | Maintainer | Developer | Reviewer | Viewer |
|---|:---:|:---:|:---:|:---:|:---:|
| `projects.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `projects.update` | ✓ | ✓ |  |  |  |
| `projects.archive` | ✓ | ✓ |  |  |  |
| `projects.restore` | ✓ | ✓ |  |  |  |
| `projects.delete` | ✓ |  |  |  |  |
| `projectMembers.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `projectMembers.add` | ✓ | ✓ |  |  |  |
| `projectMembers.updateRole` | ✓ | limited |  |  |  |
| `projectMembers.remove` | ✓ | limited |  |  |  |
| `projectMembers.transferOwnership` | ✓ |  |  |  |  |
| `repositories.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `repositories.manage` | ✓ | ✓ |  |  |  |
| `repositories.push` | ✓ | ✓ | ✓ |  |  |
| `repositories.sync` | ✓ | ✓ | ✓ |  |  |
| `branches.protect` | ✓ | ✓ |  |  |  |
| `revisions.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `analysis.trigger` | ✓ | ✓ | ✓ |  |  |
| `analysis.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `analysis.configure` | ✓ | ✓ |  |  |  |
| `findings.comment` | ✓ | ✓ | ✓ | ✓ |  |
| `findings.assign` | ✓ | ✓ | ✓ | ✓ |  |
| `findings.resolve` | ✓ | ✓ | ✓ | ✓ |  |
| `findings.suppress` | ✓ | ✓ |  |  |  |
| `assets.readPublic` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `assets.readProtected` | policy | policy | policy | policy | policy |
| `assets.upload` | ✓ | ✓ | ✓ |  |  |
| `assets.managePolicy` | ✓ | ✓ |  |  |  |
| `jobs.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.cancel` | ✓ | ✓ | own |  |  |
| `reports.export` | ✓ | ✓ | ✓ | ✓ |  |
| `projectAudit.read` | ✓ | ✓ |  |  |  |
| `workItems.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `workItems.create` | ✓ | ✓ | ✓ |  |  |
| `workItems.update` | ✓ | ✓ | ✓ |  |  |
| `workItems.assign` | ✓ | ✓ |  |  |  |
| `workItems.transition` | ✓ | ✓ | ✓ | ✓ |  |
| `workItems.delete` | ✓ | ✓ |  |  |  |
| `workItems.accept` | ✓ | delegated |  |  |  |
| `plans.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `plans.manage` | ✓ | delegated |  |  |  |
| `milestones.manage` | ✓ | ✓ |  |  |  |
| `progress.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `workload.read` | ✓ | ✓ |  |  |  |
| `discussions.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `discussions.create` | ✓ | ✓ | ✓ | ✓ |  |
| `discussions.moderate` | ✓ | ✓ |  |  |  |
| `reviews.create` | ✓ | ✓ | ✓ | ✓ |  |
| `reviews.approve` | ✓ | ✓ |  | ✓ |  |
| `pullRequests.read` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `pullRequests.create` | ✓ | ✓ | ✓ |  |  |
| `pullRequests.merge` | ✓ | ✓ |  |  |  |
| `branches.create` | ✓ | ✓ | ✓ |  |  |

`delegated` permissions (`plans.manage`, `workItems.accept`) default to `ProjectOwner` and may be explicitly granted to active project members via audited `delivery.project_member_delegations`. Self-approval prevention and reviewer role requirements are enforced in Application handlers per `ProjectDeliveryPolicy`.

For project membership changes, `limited` means Maintainer cannot add, promote, demote or remove ProjectOwner and cannot grant a role above Maintainer.

## 6. Authorization behavior

- Authorization is evaluated in Application, not only through controller attributes or frontend visibility.
- Private resource existence is masked with `404` when disclosure would leak tenant information.
- Removed/suspended memberships are excluded from authorization queries immediately.
- Project list queries return full project content only for project members. OrganizationOwner/Admin may receive minimal administration metadata for projects they do not belong to.
- Hosted Git permissions are synchronized through outbox events and periodic reconciliation. GodForge access is revoked immediately even if provider reconciliation is pending.
- Webhooks authenticate as providers, not users.
- Worker jobs carry actor, organization and project context but revalidate current state before publishing results.
- SystemAdmin break-glass access requires reason capture and separate audit records.


## Project browser permission projection — 2026-10-30

The UI projects RolePermissions: active ProjectOwner/Maintainer see metadata, membership administration and settings; ProjectOwner additionally sees ownership/deletion. Maintainer cannot manage/grant ProjectOwner. All active project roles can read the member directory and self-leave subject to backend owner protection. Archived reads and authorized restore remain available. Organization catalog administration does not enable project content/navigation. Backend authorization remains authoritative, including existing documented organization lifecycle administration exceptions. Ownership/assignment targets require active accounts and membership intersection. See [Testing Guide](TESTING.md).

## Hosted Git provider mapping

Repository provisioning and protection mutations require `repository.manage`;
browsing requires `repository.read`. Provider collaborators map ProjectOwner to
admin, Maintainer/Developer to write, Reviewer/Viewer to read. Binding proves
control of a non-admin Forgejo account with a transient personal token; stable
provider ID is authoritative, never display name or email. Removed/suspended
members and inactive scopes have no desired grants. Internal authorization is
immediate; external access remains pending/degraded until verified reconciliation.
Provider integration and revocation acceptance remain open.

## User Profile & Social Authorization (`FR-28`)

- Profile reads honor `public`, `authenticated`, and `private` visibility settings; unauthorized or private profiles return `404 PROFILE_NOT_FOUND` (including on follow/unfollow mutations so private account existence is never disclosed).
- All project, repository, pin, star, and contribution projections delegate to the same canonical tenant invariants as `AuthorizationService`: active non-deleted user, active non-deleted organization, active organization membership, active project membership in that same organization, and non-deleted/non-deleting project status.
- Revoking an organization membership immediately removes project/repository visibility and private contribution details even if a stale project membership row exists.
- Private contribution aggregates (`ShowPrivateContributions = true`) return anonymous counts only with all resource identifiers (`projectId`, `organizationId`, `repositoryId`, names, SHAs) stripped to `null`.
- All viewer-dependent profile endpoints emit `Cache-Control: private, no-store` and `Vary: Authorization`.

## Collaborative Delivery Governance & Field-Level Work Item Authorization (`FR-29`–`FR-35`, hardened 2026-12-04)

Execution fields are strictly separated from planning and governance fields on `CreateWorkItemAsync`, `UpdateWorkItemAsync`, and `TransitionWorkItemAsync`:

- `workItems.assign` — assign/reassign other project members (Developers may only self-assign unassigned items or unassign themselves; assignment takeover of another member's work is forbidden).
- `workItems.selectReviewer` — select or change work item / PR reviewers (`ProjectOwner`, `Maintainer`, or audited delegation); target must be an active project member eligible to review (`reviews.create` / `reviews.approve`).
- `workItems.selectAcceptanceOwner` — select or change `acceptanceOwnerUserId` (`ProjectOwner` or audited delegation); prevents Developers from granting themselves acceptance authority. Target must hold acceptance authority.
- `workItems.manageEstimates` — set or modify official `estimatedEffort` (`ProjectOwner` or `plans.manage` delegation).
- `workItems.managePlanScope` — set or modify `isInApprovedPlan`, `excludeFromProgress`, `milestoneId`, `sprintId`, `startDate`, `dueDate`, `parentWorkItemId` (`ProjectOwner` or `plans.manage` delegation). Developer-created items default to `isInApprovedPlan = false` (unapproved backlog) so they cannot distort official plan progress.
- `workItems.manageGovernance` — switch `workflowMode` (including preventing code items from downgrading to `lightweight`) and modify official `acceptanceCriteria` (`ProjectOwner`, `Maintainer`, or audited delegation).
- `workItems.cancel` — cancel planned work with mandatory reason (`ProjectOwner`, `Maintainer`, or audited delegation).
- `workItems.accept` — canonical acceptance/rejection/reopening authority (`ProjectOwner`, delegated `workItems.accept`, or eligible assigned `acceptanceOwnerUserId`). Self-acceptance by the work author/assignee is blocked unless `ProjectDeliveryPolicy.AllowSingleMemberSelfAcceptance` is explicitly enabled in a single-member project (and audited).
- Kanban / status transitions (`POST /work-items/{key}/transition`) NEVER bypass acceptance (`toStatus = "done"` returns `409 WORK_ITEM_ACCEPTANCE_REQUIRED`).
- All delivery write endpoints verify active, non-archived project and organization status and active project+org membership server-side.
- Frontend `GodForge-FE/src/features/workspace/permissions.ts` mirrors all 6 granular permissions byte-for-byte with backend `RolePermissions.cs`.
