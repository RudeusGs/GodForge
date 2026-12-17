# API Contract: Code Intelligence (`/api/v1/projects/{projectId}/code-intelligence`)

The Code Intelligence API exposes the deterministic code-intelligence model of an **analyzed revision**. It replaces the file-level regex matching of the legacy Dependency Canvas with lexical tokenization, scoped symbol declarations, exact UTF-16 source ranges and deterministic symbol resolution.

All endpoints are read-only projections of the canonical analysis. They never recompute the analysis on the request path and never return the complete symbol graph of a project.

## 0. Invariants

| Invariant | Statement |
|---|---|
| Revision binding | Every endpoint is bound to one immutable revision. The revision is named explicitly through `commitSha` or resolved to the latest analyzed snapshot of the project. A graph, its symbols and its source therefore always describe the same commit. |
| Determinism | Relationships are produced by a versioned deterministic resolver. No LLM is authoritative for any relationship, symbol or reference. |
| No fabrication | The API never invents a symbol, a relationship or a source range. An unresolved reference is returned with its real resolution status. |
| Non-execution | No endpoint parses, compiles or executes project source. The analyzer is a pure reader of text. |
| Scope | A module edge is an aggregation of real file-level references. The aggregation is reversible: `relationships/modules/{source}/{target}` returns the exact file pairs it summarizes. |

### Coordinate convention

`CodeRange` uses **1-based physical lines** and **1-based UTF-16 columns** with an **exclusive** end position. This matches the JavaScript string model, so a client can slice the raw source directly — no byte offsets, no re-encoding.

```json
{ "startLine": 12, "startColumn": 9, "endLine": 12, "endColumn": 15 }
```

### Canonical enums

- **Symbol kinds:** `class`, `inner_class`, `function`, `method`, `static_method`, `parameter`, `member_variable`, `local_variable`, `constant`, `exported_property`, `signal`, `enum`, `enum_member`, `autoload`.
- **Reference kinds:** `method_call`, `function_call`, `property_read`, `property_write`, `property_read_write`, `class_reference`, `instantiation`, `signal_emit`, `signal_connect`, `callback_reference`, `inheritance`, `override`, `scene_script_attachment`, `resource_load`, `constant_usage`.
- **Resolution statuses:** `resolved`, `multiple_candidates`, `inferred`, `dynamic`, `unresolved`, `external`.

## 1. Authorization

Every endpoint requires an authenticated actor and the canonical `Permissions.AnalysisRead` permission **for the project resolved server-side**. Client-supplied project, organization or module identifiers are never authorization evidence.

A permission failure is reported as `404` (`ANALYSIS_NOT_FOUND` / `RESOURCE_NOT_FOUND`), never as `403`, so an unauthorized actor cannot confirm the existence of a revision.

| Permission | Effect |
|---|---|
| `Permissions.AnalysisRead` | Read any code-intelligence projection of the project. |

All endpoints are read-only: there is no `POST`, `PUT`, `PATCH` or `DELETE` in this contract.

## 2. Endpoints

### 2.1 Architecture Overview

```
GET /api/v1/projects/{projectId}/code-intelligence/architecture
```

| Parameter | Type | Notes |
|---|---|---|
| `commitSha` | string? | Optional. Omit to bind to the latest analyzed snapshot. |

Returns the derived architecture modules and their aggregated relationships. This is the default view of the Code Intelligence Studio.

```json
{
  "commitSha": "9f2c1ab",
  "projectRootPath": "res://",
  "projectName": "Demo",
  "mainScene": "res://scenes/main.tscn",
  "autoloadNames": ["GameState"],
  "parserVersion": "4.1.0",
  "resolverVersion": "4.1.0",
  "modules": [
    {
      "moduleKey": "scripts/player",
      "label": "player",
      "detectionBasis": "directory",
      "fileCount": 3,
      "sceneCount": 0,
      "scriptCount": 3,
      "resourceCount": 0,
      "assetCount": 0,
      "symbolCount": 24,
      "referenceCount": 51
    }
  ],
  "edges": [
    {
      "sourceModuleKey": "scripts/player",
      "targetModuleKey": "scripts/enemy",
      "relationKind": "method_call",
      "referenceCount": 7,
      "fileEdgeCount": 2
    }
  ],
  "symbolCount": 128,
  "referenceCount": 305,
  "unresolvedReferenceCount": 4
}
```

- `detectionBasis` states **how** the module was derived (`directory`, `script`, `scene`, …). A module is never presented without its basis.
- `edges` are deterministic module-level aggregations of file-level references. `referenceCount` is the number of underlying references; `fileEdgeCount` is the number of distinct source/target file pairs.
- `unresolvedReferenceCount` is reported explicitly so an ambiguous graph is never presented as a clean one.

**Errors:** `404 ANALYSIS_NOT_FOUND` when the revision has no analysis or the actor lacks `AnalysisRead`.

### 2.2 Symbol Search

```
GET /api/v1/projects/{projectId}/code-intelligence/symbols
```

| Parameter | Type | Notes |
|---|---|---|
| `commitSha` | string? | Optional. |
| `q` | string? | Name or qualified-name search. |
| `kind` | string? | One canonical symbol kind. |
| `moduleKey` | string? | Restrict to one module. |
| `page` | int | Default `1`. |
| `pageSize` | int | Default `50`, clamped to `1..100`. |

Returns a server-paginated symbol list. The response is the canonical `PagedResult<CodeSymbolDto>` envelope (`items`, `page`, `pageSize`, `totalCount`).

Each `CodeSymbolDto` carries `symbolId`, `filePath`, `symbolKind`, `name`, `qualifiedName`, `parentSymbolId`, `scopePath`, `declaredType`, `signature`, `declarationRange`, `identifierRange` and `moduleKey`.

**Errors:** `404 ANALYSIS_NOT_FOUND`.

### 2.3 Symbol Definition (Go to Definition)

```
GET /api/v1/projects/{projectId}/code-intelligence/symbols/definition
```

| Parameter | Type | Notes |
|---|---|---|
| `commitSha` | string? | Optional. |
| `symbolId` | string? | Exact symbol identity. |
| `qualifiedName` | string? | Qualified name, used when the id is unknown. |

```json
{
  "symbol": { "symbolId": "…", "name": "take_damage", "qualifiedName": "Enemy.take_damage", "…": "…" },
  "candidates": []
}
```

When several declarations match, **all candidates are returned** so the caller can present a candidate selector instead of silently choosing one. A qualified-name lookup that matches more than one declaration returns every match in `candidates` and leaves `symbol` empty — it never guesses.

**Errors:** `404 RESOURCE_NOT_FOUND` when nothing matches.

### 2.4 Symbol References (Find All Usages)

```
GET /api/v1/projects/{projectId}/code-intelligence/symbols/{symbolId}/references
```

| Parameter | Type | Notes |
|---|---|---|
| `commitSha` | string? | Optional. |
| `kind` | string? | Restrict to one reference kind. |
| `page` | int | Default `1`. |
| `pageSize` | int | Default `100`, clamped to `1..200`. |

```json
{
  "symbolId": "…",
  "symbolName": "take_damage",
  "qualifiedName": "Enemy.take_damage",
  "symbolKind": "method",
  "filePath": "res://scripts/enemy.gd",
  "identifierRange": { "startLine": 40, "startColumn": 9, "endLine": 40, "endColumn": 20 },
  "references": [ { "…": "CodeReferenceDto" } ],
  "isTruncated": false,
  "totalCount": 3
}
```

`isTruncated` is set when the page did not contain every reference. The client must not present a truncated page as the complete usage list.

**Errors:** `404 RESOURCE_NOT_FOUND`.

### 2.5 File Relationship Evidence

```
GET /api/v1/projects/{projectId}/code-intelligence/relationships/evidence
```

| Parameter | Type | Notes |
|---|---|---|
| `sourceFilePath` | string | Required. |
| `targetFilePath` | string | Required. |
| `commitSha` | string? | Optional. |

Returns the evidence that establishes the relationship between two files: the individual references, the declaring symbols on both sides, the reference count, the dominant relation kind and the resolution status.

```json
{
  "sourceFilePath": "res://scripts/player.gd",
  "targetFilePath": "res://scripts/enemy.gd",
  "relationKind": "method_call",
  "referenceCount": 2,
  "resolutionStatus": "resolved",
  "references": [ { "…": "CodeReferenceDto" } ],
  "sourceSymbols": [ { "…": "CodeSymbolDto" } ],
  "targetSymbols": [ { "…": "CodeSymbolDto" } ]
}
```

**Errors:** `404 RESOURCE_NOT_FOUND`.

### 2.6 Module Relationship Evidence (Aggregation Drill-Down)

```
GET /api/v1/projects/{projectId}/code-intelligence/relationships/modules/{sourceModuleKey}/{targetModuleKey}
```

| Parameter | Type | Notes |
|---|---|---|
| `sourceModuleKey` | string | Path segment. URL-encoded. |
| `targetModuleKey` | string | Path segment. URL-encoded. |
| `commitSha` | string? | Optional. |

Returns the **file relationships that underlie an aggregated module edge**. This makes the module projection reversible: an architecture edge can always be traced to the exact file pairs and the exact references it summarizes.

```json
{
  "sourceModuleKey": "scripts/player",
  "targetModuleKey": "scripts/enemy",
  "relationKind": "method_call",
  "totalReferenceCount": 7,
  "fileRelationshipCount": 2,
  "isTruncated": false,
  "fileRelationships": [
    {
      "sourceFilePath": "res://scripts/player.gd",
      "targetFilePath": "res://scripts/enemy.gd",
      "relationKind": "method_call",
      "referenceCount": 5,
      "resolutionStatus": "resolved"
    }
  ]
}
```

**Errors:** `404 RESOURCE_NOT_FOUND` when the pair has no underlying file relationships.

### 2.7 Call Hierarchy

```
GET /api/v1/projects/{projectId}/code-intelligence/call-hierarchy
```

| Parameter | Type | Notes |
|---|---|---|
| `symbolId` | string | **Required.** |
| `commitSha` | string? | Optional. |
| `depth` | int | Default `1`. Bounded traversal budget. |

Returns the bounded call hierarchy of a function, split into `callers` and `callees`. Each node carries `symbolId`, `name`, `qualifiedName`, `symbolKind`, `filePath`, `moduleKey`, `declaredType`, `resolutionStatus`, `depth` and `identifierRange`.

`isTruncated` is set when the traversal budget was exhausted. This is a **static** call graph: it does not imply that a call always executes, and the layout does not imply an execution order. The client must present it as such.

**Errors:** `404 RESOURCE_NOT_FOUND`.

### 2.8 Signal Relationships

```
GET /api/v1/projects/{projectId}/code-intelligence/signals
```

| Parameter | Type | Notes |
|---|---|---|
| `commitSha` | string? | Optional. |
| `signalName` | string? | Restrict to one signal. |

```json
[
  {
    "signalName": "died",
    "declaringFilePath": "res://scripts/player.gd",
    "declaringSymbolId": "…",
    "declaredParameters": "amount: int",
    "emissions": [ { "…": "CodeReferenceDto" } ],
    "connections": [ { "…": "CodeReferenceDto" } ],
    "callbacks": [ { "…": "CodeReferenceDto" } ],
    "receiverFilePaths": [ "res://scripts/hud.gd" ]
  }
]
```

A signal with emissions but no detected static connection is returned with empty `connections`. This is an **observation, not a defect**: runtime connections cannot be proven statically, and the API never fabricates one.

**Errors:** `404 ANALYSIS_NOT_FOUND`.

### 2.9 Variable Usage

```
GET /api/v1/projects/{projectId}/code-intelligence/variables/{symbolId}/usage
```

| Parameter | Type | Notes |
|---|---|---|
| `commitSha` | string? | Optional. |

Returns the usages of a variable or property, split into `reads`, `writes` and `readWrites`, together with `declaredType`, the declaration `filePath`, the declaration `identifierRange` and the `accessorFilePaths` that touch the symbol from other files.

**Errors:** `404 RESOURCE_NOT_FOUND`.

## 3. Source Retrieval

The API does not return source text as part of any code-intelligence response. Source is read through the canonical repository blob endpoint and correlated by the ranges above:

```
GET /api/v1/projects/{projectId}/repository/blob?commitSha={sha}&path={path}
```

This keeps a single authorization path for source access and guarantees the source shown next to a relationship is the source of the **same** revision as the relationship.

## 4. Validation & Error Model

| Condition | Result |
|---|---|
| Missing required query parameter | `400 VALIDATION_FAILED` |
| `pageSize` outside the documented clamp | Clamped silently to the documented range (never an error) |
| Unknown `commitSha` or no analysis for the revision | `404 ANALYSIS_NOT_FOUND` |
| Actor lacks `AnalysisRead` | `404 ANALYSIS_NOT_FOUND` (never `403`) |
| Unknown `symbolId` | `404 RESOURCE_NOT_FOUND` |
| No file relationship for the requested pair | `404 RESOURCE_NOT_FOUND` |

The API never returns `500` for a caller-supplied identifier that simply does not exist.

## 5. Transaction, Idempotency, Rate Limit, Audit

- **Transaction:** None. Every endpoint is a read-only projection; no endpoint writes and no endpoint spans more than one store read.
- **Idempotency:** All `GET` endpoints are naturally idempotent. Replaying a request returns the same projection for the same revision.
- **Rate limit:** Governed by the platform-wide API rate limiter; the code-intelligence routes are read-only and therefore not additionally throttled.
- **Audit:** No write occurs, so no audit event is emitted. Read access is not an audited mutation.

## 6. Test IDs

| ID | Coverage |
|---|---|
| `CI-API-001` | Architecture overview returns deterministic modules and aggregated edges for a revision. |
| `CI-API-002` | Symbol search is server-paginated, kind- and module-filterable. |
| `CI-API-003` | Definition lookup returns all candidates and never guesses between them. |
| `CI-API-004` | References endpoint reports `isTruncated` instead of presenting a partial list as complete. |
| `CI-API-005` | File relationship evidence returns the exact references and declaring symbols. |
| `CI-API-006` | Module relationship evidence returns the file pairs underlying an aggregated module edge. |
| `CI-API-007` | Call hierarchy is bounded and reports truncation. |
| `CI-API-008` | Signal explorer returns emissions, connections and callbacks without fabricating a runtime connection. |
| `CI-API-009` | Variable usage splits reads, writes and compound read-write accesses. |
| `CI-API-010` | Every endpoint returns `404` (not `403`) when the actor lacks `AnalysisRead`. |
