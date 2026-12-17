# API Contract: User Profiles, Contributions & Social (`/api/v1/profiles`)

All profile endpoints emit `Cache-Control: private, no-store` and `Vary: Authorization` to prevent cross-viewer response leakage.

## 1. Profile & Username Endpoints

| Method | Route | Auth | Description |
|---|---|---|---|
| `GET` | `/api/v1/profiles/me` | Required | Returns current user's profile (auto-ensures username if missing). |
| `GET` | `/api/v1/profiles/{username}` | Optional | Returns public/authenticated profile; resolves previous usernames with `redirectedFromUsername`. Masks private/missing profiles with `404 PROFILE_NOT_FOUND`. |
| `GET` | `/api/v1/profiles/usernames/check?username=` | Optional | Checks format, reserved words, and uniqueness (`{ username, available, reasonCode }`). |
| `POST` / `PUT` | `/api/v1/profiles/me/username` | Required | Claims or updates profile username; records previous username in `identity.profile_username_history`. Never modifies `ForgejoIdentity`. |
| `PUT` / `PATCH` | `/api/v1/profiles/me` | Required | Explicit JSON property presence update; preserves omitted fields (`timezone`, `locale`, etc.). Validates IANA timezone, supported locales (`en-US`, `vi-VN`), and http(s) URLs. |

## 2. Avatar Endpoints

| Method | Route | Auth | Description |
|---|---|---|---|
| `POST` | `/api/v1/profiles/me/avatar` | Required | Multipart upload (`file`, max 2 MiB). Magic-byte validated PNG/JPEG/WebP/GIF only (SVG rejected). Stored via `IObjectStorageService`. |
| `DELETE` | `/api/v1/profiles/me/avatar` | Required | Deletes avatar object and clears `User.AvatarUrl`. |
| `GET` | `/api/v1/profiles/{userId}/avatar` | Optional | Streams avatar bytes respecting target profile visibility, with `X-Content-Type-Options: nosniff`. |

## 3. README & Pins Endpoints

| Method | Route | Auth | Description |
|---|---|---|---|
| `PUT` | `/api/v1/profiles/me/readme` | Required | Updates README (`max 64 KiB`) with optimistic concurrency (`expectedVersion`). Returns `409 PROFILE_README_VERSION_CONFLICT` on stale version. |
| `DELETE` | `/api/v1/profiles/me/readme?expectedVersion=` | Required | Deletes README with optimistic concurrency check. |
| `GET` | `/api/v1/profiles/{username}/pins` | Optional | Returns up to 6 pinned projects/repositories independently of paginated project lists, filtered by viewer authorization. |
| `PUT` | `/api/v1/profiles/me/pins` | Required | Atomically replaces up to 6 ordered pins (`items: [{ kind, resourceId }]`) inside a single DB transaction. Validates canonical authorization for every item. |

## 4. Paginated Resources, Contributions & Timeline

| Method | Route | Auth | Description |
|---|---|---|---|
| `GET` | `/api/v1/profiles/{me\|username}/projects` | Optional | Server-paginated authorized projects (`page`, `pageSize`, `q`, `sort=updated\|name\|stars`, `ownership=all\|owned\|contributed`, `status=all\|active\|archived`). |
| `GET` | `/api/v1/profiles/{me\|username}/repositories` | Optional | Server-paginated authorized repositories with history backfill completeness & user commit counts. |
| `GET` | `/api/v1/profiles/{me\|username}/contributions` | Optional | Returns heatmap (`range=last_12_months\|year`, `year`, `timezone`), `statistics`, `activityOverview` (repos + 4-axis radar), separate `developerInsights`, and `historySync`. Zero private IDs leaked. |
| `GET` | `/api/v1/profiles/{me\|username}/timeline` | Optional | Cursor-paginated month-grouped timeline (`range`, `year`, `date`, `timezone`, `category=all\|git\|godforge`, `cursor`, `pageSize`). |
| `POST` | `/api/v1/projects/{projectId}/repository/backfill-history` | Required (`repositories.sync`) | Returns `202 Accepted` with `jobId` to asynchronously backfill historical Git commits for an existing connected repository. |

## 5. Social Endpoints

| Method | Route | Auth | Description |
|---|---|---|---|
| `PUT` / `DELETE` | `/api/v1/profiles/{username}/follow` | Required | Idempotent follow/unfollow. Enforces profile visibility (`404 PROFILE_NOT_FOUND` on private profiles) and blocks self-follow (`400 PROFILE_SELF_FOLLOW_FORBIDDEN`). |
| `PUT` / `DELETE` | `/api/v1/projects/{projectId}/star` | Required | Idempotent project star/unstar gated by canonical `Permissions.ProjectsRead`. |
| `PUT` / `DELETE` | `/api/v1/repositories/{repositoryId}/star` | Required | Idempotent repository star/unstar gated by canonical `Permissions.RepositoryRead`. |
| `GET` | `/api/v1/profiles/{me\|username}/followers` | Optional | Paginated, searchable followers list filtered by profile visibility. |
| `GET` | `/api/v1/profiles/{me\|username}/following` | Optional | Paginated, searchable following list filtered by profile visibility. |
| `GET` | `/api/v1/profiles/{me\|username}/stars` | Optional | Paginated, searchable starred projects/repositories filtered by viewer authorization. |
