# 6. Security Requirements

M2 adapter controls: hosted repositories are private and owned by a non-admin
service account. Personal binding tokens are transient and excluded from stored
identity rows and job messages. Provider calls disable redirects, bound response
bodies and allow insecure transport only through explicit loopback/`forgejo`
development configuration. Tree/blob reads require immutable SHA, reject unsafe
paths, symlinks and submodules, and render strict UTF-8 text only. Signed raw-body
webhooks use constant-time HMAC verification and persistent delivery/revision
deduplication. Desired access is re-read under shared membership locks and verified
externally before reconciliation completion. Real provider acceptance is open.

Stabilization: project settings now reject unknown tenant/platform-policy properties before mutation, alongside strict user/organization DTOs. Remote session revocation retries optimistic refresh conflicts from fresh state, revalidates ownership, invalidates the distributed cache before saving and commits one audit on success; retry exhaustion remains an explicit failure. AI policy is rechecked after cache lookup before cached output/provider use. No atomic policy fence through final job publication is claimed by these point-in-time checks.

M1 settings controls: strict own-user full request DTOs prevent target-user injection/mass assignment. Typed organization AI restrictions are Owner/Admin-only, tenant masked, versioned and audited. Project policy checks run inside Application under shared organization/project locks; no frontend-only authorization. Effective policy uses current durable state without a cache. Queued AI rechecks fresh projections before provider/cache use and after a response, discarding revoked output. Point-in-time revalidation cannot undo an already transmitted request. No notification delivery, Gemini operation or immutable analysis execution is certified by saving preferences. See [Testing Guide](../TESTING.md).

## Identity and session

- `SEC-01`: adaptive password hashing and constant-time verification behavior.
- `SEC-02`: short-lived access tokens, rotating refresh families and revocation.
- `SEC-03`: rate limits and lockout for authentication/OTP/reset abuse.
- `SEC-04`: MFA support for privileged production accounts.

## Authorization and tenancy

- `SEC-05`: organization/project scope is enforced in Application logic.
- `SEC-06`: every resource query validates membership and permission.
- `SEC-07`: cross-tenant existence is masked where required.
- `SEC-08`: SystemAdmin actions record actor, reason, target and outcome.

## Git and workspace

- `SEC-09`: external remote URLs pass scheme, DNS/IP, redirect and private-network policy.
- `SEC-10`: credentials are encrypted/vaulted and absent from logs/messages/client output.
- `SEC-11`: Git commands use safe argument invocation with timeout and cancellation.
- `SEC-12`: workspace canonical paths remain under configured root; symlink escapes are rejected.
- `SEC-13`: repository file count, byte, depth and processing quotas are enforced.
- `SEC-14`: standard analysis never executes repository code, plugins, binaries or Godot Editor.

## Webhooks and messaging

- `SEC-15`: provider signature, timestamp/replay and repository identity are validated.
- `SEC-16`: messages use versioned schemas, no secrets and bounded references.
- `SEC-17`: consumers are idempotent; poison messages go to DLQ.

## AI

- `SEC-18`: context selection denies binary/generated/sensitive paths.
- `SEC-19`: secret scanning/redaction occurs before provider request.
- `SEC-20`: repository content is untrusted prompt data.
- `SEC-21`: AI output has no authority to mutate code, users, permissions, Git or health score.
- `SEC-22`: organization can disable external AI.

## Asset Vault

- `SEC-23`: protected buckets are private.
- `SEC-24`: signed URL issued only after current authorization and has short TTL.
- `SEC-25`: upload validates size, MIME/magic and quarantine state.
- `SEC-26`: policy changes and downloads are audited.

## Web/API/browser

- `SEC-27`: repository text, Markdown, filenames and comments are escaped/sanitized.
- `SEC-28`: CORS, TLS, trusted proxy and security headers are environment-specific and restrictive.
- `SEC-29`: errors exclude stack traces, SQL, credentials, raw provider payloads and workspace paths.
- `SEC-30`: state-changing APIs validate allowed fields and prevent mass assignment.

## Collaborative Delivery & Forgejo Enforcement Boundary

- `SEC-35`: Forgejo native branch protection is verified strictly by read-back before claiming protection (`enable_push = false`, `enable_push_whitelist = false`, `push_whitelist_deploy_keys = false`, `enable_merge_whitelist = true`, exact `merge_whitelist_usernames = [<service-account>]`, empty `merge_whitelist_teams`, `dismiss_stale_approvals`, `block_on_rejected_reviews`). Missing provider response fields or unidentifiable service account identity always fail closed.
- `SEC-36`: GodForge-specific quality gates (multi-user distinct reviewer approvals, non-self-approval across GodForge roles, unresolved inline discussions, deterministic static analysis on PR head, post-merge analysis on target branch, and multi-PR delivery acceptance) cannot be enforced natively by Forgejo under a single brokered service token (Forgejo rejects self-approval by the PR-creating service token with HTTP 422). Enforcement is guaranteed by combining Forgejo's native direct-push block and exclusive service-account merge whitelist (`merge_whitelist_usernames = [godforge-service]`, blocking all non-admin human merges directly in Forgejo) with GodForge's merge gateway (`POST /pulls/{n}/merge` pinned to `head_commit_id`).
- `SEC-37`: **Documented & audited administrator exception:** Forgejo repository/site administrators (such as the isolated provisioner or local instance admin) are exempt from Forgejo branch protection (`apply_to_admins = false`). This exception is explicitly surfaced on `ProviderBranchProtectionStatus.AdminExceptionNote` and recorded in the `project.delivery_policy_updated` audit log whenever policy synchronization occurs.
- `SEC-38`: Developers may propose Git/PR links (`isDeliveryEvidence = false`) only for artifacts with a verified relationship to the work item. Automatic Git linking (`branch_name`, `commit_message`, `pr_title`, `pr_description`) creates proposed/informational links only and skips `done`/`cancelled` work items so it can never bypass evidence governance. Promoting, demoting, or removing required delivery evidence requires governance/acceptance authority, a documented `reason`, aggregate optimistic concurrency (`WorkItem.Version`), and an immutable audit record (`work_item.git_link_promoted`, `work_item.git_link_demoted`, `work_item.git_link_removed`).

## Data and operations

- `SEC-31`: Restricted data classification handling follows `../DATA_CLASSIFICATION.md`.
- `SEC-32`: backups are encrypted and access-controlled.
- `SEC-33`: dependency, secret and container scans are release gates.
- `SEC-34`: audit logs are append-oriented and protected from normal mutation.

The detailed threats and test cases are in `../THREAT_MODEL.md` and `../SECURITY_TEST_PLAN.md`.
