# GitHub-Style User Profile & Contribution System — Implementation Plan

## Overview

This document outlines the implementation of a complete GitHub-style user profile and contribution tracking system for GodForge. The implementation follows GodForge's existing clean architecture, security model, and multi-tenancy principles.

## Phases

### Phase 1: Foundation — Database & Domain Models
**Status: Planning**
**Deliverables:**
- Extend `UserProfile` entity with username, profile metadata fields
- Add `Contribution` event model for tracking user contributions
- Add `UserFollower` relationship model
- Add `UserStar` relationship model  
- Create EF Core migrations
- Add database constraints and indexes

**Key Files:**
- `GodForge.Domain/Entities/Identity/UserProfile.cs` — extended
- `GodForge.Domain/Entities/Identity/Contribution.cs` — new
- `GodForge.Domain/Entities/Identity/UserFollower.cs` — new
- `GodForge.Domain/Entities/Identity/UserStar.cs` — new
- Migrations in `GodForge.Infrastructure/Persistence/Migrations/`

### Phase 2: Git Contribution Infrastructure
**Status: Planned**
**Deliverables:**
- Implement historical commit ingestion worker
- Implement contribution aggregation and deduplication
- Add background job for backfilling existing repositories
- Implement timezone-aware contribution calendar aggregation

**Key Files:**
- `GodForge.Worker/Handlers/ContributionBackfillHandler.cs` — new
- `GodForge.Application/Features/Contributions/` — new module
- Contribution aggregation services

### Phase 3: Core Profile APIs
**Status: Planned**
**Deliverables:**
- GET /api/v1/users/me/profile
- PUT /api/v1/users/me/profile
- GET /api/v1/users/{username}/profile
- GET /api/v1/users/username-availability
- Contribution and analytics endpoints

### Phase 4: Frontend Profile UI
**Status: Planned**
**Deliverables:**
- Profile layout and sidebar
- Profile tabs navigation
- Contribution calendar component
- Activity timeline component
- Project and repository listings

### Phase 5: Advanced Features
**Status: Planned**
**Deliverables:**
- Profile README with Markdown editor
- Pinned resources
- Following/followers system
- Contribution stars

### Phase 6: Hardening & Testing
**Status: Planned**
**Deliverables:**
- Authorization and privacy tests
- Performance optimization
- Localization verification
- Full E2E testing

---

## Database Schema Additions

### New Tables

#### `profile_usernames`
Tracks normalized usernames for fast lookup and uniqueness validation.

```sql
CREATE TABLE identity.profile_usernames (
    id UUID PRIMARY KEY,
    user_id UUID NOT NULL UNIQUE,
    username VARCHAR(39) NOT NULL,
    username_normalized VARCHAR(39) NOT NULL UNIQUE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL,
    FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE RESTRICT
);
```

#### `contributions`
Core event model for tracking user contributions from Git and GodForge.

```sql
CREATE TABLE identity.contributions (
    id UUID PRIMARY KEY,
    user_id UUID NOT NULL,
    project_id UUID,
    repository_id UUID,
    contribution_type VARCHAR(50) NOT NULL,
    source_type VARCHAR(50) NOT NULL,
    source_key VARCHAR(255) NOT NULL,
    occurred_at_utc TIMESTAMP WITH TIME ZONE NOT NULL,
    attribution_source VARCHAR(50) NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL,
    FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE,
    FOREIGN KEY (project_id) REFERENCES projects(id) ON DELETE SET NULL,
    FOREIGN KEY (repository_id) REFERENCES repositories(id) ON DELETE SET NULL
);

CREATE INDEX ix_contributions_user_time ON identity.contributions(user_id, occurred_at_utc DESC);
CREATE INDEX ix_contributions_user_project ON identity.contributions(user_id, project_id);
CREATE INDEX ix_contributions_source ON identity.contributions(source_type, source_key);
```

#### `user_followers`
Social graph for follow relationships.

```sql
CREATE TABLE identity.user_followers (
    id UUID PRIMARY KEY,
    follower_id UUID NOT NULL,
    following_id UUID NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL,
    UNIQUE(follower_id, following_id),
    FOREIGN KEY (follower_id) REFERENCES users(id) ON DELETE CASCADE,
    FOREIGN KEY (following_id) REFERENCES users(id) ON DELETE CASCADE,
    CHECK (follower_id != following_id)
);

CREATE INDEX ix_user_followers_following ON identity.user_followers(following_id);
```

#### `user_stars`
Resource starring for projects and repositories.

```sql
CREATE TABLE identity.user_stars (
    id UUID PRIMARY KEY,
    user_id UUID NOT NULL,
    project_id UUID,
    repository_id UUID,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL,
    CHECK ((project_id IS NOT NULL AND repository_id IS NULL) OR 
           (project_id IS NULL AND repository_id IS NOT NULL)),
    UNIQUE(user_id, COALESCE(project_id, '00000000-0000-0000-0000-000000000000'),
           COALESCE(repository_id, '00000000-0000-0000-0000-000000000000')),
    FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE,
    FOREIGN KEY (project_id) REFERENCES projects(id) ON DELETE CASCADE,
    FOREIGN KEY (repository_id) REFERENCES repositories(id) ON DELETE CASCADE
);
```

#### `profile_pins`
Pinned projects and repositories on user profile.

```sql
CREATE TABLE identity.profile_pins (
    id UUID PRIMARY KEY,
    user_id UUID NOT NULL,
    project_id UUID,
    repository_id UUID,
    pin_order INTEGER NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL,
    CHECK ((project_id IS NOT NULL AND repository_id IS NULL) OR 
           (project_id IS NULL AND repository_id IS NOT NULL)),
    UNIQUE(user_id, pin_order),
    FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE,
    FOREIGN KEY (project_id) REFERENCES projects(id) ON DELETE CASCADE,
    FOREIGN KEY (repository_id) REFERENCES repositories(id) ON DELETE CASCADE
);
```

#### `profile_readmes`
Markdown content for user profile README.

```sql
CREATE TABLE identity.profile_readmes (
    id UUID PRIMARY KEY,
    user_id UUID NOT NULL UNIQUE,
    markdown_content TEXT NOT NULL,
    version BIGINT NOT NULL DEFAULT 1,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL,
    FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);
```

### Extended Tables

#### `user_profiles`
Add additional profile fields:
- `location VARCHAR(255)`
- `website_url VARCHAR(2048)`
- `social_links JSONB` (normalized JSON with `github`, `twitter`, `linkedin`, `mastodon`)
- `status_message VARCHAR(255)`
- `status_emoji VARCHAR(10)`
- `profile_visibility VARCHAR(50)` (`public`, `authenticated`, `private`)
- `show_private_contributions BOOLEAN DEFAULT FALSE`

## Validation Rules

### Username
- Length: 1–39 characters
- Format: `^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$`
- Reserved: system usernames like `admin`, `api`, `users`, `organizations`, `projects`
- Case-insensitive uniqueness
- Immutable after creation (or allow one-time change with cooldown)

### Contribution Types
- `commit_created`
- `repository_created`
- `project_created`
- `finding_resolved`
- `pull_request_opened` (future)
- `pull_request_merged` (future)
- `code_review_submitted` (future)
- `issue_opened` (future)

### Attribution Sources
- `forgejo_provider_verified` — Forgejo provider ID
- `email_verified` — Email address match with verification
- `git_email_explicit` — Explicitly verified additional Git email
- `unattributed` — Fallback when no reliable attribution

---

## Implementation Constraints & Notes

1. **No duplicate counting** — Commits must be deduplicated by `(repository_id, commit_hash)` unique constraint in GitCommit table
2. **Timezone handling** — All contributions stored in UTC; profile user timezone determines calendar day boundaries
3. **Performance** — Use PostgreSQL aggregation for contribution counts; never load all commits into memory
4. **Historical backfill** — Must be bounded, resumable, and observable through job progress
5. **Privacy** — Private contributions hidden by default; visible only to owner unless explicitly enabled
6. **Authorization** — Every profile query enforces viewer authorization before returning data
7. **Localization** — All UI strings support Vietnamese and English

---

## Testing Strategy

- **Unit tests** for username validation, contribution aggregation, timezone conversion
- **Integration tests** for profile creation, historical backfill, cross-tenant isolation
- **Authorization tests** for private data leakage prevention
- **E2E tests** for complete user workflow

---

## Success Metrics

- All existing users receive valid usernames through migration
- Contribution calendar displays real historical data
- Profile performance remains under 500ms (90th percentile)
- Zero security regressions
- 100% feature completion for acceptance criteria
