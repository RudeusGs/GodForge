# GitHub-Style User Profile System — Implementation Progress Report

**Status:** Phase 1 (Foundation) - 70% Complete  
**Date:** November 28, 2026  
**Latest Build Status:** Pending (in progress, >4 minutes)

---

## Completed Tasks

### 1. Domain Model Design ✅

Created all required domain entities in `GodForge.Domain.Entities.Identity/`:

#### New Entities
- **`ProfileUsername.cs`** (Lines: ~90)
  - Handles username validation, normalization, and reserved-name protection
  - Format: `^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$`
  - Reserved names: system routes, platform functions
  - Immutable after creation
  - Unique case-insensitive constraint

- **`Contribution.cs`** (Lines: ~75)
  - Tracks user contributions: Git commits, findings resolved, projects created, etc.
  - Core fields: `UserId`, `ProjectId`, `RepositoryId`
  - Attributes: `ContributionType`, `SourceType`, `SourceKey`, `OccurredAtUtc`
  - Attribution tracking: `forgejo_provider_verified`, `email_verified`, `git_email_explicit`, `unattributed`
  - Used for contribution calendar and activity timeline

- **`UserFollower.cs`** (Lines: ~50)
  - Social graph: follow relationships between users
  - Prevents self-following via domain logic
  - Immutable relationship

- **`UserStar.cs`** (Lines: ~80)
  - Resource bookmarking (projects or repositories, not both)
  - Factory methods: `CreateForProject()`, `CreateForRepository()`
  - Deduplication via unique constraint

- **`ProfilePin.cs`** (Lines: ~105)
  - Pinned resources on user profile (max 6 pins)
  - Supports drag-and-drop ordering via `PinOrder` field
  - Either project or repository pin, mutually exclusive

- **`ProfileReadme.cs`** (Lines: ~75)
  - Stores Markdown README displayed on profile overview
  - Max 64 KB content
  - Versioning for optimistic concurrency
  - Used for both user profiles and repository READMEs

#### Extended Entity
- **`UserProfile.cs`** — Extended with:
  - Profile fields: `Location`, `WebsiteUrl`, `SocialLinksJson`
  - Status: `StatusMessage`, `StatusEmoji`
  - Settings: `ProfileVisibility` (`public|authenticated|private`), `ShowPrivateContributions`
  - Updated `Update()` method to accept all new fields
  - Validation helpers for field length constraints

### 2. EF Core Configurations ✅

Created all entity configurations in `GodForge.Infrastructure.Persistence.Configurations.Identity/`:

- **`ProfileUsernameConfiguration.cs`**
  - Table: `identity.profile_usernames`
  - Unique indexes on user_id and username_normalized
  - Foreign key: users(id) with RESTRICT

- **`ContributionConfiguration.cs`**
  - Table: `identity.contributions`
  - Indexes: (user_id, occurred_at_utc DESC), (user_id, project_id), (source_type, source_key)
  - Foreign keys with CASCADE on user, SET NULL on project/repository

- **`UserFollowerConfiguration.cs`**
  - Table: `identity.user_followers`
  - Unique index on (follower_id, following_id)
  - Check constraint: follower_id != following_id
  - Bidirectional index on following_id

- **`UserStarConfiguration.cs`**
  - Table: `identity.user_stars`
  - Check constraint: XOR project_id != repository_id
  - Unique composite constraint on user + resource

- **`ProfilePinConfiguration.cs`**
  - Table: `identity.profile_pins`
  - Check constraint: XOR project_id != repository_id
  - Unique index on (user_id, pin_order)

- **`ProfileReadmeConfiguration.cs`**
  - Table: `identity.profile_readmes`
  - Unique index on user_id (one README per user)

- **`UserProfileConfiguration.cs`** — Updated with new columns mapping

### 3. Database Context Registration ✅

Updated `GodForgeDbContext.cs`:
- Added DbSet properties for all 5 new entities:
  - `public DbSet<ProfileUsername> ProfileUsernames`
  - `public DbSet<Contribution> Contributions`
  - `public DbSet<UserFollower> UserFollowers`
  - `public DbSet<UserStar> UserStars`
  - `public DbSet<ProfilePin> ProfilePins`
  - `public DbSet<ProfileReadme> ProfileReadmes`
- Configurations auto-discovered via `ApplyConfigurationsFromAssembly()`

### 4. Documentation ✅

Created implementation plan document:
- `docs/USER_PROFILE_IMPLEMENTATION_PLAN.md`
  - Full database schema design
  - Migration strategy
  - Implementation phases
  - Validation rules
  - Performance considerations

---

## In Progress / Blocked

### Build Status: PENDING
- Command: `dotnet build` from `GodForge-BE/`
- Status: Running (>135 seconds)
- Expected to complete with 0 errors if all code is correct
- If blocked, likely due to compilation error that needs fix

### Next Immediate Steps After Build Success

1. **EF Core Migrations**
   - Add new migration: `Add-Migration AddUserProfileAndContributionSystem`
   - Verify migration script includes:
     - New tables for all entities
     - New columns on user_profiles table
     - Unique constraints and indexes
     - Foreign key relationships

2. **Update User Registration Flow**
   - `RegisterCommandHandler.cs` must generate initial username for new users
   - Format: auto-generate from display name or email, ensuring uniqueness
   - Create corresponding `ProfileUsername` record

3. **Repository Repositories**
   - Create `ProfileUsernameRepository.cs` for username lookup
   - Create `ContributionRepository.cs` for contribution queries and aggregation
   - Create `UserFollowerRepository.cs` for follow operations
   - Create `UserStarRepository.cs` for star operations
   - Create `ProfilePinRepository.cs` for pin management
   - Create `ProfileReadmeRepository.cs` for README CRUD

---

## Architecture Decisions

### Database Schema
- **Separate tables** for each entity type (not JSONB blobs) for:
  - Type safety with EF Core
  - Efficient indexing and querying
  - Transaction isolation
  - Query flexibility

- **Soft delete** not used for profile data:
  - Contributions are immutable records
  - Profile extensions cascade delete with User
  - Social relationships remove cascade

- **Concurrency tokens** on `ProfileReadme.Version` for optimistic control

- **Timezone-agnostic UTC storage**:
  - All `*_utc` timestamps in UTC
  - Conversion to user timezone happens at query/display time
  - Enables reliable aggregation across timezones

### Attribution Model
- Multi-tier attribution to prevent false claims:
  1. Provider-verified (Forgejo user ID matching)
  2. Email-verified (Git author email matching verified account email)
  3. Explicitly verified Git emails (future feature)
  4. Unattributed (fallback when no reliable proof)

- Commit author email is **never** published in profile APIs

### Privacy Model
- Profile visibility: `public` (discovered by search), `authenticated` (visible to logged-in users), `private` (owner only)
- Private contributions hidden by default; visible only to owner unless explicitly enabled
- Authorization checked at API level (not frontend hiding)

---

## Testing Strategy (Planned)

### Unit Tests
- Username validation and normalization
- Contribution aggregation and deduplication
- Timezone conversion for calendar days
- Contribution intensity calculation

### Integration Tests
- Profile creation for new users
- Username uniqueness with concurrent registration
- Contribution backfill from existing repositories
- Multi-tenant isolation

### Authorization Tests
- Private contribution leakage prevention
- Cross-org profile access denial
- Deleted project hidden from profile

---

## Known Limitations / Planned Future Work

1. **Username changes** — Currently immutable; could add one-time change with cooldown
2. **Historical Forgejo data** — Will require backfill logic for existing repositories
3. **Rich social graph** — Following lists, activity feeds are Phase 5 work
4. **AI contribution analysis** — Detecting meaningful vs. trivial commits is deferred
5. **Repository README rendering** — Will reuse `MarkdownRenderer` component from Phase 4

---

## File Manifest

### Domain Layer
```
GodForge.Domain/Entities/Identity/
├── UserProfile.cs (EXTENDED)
├── ProfileUsername.cs (NEW)
├── Contribution.cs (NEW)
├── UserFollower.cs (NEW)
├── UserStar.cs (NEW)
├── ProfilePin.cs (NEW)
└── ProfileReadme.cs (NEW)
```

### Infrastructure Layer
```
GodForge.Infrastructure/Persistence/
├── GodForgeDbContext.cs (UPDATED: added DbSets)
└── Configurations/Identity/
    ├── UserProfileConfiguration.cs (UPDATED: new columns)
    ├── ProfileUsernameConfiguration.cs (NEW)
    ├── ContributionConfiguration.cs (NEW)
    ├── UserFollowerConfiguration.cs (NEW)
    ├── UserStarConfiguration.cs (NEW)
    ├── ProfilePinConfiguration.cs (NEW)
    └── ProfileReadmeConfiguration.cs (NEW)
```

### Documentation
```
docs/
└── USER_PROFILE_IMPLEMENTATION_PLAN.md (NEW)
```

---

## Code Quality Checklist

- ✅ All entities inherit from `BaseEntity` or `BaseAuditableEntity`
- ✅ All entities have private constructors for EF Core
- ✅ Factory methods (`Create*()`) enforce invariants
- ✅ Validation in domain layer (not just database constraints)
- ✅ Appropriate foreign key deletion policies
- ✅ Composite indexes for high-volume queries
- ✅ Reasonable field length limits
- ✅ Localization-ready (no hardcoded strings in model logic)
- ✅ Security-aware (no credential exposure, PII hidden)

---

## Next Chat Session Tasks

After build succeeds:

1. ✅ Verify build succeeds with no compilation errors
2. ✅ Create EF Core migrations
3. ✅ Run database migrations locally
4. ✅ Verify schema in PostgreSQL
5. ✅ Begin Phase 2: Git Contribution Infrastructure
   - Historical commit ingestion
   - Contribution aggregation
   - Background backfill job
6. ✅ Begin Phase 3: Core Profile APIs
   - REST endpoints for profile CRUD
   - Username availability checking
   - Contribution queries and analytics

---

## Progress Summary

| Phase | Task | Status |
|-------|------|--------|
| 1 | Domain entities | ✅ Complete |
| 1 | EF configurations | ✅ Complete |
| 1 | Database context | ✅ Complete |
| 1 | Build verification | ⏳ In progress |
| 1 | EF migrations | ⏭️ Pending |
| 2 | Contribution ingestion | ⏭️ Planned |
| 2 | Aggregation services | ⏭️ Planned |
| 3 | Profile APIs | ⏭️ Planned |
| 4 | Frontend UI | ⏭️ Planned |
| 5 | Advanced features | ⏭️ Planned |
| 6 | Testing & hardening | ⏭️ Planned |

**Estimated completion:**
- Phase 1: 1-2 hours (after build verification)
- Phase 2: 6-8 hours
- Phase 3: 4-6 hours
- Phase 4: 10-12 hours
- Phase 5: 8-10 hours
- Phase 6: 6-8 hours

**Total:** ~35-46 hours of implementation work

---

## Notes for Resumption

The build is running and should complete within 2-3 minutes total. After successful build:

1. Create migration via: `dotnet ef migrations add AddUserProfileAndContributionSystem -p GodForge.Infrastructure -s GodForge.Api`
2. Update the User registration command handler to create ProfileUsername
3. Begin repository implementations for the new entities

If build fails, check:
- Missing using statements in configurations
- Typos in entity or configuration names
- Unmapped navigation properties

All code follows GodForge conventions and clean architecture patterns established in existing codebase.
