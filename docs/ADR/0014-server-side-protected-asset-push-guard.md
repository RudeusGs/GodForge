# ADR 0014: Server-side protected-asset push guard

## Status
Accepted

## Context
ADR 0008 splits protected assets into two stores: MinIO holds the bytes, Git holds only a
versioned reference manifest (`.godforge/assets.json`). That split is only meaningful if a
developer cannot trivially re-introduce the raw bytes into Git with a normal
`git add assets/hero.png && git commit && git push`.

GodForge provisions the repository on a self-hosted Forgejo instance and therefore controls
the server-side hooks. Forgejo's native `protected_file_patterns` branch protection was
audited against this requirement and rejected, because it does not close the gap:

1. `protected_file_patterns` validates only the **branch tip tree** of a pushed ref. A push
   that adds a protected blob in commit A and deletes it in commit B is accepted, and the
   blob becomes permanently reachable in repository history.
2. `protected_file_patterns` is scoped to protected branches. A push that creates a new
   branch or a tag carrying the blob is accepted without any pattern evaluation.
3. `protected_file_patterns` cannot express repository-specific policy (per-path patterns,
   per-asset exclusions, manifest consistency checks).

## Decision
GodForge installs a managed server-side `pre-receive` guard in
`hooks/pre-receive.d/godforge-protected-assets.sh` on every hosted repository. The guard:

- Inspects the **full pushed object range** with `git rev-list --objects $old..$new`, and for
  a newly created ref with `git rev-list --objects $new --not --all`. This covers
  intermediate commits and newly created branches, closing both gaps above.
- Evaluates only **blob** objects against the protected-path policy. `git rev-list --objects`
  also reports tree objects, whose entry carries the *directory* path (`assets`) rather than
  a file path; matching a pattern such as `assets/**` against the tree would report the
  directory instead of the file that actually leaked. The guard resolves object types with
  `git cat-file --batch-check` and skips every non-blob object.
- Evaluates each candidate path against server-generated pattern lists: explicit protected
  path patterns, protected file extensions, and explicit exclusions (exclusion always wins).
  The pattern language is `*` (no `/`), `**` (any depth), `?` (one character) and
  `{a,b}` alternatives.
- Validates the committed manifest when the repository declares one: the manifest must
  contain `schemaVersion` and `assets`, must be at most 1 MiB, and must not reference a
  path that is itself protected.
- Rejects the **entire push** (exit 1) when any protected path is found. No objects are
  stored, so no partial state is created.
- Enforces a bounded work limit of 20,000 inspected objects per push and refuses larger
  pushes with an actionable message instead of degrading silently.
- Contains no network access and executes no repository-provided code. It reads only Git
  plumbing output and pattern lists that GodForge generated server-side, so a hostile
  repository cannot influence the guard's execution.

The script is regenerated from the repository's current asset policy by
`ProtectedAssetGuardInstaller`, so policy changes converge without manual host edits.

## Consequences
### Positive
- Direct HTTPS and SSH pushes that carry raw protected asset bytes are rejected
  **server-side, before commit acceptance**, which is the invariant the whole Asset Vault
  design depends on.
- Intermediate-commit and new-branch leakage are closed, not just the tip.
- The guard is deterministic and auditable: the same policy always produces the same
  rejection decision, and the rejection message names the exact offending file.

### Negative
- The guarantee holds only for repositories whose hooks GodForge provisions. A repository
  migrated to an external Git host has no equivalent server-side enforcement and must be
  treated as degraded (see `tools/godforge/README.md`).
- Forgejo regeneration of `hooks/pre-receive` does not remove `hooks/pre-receive.d`
  entries, so the guard survives upstream hook regeneration, but a Forgejo upgrade that
  changes the `pre-receive.d` execution contract would require re-verification.
- A push larger than the 20,000 object limit is refused rather than partially validated.

## Deployment Requirement
The guard is written **into the Git server's own repository directory**. The GodForge API
process must therefore be able to write there. In a split-container deployment this means
the API container must both (a) mount the Git server's repository volume and (b) run under
the same UID that owns that volume. The rootless Forgejo image stores repositories as uid
1000 with mode `0700`, so the API container must run as uid 1000 as well.

When either requirement is unmet, GodForge does **not** silently degrade. It reports
`PROTECTED_ASSET_GUARD_UNAVAILABLE` and refuses to enable protected-asset management,
because advertising a protection guarantee the platform cannot deliver is worse than
refusing the request. `ProtectedAssetGuard__RequireVerifiedEnforcement` (default `true`)
governs this behaviour.

## Implementation Constraints
- Never rely on client-side tooling (CLI, `.gitignore`, pre-commit hooks) as the
  enforcement point. Those are usability aids only.
- Never place the raw protected bytes in a pattern list, a hook script, or any file the
  guard reads.
- The guard must remain a pure shell script with no network egress and no evaluation of
  repository content as code.
- Reject the whole push. A partial accept would leave the repository in a state where the
  policy is not actually enforced.
