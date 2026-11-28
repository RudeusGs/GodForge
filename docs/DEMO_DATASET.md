# GodForge Demonstration Dataset Specification

This document describes the reproducible demonstration fixtures stored under `demo/fixtures/` and seeded by `scripts/seed-demo.mjs` (`npm run demo:seed`) against the isolated `godforge-demo` stack (`docker-compose.demo.yml`).

---

## 1. Organization & Demo Accounts

- **Organization**: `GodForge Demo Studio` (`godforge-demo-studio`)
- **Accounts** (created via real Mailpit OTP verification; local password generated in gitignored `.demo-state.json`, never logged or committed):
  - `lead@godforge-demo.local` — `Avery Chen (Studio Lead)` (`OrganizationOwner` / `ProjectOwner`)
  - `dev@godforge-demo.local` — `Mina Patel (Gameplay Dev)` (`OrganizationMember` / `Developer`)
  - `viewer@godforge-demo.local` — `Liam Brooks (QA Viewer)` (`OrganizationMember` / `Viewer`)
- **Safety & Idempotency Guarantee**: `scripts/seed-demo.mjs` is strictly idempotent and non-destructive. Re-running `npm run demo:seed` verifies existing demo data, creates zero duplicates, and logs out all temporary seeder sessions cleanly.

---

## 2. Sample Godot 4.3 Projects (`demo/fixtures/`)

| Project | Fixture Path | Hosted Git & Revision Flow | Demonstrated Capabilities |
|---|---|---|---|
| **Emberfall RPG** | `demo/fixtures/emberfall-rpg/` | Real Forgejo 15 private repository with **multi-commit Git history** pushed via `git push`: Commit 1 introduces a missing scene ref (`missing_crypt.tscn`) + duplicate & orphan textures (full analysis, score `92`); Commit 2 adds `missing_crypt.tscn` & updates `overworld.gd` (**real incremental Worker run**: `mode=incremental, parsed=5, reused=11, score=98, resolved=1`). | Multi-scene hierarchy (`overworld.tscn`, `player.tscn`, `hud.tscn`, `portal.tscn`, `missing_crypt.tscn`), signal connections (`health_changed`, `quest_updated`), GDScript symbols, `.tres` (`player_stats.tres`), `.gdshader` (`ember_glow.gdshader`), duplicate SHA-256 & orphan asset hygiene findings, live Gemini AI advisory, finding collaboration, MinIO Asset Vault, and async Worker PDF/JSON/CSV reports. |
| **Pixel Dungeon** | `demo/fixtures/pixel-dungeon/` | Real Forgejo 15 private repository + full Worker analysis (`score=100`). | Procedural dungeon scene (`dungeon_floor.tscn`), multi-script dependency (`dungeon_generator.gd` -> `loot_table.gd`), deterministic parser & health verification. |
| **Celestial Platformer** | `demo/fixtures/celestial-platformer/` | Real Forgejo 15 private repository + full Worker analysis (`score=100`). | Clean Godot 4.3 scene (`sky_citadel.tscn`) with `CharacterBody2D` runner controller (`runner_controller.gd`) and zero findings. |

---

## 3. Seeded MinIO Asset Vault Entries (`Emberfall RPG`)

Procedural distinct 64×64 PNG binaries uploaded to live MinIO S3 storage and verified via SigV4 SHA-256 download checks:

| Logical Path | Visibility Scope | Access Policy Verification |
|---|---|---|
| `res://assets/characters/ember_knight_portrait.png` | `project` | Readable by active project members (`Owner`, `Developer`, `Viewer`). |
| `res://assets/concepts/boss_arena_confidential.png` | `owner` | Restricted to asset owner & project owners/maintainers; hidden from `Viewer` in both Vault list and Asset Manifest. |
| `res://assets/branding/studio_emblem.png` | `organization` | Readable across active members of `GodForge Demo Studio`. |

---

## 4. Seeded Asynchronous Worker Technical Reports (`Emberfall RPG`)

Queued via `POST /api/v1/projects/{projectId}/reports` (`202 Accepted` + `Idempotency-Key`) and rendered asynchronously in `ReportExportWorkerHandler` into live MinIO object storage:
- **PDF 1.4 Comparison Report** (`Commit 1 -> HEAD`, ~5.5 KiB): verified `%PDF-1.4` header, multi-page `Page 1 of` footer, `%%EOF`, deterministic health breakdown, resolved findings, and embedded provenance.
- **JSON Machine-Readable Report** (`HEAD`): verified valid JSON with `provenance.commitSha` and deterministic `health.overallScore`.
- **CSV Findings Export** (`HEAD`): verified `StableKey,RuleCode,Category,Severity` headers and finding rows.
