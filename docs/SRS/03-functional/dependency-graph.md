# Dependency Graph and Impact Analysis

## Purpose

Build and visualize directed relationships among Godot scenes, scripts, resources and assets.

## Actors

Viewer and higher roles; Worker generates graph.

## Requirements

| ID | Requirement | Priority |
|---|---|---|
| FR-11 | Generate versioned dependency graph | Must |
| FR-11.1 | Filter, search and traverse direct/multi-hop relationships | Must |
| FR-11.2 | Detect missing and cyclic relationships | Must |
| FR-11.3 | Calculate reverse impact for changed files | Must |
| FR-11.4 | Visualize the dependency graph through four deterministic exploration modes | Must |
| FR-11.5 | Adapt node and edge detail to the current zoom tier without visual flicker | Must |
| FR-11.6 | Group the graph into collapsible module containers with deterministic ordering | Must |
| FR-11.7 | Overlay deterministic health findings on graph nodes | Must |
| FR-11.8 | Render every relation, mode, tier and metadata label in English and Vietnamese | Must |

## Main flow

1. Parser emits normalized entities/references.
2. Graph builder creates typed nodes for scenes, resources, assets, GDScript and Godot C# scripts, then preserves script edge semantics (`extends`, `preload`, `load`).
3. API returns a bounded subgraph based on root/filter/depth.
4. UI renders an interactive 2D Dependency Canvas (`@vue-flow/core` + `@dagrejs/dagre` LR/TB/Radial + O(V+E) layered fallback for >80 nodes) inside `SplitPane.vue` panes supporting node dragging, pan/Space-pan, pointer-centered zoom (`15%–300%`), `Fit to View`, Minimap, Focus Mode, context menu, scoped visual-only layout persistence (`godforge-graph-prefs:v1:{userId}:{projectId}:{shortSha}`), and an accessible tabular alternative (`GraphTableView.vue`). The right inspector defaults closed until a node is selected and reclaims full canvas width when closed.
5. Selecting any non-binary text/source node (`.gd`, `.cs`, `.tscn`, `.tres`, `.gdshader`, `project.godot`) opens the resizable right `SplitPane` inspector (`GraphInspectorContent.vue` + `StudioCodeViewer.vue`) and immediately fetches its real revision-bound file content via `GET /api/v1/projects/{id}/repository/blob?commitSha={sha}&path={path}` via `useGraphSource.ts`, with monotonic race-condition cancellation, bounded tab caching cleared on project/revision switch, preservation across EN↔VI and Light↔Dark toggles without refetch, and strict exclusion of binary/missing nodes from blob requests.
6. Incremental analysis uses reverse graph to expand affected scope.

## Visual Architecture Explorer

The Dependency Canvas is exposed as a **Visual Architecture Explorer** built on four deterministic
client-side projections of the same revision-bound graph payload. All exploration modes reuse the
existing `GET /revisions/{sha}/graph` endpoint and the existing `analysis.read` permission — no new
backend endpoint, permission or payload is introduced by this capability.

### Exploration modes (`FR-11.4`)

| Mode | Purpose | Root required | Health data | Module grouping | Refetch |
|---|---|---|---|---|---|
| `hierarchy` | Full revision graph laid out by relationship depth | No | No | No | No |
| `module` | Nodes bucketed into collapsible module containers | No | No | Yes | No |
| `focus` | Bounded neighbourhood around the selected node | Yes | No | No | Yes |
| `health` | Nodes coloured by deterministic health findings | No | Yes | No | No |

Mode definitions live in `GodForge-FE/src/features/graph/graphModes.ts`. `hierarchy`, `module` and
`health` are pure client-side projections of the already-loaded payload and therefore never trigger a
backend refetch; only `focus` changes the graph root and therefore refetches.

### Zoom tiers and hysteresis (`FR-11.5`)

Node chrome adapts to three zoom tiers — `low`, `normal`, `high` — resolved by
`GodForge-FE/src/features/graph/zoomHysteresis.ts`:

- Tier boundaries: `ZOOM_LOW_THRESHOLD = 0.52`, `ZOOM_HIGH_THRESHOLD = 1.32`.
- A dead-band of `ZOOM_HYSTERESIS_MARGIN = 0.06` is applied **in the direction of travel**, so a
  tier only changes once the zoom clears its threshold by the margin. Without this, a user parked
  exactly on a boundary causes continuous re-rendering as the value oscillates across it.
- The tier is carried in the shared `BlueprintNodeData` shape rather than a per-node `zoom` field,
  so a tier change repaints the node set once instead of invalidating each node individually.

### Module grouping and collapse (`FR-11.6`)

`GodForge-FE/src/features/graph/modulePaths.ts` derives a module assignment from each node's path,
truncated to the tail `MAX_MODULE_DEPTH = 2` segments. Module keys are always sorted
**lexicographically**, never by insertion order, so the canvas is byte-identical for identical input
regardless of the order in which the backend returned nodes.

Module Mode renders each bucket as a `GraphModuleGroupNode.vue` container. Collapsed modules are
tracked in a `collapsedModules: Set<string>` and projected out of the render tree; the underlying
graph state is untouched, so expanding a module restores the original positions without a refetch.
Layout is computed per module and the module bands are stacked in lexicographic order, which keeps
placement deterministic and overlap-free.

### Health overlay (`FR-11.7`)

Health Mode loads the deterministic health report for the current revision through the existing
`intelligenceApi.getHealth` endpoint and colours nodes by the worst severity among their findings
(`low`, `medium`, `high`, `critical`). Findings that could not be loaded resolve to an empty set
rather than a fabricated "no issues" state, and the navigator exposes a findings chip so the count is
always visible. Findings are matched to nodes on the normalized repository path, because the health
report scopes findings by a plain path while nodes are keyed by a `res://` key.

### Viewport culling

`GodForge-FE/src/features/graph/graphLayout.ts` exposes `computeViewportBounds` and
`isNodeWithinBounds`. Nodes outside the current viewport rectangle are removed from the VueFlow
render tree only — the graph model, layout and selection state remain complete, so panning back
reveals the nodes without a refetch.

### Node and edge rendering

- `EnhancedDependencyNode.vue` dispatches to a type-specific body (`scene`, `script`, `asset`,
  `resource`, `shader`, `missing`) and renders a health badge when Health Mode is active.
- `GraphRelationEdge.vue` renders the edge path and the localized relation name for the seven
  canonical parser relations — `instances`, `attaches`, `uses`, `references`, `extends`, `preload`,
  `load`. Vue Flow resolves edge slots as `edge-${type}`, so the label is produced by a dedicated
  edge component registered on the `VueFlow` instance rather than by a generic slot. The component
  is marked raw so Vue does not wrap it in a reactive proxy.
- Resource classification resolves `.gdshader`/`.shader` **before** `.tres`/`.res`, and `.res` is
  recognized as a resource type.
- Node metadata (public method count, signal count, exported property count, scene node/connection
  counts, asset size, `extendsType`) is loaded lazily per node through `loadNodeDetail` and cached in
  `nodeDetailCache`. A count the backend does not provide stays `undefined` and renders as an em dash
  — never as a fabricated `0`. The cache survives locale switching and is cleared only when the
  project or revision changes.
- Missing nodes never trigger a blob request; the existing `isBinaryAssetPath` guard is preserved.

### Localization (`FR-11.8`)

All relation labels, mode names and descriptions, zoom tier names, health severities and node
metadata labels are defined in `GodForge-FE/src/i18n/locales/en/intelligence.ts` and mirrored with
100% key parity in `GodForge-FE/src/i18n/locales/vi/intelligence.ts`.

## Error and edge cases

- Node/edge limit exceeded.
- Missing target reference.
- Cycle detected.
- Baseline graph unavailable for impact analysis.
- Health report unavailable in Health Mode — the mode degrades to an uncoloured graph rather than an
  error state.
- Node metadata unavailable — the affected inspector field renders as an em dash.
- Module assignment cannot be derived from a node path — the node falls back to an unnamed module
  bucket instead of being dropped.

## Authorization and security

- Graph queries are project/revision scoped.
- Never return protected asset download URLs in graph payload.
- Limit depth and node count to prevent denial of service.
- The Visual Architecture Explorer introduces no new endpoint and no new permission; every request it
  makes is an existing project-scoped `analysis.read` call, and tenant ownership is verified
  server-side.

## Async processing and idempotency

- No module-specific durable job is created by read operations.
- Writes, where present, use normal transaction/concurrency rules and do not perform hidden heavy work.

## Acceptance criteria

- `AC-FR-11-01`: Same metadata version yields same canonical graph.
- `AC-FR-11-02`: Missing/cyclic edges are represented with evidence.
- `AC-FR-11-03`: Impact results are validated against full-analysis corpus.
- `AC-FR-11-04`: Module ordering is lexicographic and identical for identical input, independent of
  node insertion order.
- `AC-FR-11-05`: Zoom tier transitions never oscillate at a boundary; a tier change requires the
  zoom to clear the threshold by the hysteresis margin.
- `AC-FR-11-06`: Graph layout for 100 nodes completes under 1000 ms and a zoom tier change repaints
  the node set under 100 ms.
- `AC-FR-11-07`: English and Vietnamese locale files have 100% key parity for the graph namespace.

## Related API

- `GET /revisions/{sha}/graph`, impact and export endpoints
- `GET /revisions/{sha}/health` — reused for the Health Mode overlay

## Related data

- `analysis.dependency_graph_snapshots`, `analysis.dependency_graph_nodes`, `analysis.dependency_graph_edges`

## Tests and observability

- Test suite: `TC-GRAPH-*`, including canonical output, cycles, missing edges, impact and bounds.
- Frontend unit suites: `graphLayout.spec.ts` (module determinism, 100+ node layout, cycle safety,
  viewport culling), `nodeVisuals.spec.ts` (classification and detail mapping), `relationLabels.spec.ts`
  (7-relation coverage and i18n key existence), `zoomHysteresis.spec.ts` (boundaries, oscillation,
  hysteresis), `modulePaths.spec.ts` (derivation and collapse projection), `graphModes.spec.ts`
  (mode definitions and bilingual coverage), `useGraphSource.spec.ts` (detail caching, page size,
  missing-node suppression), `graphI18nParity.spec.ts` (EN/VI key parity), `GraphRelationEdge.spec.ts`
  (localized relation rendering), `ProjectDependencyGraphView.spec.ts` (mode switching, zoom tier,
  health data, module collapse).
- Metrics: node/edge count, graph build/query latency, truncation and impact-analysis fallback.
- Large-graph tests enforce depth/node limits.
