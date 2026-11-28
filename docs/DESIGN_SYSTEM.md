# GodForge Design System — Digital Blueprint Studio

This document defines the visual language, semantic color tokens, typography, interactive canvas grammar, bilingual localization rules, and accessibility standards for **GodForge Studio** (`GodForge-FE/`).

---

## 1. Visual Identity & Aesthetic Direction

- **Brand & Workspace Positioning**: **GodForge Studio — Digital Blueprint Workspace**. Calm, architectural, canvas-first engineering aesthetic inspired by technical blueprint software, Figma, Google Stitch, and Godot Editor.
- **Light Theme First (Primary)**: Cool-toned digital blueprint palette (`#EEF1F7` app shell, `#F6F8FC` dot-grid canvas, `#FFFFFF` crisp elevated surfaces, `#3459E6` architectural cobalt primary accent, `#7C6DF0` restrained lavender secondary accent).
- **Dark Theme (Graphite-Blue Studio)**: Deep graphite-blue surfaces (`#101522` background, `#141B2B` canvas, `#181F30` primary surface, `#222D42` raised panel, `#8CA3FF` electric cobalt primary, `#A89CFF` soft lavender accent) — never harsh pure black.
- **Brand Mark (`GodForgeMark.vue`)**: Original connected-node blueprint polygon monogram with subtle `STUDIO` mono tag (hidden `< 480px` on mobile to keep headers uncluttered).

---

## 2. Semantic Color Tokens (`src/styles/tokens.css`)

| Token | Light Theme (Primary) | Dark Theme (Graphite-Blue) | Purpose |
|---|---|---|---|
| `--gf-bg` | `#EEF1F7` | `#101522` | Application shell background |
| `--gf-canvas` | `#F6F8FC` | `#141B2B` | Interactive 2D canvas & inset workbench |
| `--gf-surface` | `#FFFFFF` | `#181F30` | Primary cards, header, rail, inspector, modals |
| `--gf-surface-secondary` | `#E8EDF5` | `#222D42` | Hover surfaces, secondary pills, toolbar groups |
| `--gf-border` | `#DCE2ED` | `#293449` | Subtle structural dividers |
| `--gf-border-strong` | `#BFCBDE` | `#394865` | Interactive controls & active outlines |
| `--gf-text` | `#182238` | `#E8EDF7` | Primary foreground text |
| `--gf-text-secondary` | `#52607A` | `#9CA8BF` | Body copy & metadata labels |
| `--gf-text-muted` | `#74839E` | `#7B88A3` | Captions, timestamps, line numbers |
| `--gf-brand` | `#3459E6` | `#8CA3FF` | Architectural cobalt primary action & focus |
| `--gf-accent` | `#7C6DF0` | `#A89CFF` | Restrained lavender accent (AI Advisory, shaders) |
| `--gf-grid-line` | `#CBD5E5` | `#34415C` | Dot-grid and blueprint drafting grid lines |
| `--gf-success` | `#0E9F6E` | `#34D399` | Healthy score (>=85), verified, clean |
| `--gf-warning` | `#C27803` | `#FBBF24` | Warnings, cycles, medium score (65–84) |
| `--gf-danger` | `#D92D20` | `#F87171` | Critical findings, missing refs, errors |

### Semantic Godot Graph Node Strip Colors

| Node Category | Light Accent | Dark Accent |
|---|---|---|
| Scene (`.tscn`, `.scn`) | Cobalt Blue (`#3459E6`) | `#8CA3FF` |
| Script (`.gd`, `.cs`) | Emerald (`#0E9F6E`) | `#34D399` |
| Resource (`.tres`, `.res`) | Amber (`#C27803`) | `#FBBF24` |
| Shader (`.gdshader`) | Violet (`#7C6DF0`) | `#A89CFF` |
| Texture / Image | Cyan (`#0284C7`) | `#38BDF8` |
| Audio | Muted Rose (`#BE123C`) | `#FB7185` |
| Missing Resource | Red (`#D92D20`) | `#F87171` |

---

## 3. Typography & Vietnamese Diacritic Support

- **Display / Headings**: `'Space Grotesk', 'Be Vietnam Pro', system-ui, sans-serif`.
- **Body / UI (Vietnamese-first clarity)**: `'Be Vietnam Pro', system-ui, -apple-system, sans-serif` — full Vietnamese diacritic legibility across all weights (`400`–`700`) with zero clipped accents.
- **Technical Monospace**: `'JetBrains Mono', ui-monospace, SFMono-Regular, Consolas, monospace` — used for commit SHAs, `res://` paths, `.tscn` node paths, rule codes, SHA-256 hashes, numeric scores, and tokenized source code lines.

---

## 4. Blueprint Surface Primitives (`src/style.css`)

- `.gf-dot-grid` — Drafting dot-grid surface for the interactive Dependency Canvas and project blueprint cards.
- `.gf-blueprint-grid` — Architectural orthogonal line grid for Landing and Auth hero panels.
- `.gf-checkerboard` — Neutral alpha-transparency checkerboard backing for Asset Explorer and authorized MinIO Asset Vault image previews.
- `.gf-icon-btn` — Compact 32x32 studio toolbar icon control with visible `:focus-visible` ring.

---

## 5. Layout, Canvas & Bilingual Architecture

- **Persistent Global Studio Shell (`WorkspaceLayout.vue`, `src/styles/shell.css`)**:
  - Compact top bar (`52px`) with collapsible sidebar rail toggle (`56px` icon rail / `232px` expanded rail), unified context switcher pill (`OrganizationSwitcher.vue`), breadcrumb trail, `Ctrl+K` Global Command Palette (`GfCommandPalette.vue`), Notifications popover (`GfNotificationsMenu.vue`), Bilingual Language Switcher (`StudioLanguageSwitcher.vue` — `EN | VI`, also surfaced inside the mobile account menu), Theme Toggle (`GfThemeToggle.vue`), and User Account disclosure.
  - Single-source-of-truth navigation: no duplicate horizontal sub-nav bars; sidebar transitions smoothly between Workspace, Organization, Project, and Account scopes without remounting the shell.
  - Independent scroll ownership via `SplitPane.vue`: viewport-locked edge-to-edge workbenches (`/graph`, `/repository`, `/scenes`) with pointer- and keyboard-resizable (`ArrowLeft`/`ArrowRight`/`Home`/`End`) dividers, width persistence, and automatic canvas reclamation when panels close.
- **Flagship Interactive Dependency Canvas (`ProjectDependencyGraphView.vue` + `src/components/graph/` + `src/features/graph/`)**:
  - Powered by `@vue-flow/core`, `@vue-flow/background`, `@vue-flow/minimap`, and `@dagrejs/dagre` (with O(V+E) topological layered fallback for >80 nodes).
  - Inspector defaults closed until a node is selected, giving the graph maximum initial space. Supports dragging individual nodes, pan/Space-pan, pointer-centered wheel zoom (`15%–300%`), single bottom-right zoom/Fit bar, `LR / TB / Radial` auto-layout, dot-grid & snap toggles, collapsible `GraphNavigator.vue`, right-click `GraphContextMenu.vue`, backend Reverse Impact Analysis, accessible `GraphTableView.vue`, and visual-only layout persistence scoped to `(userId, projectId, commitSha)`.
  - Clicking any text/source node immediately loads its **real revision-bound source code** from `GET /api/v1/projects/{id}/repository/blob` inside the resizable right `SplitPane` inspector + `StudioCodeViewer` (pure tokenized text, zero `v-html`, binary assets blocked from blob requests).
- **Complete Bilingual Experience (`en-US` & `vi-VN`)**:
  - Modular `vue-i18n@11` catalogs (`src/i18n/locales/{en,vi}/{common,feedback,public,workspace,intelligence}.ts`) plus `src/i18n/labels.ts` domain formatters (roles, statuses, severities, visibilities, Godot entity types) with automated 100% key parity tests (`src/i18n/i18n.spec.ts`), immediate reload-free switching that preserves route, viewport, selected node, and open code tabs without refetching blobs, `document.documentElement.lang` synchronization, `whitespace-nowrap` badges preventing awkward Vietnamese wraps, and `Intl` locale-aware date/number/byte formatting.
- **Responsive Visual QA**: Verified at Desktop (`1440x900`), Tablet (`768x1024`), and Mobile (`390x844`) across both English and Vietnamese in Light and Dark themes with zero horizontal overflow (`<= 4px`) (`artifacts/visual-qa-studio/`).
