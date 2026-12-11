# GodForge

**GodForge** is a web-based repository management, static analysis, architecture visualization, and Git-native collaborative delivery platform tailored specifically for **Godot Engine 4** projects.

Generic Git hosting platforms treat game projects as opaque text and binary blobs: they cannot parse Godot scene trees (`.tscn`), resource references (`.tres`), GDScript scopes and signals (`.gd`), or enforce asset storage boundaries separate from Git history. GodForge integrates hosted Git (via **Forgejo 15**) with a non-executing Godot static analysis pipeline, an interactive Dependency Canvas, an S3-backed **Asset Vault** with server-side Git push guards, and evidence-backed work item delivery.

> **Project Scope & Status:** GodForge is a graduation thesis project (*"Xây dựng hệ thống quản lý, phân tích và trực quan hóa dự án Godot Engine trên nền tảng Web"*) and engineering portfolio system verified end-to-end on local containerized infrastructure (**Graduation Ready**). It has **not** been deployed to or load-tested on a live public cloud production cluster (**Production Ready: Not Verified**). See [docs/KNOWN_LIMITATIONS.md](docs/KNOWN_LIMITATIONS.md).

---

## Core Capabilities

- **Godot-Aware Static Analysis:** Safely parses `project.godot`, `.tscn`, `.tres`, `.gd`, `.gdshader`, `.import`, and supported `.cs` metadata on immutable Git commits without executing Godot Editor or untrusted repository code.
- **GDScript Code Intelligence Studio:** Lexical tokenization, scoped symbol extraction (handling local variable shadowing and inheritance), cross-file calls, variable reads/writes, signal connections, module relationship inspection, Dependency Structure Matrix (DSM), bounded path finding, and async AI Context Pack export (`JSON`, `XML`, `Markdown`, streaming `ZIP`).
- **Interactive Dependency Visualization:** Five deterministic exploration modes (`Architecture`, `Module`, `Focus`, `Scene`, `Health`), Tarjan strongly connected component (`O(V + E)`) cycle detection, reverse impact analysis, semantic zoom, and contextual source/media inspectors.
- **Deterministic Health Assessment:** Versioned 5-category health scoring (`Structure`, `Dependency`, `Asset`, `Security`, `Maintainability`) with auditable suppressions, branch-aware finding verification (`RuleEvaluationRecord`), and bilingual explanations (`en-US` / `vi-VN`) independent of external AI providers.
- **Git-Diff Incremental Analysis:** Expands reverse-dependency closures from `git diff --name-status` with automatic fallback to full analysis on global/version changes, preserving bit-for-bit normalized equivalence with full parses.
- **Git-Native Collaborative Delivery:** Integrated `Project Plan -> Immutable Baseline -> Milestone -> Work Item -> Branch -> Commit -> Pull Request -> Inline Diff Review -> Conditional Merge -> Post-Merge Analysis -> Owner Acceptance -> Official Progress`, with field-level RBAC and non-code deliverable workflows.
- **Protected Asset Vault & Push Guard:** Private MinIO object storage with 5 visibility scopes, magic-byte quarantine, header-only `SkiaSharp` decompression-bomb caps, SVG sanitization, short-lived signed downloads (`300s` TTL), and a server-side Forgejo `pre-receive` hook blocking raw protected assets from entering Git history.
- **Optional AI Advisory & Bilingual Reports:** Server-side Gemini integration (disabled by default, secret-redacted, schema-validated, zero write authority) and async Worker-rendered technical reports (`PDF 1.4` with embedded `BeVietnamPro` Unicode font for Vietnamese, `JSON`, and formula-safe `CSV`).

---

## Screenshots

Captured from the live containerized web application (`Nginx + Vue 3 + ASP.NET Core + Forgejo 15 + PostgreSQL 16 + Worker`, `Gemini__Enabled=false`):

| Project Owner Dashboard (Dark Mode) | Interactive Studio Dependency Canvas |
|---|---|
| ![Project Dashboard](docs/assets/screenshots/02-project-dashboard.png) | ![Dependency Graph](docs/assets/screenshots/03-dependency-graph.png) |

| GDScript Code Intelligence Studio | Deterministic Health & Findings |
|---|---|
| ![Code Intelligence](docs/assets/screenshots/04-code-intelligence.png) | ![Health Report](docs/assets/screenshots/05-health-report.png) |

| Project Plan, Milestones & Timeline | MinIO Asset Vault & Quarantine |
|---|---|
| ![Project Planning](docs/assets/screenshots/07-project-planning.png) | ![Asset Vault](docs/assets/screenshots/08-asset-vault.png) |

---

## System Architecture

GodForge follows **Clean Architecture** (`Domain -> Application -> Infrastructure -> Api / Worker`) and **CQRS** (`MediatR` + `FluentValidation`) with clear source-of-truth boundaries:

```mermaid
flowchart LR
    Browser["Vue 3 + TypeScript SPA"] --> Nginx["Nginx Reverse Proxy"]
    Nginx -->|"REST /api/v1 & SignalR /hubs/workspace"| Api["ASP.NET Core API (.NET 10)"]

    subgraph CleanArch["Backend Layers (.NET 10 LTS)"]
        Api --> App["GodForge.Application\n(CQRS, Validators, RBAC)"]
        App --> Domain["GodForge.Domain\n(Entities & Invariants)"]
        Api --> Infra["GodForge.Infrastructure\n(EF Core, Parser, Git, Storage)"]
        Worker["GodForge.Worker\n(Async Pipeline & Heartbeats)"] --> App
        Worker --> Infra
    end

    Infra --> PG[("PostgreSQL 16\nBusiness Data, Outbox/Inbox")]
    Infra --> Redis[("Redis 7\nRate Limits, Cache, SignalR Control")]
    Infra --> RMQ[["RabbitMQ 3.13\nQueues, Retry & DLQ"]]
    RMQ --> Worker
    Infra --> Forgejo[("Forgejo 15\nHosted Git, PRs & Hooks")]
    Forgejo -->|"HMAC Webhooks"| Api
    Infra --> MinIO[("MinIO S3\nAsset Vault & Reports")]
    Infra -.->|"Optional Advisory Only"| Gemini["Gemini API\n(Disabled by Default)"]
```

### Source-of-Truth Boundaries
- **PostgreSQL 16:** Authoritative store for identity, tenancy, RBAC, delivery state, analysis metadata, durable job records, and transactional Outbox/Inbox.
- **Forgejo 15:** Authoritative store for hosted Git objects, refs, pull requests, branch protection, and actual merge commits.
- **MinIO:** Private binary object storage for Asset Vault versions, derived thumbnails, and rendered technical reports.
- **Redis 7 & RabbitMQ 3.13:** Ephemeral cache/rate-limiting/SignalR control backplane and durable message transport respectively (never business source of truth).

---

## Technical Highlights

- **Non-Executing Godot Parser & GDScript Resolver:** Static analysis pipeline (`GodotParserEngine`, `GdscriptCodeIntelligencePipeline`) handles `.tscn`/`.tres` resource tables, signal connections, inheritance, autoloads, and local variable shadowing while reporting unresolved dynamic dispatch truthfully.
- **Tarjan SCC & Reverse Impact Analysis:** `DependencyGraphBuilder` detects circular dependencies in $O(V + E)$ time and computes reverse-dependency closures for both impact exploration and incremental re-parsing.
- **Incremental Analysis with Equivalence Guarantee:** `ParseIncrementalAsync` pairs `git diff --name-status` with reverse-dependency expansion, symbol-index reuse on non-`.gd` commits, and mandatory full fallback on `project.godot` or parser/rule version changes.
- **Transactional Outbox / Idempotent Inbox:** Durable jobs and Forgejo permission reconciliation (`FR-27.2`) commit in the same PostgreSQL transaction as business state, preventing dual-write loss and deduplicating redelivered messages.
- **Zero-Trust Real-Time Authorization:** Active SignalR connections (`/hubs/workspace`) are revoked immediately across tabs and API instances via Redis control channel (`godforge:realtime:control`), per-delivery permission/JWT revalidation, and periodic expiry reaping.
- **Conditional Merge & Evidence-Backed Acceptance:** Pull request merges bind atomically to `ExpectedHeadCommitSha` on Forgejo 15, verify branch protection (`enable_push=false`, exclusive service merge whitelist), and enforce post-merge target-branch analysis before updating deterministic official progress.

---

## Performance Evaluation

Measured on Windows 11 (Intel Core 5 210H, 15.61 GB RAM, `.NET 10` Release, Docker Desktop) with explicit excluded warmup runs and `Gemini__Enabled=false`. Full tables and caveats are in [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

### In-Process Godot Parser: Full vs. Incremental (5 Measured Runs)

| Corpus Tier | Files (Scenes / Scripts / Assets) | Full Parse Median | Script-Edit Incremental | Script Speedup | Scene-Edit Incremental | Scene Speedup | Equivalence |
|---|---:|---:|---:|---:|---:|---:|---|
| Small | 122 (40 / 41 / 40) | `41.37 ms` | `15.42 ms` | `62.73%` | `6.83 ms` | `83.50%` | 100% Exact |
| Medium | 752 (250 / 251 / 250) | `367.17 ms` | `134.77 ms` | `63.29%` | `34.07 ms` | `90.72%` | 100% Exact |
| Large | 2,402 (800 / 801 / 800) | `512.53 ms` | `218.21 ms` | `57.42%` | `96.54 ms` | `81.16%` | 100% Exact |

*Note: Parser benchmarks measure in-process static parsing, symbol resolution, graph building, and health scoring. End-to-end repository analysis in live Worker jobs additionally includes Git fetch/checkout, RabbitMQ transport, and PostgreSQL persistence (`~314 ms–1,330 ms` on the `Emberfall RPG` fixture).*

### Live Containerized API Latency (25 Sequential Requests / Endpoint, 0% Error Rate)

- Paginated CRUD reads (Projects, Work Items, Pull Requests, Findings, Progress): **`18.24 ms – 24.26 ms` p95** (SRS target `<= 500 ms`).
- Project Dashboard (warm): **`32.40 ms` p95** (SRS target `<= 500 ms`).
- Scenes, Assets, and Dependency Graph reads: **`21.58 ms – 32.82 ms` p95** (SRS target `<= 1,000 ms`).

---

## Getting Started

### Prerequisites
- [.NET 10 SDK](GodForge-BE/global.json) (`10.0.302` or later feature band)
- [Node.js 22 LTS](GodForge-FE/package.json) & `npm`
- Docker Engine & Docker Compose v2+
- Git CLI

### 1. Configure Environment & Start Full Stack (Single Command)

```bash
cp .env.example .env
docker compose up -d --build
```

All 11 services bootstrap automatically (PostgreSQL 16 migrations, Forgejo 15 admin/service tokens via `forgejo-bootstrap`, MinIO, Redis 7, RabbitMQ 3.13, Mailpit, API, Worker, and Nginx Vue 3):

| Service | Local URL |
|---|---|
| **GodForge Web UI** | `http://localhost:8080` |
| **API Swagger / Health** | `http://localhost:15072/swagger` · `http://localhost:15072/health/ready` |
| **Forgejo 15 (Hosted Git)** | `http://localhost:3000` (SSH `localhost:2222`) |
| **Mailpit (Email OTP & Invites)** | `http://localhost:8025` |
| **MinIO Console (Asset Vault)** | `http://localhost:9001` |
| **RabbitMQ Management** | `http://localhost:15672` |

To run with external Gemini AI explicitly disabled (offline-safe mode):

```powershell
# PowerShell
$env:Gemini__Enabled='false'; docker compose up -d --build
```

```bash
# Bash
Gemini__Enabled=false docker compose up -d --build
```

### 2. Offline Demonstration Commands

```bash
npm run graduation:prepare   # Pre-build & cache images once before presenting
npm run graduation:start     # Start stack offline (--no-build --pull never, AI disabled)
npm run graduation:check     # Verify all service health endpoints
npm run graduation:stop      # Stop containers (preserves all persistent volumes)
npm run graduation:reset     # Clear demo state marker safely without deleting volumes
```

### 3. Run Automated Verification Suites

```bash
# Backend locked restore, formatting, Release build, and 502 unit tests
dotnet restore GodForge-BE/GodForge.sln --locked-mode
dotnet format GodForge-BE/GodForge.sln --verify-no-changes --no-restore
dotnet build GodForge-BE/GodForge.sln -c Release --no-restore
dotnet test GodForge-BE/tests/GodForge.UnitTests/GodForge.UnitTests.csproj -c Release --no-build
node scripts/check-dotnet-vulnerabilities.mjs

# Frontend lint, strict TypeScript typecheck, 394 Vitest unit tests, production build, and audit
npm --prefix GodForge-FE ci
npm --prefix GodForge-FE run lint
npm --prefix GodForge-FE run typecheck
npm --prefix GodForge-FE run test:unit
npm --prefix GodForge-FE run build
npm --prefix GodForge-FE audit --audit-level=high

# Controlled Playwright E2E (29 tests) and documentation link validation
npm --prefix GodForge-E2E test
npm run docs:check
```

### 4. Shutdown & Troubleshooting
- **Stop cleanly (preserving database, Git repos, and Vault assets):** `docker compose stop` (or `docker compose down` — **do not** pass `-v` unless you intentionally want to wipe local volumes).
- **OTP emails during registration:** Check Mailpit at `http://localhost:8025`. Note that `/api/v1/auth/send-otp` enforces Redis rate limiting (`3 requests / 5 min / IP`) and returns `429 RATE_LIMIT_EXCEEDED` with `Retry-After` if exceeded.
- **Nginx `502` immediately after an API restart:** Wait up to 10 seconds for Nginx dynamic Docker DNS (`valid=10s`) to refresh the container IP.

---

## Security Model

- **Authentication:** Email OTP verification, memory-only JWT access tokens (zero tokens in `localStorage`/`sessionStorage`), `HttpOnly; SameSite=Strict` refresh cookies with rotation & reuse detection, distributed Redis rate limiting, and fail-safe PostgreSQL session fallback.
- **Authorization & Multi-Tenancy:** Server-evaluated RBAC (`OrganizationOwner/Admin/Member` + `ProjectOwner/Maintainer/Developer/Reviewer/Viewer` + granular work-item governance permissions), strict cross-tenant isolation, and real-time SignalR revocation across API instances.
- **Git & Asset Safety:** SSRF/DNS-pinning checks, disabled Git hooks/symlinks/submodules, pre-checkout size limits, non-root read-only containers (`cap_drop: [ALL]`), magic-byte quarantine, SVG sanitization, and server-side Forgejo `pre-receive` push guards.
- **Production Guard:** `ProductionSecurityGuard` fails closed on startup if placeholder secrets, default passwords, or non-HTTPS URLs are used in `Production` (`docker-compose.prod.yml`).

Full details: [SECURITY.md](SECURITY.md), [docs/THREAT_MODEL.md](docs/THREAT_MODEL.md), and [docs/RBAC_MATRIX.md](docs/RBAC_MATRIX.md).

---

## Documentation Index

- [Technical Documentation Home](docs/README.md) · [SRS Overview](docs/SRS/00-overview.md) · [ADRs](docs/ADR/README.md)
- [Performance Benchmarks](docs/BENCHMARKS.md) · [Known Limitations](docs/KNOWN_LIMITATIONS.md)
- [Implementation Status](docs/IMPLEMENTATION_STATUS.md) · [Release Verification](docs/RELEASE_VERIFICATION.md) · [Release Checklist](docs/RELEASE_CHECKLIST.md)
- [Testing Guide](docs/TESTING.md) · [Live Demo Guide](docs/DEMO_GUIDE.md) · [Backup & Restore Runbook](docs/BACKUP_RESTORE_RUNBOOK.md)
- [Contributing Guidelines](CONTRIBUTING.md) · [Security Policy](SECURITY.md)
