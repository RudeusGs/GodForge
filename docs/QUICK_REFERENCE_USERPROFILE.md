# Quick Reference — User Profile System Implementation

**Last Updated:** November 28, 2026  
**Phase:** 1/6 Complete ✅  
**Next Phase:** 2 — Git Contribution Infrastructure

---

## Current State Summary

### What's Done ✅
- 6 new domain entities (ProfileUsername, Contribution, UserFollower, UserStar, ProfilePin, ProfileReadme)
- 7 EF Core configurations with proper indexing
- 1 extended domain entity (UserProfile)
- 1 database migration generated (20261128040405_AddUserProfileAndContributionSystem)
- Build: 0 errors, 0 warnings
- Git commit: Staged (pre-commit hooks running)

### What's Next ⏭️
1. Apply migration: `dotnet ef database update`
2. Create repository implementations
3. Build contribution ingestion worker
4. Implement profile APIs
5. Build frontend profile UI
6. Add advanced features and testing

---

## Key Files Created

### Domain Layer
```
GodForge.Domain/Entities/Identity/
├── ProfileUsername.cs (90 lines)
├── Contribution.cs (75 lines)
├── UserFollower.cs (50 lines)
├── UserStar.cs (80 lines)
├── ProfilePin.cs (105 lines)
├── ProfileReadme.cs (75 lines)
└── UserProfile.cs (EXTENDED +70 lines)
```

### Infrastructure Layer
```
GodForge.Infrastructure/Persistence/Configurations/Identity/
├── ProfileUsernameConfiguration.cs (30 lines)
├── ContributionConfiguration.cs (50 lines)
├── UserFollowerConfiguration.cs (45 lines)
├── UserStarConfiguration.cs (45 lines)
├── ProfilePinConfiguration.cs (50 lines)
├── ProfileReadmeConfiguration.cs (30 lines)
└── UserProfileConfiguration.cs (UPDATED +30 lines)

GodForge.Infrastructure/Persistence/
├── GodForgeDbContext.cs (UPDATED +6 DbSets)
└── Migrations/
    └── 20261128040405_AddUserProfileAndContributionSystem.*
```

### Documentation
```
docs/
├── USER_PROFILE_IMPLEMENTATION_PLAN.md (Full architecture + DB schema)
├── PROFILE_IMPLEMENTATION_PROGRESS.md (Detailed implementation progress)
├── PHASE1_COMPLETION_SUMMARY.md (Phase 1 handoff notes)
└── PHASE1_FINAL_SUMMARY.md (This folder's completion report)
```

---

## Database Schema Quick Reference

### New Tables (identity schema)

#### profile_usernames
- `id` UUID PRIMARY KEY
- `user_id` UUID UNIQUE (foreign key → users)
- `username` VARCHAR(39)
- `username_normalized` VARCHAR(39) UNIQUE
- `created_at` TIMESTAMPTZ

#### contributions
- `id` UUID PRIMARY KEY
- `user_id` UUID (foreign key → users, CASCADE)
- `project_id` UUID (foreign key → projects, SET NULL)
- `repository_id` UUID (foreign key → repositories, SET NULL)
- `contribution_type` VARCHAR(50)
- `source_type` VARCHAR(50)
- `source_key` VARCHAR(255)
- `occurred_at_utc` TIMESTAMPTZ
- `attribution_source` VARCHAR(50)
- `created_at` TIMESTAMPTZ
- **Indexes:** (user_id, occurred_at_utc DESC), (user_id, project_id), (source_type, source_key)

#### user_followers
- `id` UUID PRIMARY KEY
- `follower_id` UUID (foreign key → users, CASCADE)
- `following_id` UUID (foreign key → users, CASCADE)
- `created_at` TIMESTAMPTZ
- **Unique:** (follower_id, following_id)
- **Constraint:** follower_id != following_id

#### user_stars
- `id` UUID PRIMARY KEY
- `user_id` UUID (foreign key → users, CASCADE)
- `project_id` UUID (foreign key → projects, CASCADE) OR NULL
- `repository_id` UUID (foreign key → repositories, CASCADE) OR NULL
- `created_at` TIMESTAMPTZ
- **Constraint:** XOR project_id/repository_id

#### profile_pins
- `id` UUID PRIMARY KEY
- `user_id` UUID (foreign key → users, CASCADE)
- `project_id` UUID (foreign key → projects, CASCADE) OR NULL
- `repository_id` UUID (foreign key → repositories, CASCADE) OR NULL
- `pin_order` INTEGER
- `created_at` TIMESTAMPTZ
- `updated_at` TIMESTAMPTZ
- **Unique:** (user_id, pin_order)
- **Constraint:** XOR project_id/repository_id

#### profile_readmes
- `id` UUID PRIMARY KEY
- `user_id` UUID UNIQUE (foreign key → users, CASCADE)
- `markdown_content` TEXT
- `version` BIGINT DEFAULT 1
- `created_at` TIMESTAMPTZ
- `updated_at` TIMESTAMPTZ

### Extended Table

#### user_profiles (7 new columns)
- `location` VARCHAR(255)
- `website_url` VARCHAR(2048)
- `social_links` JSONB
- `status_message` VARCHAR(255)
- `status_emoji` VARCHAR(10)
- `profile_visibility` VARCHAR(50) DEFAULT 'authenticated'
- `show_private_contributions` BOOLEAN DEFAULT FALSE

---

## Migration Commands

### Apply Migration
```bash
cd d:\Project\GodForge\GodForge-BE
dotnet ef database update AddUserProfileAndContributionSystem -p src/GodForge.Infrastructure -s src/GodForge.Api
```

### Verify Schema
```sql
-- List new tables
SELECT table_name FROM information_schema.tables WHERE table_schema = 'identity' AND table_name LIKE 'profile_%' OR table_name LIKE 'contribution%' OR table_name LIKE 'user_%';

-- Check user_profiles columns
SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = 'user_profiles' ORDER BY ordinal_position;
```

### Rollback (if needed)
```bash
dotnet ef migrations remove -p src/GodForge.Infrastructure -s src/GodForge.Api
```

---

## Username Validation Rules

### Format
- Pattern: `^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$`
- Length: 1–39 characters
- Case-insensitive unique
- Immutable after creation

### Reserved Names (25 protected)
admin, root, system, api, users, organizations, projects, repositories, settings, help, about, terms, privacy, contact, search, discover, trending, new, home, dashboard, workspace, profile, account, sessions, notifications, preferences, security, oauth, login, register, logout

---

## Entity Relationships

```
User (1) ──┬─→ (1) UserProfile
           │
           ├─→ (*) ProfileUsername
           ├─→ (*) Contribution
           ├─→ (*) UserFollower (as follower or following)
           ├─→ (*) UserStar
           ├─→ (*) ProfilePin
           └─→ (0-1) ProfileReadme

Project (1) → (*) Contribution (via project_id)
Repository (1) → (*) Contribution (via repository_id)
```

---

## Contribution Types (For Phase 2)

**Git-based:**
- `commit_created` — Git commit on a repository
- `repository_created` — New repository created

**GodForge-platform:**
- `project_created` — New project created
- `finding_resolved` — Health finding marked resolved
- `code_review_submitted` — Code review/feedback (future)
- `pull_request_opened` — PR opened (future)

---

## Privacy Model

### Profile Visibility
- `public` — Discoverable via search/directory
- `authenticated` — Visible to logged-in users (default)
- `private` — Only owner can view

### Private Contributions
- **Default:** Hidden from other users (show_private_contributions = false)
- **If enabled:** Aggregate counts only, never details
- **Never exposed:** Project names, commit messages, file paths

---

## Performance Considerations

### Indexes for Phase 2+
- Contribution queries: Use `(user_id, occurred_at_utc DESC)` composite
- Deduplication: Use `(source_type, source_key)` for fast lookup
- Follow operations: Use `(follower_id, following_id)` for uniqueness checks

### Timezone Handling
- **Storage:** Always UTC (OccurredAtUtc)
- **Conversion:** At display time using user's configured timezone
- **Calendar:** Daily grouping by backend, not frontend

---

## Next Session Checklist

- [ ] Apply database migration
- [ ] Verify schema in PostgreSQL
- [ ] Create repository implementations:
  - [ ] ProfileUsernameRepository
  - [ ] ContributionRepository
  - [ ] UserFollowerRepository
  - [ ] UserStarRepository
  - [ ] ProfilePinRepository
  - [ ] ProfileReadmeRepository
- [ ] Begin Phase 2: Contribution infrastructure
- [ ] Create contribution ingestion worker

---

## Build & Test Commands

### Backend Build
```bash
cd d:\Project\GodForge\GodForge-BE
dotnet build
```

### Run Tests
```bash
dotnet test  # All tests
dotnet test GodForge.UnitTests  # Unit tests only
dotnet test GodForge.IntegrationTests  # Integration tests only
```

### Format Code
```bash
dotnet format GodForge.sln
```

---

## Important Notes

1. **Username is immutable** — Design allows for future "username change requests" but initial implementation locks after creation
2. **Contributions are append-only** — Historical data cannot be deleted (for audit trail)
3. **Privacy enforcement** — Happens at API layer, not frontend
4. **Timezone UTC storage** — All timestamps in UTC, converted at display layer
5. **Deduplication by (repo, commit_hash)** — Required to prevent duplicate counting

---

## Documentation Index

| Document | Purpose |
|----------|---------|
| USER_PROFILE_IMPLEMENTATION_PLAN.md | Architecture + DB schema design |
| PROFILE_IMPLEMENTATION_PROGRESS.md | Detailed Phase 1 progress |
| PHASE1_COMPLETION_SUMMARY.md | Handoff notes to next session |
| PHASE1_FINAL_SUMMARY.md | Executive summary |
| This file (QUICK_REFERENCE.md) | Quick lookup for commands/schemas |

---

**Phase 1 Status: ✅ COMPLETE**  
**Next: Phase 2 — Git Contribution Infrastructure (6-8 hours)**
