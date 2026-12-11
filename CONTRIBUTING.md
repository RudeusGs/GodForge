# Contributing to GodForge

Thank you for your interest in GodForge. This repository follows strict architectural boundaries, automated quality gates, and reproducible verification practices.

## Architecture Boundaries

Maintain strict one-way dependencies across the backend solution (`GodForge-BE/GodForge.sln`):

```text
GodForge.Domain         -> (no project references)
GodForge.Application    -> GodForge.Domain
GodForge.Infrastructure -> GodForge.Application, GodForge.Domain
GodForge.Api            -> GodForge.Application, GodForge.Infrastructure
GodForge.Worker         -> GodForge.Application, GodForge.Infrastructure
```

- All backend projects target `.NET 10 LTS` (`net10.0`) with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` and locked NuGet restores (`packages.lock.json`).
- Never return Domain entities directly from API controllers; always project to typed DTOs in Application/Infrastructure.
- Enforce multi-tenant authorization inside Application handlers/services — never rely on frontend UI visibility or controller attributes alone.
- Keep heavy operations (Git sync, Godot parsing, report rendering, AI context export) asynchronous via durable PostgreSQL jobs, transactional Outbox, and RabbitMQ Worker handlers.

## Commit Message Convention

Commits are validated by `commitlint` (`commitlint.config.js`) using Conventional Commits:

```text
<type>(<scope>): <lower-case summary>
```

- **Allowed types:** `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`, `ci`, `chore`, `revert`
- **Allowed scopes:** `auth`, `user`, `project`, `repository`, `git`, `scene`, `asset`, `dependency`, `health`, `diff`, `dashboard`, `notification`, `activity`, `job`, `worker`, `queue`, `cache`, `storage`, `database`, `api`, `config`, `security`, `infra`, `test` (or omitted for cross-cutting changes)
- **Rules:** lower-case subject, header length `<= 100` characters.

## Local Quality Gates (Run Before Opening a PR)

```bash
# Backend
dotnet restore GodForge-BE/GodForge.sln --locked-mode
dotnet format GodForge-BE/GodForge.sln --verify-no-changes --no-restore
dotnet build GodForge-BE/GodForge.sln -c Release --no-restore
dotnet test GodForge-BE/tests/GodForge.UnitTests/GodForge.UnitTests.csproj -c Release --no-build
node scripts/check-dotnet-vulnerabilities.mjs

# Frontend
npm --prefix GodForge-FE ci
npm --prefix GodForge-FE run lint
npm --prefix GodForge-FE run typecheck
npm --prefix GodForge-FE run test:unit
npm --prefix GodForge-FE run build
npm --prefix GodForge-FE audit --audit-level=high

# Controlled Browser E2E & Documentation Links
npm --prefix GodForge-E2E test
npm run docs:check
git diff --check
```

## Documentation & Testing Rules

- Any behavior or schema change must include automated unit/integration tests (and cross-tenant / security regression coverage where applicable).
- Database migrations must be forward-only and tested against both an empty database and prior schema data.
- Never commit `.env` files, real API keys, tokens, private keys, or database dumps.
- See [docs/TESTING.md](docs/TESTING.md) and [docs/QUALITY_GATES.md](docs/QUALITY_GATES.md) for complete verification details.
