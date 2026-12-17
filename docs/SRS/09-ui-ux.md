# 9. UI/UX Requirements

## Navigation

- Persistent `WorkspaceLayout` shell across Workspace, Organization, Project, and Account scopes (no remounting or duplicate horizontal section tabs).
- Unified topbar organization/project context switcher and `Ctrl+K` Global Command Palette.
- Context-aware collapsible sidebar covering Dashboard, My Projects, Organizations, Repository, Dependency Canvas, Scene Explorer, Asset Explorer, Health, Findings, Revisions, AI Advisory, Asset Vault, Jobs & Activity, Reports, Members, and Settings.
- User notifications, live EN/VI language switcher (topbar + mobile account menu + Account Preferences), theme toggle, and session/preferences menu.

## Screens

| Screen | Required content |
|---|---|
| Public landing | Digital Blueprint Studio positioning, interactive read-only dependency blueprint & source preview, EN/VI language switcher, Light/Dark theme switcher, and clear login/register/dashboard actions. |
| Authentication | Login, registration/OTP, forgot/reset password with Blueprint Studio shell, EN/VI switcher, and Light/Dark theme support. |
| Account security | Current-user profile, active/recent sessions, current-session label and own-session revocation with re-authentication after current-session revocation. |
| Organization | Projects, members, policies, quotas and activity. |
| Project dashboard | Repository state, latest revision, health trend, critical findings, Architecture Blueprint quick-entry card, jobs and activity. |
| Repository | Mode/provider, clone information, branches, commits, filterable tree, open file tabs, and reusable read-only `StudioCodeViewer` supporting `?path=`/`?commitSha=` deep links. |
| Revision detail | Validation, parser/analysis versions, status and provenance. |
| Scene Explorer | Searchable/collapsible 3-pane scene tree, node details, signal connections, and direct read-only script source inspection. |
| Asset Explorer | Filters, sorting, usage, duplicates, health, checkerboard preview inspector, and visibility. |
| Dependency Graph | Interactive 2D Dependency Canvas (Vue Flow + Dagre) with node dragging, pan/zoom/Fit, Minimap, Focus Mode, context menu, scoped visual layout persistence, backend reverse Impact Analysis, resizable Source Code Inspector (real revision-bound blob), and accessible Table view. |
| Health | Score categories, deterministic finding list with localized rule names/explanations/recommendations (preserving stable rule codes & evidence), suppression and comparison. |
| AI Advisory | Clearly labeled advisory, output-language badge (`vi-VN`/`en-US`/legacy), contextual language override (`Follow app language`, `vi-VN`, `en-US`), lookup-only language switching (zero auto Gemini calls), missing-language generation & alternate-language viewer, evidence links, model/prompt provenance and degraded state. |
| Findings | Assignment, localized deterministic rule descriptions, comments, state and revision history. |
| Jobs | Status, progress, attempts, safe errors, cancel/retry actions (preserving original output locale on retry). |
| Asset Vault | Versions, policy, manifest state, upload/download audit. |
| Reports | Export requests with locale selector (`vi-VN`/`en-US`), matching-language AI availability check & explicit exclude/generate choice, embedded Unicode TrueType Vietnamese PDF rendering, status, provenance and download. |
| Settings | Effective platform/org/project policies and version conflicts. |

## Interaction rules

- A user always sees selected organization, project and revision context.
- Destructive actions require confirmation and explain retention effect.
- Long operations immediately show a durable job and navigable status.
- SignalR updates are optional acceleration; page refresh obtains authoritative job state.
- AI content is visually separated from deterministic findings.
- Partial and stale data are labeled with last successful revision/time.
- Permission-denied actions are hidden when appropriate, but backend remains authoritative.

## Large data

- Virtualize or paginate scene trees, commits, assets and findings.
- Graph defaults to a meaningful bounded subgraph, not the entire repository.
- Filters and search are shareable through safe URL query parameters where appropriate.

## Accessibility & Localization

- Bilingual UI (`en-US` and `vi-VN`) with live reload-free switching on public, auth, workspace topbar, and account preferences views, `document.documentElement.lang` synchronization, and Vietnamese diacritic-safe typography (`Be Vietnam Pro`).
- Keyboard-accessible forms, dialogs, canvas controls, resizable inspector splitter, and navigation.
- Focus management on route/dialog changes.
- Severity and node categories use icon/text in addition to color.
- Error summary links to invalid fields.
- Dependency Canvas provides a full semantic HTML tabular alternative (`Table` mode) for essential relationships.
