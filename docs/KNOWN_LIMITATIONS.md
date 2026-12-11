# Known Limitations & Scope Boundaries

GodForge is a graduation thesis and engineering portfolio project verified thoroughly in local containerized environments (`GRADUATION READY`). It has **not** been deployed to or audited on a live public cloud production cluster (`PRODUCTION READY = NOT VERIFIED`).

## 1. Operational & Production Hosting Boundaries

- **Cloud Infrastructure Not Verified:** Real public TLS 1.3 termination, cloud KMS/Secret Manager integration, Kubernetes/HA autoscaling, WAF/firewalling, centralized Prometheus/Grafana/Loki alerting, and multi-user production load testing are outside local verification scope. See [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) and `docker-compose.prod.yml` for required production hardening steps.
- **Third-Party Dependency Base Images:** While built GodForge backend and frontend images are patched and audited via Docker Scout, operators deploying to production should pin fresh upstream digests for `postgres:16-alpine`, `redis:7-alpine`, and `rabbitmq:4-alpine` and consider `nginxinc/nginx-unprivileged` behind an ingress controller.
- **Frontend Dev-Only npm Advisories:** Production runtime bundles have `0` Critical and `0` High npm advisories (`npm audit --audit-level=high` passes across Root, `GodForge-FE`, and `GodForge-E2E`). Moderate dev-only ESLint/minimatch advisories remain in `devDependencies` (not shipped in `dist/`).

## 2. Git & Forgejo Integration Boundaries

- **Brokered Approval Model & Forgejo Admin Exception:** GodForge brokers Pull Request management through a managed Forgejo service account (`godforge-service`). Multi-reviewer approval counts, reviewer role checks, self-approval prohibition, and static quality gates are enforced by GodForge's Merge Gateway and backed natively on Forgejo 15 by verified direct-push denial (`enable_push=false`) and an exclusive merge whitelist (`merge_whitelist_usernames=[godforge-service]`). Forgejo site/repository administrators remain exempt (`apply_to_admins=false`, explicitly surfaced and audited). Native Forgejo `required_approvals >= 1` would require per-user Forgejo OAuth tokens (deferred post-graduation).
- **Pull Request Pagination Cap (`2,000` Entries):** PR changed-file and commit retrieval is bounded to 20 pages × 100 items (`2,000`). PRs exceeding that limit return explicit `filesComplete=false` / `commitsComplete=false` flags with a UI completeness warning and fail closed (`409 PR_DIFF_TRUNCATED`) for unretrieved inline anchors.
- **Read-Only External Linked Repositories:** External Git repositories without managed write credentials expose truthful read-only browsing and analysis capabilities without advertising unavailable branch creation, PR merge, or server-side push guards.
- **Protected Asset Push Guard Volume Mount:** Installing Forgejo `pre-receive` hooks (`ADR 0014`) requires mounting the Forgejo repository root into the API container; multi-host cloud deployments would require shared storage or a Forgejo sidecar agent.

## 3. Asset Vault & Signed URL Boundary

- **Stateless S3 Signed URL TTL Window (`300s`):** Pre-signed MinIO download URLs cannot be individually revoked prior to their 5-minute TTL expiration without rotating signing keys. Mitigated by short TTL, RBAC + download audit logging prior to issuance, and an authenticated `/content` proxy endpoint that checks live RBAC on every request.
- **Git History Immutability:** Files previously committed to public Git history cannot be retroactively made private by hiding paths; sensitive assets must be guarded via Protected Asset Push Guard and stored in Asset Vault.

## 4. Godot Analysis, AI & Feature Extensions

- **Text-Format Godot 4 Focus:** Parses `project.godot`, `.tscn`, `.tres`, `.gd`, `.gdshader`, `.import`, `.uid`, and supported `.cs` metadata without executing untrusted code. Binary `.scn`/`.res` formats emit an explicit `GODOT_BINARY_FORMAT_UNSUPPORTED` diagnostic (downgrading rule coverage to `partial`), and full Roslyn C# semantic symbol graphs are deferred.
- **Dynamic GDScript Dispatch & Virtual Overrides:** Runtime-computed `call(var_name)`, untyped receivers, reassigned inferred variables, or dynamic `load(expr)` targets cannot be statically proven and are transparently reported as `dynamic`/`unresolved` rather than fabricated. When a method call resolves statically to a base-class method overridden by a subclass in the revision, virtual dispatch is flagged in evidence rather than claiming a guaranteed runtime implementation.
- **Multi-Project Repository Selection:** Repositories containing multiple Godot projects isolate symbol, resource, and autoload namespaces strictly to the shallowest discovered project root (`segment depth`, tie-breaking deterministically with an explicit `GODOT_PROJECT_ROOT_AMBIGUOUS` warning when multiple roots share the shallowest depth); user-selectable root switching per project is deferred.
- **Media Preview Extensions:** Raster images, Godot SpriteSheets/TileSets, sanitized SVGs, and audio playback are supported; 3D `.glb`/`.gltf` WebGL turntable previews and audio waveform peaks are deferred.
- **Authentication & AI Extensions:** Multi-factor authentication (`FR-01.6`) is a documented post-graduation extension. External Gemini AI Advisory is strictly optional and depends on operator API quota; when `Gemini__Enabled=false` or upstream errors occur, GodForge degrades cleanly without affecting deterministic Health Scores or Collaborative Delivery.
