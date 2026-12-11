# Performance & Algorithm Evaluation Benchmarks

This report documents measured performance across GodForge's Godot static parser, incremental analysis engine, live containerized REST APIs, and GDScript Code Intelligence queries against SRS non-functional targets ([docs/SRS/07-non-functional.md](SRS/07-non-functional.md)).

## Measurement Environment

- **Host:** Windows 11, Intel Core 5 210H (12 logical cores), 15.61 GB RAM, Docker Desktop
- **Runtime:** `.NET 10 LTS` (`Release`), PostgreSQL `16-alpine`, Redis `7-alpine`, RabbitMQ `3.13`, MinIO, Forgejo `15.0.11`
- **Methodology:** Explicit excluded warmup runs prior to measured runs; median (`p50`), `p95`, and `p99` reported without cherry-picking; `Gemini__Enabled=false`.

> **Important Distinction:** Section 1 measures **in-process Godot parser & GDScript Code Intelligence execution time** (filesystem read, `.tscn`/`.tres`/`.gd`/`.import` parsing, symbol resolution, dependency graph, and deterministic health scoring). End-to-end repository analysis additionally includes Git fetch/checkout, RabbitMQ queue transport, and PostgreSQL/MinIO persistence (measured at `~314ms–1,330ms` end-to-end on the `Emberfall RPG` fixture in live Worker jobs).

---

## 1. Full vs. Incremental Godot Parser Benchmark (3 Corpus Tiers)

Executed via `IncrementalParserTests.Benchmark_FullVsIncrementalAcrossSmallMediumLargeTiers_PreservesEquivalenceAndSpeedup` (`1` excluded warmup + `5` measured runs per tier):

| Tier | Total Files | Scenes / Scripts / Assets | Symbols / Refs | Full Parse Median | Script-Edit Incremental Median | Script-Edit Speedup | Scene-Edit Incremental Median | Scene-Edit Speedup | File Re-Parse Reduction | Full == Incremental Equivalence |
|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---|
| **Small** | 122 | 40 / 41 / 40 | 241 / 360 | `41.37 ms` | `15.42 ms` | **`62.73%`** | `6.83 ms` | **`83.50%`** | `98.36%` | **100% Exact** |
| **Medium** | 752 | 250 / 251 / 250 | 1,501 / 2,250 | `367.17 ms` | `134.77 ms` | **`63.29%`** | `34.07 ms` | **`90.72%`** | `99.73%` | **100% Exact** |
| **Large** | 2,402 | 800 / 801 / 800 | 4,801 / 7,200 | `512.53 ms` | `218.21 ms` | **`57.42%`** | `96.54 ms` | **`81.16%`** | `99.92%` | **100% Exact** |

- **SRS NFR-08 Target (`>= 50%` file & median duration reduction with canonical equivalence):** **MET across all three tiers.**
- **Key Engineering Optimization Applied:** Hoisting `BuildResourceTargets()` out of the per-file loop in `GdscriptCodeIntelligencePipeline` eliminated an $O(N^2)$ allocation hotspot (cutting Large full parse from `993.92 ms` to `512.53 ms`), combined with single-pass file-size caching, direct symbol-index reuse on non-`.gd` commits, and bounded parallel `.gd` reads (`max 8`).
- **Correctness Fallback:** File renames, deletes, dependency changes, `project.godot` edits, and parser/rule-set version changes are verified to either expand reverse-dependency closure or safely fall back to full analysis (`IncrementalParserTests` **4/4 PASS**).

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

## Measurement Caveats

Live API benchmarks reflect single-client sequential baseline load on local Docker Desktop. High-concurrency production load testing (`500+` concurrent users on dedicated cloud hardware) has not been executed and remains a pre-production prerequisite.
