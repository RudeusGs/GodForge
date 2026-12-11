# Security Policy & Architecture

GodForge is designed around defense-in-depth for multi-tenant Git hosting, untrusted Godot repository parsing, private asset storage, and Git-native collaborative delivery.

## Security Model Summary

### 1. Authentication & Session Hygiene
- Email verification via 6-digit OTP challenge before account activation.
- Short-lived JWT access tokens kept strictly in SPA memory (never persisted in `localStorage` or `sessionStorage`).
- Refresh tokens stored in `HttpOnly; SameSite=Strict` cookies (`Secure` outside local HTTP development) with token rotation and family-wide reuse detection.
- Distributed Redis-backed rate limiting (`HTTP 429` + `Retry-After`) on authentication endpoints (`login`, `send-otp`, `register`, `forgot-password`, `reset-password`, `refresh`) with uniform `202` responses to prevent account enumeration.
- Session validation falls back safely to PostgreSQL (`user_sessions` + `users.deleted_at IS NULL`) when Redis is temporarily unavailable.

### 2. Multi-Tenant Isolation & RBAC
- Every project belongs to exactly one organization; active project membership requires active membership in the parent organization.
- Organization removal or suspension atomically revokes all project memberships in the same PostgreSQL transaction, flags unfinished work items for reassignment, schedules Forgejo collaborator revocation (`FR-27.2`), and terminates active SignalR subscriptions immediately across API instances via Redis control channel (`godforge:realtime:control`) plus per-delivery re-authorization.
- Unauthorized cross-tenant access is masked without existence oracles (`404` across project resources; uniform `403` pre-lookup on `/repository`).
- Organization administrators do not automatically receive private repository source, asset, or analysis access unless explicitly granted a project role.
- Collaborative Delivery enforces granular field-level authorization separating execution updates from governance mutations (reviewer/acceptance owner selection, official estimates, workflow mode, plan scope, mandatory delivery evidence, and acceptance).

### 3. Repository & Static Analysis Sandboxing
- Repository content is treated as hostile input. GodForge **never executes** untrusted Godot projects, GDScript, C#, shaders, editor plugins, or native extensions.
- Git operations enforce scheme/host allowlists, private-network SSRF checks (`IsRestrictedAddress`), DNS pinning (`http.curloptResolve`), disabled HTTP redirects, safe `ArgumentList` invocation, hardened flags (`core.symlinks=false`, `core.hooksPath`, `submodule.recurse=false`, `protocol.file.allow=never`, `fetch/transfer.fsckObjects=true`), pre-checkout blob-size/file-count enforcement (`git ls-tree -r -l -z`), and active disk monitoring (`250ms` interval).
- Backend API and Worker containers run non-root (`uid=1000`), read-only root filesystem, dropped Linux capabilities (`cap_drop: [ALL]`), and without Docker socket access.

### 4. Asset Protection & Media Preview
- Protected assets live in private MinIO storage with 5 visibility scopes (`public`, `project`, `organization`, `selected`, `owner`), short-lived signed download URLs (`300s` TTL), and download audit logs.
- Uploaded files undergo extension allowlisting, magic-byte validation/quarantine, header-only `SkiaSharp.SKCodec` decompression-bomb caps (`20MB` / `8192px` / `32MP`), and strict SVG XML sanitization (no DTD, `<script>`, event handlers, or external references).
- Server-side Forgejo `pre-receive` hook (`pre-receive.d/godforge-protected-assets.sh`) inspects both newly introduced Git blobs and added/modified/copied/renamed paths across the full pushed commit range to reject raw protected asset bytes before acceptance.

### 5. Optional AI Advisory Boundary
- Gemini AI integration is strictly server-side, optional, and advisory-only (`Gemini__Enabled=false` by default).
- Sensitive files (`.env*`, `.pem`, `.key`, `id_rsa`) are excluded and remaining excerpts pass through `SecretRedactor` before any external call.
- AI output is validated against a strict JSON schema and revision file allowlist and has zero write authority over Git, code, permissions, assets, jobs, or deterministic Health Scores.

### 6. Production Configuration Fail-Closed Guard
- When `ASPNETCORE_ENVIRONMENT=Production` / `DOTNET_ENVIRONMENT=Production`, `ProductionSecurityGuard` refuses to boot if placeholder JWT/hashing/encryption keys, default local database/broker/storage passwords, non-HTTPS `Frontend:BaseUrl`, local HTTP Forgejo overrides, or private-network Git remotes are enabled.

## Reporting a Vulnerability

If you discover a security issue in this repository, please do not open a public issue containing exploit details or credentials. Report it privately through GitHub Security Advisories on this repository with reproduction steps, affected component paths, and impact assessment.

For detailed threat analysis and controls, see [docs/THREAT_MODEL.md](docs/THREAT_MODEL.md) and [docs/SRS/06-security.md](docs/SRS/06-security.md).
