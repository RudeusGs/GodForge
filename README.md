# GodForge

A specialized Git and project-intelligence platform for Godot Engine development teams.

GodForge bridges the gap between raw Git repositories and game engine architecture. While generic Git hosting services treat Godot projects as opaque collections of text and binary files, GodForge provides tenant-aware project management, asset visibility boundaries, and an engine-aware analysis pipeline tailored specifically to Godot games and tools.

GodForge does not reinvent Git protocols or replace Git servers: external Git providers or self-hosted Forgejo instances serve as the authoritative Git-object storage. GodForge owns the multi-tenant collaboration layer, scene/script validation, architecture dependency graph extraction, and project health analysis.

---

## Architecture Overview

GodForge follows **Clean Architecture** and **CQRS (Command Query Responsibility Segregation)**:

```text
Browser Client (Vue 3 + TypeScript + Vite + Tailwind CSS)
                       |
                       v
         ASP.NET Core Web API (.NET 10 LTS)
         +-- MediatR CQRS Pipelines & FluentValidation
         +-- JWT Authentication & HttpOnly Session Cookies
         +-- Server-Evaluated Multi-Tenant RBAC Matrix
                       |
        +--------------+--------------+
        |              |              |
        v              v              v
  PostgreSQL 16     Redis 7       RabbitMQ 3.13
  (Business Data   (Distributed   (Asynchronous
   & Outbox)       Locks & Cache)  Job Transport)
                       |
                       v
         GodForge Background Worker (.NET 10 LTS)
         +-- Outbox Message Dispatcher
         +-- Isolated Workspace Execution
         +-- Analysis Pipeline & Engine Validation
```

### Architectural Invariants
- **Database Authority:** PostgreSQL is the source of truth for business data, tenancy, and job state. Redis is strictly for caching and distributed locks; RabbitMQ is strictly transport.
- **Tenant Isolation:** Every project belongs to exactly one organization. Effective permissions represent the intersection of platform minimums, organization policy, project role, and resource policies.
- **Untrusted Code Sandbox:** Repository contents are treated as untrusted data. GodForge never executes untrusted Godot game scripts, editor plugins, or binary extensions on host servers or worker containers.

---

## Current Implemented Functionality

### Implemented & Verified
- **Identity & Authentication (M1):** Email registration with one-time verification challenge (OTP), secure login with memory-only access tokens and `HttpOnly` `SameSite=Strict` refresh cookies, multi-device session management, remote revocation, and password recovery.
- **Organization Management, Projects & Policies (M1):** Multi-tenant organizations, server-paginated member directories (>100 members), invitations with URL token scrubbing, atomic ownership transfers, project archive/restore/deletion requests, user preferences, and hierarchical AI policy resolution (`Platform > Organization > Project`).
- **Hosted & Linked Git Integration (M2):** Real Forgejo repository provisioning, HTTPS/SSH clone & push, branch protection, tree/blob/commit browsing, signed webhooks with replay protection, outage recovery, and asynchronous external permission revocation reconciliation (`FR-27.2` / `AC-FR-27.2-02`).
- **Durable Worker & Jobs (M3):** Transactional outbox/inbox, RabbitMQ retries & DLQ admin operations, worker heartbeats, PostgreSQL advisory locks, job stage timelines, cancel/retry APIs, and SignalR `/hubs/workspace`.
- **Godot Validation, Parser, Graph, Health & Comparison (M4–M6):** Non-executing deterministic parser for `project.godot`, `.tscn`, `.tres`, `.gd`, `.cs`, `.gdshader`, `.import`; Tarjan SCC cycle detection & bounded reverse Impact Analysis graph; 5-category deterministic Health Engine with suppression; real Git-diff incremental Worker execution with canonical output equivalence; MinIO-backed revision comparison diffs; and tenant-authorized `Ctrl+K` global search.
- **Optional AI Advisory (M7):** Server-side Gemini integration (`gemini-3.8-flash` default with bounded transient retry, evidence-path allow-list, secret redaction, policy gating) verified in both live enabled and degraded/disabled modes (never alters deterministic health scores).
- **Asset Vault (M8):** Private binary asset storage via live MinIO AWS SigV4 adapter (with local fallback), executable/magic-byte quarantine checks, 5 visibility scopes (`public`, `project`, `organization`, `selected`, `owner`), short-lived signed downloads & authorized previews, download auditing, and role-filtered SHA-256 manifest validation.
- **Collaboration, Dashboard & Technical Reports (M9):** Finding assignment, versioned workflow transitions, comment threads, in-app notifications, Project Intelligence Dashboard with SVG trend chart, and async Worker-rendered PDF 1.4 / JSON / CSV technical reports with dual-point permission revalidation and provenance.
- **Observability, Retention & Live Demo (M10):** OpenTelemetry-compatible `.NET Meter` metrics, `LegalHold`-aware retention worker, Godot 4.3 demo fixtures (`demo/fixtures/`), isolated `godforge-demo` lifecycle (`npm run demo:start`, `demo:seed`, `demo:verify`, `demo:stop`), and zero-mock live E2E acceptance (`npm run test:demo:e2e`).

---

## Technology Stack

- **Backend:** .NET 10 LTS, ASP.NET Core Web API, SignalR, MediatR (CQRS), FluentValidation, Entity Framework Core 10.
- **Frontend:** Vue 3 Composition API, TypeScript (strict mode), Vite, Pinia, Vue Router, Tailwind CSS (dark-first + light-theme Developer Workspace).
- **Data & Infrastructure:** PostgreSQL 16 (relational data & outbox), Redis 7 (locks & abuse limits), RabbitMQ 3.13 (message broker), Forgejo 15 (hosted Git), MinIO / S3 SigV4 (Asset Vault), Mailpit (local SMTP capture), Docker & Docker Compose.
- **Testing & QA:** xUnit, ASP.NET Core `WebApplicationFactory` (real PostgreSQL/Redis integration), Vitest & Vue Test Utils, Playwright (Chromium E2E), dependency vulnerability audits.

---

## Current Status

| Area | Status | Verified Evidence |
|---|---|---|
| **Foundation & Runtime (M0)** | Verified | `.NET 10 LTS`, locked restores, Docker Compose, `npm.cmd run verify` (0 warnings/errors) |
| **Identity, Tenancy, Projects & Settings (M1)** | Verified | 333 unit + 171 PostgreSQL/Redis integration tests, 22 controlled E2E, 10 live E2E + 41 smoke |
| **Hosted & Linked Git (M2)** | Verified | `npm.cmd run test:m2:acceptance` (Real Forgejo 15, 169 HTTP/Git/SSH assertions, 3/3 Chromium M2) |
| **Durable Worker & Jobs (M3)** | Verified | `JobOperationsTests`, `ReportExportWorkerHandlerTests`, `M4ToM9IntegrationTests`, live Worker |
| **Godot Parser, Graph, Health & Diff (M4–M6)** | Verified | `GodotParserAndHealthEngineTests`, `IncrementalParserTests`, live `godforge-demo` (`mode=incremental, parsed=5, reused=11`), `test:demo:e2e` |
| **AI Advisory (M7)** | Verified (Live & Degraded-Safe) | `GeminiAnalysisProviderTests`, `QueuedAiPolicyTests`, `test:workspace:live` (disabled), live `godforge-demo` + `test:demo:e2e` |
| **Asset Vault (M8)** | Verified | `AssetVaultTests`, `M4ToM9IntegrationTests`, live MinIO persistence & `test:demo:e2e` PNG upload/preview/download |
| **Collaboration, Dashboard & Reports (M9)** | Verified | `CollaborationAndReportsTests`, `ReportExportWorkerHandlerTests`, `M4ToM9IntegrationTests`, live `test:demo:e2e` PDF/JSON/CSV |
| **Observability, Retention & Demo (M10)** | Verified (Local Release) | `GodForgeMetrics`, `RetentionMaintenanceService`, `DEMO_GUIDE.md`, `RELEASE_VERIFICATION.md`, `artifacts/visual-qa/` |

For the full detailed status matrix, see [docs/IMPLEMENTATION_STATUS.md](docs/IMPLEMENTATION_STATUS.md), [docs/DEMO_GUIDE.md](docs/DEMO_GUIDE.md), and [docs/RELEASE_VERIFICATION.md](docs/RELEASE_VERIFICATION.md).

---

## Getting Started Locally

### Prerequisites
- [.NET 10 SDK](GodForge-BE/global.json)
- [Node.js 22 LTS](GodForge-FE/package.json) & npm
- [Docker & Docker Compose](docker-compose.yml)
- Git

### Mode A: Local Host Development (Fast Iteration)

Run infrastructure dependencies in Docker while executing the .NET API, Worker, and Vue frontend directly on your development host:

1. **Start Infrastructure Services:**
   ```bash
   cp .env.example .env
   docker compose up -d postgres redis rabbitmq mailpit
   ```

2. **Run Backend API & Background Worker:**
   In terminal 1 (API):
   ```bash
   cd GodForge-BE
   dotnet restore
   dotnet build
   dotnet run --project src/GodForge.Api
   ```
   In terminal 2 (Worker):
   ```bash
   cd GodForge-BE
   dotnet run --project src/GodForge.Worker
   ```
   - API Swagger UI: `http://localhost:5072/swagger`
   - Local Mailbox (Mailpit): `http://localhost:8025`

3. **Run Frontend Development Server:**
   In terminal 3 (Frontend):
   ```bash
   cd GodForge-FE
   npm ci
   npm run dev
   ```
   - Web Application: `http://localhost:5173`

### Mode B: Full Containerized Backend

Run the complete backend stack (PostgreSQL, Redis, RabbitMQ, Mailpit, API, and Worker) in isolated Docker containers:

```bash
# 1. Start backend stack
docker compose -f docker-compose.backend.yml up -d --build --wait

# 2. Run Frontend configured for Docker backend (targets published port 15072)
cd GodForge-FE
npm ci
npm run dev:docker

# Alternatively, configure .env.local for standard 'npm run dev':
# Windows PowerShell: 'VITE_API_BASE_URL=http://localhost:15072/api/v1' | Set-Content .env.local
# Linux / macOS:     echo "VITE_API_BASE_URL=http://localhost:15072/api/v1" > .env.local

# 3. Stop backend stack when finished
docker compose -f docker-compose.backend.yml down
```
- Containerized API Swagger: `http://localhost:15072/swagger`
- Containerized Mailpit Mailbox: `http://localhost:18025`

### Mode C: Frontend-Only Development

To work strictly on the frontend against an existing running API instance:

```bash
cd GodForge-FE
npm ci
npm run dev
```
The frontend connects to `http://localhost:5072/api/v1` by default (configurable via `VITE_API_BASE_URL` in `.env`).

### Mode D: Automated Testing & Verification

GodForge provides comprehensive automated test suites across all layers. Detailed command references, architecture breakdowns, and scenario catalogs are documented in the [Testing and Verification Guide](docs/TESTING.md).

Quick verification commands from the repository root:

```powershell
# Full automated local verification gate (docs, containers, BE unit/integration, FE lint/test/build, browser E2E)
npm.cmd run verify

# Backend unit and integration tests only (disposable Postgres 16 & Redis 7)
npm.cmd run verify:backend

# Live browser acceptance E2E (builds API/Worker images, tests against live services without mock HTTP)
npm.cmd run test:workspace:live

# Isolated Forgejo adapter and complete HTTP/Worker/Git/browser acceptance
npm.cmd run test:m2:provider
npm.cmd run test:m2:acceptance

# Backend runtime smoke gate (41 HTTP assertions against docker-compose.backend.yml)
docker compose -f docker-compose.backend.yml up -d --build --wait
try { npm.cmd run test:backend:smoke } finally { docker compose -f docker-compose.backend.yml down }

# Documentation Markdown links validation
npm.cmd run docs:check
```

Detailed test catalogs, concurrency scenarios, and regression history are documented in the [Testing and Verification Guide](docs/TESTING.md).

---

## Technical Documentation Index

Key architecture and specification documents:
- [Product Vision](docs/PRODUCT_VISION.md) — Product requirements and differentiation.
- [System Architecture](docs/SRS/02-architecture.md) — Service boundaries, data flow, and components.
- [RBAC Matrix](docs/RBAC_MATRIX.md) — Permission model across platform, organization, and project scopes.
- [Quality Gates](docs/QUALITY_GATES.md) — Code review, build, and merge verification criteria.
- [Testing Guide](docs/TESTING.md) — Execution guide for unit, integration, and E2E suites.
- [Implementation Status](docs/IMPLEMENTATION_STATUS.md) — Current state of feature verification.
- [Implementation Plan](docs/IMPLEMENTATION_PLAN.md) — Ordered roadmap and milestone dependencies.
- [All Technical Documentation](docs/README.md) — Complete documentation index.
