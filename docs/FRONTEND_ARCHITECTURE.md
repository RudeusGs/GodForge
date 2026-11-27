# Frontend Architecture

Settings extension: `/account/preferences` uses typed settingsApi, explicit labels, versioned full writes, dirty/revert/loading/conflict states and unmount guards. Account/session/workspace navigation links the screen. App loads persisted theme after authentication; generation plus theme revision prevent late bootstrap reads from replacing a saved theme. Light/dark switch shared Tailwind color tokens on the document; workspace/account surfaces respond consistently, public/auth editorial palettes retain their design. No personal preferences are stored in local storage. Notification toggles explicitly store intent without promising delivery. OrganizationPolicyPanel is keyed by tenant and discards disposed completions. ProjectSettingsView displays authoritative effective policy/source/restriction and registry options. Resetting its settings resource invalidates requests on project navigation. See [contracts](SRS/05-api-contracts/settings.md) and [testing guide](TESTING.md).

## Stack

OrganizationPolicyPanel watches tenant IDs as well as parent keying. Generation guards discard stale reads, writes and reconciliation. Conflicts reload the current version while retaining edits; unknown write outcomes reconcile values/version before a user-initiated conditional PUT. Authorization failures require an authorized reload; validation remains editable. Failed reconciliation blocks Save while leaving reload available. No automatic mutation retry.

- Vue 3 Composition API.
- TypeScript with strict mode.
- Vite.
- Vue Router.
- Pinia.
- Axios or equivalent typed API client.
- `@vue-flow/core` (`@vue-flow/background`, `@vue-flow/minimap`) + `@dagrejs/dagre` for the interactive 2D Dependency Canvas.
- `vue-i18n@11` for modular bilingual localization (`en-US` and `vi-VN`).

## Structure target

```text
src/
├── api/                 # typed transport models and clients
├── components/          # reusable presentational components
├── composables/         # reusable stateful behavior
├── features/            # module-specific views/components/store
├── router/
├── stores/              # session and global UI state only
├── types/
├── utils/
└── views/
```

## State rules

- Server state is re-fetchable and must not exist only in Pinia.
- Job progress may use polling and optional SignalR, but REST job state is authoritative.
- Tokens are handled according to the chosen session strategy; never log or expose them in URLs.
- Project context includes organization ID, project ID and current revision.

## Authentication coordination

- Access tokens remain tab/runtime memory only; refresh tokens remain in the server-managed HttpOnly cookie.
- All silent refresh entry points use one coordinator. Same-tab calls share one promise.
- Cross-tab refresh prefers Web Locks and propagates authentication/invalidation with BroadcastChannel.
- If Web Locks are unavailable, the coordinator may use an atomic IndexedDB lease containing only owner/expiry metadata. A non-atomic localStorage lease is not an acceptable mutual-exclusion primitive for refresh rotation.
- Lease ownership is bounded and renewed while a leader is active so a crashed leader cannot deadlock other tabs indefinitely.
- A leader refresh failure is propagated to tabs already waiting on that attempt; waiters do not immediately create a sequential refresh storm.
- Logout/password reset/current-session revocation invalidation must win over an in-flight stale refresh result.
- Logout failure clears local authentication and blocks silent restoration until explicit sign-in, while explaining that server revocation was not confirmed. Bootstrap retry must re-evaluate both initialization and authentication state before protected content is rendered.

## Typed transport boundary

The Axios instance retains `AxiosResponse<T>` through response and refresh-retry interceptors. `baseApi` unwraps `.data` once and exposes `Promise<T>` to typed feature modules. Do not declare an interceptor-mutated generic Axios response as the payload; keeping the boundary explicit preserves compile-time checks when Axios types change. `npm run typecheck` checks both referenced application and Vite/Node projects explicitly.

## M1–M10 Persistent Workspace Shell, Navigation & Scroll Ownership

Authenticated routes (`/dashboard`, `/projects`, `/organizations/:organizationId/*`, `/organizations/:organizationId/projects/:projectId/*`, `/organization-invitations/accept`, `/account/sessions`, `/account/preferences`) share a single persistent `layouts/WorkspaceLayout.vue` shell. In `App.vue`, `<component :is="Component" :key="..."/>` keys authenticated routes by `auth:${userId}` (rather than route path) and unauthenticated routes (including `/reset-password` and `/not-found`) by route name so navigating between organization, project, and account views never remounts the shell or refetches organization context, while `/reset-password` remains mounted through post-reset session clearing.

- **Unified Topbar & Single Context-Aware Sidebar (`src/features/workspace/navigation.ts`, `src/features/workspace/context.ts`, `src/styles/shell.css`)**:
  - Replaces legacy duplicate horizontal section tabs (`OrganizationSectionNav.vue` and `ProjectSectionNav.vue` removed) with one context-aware collapsible left rail (`workspace`, `organization`, `project`, or `account` context) paired with a unified topbar context switcher (`OrganizationSwitcher.vue`) and `Ctrl+K` Command Palette (`GfCommandPalette.vue`).
  - `useWorkspaceContext()` deduplicates in-flight organization/project fetches and caches active tenant/project context across sibling routes with request-generation invalidation.
  - Shell-level access checks keep organization administration links accessible in read-only mode to owners/admins when an organization is in `deleting` status, while non-members receive masked `404` responses from the authoritative backend.
- **Independent Scroll Ownership & `SplitPane.vue`**:
  - The root shell locks viewport height (`100dvh`) with `.app-main` owning document scroll for standard reading routes (`Dashboard`, `Health`, `Settings`, etc.) and edge-to-edge locked-viewport workbenches (`workbench: true` in route meta) delegating independent overflow containers to `SplitPane.vue` panes (`Dependency Canvas`, `Repository Browser`, `Scene Explorer`).
  - `SplitPane.vue` provides a pointer- and keyboard-resizable (`ArrowLeft`/`ArrowRight`/`Home`/`End`) splitter, width persistence, fullscreen expansion, and automatic width reclamation when panels close.
- **Router Safety (`src/router/index.ts`)**:
  - `/reset-password` is registered before the catch-all `/:pathMatch(.*)*` (`notFound` -> `NotFoundView.vue`) route so reset links are never shadowed; verified by unit tests (`src/router/index.spec.ts`) and Playwright (`ARCH-004`).

`api/workspace/` types mirror executable organization, member, invitation, ownership-transfer, and project DTOs and standard `{ data, meta }` envelopes. Lists use server pagination at 20 rows. `features/workspace/` owns forms, permission helpers, error mapping, and re-fetchable request state; selections live in routes rather than persisted browser tenant data. Invitation acceptance (`/organization-invitations/accept`) captures `?token=` into transient in-memory module state and immediately scrubs the query parameter via `router.replace`, never writing raw invitation tokens to `localStorage`, `sessionStorage`, or logs, and preserving `returnTo=/organization-invitations/accept` across `/login` and `/register`.

Your projects uses the membership-scoped `/projects?organizationId=…` endpoint. Organization catalog uses `/organizations/{id}/projects` and renders only administration metadata, without content links. Creation and invitation forms retain an `Idempotency-Key` for identical retries, disable duplicate submissions, and surface safe stable errors. Shared workspace validation rules in `features/workspace/workspaceState.ts` align organization name (`1–160` characters), project name (`1–80` characters), and slug (`1–80` characters, `^[a-z0-9]+(?:-[a-z0-9]+)*$`) bounds with the backend domain model. Ownership-transfer candidate selection uses server-paginated (`pageSize = 20`) and searchable active-member queries (`GET /organizations/{id}/members?status=active&search=…`) while preserving selected candidates across page navigation. Member removal/self-leave delegates last-owner enforcement to the authoritative backend (`409 LAST_OWNER_REQUIRED`) rather than speculating from a single 20-row page. Versioned mutations (`PATCH /organizations/{id}`, `PATCH /organizations/{id}/members/{userId}`, `POST /organizations/{id}/transfer-ownership`, `DELETE /organizations/{id}`) submit the current server version, guard async responses against stale request generations and tenant switches (`useResource` `onSuccess` + `activeTenantEpoch`), and handle `409 CONCURRENCY_CONFLICT` by preserving user context and offering a clean state reload.

Loading, empty, network/retry, outage recovery (`AppLoading.vue`), forbidden, masked-not-found and conflict messages are implemented. Text uses Vue escaping, controls have labels and visible focus, navigation focuses main content, mobile navigation exposes expanded state, and the loading pulse respects reduced motion.

Evidence and exact reproduction: [Testing Guide](TESTING.md).

## Required UI states

Every screen must implement:

- Loading skeleton.
- Empty state.
- Permission-denied or masked-not-found state.
- Recoverable error state.
- Degraded AI state when deterministic output remains available.
- Stale/retry state for jobs.

## Performance

- Lazy-load feature routes.
- Virtualize large trees and tables.
- Never render an unbounded dependency graph; apply server/client limits and filters.
- Paginate commit, activity, finding and asset lists.
- Escape repository text and sanitize rendered Markdown/HTML.

## Accessibility

- Keyboard navigation for major workflows.
- Visible focus state.
- Semantic labels for graph controls, forms and status indicators.
- Do not encode severity by color alone.


## Project workspace management

The unified left sidebar connects `/organizations/:organizationId/projects/:projectId` to Repository, Dependency Canvas, Scene Explorer, Asset Explorer, Health, Findings, Revisions, AI Advisory, Asset Vault, Jobs & Activity, Reports, Members, and Settings without duplicate secondary tab bars. ProjectMembersView provides server-paginated search/filtering, assignment, confirmed role changes/removal and self-leave with explicit canonical enum values on every `<select>` option (preventing localized labels from submitting invalid API enums). ProjectSettingsView provides General, Analysis & Preferences, Ownership, Lifecycle and Danger Zone. Organization catalog authority never enables project controls. Tenant mismatch is rejected before dependent requests.

projectWorkspace.ts shares resource/mutation state with identity/epoch/unmount guards. ProjectMemberPicker pages organization or project members on the server, excludes inactive accounts and checks active duplicates. WorkspaceActionPanel provides non-modal accessible dialogs, focuses on open and restores the previous connected control. Existing focus tokens/responsive shell are reused. General edits survive conflicts while current project versions reload; member conflicts require selecting the refreshed row. Settings use their independent version and preserve supported key/notification fields. All requests use existing baseApi/Axios infrastructure. See the [Testing Guide](TESTING.md).

## GodForge Studio — Canvas Workspace, Source Inspection & Bilingual i18n

- **Modular Interactive Dependency Canvas (`src/views/ProjectDependencyGraphView.vue`, `src/features/graph/`, `src/components/graph/`)**:
  - Decomposed into focused modules: `useGraphSource.ts` (revision-bound blob fetch/cache, multi-tab management, monotonic race-condition guard, supplemental scene/script metadata), `graphLayout.ts` (`@dagrejs/dagre` LR/TB up to 80 nodes, Radial, and O(V+E) topological layered fallback for >80 nodes), `GraphNavigator.vue`, `GraphCanvasToolbar.vue` (floating top-center tool bar + legend popover + single bottom-right zoom/fit bar), `GraphInspectorContent.vue`, `GraphTableView.vue`, `GraphContextMenu.vue`, and `DependencyNode.vue`.
  - Uses `@vue-flow/core` + `@vue-flow/background` + `@vue-flow/minimap` inside nested `SplitPane.vue` panes. The right Inspector defaults closed (`inspectorOpen = false`) to maximize canvas area and opens automatically when a node is selected, reclaiming full canvas width when closed.
  - Visual layout preferences (node drag overrides, layout mode, grid/snap toggles) persist locally under `godforge-graph-prefs:v1:{userId}:{projectId}:{shortSha}`; no source code, credentials, tokens, or signed URLs are ever written to `localStorage`.
  - Clicking a scene, script, shader, or resource node loads its real revision-bound file content via `repositoryApi.blob(projectId, commitSha, normalizedPath)` with monotonic request-generation cancellation, per-revision bounded in-memory LRU cache cleared on project/revision switch, and strict client-side binary-extension exclusion.
- **Reusable Read-Only Source Viewer & Resizable Inspector (`src/components/studio/`, `src/layouts/SplitPane.vue`)**:
  - `StudioCodeViewer.vue` + pure TypeScript `src/utils/codeTokenizer.ts` render syntax-highlighted GDScript, C#, `.tscn`, `.tres`, `.gdshader`, JSON, and `project.godot` as escaped text nodes (`v-html` is never used). Includes open file tabs, in-file search with match navigation, jump-to-line, word wrap, font-size scaling, copy path/code, and expand mode. Reused across Dependency Canvas, Repository Browser (consolidated single toolbar + collapsible metadata details), Scene Explorer, Health, and Findings.
- **Bilingual Localization, Language-Aware AI Advisory & Deterministic Findings (`src/i18n/`)**:
  - Supports `en-US` and `vi-VN` via modular locale catalogs (`common`, `feedback`, `public`, `workspace`, `intelligence`), domain label formatters (`src/i18n/labels.ts`), and zero-AI deterministic finding localizers (`src/i18n/findings.ts`) across Health, Findings, and Revisions views (preserving stable `ruleCode`, `severity`, `filePath`, and raw evidence fallback). Verified by `src/i18n/i18n.spec.ts` (100% key parity) and `src/i18n/findings.spec.ts`.
  - `ProjectAiAdvisoryView.vue` sends `outputLocale` (`vi-VN` / `en-US`) on trigger, provides a compact contextual selector (`Follow app language` / `vi-VN` / `en-US`) without altering global UI locale, performs lookup-only `GET ?locale=` on language switch (zero automatic Gemini calls), surfaces missing-language actions and labeled alternate/legacy advisories, and tracks `inFlightJobLocale` independently if the user switches UI language mid-run.
  - `ProjectReportsView.vue` selects report locale (`vi-VN` / `en-US`), checks matching-language AI advisory availability without calling Gemini, and offers an explicit choice to exclude the AI section or generate a matching-language advisory first.
  - `StudioLanguageSwitcher.vue` switches language live across Landing, Auth, Workspace Topbar (and mobile account menu), and Account Preferences without page reload or losing canvas viewport/selection/open code tabs (verified by `ARCH-003` and `ARCH-005`), while updating `document.documentElement.lang` and persisting only the UI locale tag (`godforge-locale`) in `localStorage`.
