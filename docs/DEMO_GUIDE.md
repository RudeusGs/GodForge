# GodForge Executive Live Demonstration Guide & Recovery Playbook

This guide provides a reproducible runbook to start the isolated **`godforge-demo`** stack (PostgreSQL 16, Redis 7, RabbitMQ 3.13, MinIO S3, Forgejo 15, Mailpit, GodForge API, and Background Worker), seed the **GodForge Demo Studio** dataset, deliver a structured **10–15 minute technical presentation**, and recover cleanly from any external service interruption.

---

## 1. Prerequisites

- Docker Desktop (running)
- `.NET 10 SDK`
- `Node.js 22+` and `npm`
- `Git`
- Optional: local gitignored `.env` with `GEMINI_ENABLED=true`, `GEMINI_MODEL=gemini-3.8-flash`, and `GEMINI_API_KEY=<your-key>` (if omitted, GodForge runs cleanly in deterministic-only mode with honest AI-disabled notices).

---

## 2. Pre-Demo Launch Checklist (5 Minutes Before Presenting)

```powershell
# 1. Start the isolated godforge-demo stack (preserves persistent volumes across restarts)
npm.cmd run demo:start

# 2. Seed and verify the idempotent "GodForge Demo Studio" dataset (safe to re-run)
npm.cmd run demo:seed

# 3. Verify all services, incremental analysis, MinIO Vault, and async PDF bytes
npm.cmd run demo:verify

# 4. Launch the Vite frontend pointed at the demo API (http://127.0.0.1:15072)
npm.cmd run dev:frontend:docker
```

Open **`http://localhost:5173`** in Chromium/Chrome/Edge.

### Service Endpoints (Isolated `godforge-demo` Project)
- **GodForge Web UI**: `http://localhost:5173`
- **GodForge API / Swagger**: `http://127.0.0.1:15072/swagger`
- **Forgejo 15 Hosted Git**: `http://localhost:13000`
- **MinIO S3 API / Console**: `http://127.0.0.1:19000` / `http://127.0.0.1:19001`
- **Mailpit SMTP Capture**: `http://127.0.0.1:18025`

### Demo Accounts (Generated Locally — Never Hardcoded or Logged)
`npm.cmd run demo:start` generates a unique local demo password stored strictly inside gitignored `.demo-state.json` (`demoPassword`):
- **Studio Lead (OrganizationOwner / ProjectOwner)**: `lead@godforge-demo.local`
- **Gameplay Developer (OrganizationMember / Developer)**: `dev@godforge-demo.local`
- **QA Viewer (OrganizationMember / Viewer)**: `viewer@godforge-demo.local`

---

## 3. Executive Presentation Script (10–15 Minutes)

### Segment 1 — Vision, Security Model & Authentication (1.5 min)
- **Route**: `/` -> `/login`
- Show the public Landing page explaining GodForge's core architectural invariants: Git remains the object store (Forgejo 15), PostgreSQL is business truth, repository code is **never executed**, and AI is strictly advisory.
- Sign in as `lead@godforge-demo.local`. Highlight memory-only JWT access tokens + `HttpOnly SameSite=Strict` rotating refresh cookies (reload the page later to prove seamless session restoration without `localStorage` tokens).

### Segment 2 — Multi-Tenant Workspace, Bilingual Switching, Theme Toggle & Global Search (1.5 min)
- **Route**: `/dashboard`
- Show the **GodForge Demo Studio** overview in the primary **Digital Blueprint Light** theme: 3 live Godot 4.3 projects (`Emberfall RPG`, `Pixel Dungeon`, `Celestial Platformer`), average health (`99/100`), open findings, scene/script/asset counts, and protected Vault count.
- Switch live between **English (`EN`)** and **Vietnamese (`VI`)** and toggle **Light / Graphite-Blue Dark** theme in the top bar without reload, then press **`Ctrl+K`** to demonstrate tenant-authorized global search and studio commands.
- Briefly open **Organization Settings** (`/organizations/{id}/settings`) to highlight the effective policy hierarchy (`Platform > Organization > Project`).

### Segment 3 — Project Intelligence Overview & Hosted Forgejo Repository (2 min)
- **Route**: `/organizations/{orgId}/projects/{projectId}` -> `/repository`
- Point out the 5 deterministic health categories (`Structure`, `Dependency`, `Asset Hygiene`, `Security`, `Maintainability`) and the **Revision Health Trend** SVG chart (`92 -> 98`, `+6 pts`).
- Open **Repository**: show real Forgejo 15 Hosted Git status (`Ready`, `Provider permissions confirmed`), copyable clone URL, branch selector (`main`), tree navigation, and click **`project.godot`** to inspect safe line-numbered syntax-highlighted content.

### Segment 4 — Multi-Commit Revisions & Real Incremental Worker Execution (2 min)
- **Route**: `/revisions` -> `/health`
- On **Revisions**, click **`Compare revisions`** (pre-selected Commit 1 -> HEAD). Highlight:
  - **`Score Delta: +6`** (`92 -> 98`)
  - **`Resolved Findings (1)`**: `GODOT_RESOURCE_MISSING` (`res://scenes/dungeons/missing_crypt.tscn`) resolved in Commit 2.
  - **`Scene Structural Changes`**: `+2 nodes` added in `missing_crypt.tscn`.
- On **Deterministic Health**, highlight the **`incremental`** execution badge and measured reuse metrics (**`5 parsed · 11 reused`**), proving real Git-diff incremental Worker execution with canonical equivalence (`AC-FR-26-01`).

### Segment 5 — Flagship Interactive Dependency Canvas + Source Inspector, Scene Explorer & Asset Hygiene (2.5 min)
- **Route**: `/graph` -> `/scenes` -> `/assets`
- On **Dependency Canvas**:
  - Drag a node directly on the dot-grid canvas to show smooth Figma/Stitch-style visual manipulation (visual-only — never mutates Git).
  - Use **`Zoom In`**, **`Fit to View`**, **`LR / TB / Radial`** auto-layout, and **`Focus mode`**.
  - Click **`player.gd`** to immediately inspect its **real revision-bound GDScript source code** inside the resizable right `StudioInspector` (`Read-only`, line numbers, syntax highlighting, in-file search, copy path/code).
  - Switch **`EN ↔ VI`** live while inspecting `player.gd` to show Vietnamese Studio UI (`Bản đồ phụ thuộc`, `Mã nguồn`, `Chỉ đọc`) preserving the selected node and open code tab.
  - Switch to the Inspector **`Overview`** tab and click **`Reverse impact analysis`** to isolate affected scenes (`player.tscn`, `overworld.tscn`), then toggle **`Table`** view for the accessible tabular view.
- On **Scene & Script Explorer**: open **`overworld.tscn`**, inspect the 5-node Godot hierarchy (`Overworld` -> `Terrain`, `Player`, `EmberShrine`, `HUD`), click **`View script source`** to open attached GDScript inline, show **Signal Connections**, and switch to **`Scripts (5)`**.
- On **Asset Explorer**: toggle **`Duplicates only`** to highlight real SHA-256 duplicate detection (`ember_icon.png` vs `ember_icon_copy.png`) and **`Orphans only`** (`unused_tile_orphan.png`).

### Segment 6 — Optional Gemini AI Advisory with Strict Boundaries (1.5 min)
- **Route**: `/ai-advisory`
- Emphasize the **Advisory Boundary Guarantee** banner: AI cannot modify Git commits, alter deterministic health scores, change permissions, or execute code; secrets are redacted server-side before any call.
- Show the persisted advisory provenance (`provider`, `model`, `promptVersion`, token usage) and evidence-grounded recommendations.

### Segment 7 — Findings Collaboration, MinIO Asset Vault & Viewer RBAC (2 min)
- **Route**: `/findings` -> `/vault`
- On **Findings**: show assigned finding (`Mina Patel (Gameplay Dev)`), workflow transition controls with optimistic concurrency (`v2`), and post a live review comment.
- On **Asset Vault**:
  - Show per-asset visibility scopes (`project`, `organization`, `owner`), click **`Validate checksums`** (`Manifest valid`), click **`Inspect`** to load the authorized short-lived MinIO preview image, and click **`Signed Download`** to verify real MinIO SigV4 PNG download & download audit log entry.
  - Optionally open a private window signed in as `viewer@godforge-demo.local` to prove `res://assets/concepts/boss_arena_confidential.png` (`owner`-scoped) is completely hidden from both the Vault list and the Asset Manifest, and Project Settings is denied.

### Segment 8 — Durable Worker Jobs & Async Technical Reports (1.5 min)
- **Route**: `/reports` -> `/jobs`
- On **Technical Reports**: download the Worker-rendered **`PDF`** (show multi-page `%PDF-1.4` layout with commit provenance, health breakdown, and `Page 1 of N` pagination), **`JSON`**, and **`CSV`** artifacts. Optionally queue a fresh report to show `202 Accepted` async polling.
- On **Jobs & Activity**: click **`Timeline`** on a job to inspect durable Worker attempts and stage events.

---

## 4. External Service Failure & Live Demo Recovery Procedures

| Failure Scenario | Symptom During Demo | Immediate Recovery Procedure |
|---|---|---|
| **Gemini API 503 / Quota / Offline** | AI Advisory shows `degraded` or `AI_PROVIDER_UNAVAILABLE` after 3 bounded retries. | **Do not restart.** Point directly to the **Advisory Boundary Guarantee** — deterministic health (`98/100`), graph, scenes, Vault, and PDF reports remain 100% operational. Explain that graceful degradation is a core `FR-22` / `NFR-24` design requirement. |
| **Auth Rate Limit (`429`) or Session Cap (`409`)** | Login shows too many attempts or active session limit reached after rapid rehearsal runs. | Clear only demo Redis rate-limit keys or revoke stale demo sessions without touching data:<br>`docker exec godforge-demo-redis-1 redis-cli EVAL "for _, k in ipairs(redis.call('KEYS','auth:rate:*')) do redis.call('DEL',k) end return 1" 0`<br>Or sign out cleanly via the top-right account menu (`Logout`). |
| **Forgejo 15 Container Unresponsive** | Repository browser shows transient provider error. | Restart only Forgejo while preserving volumes: `docker restart godforge-demo-forgejo-1`, then click **Refresh** in `/repository`. Note that cached analysis snapshots, scenes, health, and Vault remain readable from PostgreSQL/MinIO even while Forgejo is offline. |
| **MinIO Container Unresponsive** | Asset Vault preview or report download fails. | Restart MinIO: `docker restart godforge-demo-minio-1`. Wait 5s (`docker ps` shows `healthy`), then retry `Signed Download` or `Download PDF`. Existing objects persist on the named `godforge-demo_minio-data` volume. |
| **Worker / RabbitMQ Stall** | Queued analysis or report export stays `Processing` beyond 30s. | Restart Worker: `docker restart godforge-demo-worker-1`. Durable PostgreSQL outbox + RabbitMQ queues + stale-lease recovery automatically resume pending jobs without data loss. |
| **Full Demo Environment Check** | Unsure if all containers are healthy before walking on stage. | Run `npm.cmd run demo:verify` (read-only verification of API, revisions, incremental metrics, Vault, and PDF bytes) — completes in < 5 seconds. |

---

## 5. Safe Teardown (Preserves Persistent Volumes)

```powershell
# Stops godforge-demo containers while preserving Postgres, MinIO, and Forgejo volumes
npm.cmd run demo:stop
```

To verify full M2 Hosted Git acceptance (including SSH key revocation and Forgejo outage drills) in an isolated disposable stack:

```powershell
npm.cmd run test:m2:acceptance
```
