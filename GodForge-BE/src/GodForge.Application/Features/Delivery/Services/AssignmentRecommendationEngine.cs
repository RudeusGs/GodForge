namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Deterministic, explainable assignment and reviewer recommendation engine.
/// Zero AI dependency, never uses raw LOC or commit counts as productivity signals,
/// treats missing data neutrally (never penalizes missing skills/capacity as low competence),
/// and reports explicit data completeness percentage.
/// </summary>
public static class AssignmentRecommendationEngine
{
    public const decimal WeightCapacityFit = 0.40m;
    public const decimal WeightSkillMatch = 0.25m;
    public const decimal WeightModuleFamiliarity = 0.20m;
    public const decimal WeightScheduleAvailability = 0.15m;

    public sealed record CandidateMemberProfile(
        Guid UserId,
        string DisplayName,
        string Role,
        bool CanBeAssigned,
        bool CanReview,
        bool CapacityConfigured,
        decimal? EffectiveWindowCapacity,
        string CapacityUnit,
        decimal CurrentActiveEffort,
        int ActiveItemCount,
        int OverdueItemCount,
        int DueSoonItemCount,
        int PendingReviewCount,
        IReadOnlyList<string> DeclaredSkills,
        string AvailabilityStatus,
        decimal AvailabilityPercent,
        int AcceptedItemsInRelatedModules,
        int ReviewsInRelatedModules);

    public sealed record WorkItemAssignmentContext(
        Guid WorkItemId,
        string Key,
        decimal? EstimatedEffort,
        string EstimationUnit,
        Guid? CurrentAssigneeUserId,
        Guid? AuthorOrReporterUserId,
        IReadOnlyList<string> RequiredSkills,
        IReadOnlyList<string> RelatedModuleKeys,
        bool PreventSelfApproval);

    public sealed record ScoreExplanationDto(
        string Key,
        IReadOnlyDictionary<string, string> Params);

    public sealed record AssignmentCandidateDto(
        Guid UserId,
        string DisplayName,
        string Role,
        decimal TotalScore,
        int DataCompletenessPercent,
        string ConfidenceLevel,
        decimal CapacityFitScore,
        decimal SkillMatchScore,
        decimal ModuleFamiliarityScore,
        decimal ScheduleAvailabilityScore,
        bool CapacityConfigured,
        string CapacityState,
        decimal CurrentActiveEffort,
        decimal ProjectedEffortAfterAssign,
        decimal? EffectiveWindowCapacity,
        string CapacityUnit,
        string AvailabilityStatus,
        decimal AvailabilityPercent,
        IReadOnlyList<string> MatchedSkills,
        IReadOnlyList<string> MissingSkills,
        IReadOnlyList<ScoreExplanationDto> Explanations,
        bool HasUnitMismatch = false,
        bool TaskEstimateMissing = false);

    public sealed record ReviewerCandidateDto(
        Guid UserId,
        string DisplayName,
        string Role,
        decimal TotalScore,
        int DataCompletenessPercent,
        int PendingReviewCount,
        int ReviewsInRelatedModules,
        string AvailabilityStatus,
        IReadOnlyList<ScoreExplanationDto> Explanations);

    public sealed record WorkItemRecommendationsDto(
        Guid WorkItemId,
        string WorkItemKey,
        string WindowLabel,
        string MethodologyDisclosure,
        IReadOnlyList<AssignmentCandidateDto> AssigneeRecommendations,
        IReadOnlyList<ReviewerCandidateDto> ReviewerRecommendations);

    public static string ClassifyCapacityState(bool capacityConfigured, decimal? effectiveCapacity, decimal activeEffort)
    {
        if (!capacityConfigured) return "unconfigured";
        if (!effectiveCapacity.HasValue || effectiveCapacity.Value <= 0m) return "zero";
        if (activeEffort > effectiveCapacity.Value) return "overallocated";
        if (activeEffort >= effectiveCapacity.Value * 0.90m) return "fully_allocated";
        return "available";
    }

    public static bool AreUnitsCompatible(string? estimationUnit, string? capacityUnit)
    {
        var a = (estimationUnit ?? string.Empty).Trim();
        var b = (capacityUnit ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return true;
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static WorkItemRecommendationsDto Recommend(
        WorkItemAssignmentContext context,
        IReadOnlyList<CandidateMemberProfile> activeMembers,
        string windowLabel)
    {
        var taskEstimateMissing = !context.EstimatedEffort.HasValue || context.EstimatedEffort.Value <= 0m;
        var taskEffort = taskEstimateMissing ? 0m : context.EstimatedEffort!.Value;
        var requiredSkills = context.RequiredSkills
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var assigneeCandidates = new List<AssignmentCandidateDto>();
        foreach (var member in activeMembers.Where(m => m.CanBeAssigned))
        {
            var explanations = new List<ScoreExplanationDto>();
            var knownDimensions = 0;

            // 1. Capacity Fit (40%) — strictly checks unit compatibility & never silently invents effort for unestimated tasks.
            var alreadyAssigned = context.CurrentAssigneeUserId == member.UserId;
            var unitsCompatible = AreUnitsCompatible(context.EstimationUnit, member.CapacityUnit);
            var unitMismatch = member.CapacityConfigured && !unitsCompatible;
            var projectedEffort = alreadyAssigned || unitMismatch
                ? member.CurrentActiveEffort
                : member.CurrentActiveEffort + taskEffort;
            var capacityState = unitMismatch
                ? "unit_mismatch"
                : ClassifyCapacityState(member.CapacityConfigured, member.EffectiveWindowCapacity, member.CurrentActiveEffort);

            decimal capacityScore;
            if (!member.CapacityConfigured)
            {
                capacityScore = 50m; // Neutral — missing capacity is NEVER penalized as incompetence.
                explanations.Add(new("delivery.recommend.capacityUnconfigured", new Dictionary<string, string>
                {
                    ["active"] = member.CurrentActiveEffort.ToString("0.##")
                }));
            }
            else if (unitMismatch)
            {
                capacityScore = 50m; // Neutral — NEVER add hours to points or corrupt capacity fit across incompatible units.
                explanations.Add(new("delivery.recommend.capacityUnitMismatch", new Dictionary<string, string>
                {
                    ["taskUnit"] = context.EstimationUnit,
                    ["capacityUnit"] = member.CapacityUnit
                }));
            }
            else if (!member.EffectiveWindowCapacity.HasValue || member.EffectiveWindowCapacity.Value <= 0m)
            {
                knownDimensions++;
                capacityScore = 0m;
                explanations.Add(new("delivery.recommend.capacityZero", new Dictionary<string, string>()));
            }
            else
            {
                if (!taskEstimateMissing)
                    knownDimensions++;
                var ratio = projectedEffort / member.EffectiveWindowCapacity.Value;
                capacityScore = ratio switch
                {
                    <= 0.70m => 100m,
                    <= 1.00m => Math.Round(100m - ((ratio - 0.70m) / 0.30m) * 35m, 1),
                    <= 1.30m => Math.Round(65m - ((ratio - 1.00m) / 0.30m) * 45m, 1),
                    _ => Math.Max(0m, Math.Round(20m - (ratio - 1.30m) * 40m, 1))
                };
                if (taskEstimateMissing)
                {
                    explanations.Add(new("delivery.recommend.taskUnestimated", new Dictionary<string, string>
                    {
                        ["active"] = member.CurrentActiveEffort.ToString("0.##"),
                        ["capacity"] = member.EffectiveWindowCapacity.Value.ToString("0.##"),
                        ["unit"] = member.CapacityUnit
                    }));
                }
                else
                {
                    explanations.Add(new(
                        ratio > 1.00m ? "delivery.recommend.capacityOverallocated" : "delivery.recommend.capacityFit",
                        new Dictionary<string, string>
                        {
                            ["projected"] = projectedEffort.ToString("0.##"),
                            ["capacity"] = member.EffectiveWindowCapacity.Value.ToString("0.##"),
                            ["unit"] = member.CapacityUnit
                        }));
                }
            }

            // 2. Skill Match (25%)
            var declaredSet = new HashSet<string>(
                member.DeclaredSkills.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var matchedSkills = requiredSkills.Where(declaredSet.Contains).ToList();
            var missingSkills = requiredSkills.Where(s => !declaredSet.Contains(s)).ToList();

            decimal skillScore;
            if (requiredSkills.Count == 0 || declaredSet.Count == 0)
            {
                skillScore = 50m; // Honest neutral when skill metadata is absent.
                explanations.Add(new("delivery.recommend.skillsNeutral", new Dictionary<string, string>()));
            }
            else
            {
                knownDimensions++;
                skillScore = Math.Round(((decimal)matchedSkills.Count / requiredSkills.Count) * 100m, 1);
                explanations.Add(new("delivery.recommend.skillsMatched", new Dictionary<string, string>
                {
                    ["matched"] = matchedSkills.Count.ToString(),
                    ["total"] = requiredSkills.Count.ToString()
                }));
            }

            // 3. Module Familiarity (20%) — strictly accepted work & reviews in related modules, NEVER LOC/commit counts.
            decimal moduleScore;
            if (context.RelatedModuleKeys.Count == 0 || (member.AcceptedItemsInRelatedModules == 0 && member.ReviewsInRelatedModules == 0))
            {
                moduleScore = 50m;
                if (context.RelatedModuleKeys.Count > 0)
                    knownDimensions++;
                explanations.Add(new("delivery.recommend.moduleNeutral", new Dictionary<string, string>()));
            }
            else
            {
                knownDimensions++;
                moduleScore = Math.Min(100m, 50m + member.AcceptedItemsInRelatedModules * 18m + member.ReviewsInRelatedModules * 10m);
                explanations.Add(new("delivery.recommend.moduleFamiliar", new Dictionary<string, string>
                {
                    ["accepted"] = member.AcceptedItemsInRelatedModules.ToString(),
                    ["reviews"] = member.ReviewsInRelatedModules.ToString()
                }));
            }

            // 4. Schedule Availability (15%)
            decimal scheduleScore;
            if (!member.CapacityConfigured && string.Equals(member.AvailabilityStatus, "available", StringComparison.OrdinalIgnoreCase) && member.OverdueItemCount == 0 && member.DueSoonItemCount == 0)
            {
                scheduleScore = 65m;
            }
            else
            {
                knownDimensions++;
                var baseAvail = member.AvailabilityStatus switch
                {
                    "away" => 10m,
                    "limited" => 60m,
                    _ => 100m
                };
                var scaled = baseAvail * (Math.Clamp(member.AvailabilityPercent, 0m, 100m) / 100m);
                var deadlinePressure = (member.OverdueItemCount * 12m) + (member.DueSoonItemCount * 5m);
                scheduleScore = Math.Clamp(Math.Round(scaled - deadlinePressure, 1), 0m, 100m);
                explanations.Add(new("delivery.recommend.availability", new Dictionary<string, string>
                {
                    ["status"] = member.AvailabilityStatus,
                    ["overdue"] = member.OverdueItemCount.ToString(),
                    ["dueSoon"] = member.DueSoonItemCount.ToString()
                }));
            }

            var totalScore = Math.Round(
                (capacityScore * WeightCapacityFit) +
                (skillScore * WeightSkillMatch) +
                (moduleScore * WeightModuleFamiliarity) +
                (scheduleScore * WeightScheduleAvailability),
                1,
                MidpointRounding.AwayFromZero);

            var completeness = (int)Math.Round((knownDimensions / 4.0) * 100.0);
            var confidence = completeness >= 75 ? "high" : completeness >= 50 ? "medium" : "low";

            assigneeCandidates.Add(new AssignmentCandidateDto(
                UserId: member.UserId,
                DisplayName: member.DisplayName,
                Role: member.Role,
                TotalScore: totalScore,
                DataCompletenessPercent: completeness,
                ConfidenceLevel: confidence,
                CapacityFitScore: capacityScore,
                SkillMatchScore: skillScore,
                ModuleFamiliarityScore: moduleScore,
                ScheduleAvailabilityScore: scheduleScore,
                CapacityConfigured: member.CapacityConfigured,
                CapacityState: capacityState,
                CurrentActiveEffort: member.CurrentActiveEffort,
                ProjectedEffortAfterAssign: projectedEffort,
                EffectiveWindowCapacity: member.EffectiveWindowCapacity,
                CapacityUnit: member.CapacityUnit,
                AvailabilityStatus: member.AvailabilityStatus,
                AvailabilityPercent: member.AvailabilityPercent,
                MatchedSkills: matchedSkills,
                MissingSkills: missingSkills,
                Explanations: explanations,
                HasUnitMismatch: unitMismatch,
                TaskEstimateMissing: taskEstimateMissing));
        }

        // Reviewer recommendations (strictly active members with review permission, respecting PreventSelfApproval).
        var reviewerCandidates = new List<ReviewerCandidateDto>();
        foreach (var member in activeMembers.Where(m => m.CanReview))
        {
            if (context.PreventSelfApproval &&
                (context.CurrentAssigneeUserId == member.UserId ||
                 (context.CurrentAssigneeUserId is null && context.AuthorOrReporterUserId == member.UserId)))
                continue;

            var explanations = new List<ScoreExplanationDto>();
            var known = 1; // Review workload is always observed from live DB.

            var reviewLoadScore = Math.Clamp(100m - (member.PendingReviewCount * 20m), 10m, 100m);
            explanations.Add(new("delivery.recommend.reviewerLoad", new Dictionary<string, string>
            {
                ["pending"] = member.PendingReviewCount.ToString()
            }));

            decimal moduleScore;
            if (context.RelatedModuleKeys.Count > 0 && (member.AcceptedItemsInRelatedModules > 0 || member.ReviewsInRelatedModules > 0))
            {
                known++;
                moduleScore = Math.Min(100m, 55m + member.ReviewsInRelatedModules * 15m + member.AcceptedItemsInRelatedModules * 10m);
                explanations.Add(new("delivery.recommend.moduleFamiliar", new Dictionary<string, string>
                {
                    ["accepted"] = member.AcceptedItemsInRelatedModules.ToString(),
                    ["reviews"] = member.ReviewsInRelatedModules.ToString()
                }));
            }
            else
            {
                moduleScore = 50m;
            }

            var availScore = member.AvailabilityStatus switch
            {
                "away" => 10m,
                "limited" => 60m,
                _ => 100m
            } * (Math.Clamp(member.AvailabilityPercent, 0m, 100m) / 100m);
            if (member.CapacityConfigured) known++;

            var total = Math.Round((reviewLoadScore * 0.50m) + (moduleScore * 0.30m) + (availScore * 0.20m), 1, MidpointRounding.AwayFromZero);
            var completeness = (int)Math.Round((known / 3.0) * 100.0);

            reviewerCandidates.Add(new ReviewerCandidateDto(
                member.UserId,
                member.DisplayName,
                member.Role,
                total,
                completeness,
                member.PendingReviewCount,
                member.ReviewsInRelatedModules,
                member.AvailabilityStatus,
                explanations));
        }

        return new WorkItemRecommendationsDto(
            WorkItemId: context.WorkItemId,
            WorkItemKey: context.Key,
            WindowLabel: windowLabel,
            MethodologyDisclosure: "deterministic_weighted_recommendation_advisory_only",
            AssigneeRecommendations: assigneeCandidates
                .OrderByDescending(c => c.TotalScore)
                .ThenBy(c => c.CurrentActiveEffort)
                .ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            ReviewerRecommendations: reviewerCandidates
                .OrderByDescending(c => c.TotalScore)
                .ThenBy(c => c.PendingReviewCount)
                .ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList());
    }
}
