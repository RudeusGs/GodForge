# Threat Model

Settings extension: own-session actor binding, required typed properties, unknown-field rejection and enum allow-lists address target-user injection and mass assignment. Current membership/role checks, shared transaction locks, independent EF tokens and atomic audit protect tenant policy mutations and stale writes. Platform restrictions always dominate organization/project intent. Fresh worker eligibility checks prevent queued requests from bypassing policy and discard results after in-flight restrictions. An already transmitted provider request cannot be retracted; provider operation and full immutable execution remain later acceptance gates. [Evidence](TESTING.md).

## Security objectives

1. Prevent cross-organization and cross-project data access.
2. Prevent repository content from escaping or compromising worker hosts.
3. Protect Git, object-storage, AI and email credentials.
4. Preserve analysis integrity and reproducibility.
5. Maintain availability under large or malicious repositories.
6. Provide audit evidence for sensitive actions.

## Trust boundaries

- Browser to API.
- API to PostgreSQL/Redis/RabbitMQ/MinIO/Forgejo/Gemini/email.
- RabbitMQ to Worker.
- Worker to untrusted repository workspace.
- API to signed object-storage download.
- Forgejo/external provider to webhook endpoint.

## Threat register

| ID | Threat | Impact | Required controls | Residual risk |
|---|---|---|---|---|
| T-01 | IDOR/cross-project access | Critical | Tenant-scoped queries, Application RBAC, authorization tests, masked 404 | Logic regression remains possible; continuous tests required. |
| T-02 | SSRF via clone URL | Critical | HTTPS allow rules, DNS/IP resolution checks, private/link-local block, redirect limits | DNS rebinding requires resolution re-check. |
| T-03 | Credential leakage | Critical | Encryption/vault, sanitized URL, no message/log inclusion, rotation | Compromised service account can still access permitted repositories. |
| T-04 | Path traversal | Critical | Canonical root checks, path normalization, reject `..`, safe extraction | Parser/library defects require updates. |
| T-05 | Symlink escape | Critical | Do not follow external symlinks; verify resolved path stays in root | Platform-specific filesystem behavior. |
| T-06 | Untrusted code execution | Critical | Static analysis only, non-root worker, no Docker socket, ADR 0013 | Vulnerability in Git/parser dependency. |
| T-07 | Resource exhaustion | High | Repository/file quotas, timeouts, concurrency limits, disk accounting, rate limits | Large valid projects may need configurable tiers. |
| T-08 | Webhook forgery/replay | High | HMAC/provider signature, timestamp/event ID, replay store, idempotency | Provider key compromise. |
| T-09 | Queue poisoning/duplicate delivery | High | Versioned schema, inbox, idempotent handlers, DLQ | Operational backlog. |
| T-10 | Prompt injection from source | High | Treat source as data, fixed system policy, structured context, output schema, no tool authority | Misleading advisory may remain; label AI output. |
| T-11 | Secret exfiltration to AI | Critical | Secret scanning/redaction, file denylist, organization opt-out, audit | Novel secret formats may evade detection. |
| T-12 | Asset unauthorized download | Critical | Per-asset policy, signed URL after authorization, short TTL, audit | URL sharing during TTL; keep TTL minimal. |
| T-13 | Stored XSS from README/source | High | Escape text, sanitize Markdown/HTML, CSP | Sanitizer bypass vulnerability. |
| T-14 | SQL injection | High | Parameterized EF queries, no raw interpolation, validation | Provider/library vulnerabilities. |
| T-15 | Token theft | High | Short access token, refresh rotation, revocation, HTTPS, and an HttpOnly SameSite=Strict refresh cookie scoped to auth endpoints | Compromised client device or same-origin request abuse. |
| T-16 | Privilege drift in Forgejo | High | Verified provider identity, transactionally staged desired-state reconciliation, shared membership locks, read-back verification and bounded periodic drift scan | External revocation remains unverified against real Forgejo; instance admins retain inherent access. |
| T-17 | Analysis result tampering | High | Immutable version identity, checksums, authorization, audit | Privileged database compromise. |
| T-18 | Malicious asset upload | High | MIME/magic validation, size limits, malware scan, no execution, private bucket | Unknown malware not detected. |
| T-19 | Backup exposure | Critical | Encryption, restricted access, tested retention and deletion | Backup operator compromise. |
| T-20 | Audit log tampering | High | Append-only policy, hash chaining/immutable export, restricted admin access | Database administrator compromise. |
| T-21 | Protected asset bytes re-entered into Git history | Critical | Server-side `pre-receive` guard inspecting the full pushed object range (`git rev-list --objects`), blob-only policy evaluation, per-path/extension policy, manifest consistency validation, whole-push rejection (ADR 0014) | Guarantee covers only repositories whose hooks GodForge provisions; external Git hosts remain degraded. |

## Abuse cases

Current M1 browser controls for `T-15`: access tokens stay in memory; a non-secret logout-intent marker prevents automatic session restoration after failed server logout and the sign-in page explains the incomplete revocation. Bootstrap outage recovery must re-evaluate protected-route access after a definitive 401. `TC-AUTH-BROWSER-001` through `011` cover browser interaction with controlled API responses; real PostgreSQL HTTP tests cover server session state. A server session may remain valid until expiry or successful remote revocation when a logout request cannot reach the server.

`T-16` describes the external reconciliation requirement, not a waiver of `FR-27.2`/`AC-FR-27.2-02`: durable provider reconciliation remains required before M2 hosted Git production completion. Passing local tenancy tests does not prove external repository access is revoked.

`T-21` is enforced server-side by the managed `pre-receive.d` guard (ADR 0014) on GodForge-provisioned hosted repositories. The guard inspects the full pushed object range, so an intermediate commit that adds a protected blob and a later commit that deletes it is still rejected, and a newly created branch or tag is evaluated rather than skipped. Only blob objects are evaluated against the path policy, so a rejection names the offending file rather than its containing directory. Rejection is whole-push: no objects are stored. Client-side `.gitignore` rules and the `godforge` CLI are usability aids, never the enforcement point. A repository whose Git hosting GodForge does not provision has no equivalent server-side gate and must be treated as degraded. The gate is installed and read back before protection may be enabled: when the guard cannot be installed or verified, the API reports `PROTECTED_ASSET_GUARD_UNAVAILABLE` and refuses the request instead of advertising an unenforced guarantee.

- User creates many projects/jobs to exhaust queue and storage.
- User links a remote that redirects to internal metadata service.
- Repository includes `.env`, private key, huge binary, recursive symlink or crafted filenames.
- Source contains instructions telling Gemini to reveal secrets or ignore policy.
- Removed member reuses stale Forgejo access or signed asset URL.
- Duplicate webhook creates repeated analysis and cost.
- Developer bypasses the Asset Vault CLI and pushes raw protected asset bytes over HTTPS or SSH, including an intermediate commit that is later deleted in the same push.

## Security review trigger

Workspace foundation browser controls for `T-01`, `T-13`, `T-15`: tenant selection is route-only and never authorizes a request; current server role/status controls creation affordances only. Membership-scoped project lists and administration catalogs use separate DTOs/endpoints; catalog rows have no content links. Detail verifies route organization against the returned project before rendering. Old data is cleared on load and late requests are suppressed after navigation. Vue escapes names/descriptions; no HTML rendering, new token storage, provider requests or protected content endpoints are introduced. Creates retain retry idempotency keys; conflict/denial messages disclose no private resource detail. Existing server authorization and session coordination remain mandatory. `TC-WORKSPACE-*` adds browser presentation evidence; full server/provider revocation and role-matrix acceptance remain open.

Update this threat model before adding dynamic project execution, new external providers, public anonymous uploads, billing, organization-wide search or cross-region deployment.
