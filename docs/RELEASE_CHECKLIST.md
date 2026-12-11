# Production Release Checklist

- **Last Verified:** 2026-12-11
- **Graduation Readiness:** **`YES`** (Local Docker Compose / Defense Scope — see [KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md))
- **Production Readiness:** **`NOT VERIFIED` (`NO`)** — Items marked `[ ]` require execution on a real target production environment before public launch.

- [ ] Tagged immutable build artifacts in production container registry (pin fresh upstream `postgres`/`redis`/`rabbitmq` digests; built `godforge-api`, `godforge-worker`, `godforge-frontend` all verified **`0C / 0H / 0M / 0L`** via Docker Scout).
- [ ] Production database pre-migration backup completed.
- [x] Migration tested from empty schema and prior schema copy (`28` migrations, `HasPendingModelChanges() == false`, `5/5` migration tests PASS).
- [ ] Production secrets injected from external Secret Manager / KMS (`ProductionSecurityGuard` verified fail-closed in `Production` mode; rotation owners to be assigned on target cloud).
- [ ] Production TLS 1.3 certificates, trusted proxy CIDRs, CORS allowlist, and rate limits verified on target public domain (locally verified in [SECURITY.md](../SECURITY.md)).
- [x] Forgejo webhook HMAC/replay protection, branch protection (`enable_push=false`, exclusive `merge_whitelist_usernames=[godforge-service]`), Protected Asset Push Guard (incl. duplicate-blob/rename bypass fix), and permission reconciliation verified against real Forgejo 15.0.11.
- [x] RabbitMQ queues, DLQ, Outbox/Inbox durability, and Worker/RabbitMQ/Redis fault-injection recovery verified locally (`6/6` drills PASS); production Prometheus/Grafana dashboards pending cloud rollout.
- [x] MinIO bucket privacy, magic-byte quarantine, Signed URL TTL (`300s`), and download audit log verified locally ([SECURITY.md](../SECURITY.md)).
- [x] PostgreSQL 16, Forgejo 15, and MinIO synchronized 3-tier backup & restore drill passed (`RTO 3.72s`).
- [x] Security regression suite passed (SignalR multi-instance revocation `4/4`, PR approval consistency, CSV formula neutralization, Git size/flag hardening, zero High/Critical NuGet & npm CVEs, Push Guard bypass fix, native PostgreSQL JSONB `My Work` query, 14-API cross-tenant audit).
- [ ] Multi-user high-concurrency production load test executed on production-like cloud hardware (local baseline benchmark verified `max p95 = 32.82ms` and `57%–91%` incremental parser speedup in [BENCHMARKS.md](BENCHMARKS.md)).
- [ ] Production rollback/forward-fix decision and release owner documented.
- [ ] Production incident channel and on-call contacts ready.
- [x] Portfolio README, technical documentation, demo runbook, and external graduation defense package prepared.
