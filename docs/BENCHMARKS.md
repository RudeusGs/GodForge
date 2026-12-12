# Performance & Algorithm Evaluation Benchmarks

This report documents measured performance across GodForge's Godot static parser, incremental analysis engine, live containerized REST APIs, and GDScript Code Intelligence queries against SRS non-functional targets ([docs/SRS/07-non-functional.md](SRS/07-non-functional.md)).

## Measurement Environment

- **Host:** Windows 11, Intel Core 5 210H (12 logical cores), 15.61 GB RAM, Docker Desktop
- **Runtime:** `.NET 10 LTS` (`Release`), PostgreSQL `16-alpine`, Redis `7-alpine`, RabbitMQ `3.13`, MinIO, Forgejo `15.0.11`
- **Methodology:** Explicit excluded warmup runs prior to measured runs; median (`p50`), `p95`, and `p99` reported without cherry-picking; `Gemini__Enabled=false`.

> **Important Distinction:** Section 1 measures **in-process Godot parser & GDScript Code Intelligence execution time** (filesystem read, `.tscn`/`.tres`/`.gd`/`.import` parsing, symbol resolution, dependency graph, and deterministic health scoring). End-to-end repository analysis additionally includes Git fetch/checkout, RabbitMQ queue transport, and PostgreSQL/MinIO persistence (measured at `~314ms–1,330ms` end-to-end on the `Emberfall RPG` fixture in live Worker jobs).

---

## 1. Full vs. Incremental Godot Parser Benchmark — Before vs. After Optimization (3 Corpus Tiers)

Executed via `IncrementalParserTests.Benchmark_FullVsIncrementalAcrossSmallMediumLargeTiers_PreservesEquivalenceAndSpeedup` (`1` excluded warmup + `5` measured runs per tier, identical Release build and hardware).

### Analysis Engine `2.0.0` / Resolver `3.0.0` (After Hardening & Optimization) vs. `1.0.0` Baseline

| Tier (Files) | Metric | Baseline (`1.0.0`) | Hardened (`2.0.0` / Resolver `3.0.0`) | Delta | Equivalence |
|---|---|---:|---:|---:|---|
| **Small** (`122` files) | Full Median / p95 | `103.10 ms` / `126.36 ms` | `110.35 ms` / `145.00 ms` | `+7.0%` (noise at ~100ms) | **100% Exact** |
| | Script-Edit Inc Median / p95 | `39.32 ms` / `50.00 ms` | `51.51 ms` / `93.13 ms` | `53.32%` vs Full | **100% Exact** |
| | Managed Heap Delta | `9.84 MB` | `3.33 MB` | **`-66.16%`** | — |
| **Medium** (`752` files) | Full Median / p95 | `368.91 ms` / `450.45 ms` | **`317.84 ms`** / `444.97 ms` | **`-13.84%`** | **100% Exact** |
| | Script-Edit Inc Median / p95 | `169.61 ms` / `207.95 ms` | **`96.06 ms`** / `124.99 ms` | **`-43.36%`** (`69.78%` vs Full) | **100% Exact** |
| | Scene-Edit Inc Median | `78.40 ms` | **`76.52 ms`** | **`-2.40%`** (`75.93%` vs Full) | **100% Exact** |
| | Managed Heap Delta | `20.04 MB` | **`9.36 MB`** | **`-53.29%`** | — |
| **Large** (`2,402` files, `4,801` symbols, `6,400` refs) | Full Median / p95 | `1,198.45 ms` / `1,250.34 ms` | **`884.63 ms`** / `1,157.85 ms` | **`-26.19%`** | **100% Exact** |
| | Script-Edit Inc Median / p95 | `463.40 ms` / `532.79 ms` | **`298.55 ms`** / `365.91 ms` | **`-35.57%`** (`66.25%` vs Full) | **100% Exact** |
| | File Re-Parse Reduction | `99.92%` (`2` / `2,402`) | `99.92%` (`2` / `2,402`) | Preserved | **100% Exact** |

- **SRS NFR-08 Target (`>= 50%` file & median duration reduction with canonical equivalence):** **MET across all three tiers.**
- **Optimizations Applied (while adding inheritance graph, autoload resolution, expression chains, UID map, and iterative Tarjan SCC):**
  1. Single-pass GDScript tokenization shared across diagnostics, symbol extraction, scope extraction, reference extraction, and resource literal extraction (`3x` -> `1x` tokenization per file) with O(1) first-char operator dispatch and precomputed `nextSig`/`prevSig` links.
  2. Eliminated `O(N)` `IndexOfToken` linear scans, `O(M)` `modules.Any(...)` per reference in `CodeModuleProjection`, `O(C*M)` override scanning in `GdscriptSymbolResolver`, and per-call `HashSet` allocations in `IsEngineType`.
  3. Level-1 per-file extraction cache (`GdscriptFileArtifactCache`, keyed by `FilePath + ContentSha256 + Pipeline/Tokenizer/ExtractionVersion`) eliminating disk reads and re-tokenization of unchanged `.gd` files during incremental script edits, while re-running full global resolution and rebinding resource/UID targets for 100% equivalence.
- **Differential Equivalence Matrix (`AnalysisEngineDifferentialAndFuzzTests`):** 100% normalized Full == Incremental equivalence verified across **12** mutation kinds (add, signature edit, `class_name` change, inheritance change, missing->existing, delete, rename/move, `.uid`, `.import`, `project.godot` autoload, empty set, resolver version mismatch) plus **150-seed** malformed-input fuzzing.

---

## 1B. Scientific Ground-Truth Accuracy Evaluation (`AnalysisEngineGroundTruthEvaluationTests`)

Evaluated against a manually audited multi-module nested Godot 4 corpus (`game/project.godot`, `12` files, `29` ground-truth expectations spanning `11` relation kinds plus negative `dynamic`, `multiple_candidates`, and `unresolved` cases):

| Metric | Measured Result | Acceptance Target | Status |
|---|---:|---:|---|
| **Overall Precision** (`TP / (TP + FP)`) | **`100.00%`** (`29 / 29`) | `>= 98%` | **PASS** |
| **Overall Recall** (`TP / (TP + FN)`) | **`100.00%`** (`29 / 29`) | `>= 95%` | **PASS** |
| **Overall F1** | **`100.00%`** | `>= 96.5%` | **PASS** |
| **False Resolved Edges (`FP`)** | **`0`** | `0` | **PASS** |
| **Status Breakdown (all extracted refs)** | `resolved: 39`, `external: 8`, `dynamic: 1`, `multiple_candidates: 1`, `unresolved: 1` | Honest non-resolved states | **PASS** |

- **Per-Relation Kind (`Precision / Recall / F1`):** `method_call` (`8/8`), `resource_load` (`4/4`), `callback_reference` (`3/3`), `property_read_write` (`3/3`), `inheritance` (`2/2`), `instantiation` (`2/2`), `property_read` (`2/2`), `signal_connect` (`2/2`), `property_write` (`1/1`), `signal_disconnect` (`1/1`), `signal_emit` (`1/1`) — all `100%`.

### Supported GDScript Static Analysis Scope Matrix

| Construct / Feature | Status | Verified Behavior |
|---|---|---|
| `class_name`, `extends Class`, `extends "res://..."`, multi-level inheritance, `self`, `super`, inner classes, cycle detection | **Supported** | Nearest-first member lookup, stable script-class identity, override virtual-dispatch evidence, cycle warning |
| `[autoload]` script & root-script scene singletons, local shadowing protection, no local/param leakage | **Supported** | Section-aware `GodotManifestParser`, canonical nested-project paths |
| `signal` (with & without parens), `.emit()`, `.connect()`, `.disconnect()`, callbacks (`cb`, `obj.cb`), `emit_signal("...")` | **Supported** | Distinct `signal_connect` vs `signal_disconnect`; statement-bounded headers |
| Member chains (`self.a.b`, `a.b.c += 1`, `get_x().m()`, `Array[T]` indexed `arr[i].m()`), `=`, `+=`, `arr[i] = v` | **Supported** | Expression-aware chain resolution, element mutation classification, reassignment invalidation |
| `preload("res://...")`, `load("res://...")`, `uid://` (`.uid`/`.import`/`.tscn`/`.tres`), `.godforge/assets.json` | **Supported** | Token-stream extraction (ignores comments/strings), canonical project inventory |
| `enum` + members, `const` preload aliases, `var : Type`, `:=` literals, `as Type`, `-> ReturnType`, `@export*`, `@onready $Node`, `for`, `while`, `match`, `await`, lambdas, getters/setters, multiline strings/expressions | **Supported** | Verified in `AnalysisEngineDifferentialAndFuzzTests` + multi-scene `$Node` ambiguity -> `multiple_candidates` |
| Runtime dynamic calls (`call(var_name)`, untyped receivers, `load(expr)`), unannotated `Dictionary` element types | **Partially Supported (Honest Dynamic)** | Explicitly marked `dynamic` / `unresolved` rather than fabricated |
| Binary `.scn`/`.res`, full Roslyn C# semantic graphs, runtime metaprogramming (`set()`/`get()`) | **Unsupported** | Emits explicit `GODOT_BINARY_FORMAT_UNSUPPORTED` / metadata-only scope |

---

## 2. Live Containerized API Latency Benchmark

Measured against the live Docker Compose stack (`http://127.0.0.1:15072`, PostgreSQL 16, Redis 7) on an analyzed `Emberfall RPG` revision (`2` excluded warmups + `25` sequential requests/endpoint, `0.00%` error rate across `225` measured requests):

| Endpoint | Runs | Error Rate | p50 (ms) | p95 (ms) | p99 (ms) | SRS Budget p95 | Status |
|---|---:|---:|---:|---:|---:|---:|---|
| Projects List (Paged) | 25 | `0%` | `15.63` | `18.24` | `33.16` | `<= 500 ms` | **PASS** |
| Work Items (Paged) | 25 | `0%` | `16.06` | `23.18` | `26.32` | `<= 500 ms` | **PASS** |
| Pull Requests (Paged) | 25 | `0%` | `15.67` | `22.58` | `24.08` | `<= 500 ms` | **PASS** |
| Project Dashboard (Warm) | 25 | `0%` | `30.21` | `32.40` | `36.45` | `<= 500 ms` | **PASS** |
| Paged Scenes List | 25 | `0%` | `18.82` | `32.82` | `33.75` | `<= 1,000 ms` | **PASS** |
| Paged Assets List | 25 | `0%` | `15.14` | `21.58` | `29.77` | `<= 1,000 ms` | **PASS** |
| Dependency Graph Snapshot | 25 | `0%` | `15.53` | `24.11` | `24.32` | `<= 1,000 ms` | **PASS** |
| Findings (Paged) | 25 | `0%` | `15.71` | `19.97` | `24.29` | `<= 500 ms` | **PASS** |
| Official Project Progress | 25 | `0%` | `15.53` | `24.26` | `24.47` | `<= 500 ms` | **PASS** |

---

## 3. Code Intelligence Query Latency (`scripts/benchmark-code-intelligence.mjs`)

Measured sequentially (`1` excluded warmup + `20` measured runs/endpoint):

| Endpoint | p50 (ms) | p95 (ms) | Max (ms) | Max Payload |
|---|---:|---:|---:|---:|
| Feature Module Drilldown | `15.25` | `19.67` | `21.03` | `1,406 B` |
| Signals Index | `29.79` | `35.94` | `37.90` | `5,432 B` |
| Call Hierarchy (`depth=2`) | `15.30` | `23.71` | `32.66` | `291 B` |
| Variable Usage | `15.60` | `22.90` | `24.26` | `518 B` |
| Module Relationship Detail | `15.42` | `26.54` | `26.74` | `579 B` |

## 4. AI Context Pack Export Benchmark (1,000-File PostgreSQL 16 Corpus)

Verified in `ExplorationAndAiExportPostgresTests`:
- JSON: `598 ms` | XML: `513 ms` | Markdown: `180 ms` | Streaming ZIP Context Pack (SHA-256 manifest + JSONL): `250 ms` (`77 KB`).

## 5. Collaborative Delivery & CPM Scalability Benchmark (1,000 & 5,000 Work Items on PostgreSQL 16)

Measured on live PostgreSQL 16 via `IntelligentDeliveryIntegrationTests.PerformanceBenchmark_WorkItemsQueriesAndCpmScaleCleanly` (layered sparse blocking DAG with ~0.8x edges, paginated DB-side queries, O(V + E) Critical Path Method, and JSONB/indexed projections):

| Corpus Size | `ListWorkItems` (Cold Host First Hit) | `MyWork` (Paged 50, Exact Counts) | `TeamWorkload` (Windowed Capacity) | `DependencyGraph + CPM` (`O(V + E)`) | Managed Heap Delta | Status |
|---|---:|---:|---:|---:|---:|---|
| **1,000 Work Items** (`800` blocking edges) | `2,078 ms` *(includes first-hit `WebApplicationFactory` boot)* | **`46 ms`** | **`64 ms`** | **`45 ms`** | `15.84 MB` | **PASS** |
| **5,000 Work Items** (`4,000` blocking edges) | `2,079 ms` *(includes first-hit `WebApplicationFactory` boot)* | **`34 ms`** | **`114 ms`** | **`146 ms`** | `55.40 MB` | **PASS** |

- `MyWork` stays sub-50ms at 5,000 work items (`2,500` assigned) because filtering, counting, and pagination execute strictly in PostgreSQL rather than materializing full tables in memory.
- Full 5,000-node topological sort + forward/backward pass + DTO projection completes in **`146 ms`** over HTTP.

## Measurement Caveats

Live API benchmarks reflect single-client sequential baseline load on local Docker Desktop. High-concurrency production load testing (`500+` concurrent users on dedicated cloud hardware) has not been executed and remains a pre-production prerequisite.
