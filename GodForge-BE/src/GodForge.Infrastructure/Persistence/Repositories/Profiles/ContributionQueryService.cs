using System.Globalization;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories.Profiles;

/// <summary>
/// Authoritative contribution calendar, analytics, activity overview, developer insights, and timeline service.
/// Key invariants:
/// - Default heatmap dataset is strictly Git contributions (identity.contributions where Category == "git"), never double-counted.
/// - GodForge Developer Insights is kept separate and strictly allowlists user-initiated development actions.
/// - Unauthorized private resources NEVER leak ProjectId, OrganizationId, RepositoryId, names, hashes, or metadata.
/// - Date bucketing respects validated profile/requested timezone and excludes future contributions.
/// </summary>
public sealed class ContributionQueryService(
    GodForgeDbContext context,
    ProfileAuthorizationHelper auth,
    IClock clock) : IContributionQueryService
{
    public async Task<ContributionCalendarDto?> GetContributionCalendarAsync(
        Guid targetUserId,
        Guid? viewerId,
        ContributionQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (_, profile, _, isOwner) = loaded.Value;
        var tz = ProfileValidationRules.ResolveTimeZoneOrUtc(query.Timezone ?? profile?.Timezone, out var tzId);
        var nowUtc = clock.UtcNow;
        var todayLocal = TimeZoneInfo.ConvertTime(nowUtc, tz).Date;

        var (rangeMode, selectedYear, startLocalDate, endLocalDate, startUtc, endUtc) =
            ComputeDateWindow(query.RangeMode, query.Year, todayLocal, tz);

        var visibleProjectIds = await auth.GetVisibleProjectIdsAsync(targetUserId, viewerId, isOwner, cancellationToken);
        var includeAnonymousPrivate = isOwner || (profile?.ShowPrivateContributions ?? false);

        // Fetch Git contributions strictly from identity.contributions (authoritative deduplicated ledger)
        // Exclude any future-dated events beyond nowUtc.
        var effectiveEndUtc = endUtc > nowUtc ? nowUtc : endUtc;

        var rawGitEvents = await (
            from c in context.Contributions.AsNoTracking()
            where c.UserId == targetUserId &&
                  c.Category == ContributionCategories.Git &&
                  c.OccurredAtUtc >= startUtc &&
                  c.OccurredAtUtc <= effectiveEndUtc
            select new
            {
                c.OccurredAtUtc,
                c.ContributionType,
                c.ProjectId,
                c.RepositoryId
            }
        ).ToListAsync(cancellationToken);

        // Resolve metadata ONLY for viewer-authorized projects/repositories
        var authorizedProjIdsInEvents = rawGitEvents
            .Where(e => e.ProjectId.HasValue && visibleProjectIds.Contains(e.ProjectId.Value))
            .Select(e => e.ProjectId!.Value)
            .Distinct()
            .ToList();

        var projectInfoMap = authorizedProjIdsInEvents.Count == 0
            ? []
            : await (
                from p in context.Projects.AsNoTracking()
                join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
                where authorizedProjIdsInEvents.Contains(p.Id) && p.DeletedAt == null && o.DeletedAt == null && o.Status == OrganizationStatus.Active
                select new { p.Id, p.OrganizationId, OrganizationName = o.Name, p.Name }
            ).ToDictionaryAsync(x => x.Id, cancellationToken);

        var authorizedRepoIdsInEvents = rawGitEvents
            .Where(e => e.RepositoryId.HasValue && e.ProjectId.HasValue && projectInfoMap.ContainsKey(e.ProjectId.Value))
            .Select(e => e.RepositoryId!.Value)
            .Distinct()
            .ToList();

        var repoInfoMap = authorizedRepoIdsInEvents.Count == 0
            ? []
            : await context.GitRepositories.AsNoTracking()
                .Where(r => authorizedRepoIdsInEvents.Contains(r.Id) && r.DeletedAt == null)
                .Select(r => new { r.Id, r.ProjectId, Name = r.HostedName })
                .ToDictionaryAsync(x => x.Id, cancellationToken);

        // Project each raw event into timezone-converted local date & enforce ZERO private data leaks
        var projected = new List<ProjectedEvent>(rawGitEvents.Count);
        foreach (var e in rawGitEvents)
        {
            var localDate = TimeZoneInfo.ConvertTime(e.OccurredAtUtc, tz).Date;
            if (localDate < startLocalDate || localDate > endLocalDate)
                continue;

            var isAuthorizedResource = e.ProjectId.HasValue && projectInfoMap.ContainsKey(e.ProjectId.Value);
            if (!isAuthorizedResource)
            {
                if (!includeAnonymousPrivate)
                    continue;

                // STRICT PRIVACY: all resource IDs and names MUST be null for unauthorized private contributions!
                projected.Add(new ProjectedEvent(localDate, ContributionCategories.Git, e.ContributionType, null, null, null, null, null, true));
            }
            else
            {
                var pInfo = projectInfoMap[e.ProjectId!.Value];
                string? repoName = null;
                Guid? repoId = null;
                if (e.RepositoryId.HasValue && repoInfoMap.TryGetValue(e.RepositoryId.Value, out var rInfo))
                {
                    repoId = rInfo.Id;
                    repoName = string.IsNullOrWhiteSpace(rInfo.Name) ? pInfo.Name : rInfo.Name;
                }

                projected.Add(new ProjectedEvent(
                    localDate,
                    ContributionCategories.Git,
                    e.ContributionType,
                    pInfo.Id,
                    pInfo.OrganizationId,
                    repoId,
                    pInfo.Name,
                    repoName,
                    false));
            }
        }

        // Build heatmap days across [startLocalDate .. endLocalDate]
        var countsByDate = projected.GroupBy(e => e.LocalDate).ToDictionary(g => g.Key, g => g.Count());
        var totalDays = (int)(endLocalDate - startLocalDate).TotalDays + 1;
        var maxCount = countsByDate.Count > 0 ? countsByDate.Values.Max() : 0;
        var days = new List<ContributionDayDto>(totalDays);

        var longestStreak = 0;
        var runningStreak = 0;
        var activeDays = 0;
        var weekdayTotals = new int[7];

        for (var i = 0; i < totalDays; i++)
        {
            var d = startLocalDate.AddDays(i);
            var count = countsByDate.GetValueOrDefault(d, 0);
            if (count > 0)
            {
                activeDays++;
                runningStreak++;
                if (runningStreak > longestStreak) longestStreak = runningStreak;
                weekdayTotals[(int)d.DayOfWeek] += count;
            }
            else
            {
                runningStreak = 0;
            }

            days.Add(new ContributionDayDto(
                d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                count,
                ComputeLevel(count, maxCount)));
        }

        // Current streak anchored at todayLocal (if within window) or endLocalDate
        var streakAnchor = endLocalDate >= todayLocal ? todayLocal : endLocalDate;
        var currentStreak = 0;
        for (var d = streakAnchor; d >= startLocalDate; d = d.AddDays(-1))
        {
            if (countsByDate.GetValueOrDefault(d, 0) > 0)
            {
                currentStreak++;
            }
            else if (d == todayLocal)
            {
                continue;
            }
            else
            {
                break;
            }
        }

        // Monthly breakdown across window
        var monthlyTotals = projected
            .GroupBy(e => e.LocalDate.ToString("yyyy-MM", CultureInfo.InvariantCulture))
            .OrderBy(g => g.Key)
            .Select(g => new ContributionMonthTotalDto(g.Key, g.Count()))
            .ToList();

        var mostActiveMonth = monthlyTotals.OrderByDescending(m => m.Count).ThenByDescending(m => m.Month).FirstOrDefault()?.Month;

        // Contributed repositories (authorized only) + single anonymous private count
        var contributedRepos = projected
            .Where(e => !e.IsPrivateAnonymous && e.RepositoryId.HasValue && e.ProjectId.HasValue && e.OrganizationId.HasValue)
            .GroupBy(e => e.RepositoryId!.Value)
            .Select(g =>
            {
                var first = g.First();
                var pInfo = projectInfoMap[first.ProjectId!.Value];
                return new ContributedRepositorySummaryDto(
                    first.RepositoryId!.Value,
                    first.ProjectId!.Value,
                    first.OrganizationId!.Value,
                    pInfo.OrganizationName,
                    pInfo.Name,
                    first.RepositoryName ?? pInfo.Name,
                    g.Count());
            })
            .OrderByDescending(r => r.CommitCount)
            .ThenBy(r => r.RepositoryName)
            .ToList();

        var privateContributionsCount = projected.Count(e => e.IsPrivateAnonymous);
        var contributedProjectsCount = projected.Where(e => !e.IsPrivateAnonymous && e.ProjectId.HasValue).Select(e => e.ProjectId!.Value).Distinct().Count();

        // 4-axis Radar: ONLY authoritative provider-supported categories are reported; unsupported axes are explicitly marked unavailable!
        var totalGitCommits = projected.Count;
        var radarAxes = new List<RadarAxisDto>
        {
            new("commits", true, totalGitCommits, totalGitCommits > 0 ? 100.0 : 0.0),
            new("pull_requests", false, null, null),
            new("issues", false, null, null),
            new("code_reviews", false, null, null)
        };

        // Available years strictly derived from actual contribution history (including years BEFORE account registration!)
        var availableYears = await ComputeAvailableYearsAsync(targetUserId, visibleProjectIds, includeAnonymousPrivate, tz, todayLocal.Year, nowUtc, cancellationToken);

        // Separate GodForge Developer Insights (real user-initiated actions on authorized projects ONLY!)
        var insights = await ComputeDeveloperInsightsAsync(targetUserId, visibleProjectIds, startUtc, effectiveEndUtc, cancellationToken);

        // History sync completeness across authorized repositories
        var historySync = await ComputeHistorySyncSummaryAsync(visibleProjectIds, cancellationToken);

        // Recent activity preview (strictly sanitized — private items collapsed into anonymous bucket per date)
        var recentActivity = GroupTimelineItems(projected).Take(20).ToList();

        return new ContributionCalendarDto(
            RangeMode: rangeMode,
            Year: selectedYear,
            StartDate: startLocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EndDate: endLocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Timezone: tzId,
            AvailableYears: availableYears,
            TotalContributions: projected.Count,
            CurrentStreak: currentStreak,
            LongestStreak: longestStreak,
            Days: days,
            Statistics: new ContributionStatisticsDto(
                activeDays,
                currentStreak,
                longestStreak,
                monthlyTotals,
                Enumerable.Range(0, 7).Select(d => new ContributionWeekdayTotalDto(d, weekdayTotals[d])).ToList(),
                mostActiveMonth,
                contributedRepos.Count,
                contributedProjectsCount),
            ActivityOverview: new ContributionActivityOverviewDto(
                contributedRepos.Take(10).ToList(),
                contributedRepos.Count,
                privateContributionsCount,
                radarAxes),
            DeveloperInsights: insights,
            HistorySync: historySync,
            RecentActivity: recentActivity);
    }

    public async Task<ContributionTimelinePageDto?> GetContributionTimelineAsync(
        Guid targetUserId,
        Guid? viewerId,
        ContributionTimelineQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (_, profile, _, isOwner) = loaded.Value;
        var tz = ProfileValidationRules.ResolveTimeZoneOrUtc(query.Timezone ?? profile?.Timezone, out _);
        var nowUtc = clock.UtcNow;
        var todayLocal = TimeZoneInfo.ConvertTime(nowUtc, tz).Date;

        var (_, _, startLocalDate, endLocalDate, startUtc, endUtc) =
            ComputeDateWindow(query.RangeMode, query.Year, todayLocal, tz);

        DateTime? exactDateFilter = null;
        if (!string.IsNullOrWhiteSpace(query.Date) &&
            DateTime.TryParseExact(query.Date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            exactDateFilter = parsedDate.Date;
        }

        var effectiveEndUtc = endUtc > nowUtc ? nowUtc : endUtc;
        var visibleProjectIds = await auth.GetVisibleProjectIdsAsync(targetUserId, viewerId, isOwner, cancellationToken);
        var includeAnonymousPrivate = isOwner || (profile?.ShowPrivateContributions ?? false);
        var category = (query.Category ?? "all").Trim().ToLowerInvariant();
        var events = new List<ProjectedEvent>();

        // 1. Git contributions
        if (category is "all" or "git")
        {
            var rawGit = await context.Contributions.AsNoTracking()
                .Where(c => c.UserId == targetUserId &&
                            c.Category == ContributionCategories.Git &&
                            c.OccurredAtUtc >= startUtc &&
                            c.OccurredAtUtc <= effectiveEndUtc)
                .Select(c => new { c.OccurredAtUtc, c.ContributionType, c.ProjectId, c.RepositoryId })
                .ToListAsync(cancellationToken);

            var authProjIds = rawGit.Where(x => x.ProjectId.HasValue && visibleProjectIds.Contains(x.ProjectId.Value)).Select(x => x.ProjectId!.Value).Distinct().ToList();
            var projMap = authProjIds.Count == 0
                ? []
                : await context.Projects.AsNoTracking()
                    .Where(p => authProjIds.Contains(p.Id) && p.DeletedAt == null)
                    .Select(p => new { p.Id, p.OrganizationId, p.Name })
                    .ToDictionaryAsync(x => x.Id, cancellationToken);

            var authRepoIds = rawGit.Where(x => x.RepositoryId.HasValue && x.ProjectId.HasValue && projMap.ContainsKey(x.ProjectId.Value)).Select(x => x.RepositoryId!.Value).Distinct().ToList();
            var repoMap = authRepoIds.Count == 0
                ? []
                : await context.GitRepositories.AsNoTracking()
                    .Where(r => authRepoIds.Contains(r.Id) && r.DeletedAt == null)
                    .Select(r => new { r.Id, Name = r.HostedName })
                    .ToDictionaryAsync(x => x.Id, cancellationToken);

            foreach (var e in rawGit)
            {
                var localDate = TimeZoneInfo.ConvertTime(e.OccurredAtUtc, tz).Date;
                if (localDate < startLocalDate || localDate > endLocalDate) continue;
                if (exactDateFilter.HasValue && localDate != exactDateFilter.Value) continue;

                if (e.ProjectId.HasValue && projMap.TryGetValue(e.ProjectId.Value, out var pInfo))
                {
                    Guid? repoId = null;
                    string? repoName = null;
                    if (e.RepositoryId.HasValue && repoMap.TryGetValue(e.RepositoryId.Value, out var rInfo))
                    {
                        repoId = rInfo.Id;
                        repoName = string.IsNullOrWhiteSpace(rInfo.Name) ? pInfo.Name : rInfo.Name;
                    }
                    events.Add(new ProjectedEvent(localDate, ContributionCategories.Git, e.ContributionType, pInfo.Id, pInfo.OrganizationId, repoId, pInfo.Name, repoName, false));
                }
                else if (includeAnonymousPrivate)
                {
                    events.Add(new ProjectedEvent(localDate, ContributionCategories.Git, e.ContributionType, null, null, null, null, null, true));
                }
            }
        }

        // 2. GodForge user-initiated development activity (strictly allowlisted & authorized projects ONLY)
        if (category is "all" or "godforge" && visibleProjectIds.Count > 0)
        {
            // DeveloperEventsAsync already materializes its result in memory, so it cannot be
            // re-joined through EF Core asynchronously (an in-memory IQueryable is not an
            // IAsyncEnumerable). The project metadata is therefore fetched separately and the
            // join is performed in memory.
            var developerEvents = await DeveloperEventsAsync(targetUserId, visibleProjectIds, startUtc, effectiveEndUtc, cancellationToken);
            var developerProjectIds = developerEvents.Select(e => e.ProjectId).Distinct().ToList();
            var developerProjectMap = developerProjectIds.Count == 0
                ? []
                : await context.Projects.AsNoTracking()
                    .Where(p => developerProjectIds.Contains(p.Id) && p.DeletedAt == null)
                    .Select(p => new { p.Id, p.OrganizationId, p.Name })
                    .ToDictionaryAsync(x => x.Id, cancellationToken);

            foreach (var a in developerEvents)
            {
                var localDate = TimeZoneInfo.ConvertTime(a.CreatedAt, tz).Date;
                if (localDate < startLocalDate || localDate > endLocalDate) continue;
                if (exactDateFilter.HasValue && localDate != exactDateFilter.Value) continue;
                if (!developerProjectMap.TryGetValue(a.ProjectId, out var pInfo)) continue;

                events.Add(new ProjectedEvent(localDate, ContributionCategories.GodForge, a.Type, pInfo.Id, pInfo.OrganizationId, null, pInfo.Name, null, false));
            }
        }

        var groupedItems = GroupTimelineItems(events);
        var offset = 0;
        if (!string.IsNullOrWhiteSpace(query.Cursor) && int.TryParse(query.Cursor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOffset) && parsedOffset >= 0)
        {
            offset = parsedOffset;
        }

        var pageSize = Math.Clamp(query.PageSize, 1, 50);
        var pageSlice = groupedItems.Skip(offset).Take(pageSize).ToList();
        var hasMore = offset + pageSlice.Count < groupedItems.Count;
        var nextCursor = hasMore ? (offset + pageSlice.Count).ToString(CultureInfo.InvariantCulture) : null;

        var monthGroups = pageSlice
            .GroupBy(i => i.Month)
            .OrderByDescending(g => g.Key)
            .Select(g => new ContributionMonthGroupDto(g.Key, g.Sum(x => x.Count), g.ToList()))
            .ToList();

        return new ContributionTimelinePageDto(monthGroups, groupedItems.Count, nextCursor, hasMore);
    }

    private async Task<IReadOnlyList<int>> ComputeAvailableYearsAsync(
        Guid targetUserId,
        HashSet<Guid> visibleProjectIds,
        bool includeAnonymousPrivate,
        TimeZoneInfo tz,
        int currentLocalYear,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var timestamps = await context.Contributions.AsNoTracking()
            .Where(c => c.UserId == targetUserId &&
                        c.Category == ContributionCategories.Git &&
                        c.OccurredAtUtc <= nowUtc &&
                        (includeAnonymousPrivate || (c.ProjectId != null && visibleProjectIds.Contains(c.ProjectId.Value))))
            .Select(c => c.OccurredAtUtc)
            .ToListAsync(cancellationToken);

        var years = new HashSet<int> { currentLocalYear };
        foreach (var ts in timestamps)
        {
            var localYear = TimeZoneInfo.ConvertTime(ts, tz).Year;
            if (localYear >= 1970 && localYear <= currentLocalYear)
                years.Add(localYear);
        }

        return years.OrderByDescending(y => y).ToList();
    }

    private async Task<DeveloperInsightsDto> ComputeDeveloperInsightsAsync(
        Guid targetUserId,
        HashSet<Guid> visibleProjectIds,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken)
    {
        if (visibleProjectIds.Count == 0)
            return new DeveloperInsightsDto(0, 0, 0, 0, 0, 0, 0);

        var counts = (await DeveloperEventsAsync(targetUserId, visibleProjectIds, startUtc, endUtc, cancellationToken))
            .GroupBy(e => e.Type).ToDictionary(g => g.Key, g => g.Count());
        var analyses = counts.GetValueOrDefault(ContributionTypes.AnalysisTriggered);
        // A resolution is ONLY a status transition that actually reached `resolved`.
        // Assignments, comments, re-opens and in-progress moves are `finding_activity`.
        var findings = counts.GetValueOrDefault(ContributionTypes.FindingResolved);
        var reviews = counts.GetValueOrDefault(ContributionTypes.ReviewComment);
        var reports = counts.GetValueOrDefault(ContributionTypes.ReportExported);
        var assets = counts.GetValueOrDefault(ContributionTypes.AssetUploaded);
        var projects = counts.GetValueOrDefault(ContributionTypes.ProjectCreated);
        var total = counts.Values.Sum();

        return new DeveloperInsightsDto(total, analyses, findings, reviews, reports, assets, projects);
    }

    private async Task<HistorySyncSummaryDto> ComputeHistorySyncSummaryAsync(HashSet<Guid> visibleProjectIds, CancellationToken cancellationToken)
    {
        if (visibleProjectIds.Count == 0)
            return new HistorySyncSummaryDto(0, 0, 0, 0);

        var statuses = await context.GitRepositories.AsNoTracking()
            .Where(r => visibleProjectIds.Contains(r.ProjectId) && r.DeletedAt == null)
            .Select(r => new { r.HistoryBackfillStatus, r.HistoryIsComplete })
            .ToListAsync(cancellationToken);

        var completed = statuses.Count(s => s.HistoryIsComplete || s.HistoryBackfillStatus == "completed");
        var partial = statuses.Count(s => !s.HistoryIsComplete && s.HistoryBackfillStatus == "partial");
        var pending = statuses.Count - completed - partial;
        return new HistorySyncSummaryDto(statuses.Count, completed, partial, pending);
    }

    private static (string RangeMode, int? SelectedYear, DateTime StartLocal, DateTime EndLocal, DateTimeOffset StartUtc, DateTimeOffset EndUtc)
        ComputeDateWindow(string? requestedMode, int? year, DateTime todayLocal, TimeZoneInfo tz)
    {
        var isYearMode = year.HasValue || string.Equals(requestedMode, "year", StringComparison.OrdinalIgnoreCase);
        DateTime startLocal;
        DateTime endLocal;
        string mode;
        int? selectedYear = null;

        if (isYearMode)
        {
            var yr = year ?? todayLocal.Year;
            selectedYear = yr;
            mode = "year";
            startLocal = new DateTime(yr, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
            var yearEnd = new DateTime(yr, 12, 31, 0, 0, 0, DateTimeKind.Unspecified);
            // Never return future contribution dates; cap current year calendar range at yearEnd (UI grays out future days or we end at yearEnd while excluding future events)
            endLocal = yr == todayLocal.Year ? todayLocal : yearEnd;
        }
        else
        {
            mode = "last_12_months";
            endLocal = todayLocal;
            startLocal = todayLocal.AddDays(-364); // 365 inclusive days ending today
        }

        // Pad UTC fetch window by +/- 1 day to handle DST/timezone offset edges safely; exact localDate filtering is applied after conversion.
        var startUtc = new DateTimeOffset(startLocal.AddDays(-1), TimeSpan.Zero);
        var endUtc = new DateTimeOffset(endLocal.AddDays(2), TimeSpan.Zero);

        return (mode, selectedYear, startLocal, endLocal, startUtc, endUtc);
    }

    private static List<ContributionTimelineItemDto> GroupTimelineItems(IReadOnlyList<ProjectedEvent> events)
    {
        return events
            .GroupBy(e => new
            {
                Date = e.LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Month = e.LocalDate.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                e.Category,
                e.Type,
                // Private items MUST all collapse under null IDs so hidden projects are NEVER individually distinguishable
                ProjectId = e.IsPrivateAnonymous ? (Guid?)null : e.ProjectId,
                OrganizationId = e.IsPrivateAnonymous ? (Guid?)null : e.OrganizationId,
                RepositoryId = e.IsPrivateAnonymous ? (Guid?)null : e.RepositoryId,
                ProjectName = e.IsPrivateAnonymous ? null : e.ProjectName,
                RepositoryName = e.IsPrivateAnonymous ? null : e.RepositoryName,
                e.IsPrivateAnonymous
            })
            .OrderByDescending(g => g.Key.Date)
            .ThenByDescending(g => g.Count())
            .ThenBy(g => g.Key.Type)
            .Select(g => new ContributionTimelineItemDto(
                g.Key.Date,
                g.Key.Month,
                g.Key.Category,
                g.Key.Type,
                g.Count(),
                g.Key.ProjectId,
                g.Key.OrganizationId,
                g.Key.RepositoryId,
                g.Key.ProjectName,
                g.Key.RepositoryName,
                g.Key.IsPrivateAnonymous))
            .ToList();
    }

    private sealed class DeveloperEvent
    {
        public Guid ProjectId { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public required string Type { get; init; }
    }

    /// <summary>
    /// Materializes the user-initiated developer activity for the given actor, restricted
    /// to projects the viewer is authorized to observe.
    ///
    /// The activity branch is materialized eagerly because the canonical action →
    /// contribution-type mapping (<see cref="ContributionTypes.FromActivityAction"/>)
    /// is a .NET method and cannot be translated to SQL by EF Core. The allowlist
    /// (<see cref="ActivityActions.DeveloperInsightActions"/>) is still pushed into the
    /// query so an unrelated action never reaches the materialization stage.
    /// </summary>
    private async Task<List<DeveloperEvent>> DeveloperEventsAsync(
        Guid actorId,
        HashSet<Guid> visibleProjects,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        var projects = await context.Projects.AsNoTracking()
            .Where(p => p.CreatedBy == actorId)
            .Select(p => new DeveloperEvent { ProjectId = p.Id, CreatedAt = p.CreatedAt, Type = ContributionTypes.ProjectCreated })
            .ToListAsync(cancellationToken);

        var analyses = await context.Jobs.AsNoTracking()
            .Where(j => j.TriggeredBy == actorId && j.Type == JobType.AnalyzeProject &&
                        j.IdempotencyKey != null && j.IdempotencyKey.StartsWith("manual:"))
            .Select(j => new DeveloperEvent { ProjectId = j.ProjectId, CreatedAt = j.CreatedAt, Type = ContributionTypes.AnalysisTriggered })
            .ToListAsync(cancellationToken);

        // A finding status history row is a RESOLUTION only when it actually transitioned
        // TO `resolved`. Every other transition (in_progress, reopened, ignored, ...) is
        // ordinary finding activity. Previously any transition was bucketed by the
        // ToStatus literal, and an assignment could be mistaken for a resolution.
        var changes = await (
            from h in context.FindingStatusHistories.AsNoTracking()
            join f in context.FindingStates.AsNoTracking() on h.FindingStateId equals f.Id
            where h.ChangedBy == actorId && h.FromStatus != h.ToStatus
            select new DeveloperEvent
            {
                ProjectId = f.ProjectId,
                CreatedAt = h.CreatedAt,
                Type = h.ToStatus == FindingStatusValues.Resolved
                    ? ContributionTypes.FindingResolved
                    : ContributionTypes.FindingActivity
            }).ToListAsync(cancellationToken);

        var comments = await (
            from c in context.ReviewThreadComments.AsNoTracking()
            join t in context.ReviewThreads.AsNoTracking() on c.ThreadId equals t.Id
            where c.AuthorId == actorId
            select new DeveloperEvent { ProjectId = t.ProjectId, CreatedAt = c.CreatedAt, Type = ContributionTypes.ReviewComment })
            .ToListAsync(cancellationToken);

        var allowedActions = ActivityActions.DeveloperInsightActions.ToArray();
        var activityRows = await context.Activities.AsNoTracking()
            .Where(a => a.ActorId == actorId && a.Status == ActivityStatus.Succeeded &&
                        a.CreatedAt >= start && a.CreatedAt <= end &&
                        allowedActions.Contains(a.Action))
            .Select(a => new { a.ProjectId, a.CreatedAt, a.Action })
            .ToListAsync(cancellationToken);

        var activity = activityRows
            .Select(a => new DeveloperEvent
            {
                ProjectId = a.ProjectId,
                CreatedAt = a.CreatedAt,
                Type = ContributionTypes.FromActivityAction(a.Action) ?? ContributionTypes.FindingActivity
            })
            .ToList();

        return projects.Concat(analyses).Concat(changes).Concat(comments).Concat(activity)
            .Where(e => visibleProjects.Contains(e.ProjectId) && e.CreatedAt >= start && e.CreatedAt <= end)
            .ToList();
    }

    private static int ComputeLevel(int count, int maxCount)
    {
        if (count <= 0 || maxCount <= 0) return 0;
        var ratio = (double)count / maxCount;
        if (ratio >= 0.75) return 4;
        if (ratio >= 0.50) return 3;
        if (ratio >= 0.25) return 2;
        return 1;
    }

    private sealed record ProjectedEvent(
        DateTime LocalDate,
        string Category,
        string Type,
        Guid? ProjectId,
        Guid? OrganizationId,
        Guid? RepositoryId,
        string? ProjectName,
        string? RepositoryName,
        bool IsPrivateAnonymous);
}
