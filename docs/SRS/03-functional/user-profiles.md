# FR-28: User Profile, Contribution Analytics & Social System

## 1. Scope & Architecture

The GodForge User Profile System provides GitHub-style developer profiles, authoritative Git contribution tracking, separate GodForge developer insights, GFM README rendering, customizable pins, and social relationships while strictly enforcing multi-tenant isolation and canonical RBAC.

## 2. Username Lifecycle (`FR-28.1`)

- Every user automatically receives a unique normalized username on registration (derived from `DisplayName`, never from private email).
- Existing users without usernames are backfilled idempotently via EF Core migration and lazy resolution on `GET /api/v1/profiles/me`.
- Reserved system route names (`admin`, `api`, `profile`, `projects`, `login`, etc.) are rejected.
- Users may check availability (`GET /api/v1/profiles/usernames/check`) and change their username (`PUT /api/v1/profiles/me/username`).
- Previous usernames are persisted in `identity.profile_username_history` so legacy `/u/{oldUsername}` links resolve cleanly to the canonical `/u/{username}` without hijacking or mutating `repo.forgejo_identities`.

## 3. Git History Ingestion & Commit Attribution Policy (`FR-28.2`)

- **Complete History Ingestion**: `RepositorySyncHandler` paginates commits (`50/page`, bounded `20 pages/branch`, up to `10` branches on backfill) for both Forgejo-hosted and External Linked repositories.
- **Separation of Concerns**: Historical commit persistence (`SaveHistoricalCommitsAsync`) NEVER overwrites mutable branch HEAD references (`GitRef`) or `GitRepository.CurrentCommitHash`. Only page-1 newest branch HEAD updates `GitRef`.
- **Durable Checkpoints**: Backfill runs persist commits and advance `HistoryCheckpointBranch` / `HistoryCheckpointPage` per page in isolated scopes so Worker restarts resume cleanly without losing progress.
- **Recovery Backfill**: Already-connected repositories can be backfilled asynchronously via `POST /api/v1/projects/{projectId}/repository/backfill-history` (`202 Accepted`) without deleting or recreating projects.
- **Eligibility Rules**:
  - Eligible Git commits: non-merge commits (`ParentCount <= 1`) on tracked branches, authored on or before `now + 5 minutes` (no future-dated clock skew contributions; historical commits authored BEFORE account registration ARE eligible).
  - Deduplication: Stable source key `{repositoryId:N}:{commitSha}` enforced by DB unique constraint `ux_contributions_user_source_key (user_id, source_type, source_key, contribution_type)` ensures commits on multiple branches, webhook retries, and worker restarts are counted at most ONCE.
- **Authoritative Attribution Priority**:
  1. `forgejo_provider_verified`: Forgejo top-level `author.id` mapped to an active `Ready` `ForgejoIdentity`.
  2. `email_verified`: Case-insensitive match of `GitCommit.AuthorEmailNormalized` (`ToUpperInvariant`) against an active user's `NormalizedEmail` ONLY when `EmailVerifiedAt IS NOT NULL`.
  3. Never attributes by display name alone, repository ownership, or sync trigger actor. Unsigned Git email attribution is explicitly distinguished from provider-verified attribution.

## 4. Contribution Counting & Privacy Policy (`FR-28.3`)

- **Default Heatmap Dataset**: Strictly `Category = "git"` rows from `identity.contributions`.
- **Separate GodForge Developer Insights**: User-initiated GodForge actions (`analysis.triggered`, `finding.resolved`, `review.comment_created`, `report.exported`, `vault.asset_uploaded`, `project.created`) are aggregated in a separate card and NEVER merged into the Git heatmap. Automated syncs, worker retries, logins, page views, and failed operations are excluded.
- **Zero Private Data Leaks**: For viewers lacking canonical project/repository read permission, contribution APIs NEVER return `projectId`, `organizationId`, `repositoryId`, `projectName`, `repositoryName`, commit hashes, branches, file paths, or commit messages. When `ShowPrivateContributions = true`, only anonymous aggregate counts are returned (collapsed into a single anonymous bucket per day, never grouped per hidden project).
- **Provider-Truthful Radar Chart**: Only authoritative provider-supported categories (`Commits`) are rendered with real counts; unsupported provider axes (`Pull Requests`, `Issues`, `Code Reviews`) are explicitly marked unavailable and never fabricated.
- **Timezone & Calendar Semantics**: Default range is Last 12 Months ending today in the user's validated IANA timezone (`UTC` fallback); historical years derive strictly from actual contribution history and handle leap years (366 days) accurately.

## 5. Markdown, README Concurrency & Avatars (`FR-28.4`)

- Profile README and Repository README/Markdown files share a single reusable `MarkdownRenderer.vue` powered by `markdown-it` (full GFM: tables, H1–H6, nested/task lists, strikethrough, blockquotes, fenced code with syntax highlighting, safe links, HTTPS-only raster images) sanitized strictly through `DOMPurify`.
- `ProfileReadme.Version` is configured as an EF Core concurrency token; updates require `expectedVersion` and return `409 PROFILE_README_VERSION_CONFLICT` on concurrent edits.
- Avatars are stored in private object storage (`IObjectStorageService` / MinIO), capped at 2 MiB, magic-byte validated (PNG/JPEG/WebP/GIF only; SVG/XML/HTML rejected to prevent stored XSS), and served with `X-Content-Type-Options: nosniff` and `Cache-Control: private, no-store`.

## 6. Public Profile Routing & Discoverability (`FR-28.5`)

- `/u/:username` uses `PublicProfileLayout.vue` (renders full `WorkspaceLayout` for authenticated visitors and an isolated public shell with zero private workspace chrome for anonymous visitors).
- `/profile` resolves to the authenticated user's canonical `/u/:username`.
- Profile links are discoverable from Organization Members, Project Members, and reliably attributed Repository Commits.
