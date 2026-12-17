using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Delivery;

public sealed class ProjectPlan : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public string Title { get; private set; } = "Delivery Plan";
    public string Objectives { get; private set; } = string.Empty;
    public DateOnly? PlannedStartDate { get; private set; }
    public DateOnly? PlannedEndDate { get; private set; }
    public string ProjectTimezone { get; private set; } = "UTC";
    public string PhasesJson { get; private set; } = "[]";
    public string DeliveryCriteriaJson { get; private set; } = "[]";
    public string AcceptanceCriteriaJson { get; private set; } = "[]";
    public string Assumptions { get; private set; } = string.Empty;
    public int CurrentVersionNumber { get; private set; } = 1;
    public int? ApprovedBaselineVersionNumber { get; private set; }
    public DateTimeOffset? ApprovedBaselineAt { get; private set; }
    public Guid? ApprovedBaselineBy { get; private set; }
    public Guid UpdatedBy { get; private set; }
    public int Version { get; private set; } = 1;

    private ProjectPlan() { }

    public static ProjectPlan Create(
        Guid projectId,
        string title,
        string objectives,
        DateOnly? plannedStartDate,
        DateOnly? plannedEndDate,
        string projectTimezone,
        string phasesJson,
        string deliveryCriteriaJson,
        string acceptanceCriteriaJson,
        string assumptions,
        Guid createdBy,
        DateTimeOffset now)
    {
        return new ProjectPlan
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Title = string.IsNullOrWhiteSpace(title) ? "Delivery Plan" : title.Trim(),
            Objectives = objectives?.Trim() ?? string.Empty,
            PlannedStartDate = plannedStartDate,
            PlannedEndDate = plannedEndDate,
            ProjectTimezone = string.IsNullOrWhiteSpace(projectTimezone) ? "UTC" : projectTimezone.Trim(),
            PhasesJson = string.IsNullOrWhiteSpace(phasesJson) ? "[]" : phasesJson,
            DeliveryCriteriaJson = string.IsNullOrWhiteSpace(deliveryCriteriaJson) ? "[]" : deliveryCriteriaJson,
            AcceptanceCriteriaJson = string.IsNullOrWhiteSpace(acceptanceCriteriaJson) ? "[]" : acceptanceCriteriaJson,
            Assumptions = assumptions?.Trim() ?? string.Empty,
            CurrentVersionNumber = 1,
            UpdatedBy = createdBy,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(
        string title,
        string objectives,
        DateOnly? plannedStartDate,
        DateOnly? plannedEndDate,
        string projectTimezone,
        string phasesJson,
        string deliveryCriteriaJson,
        string acceptanceCriteriaJson,
        string assumptions,
        Guid updatedBy,
        int expectedVersion,
        DateTimeOffset now)
    {
        if (Version != expectedVersion)
            throw new InvalidOperationException("Concurrency conflict on project plan.");
        if (plannedStartDate.HasValue && plannedEndDate.HasValue && plannedEndDate.Value < plannedStartDate.Value)
            throw new ArgumentException("Planned end date cannot precede planned start date.");

        Title = string.IsNullOrWhiteSpace(title) ? Title : title.Trim();
        Objectives = objectives?.Trim() ?? string.Empty;
        PlannedStartDate = plannedStartDate;
        PlannedEndDate = plannedEndDate;
        ProjectTimezone = string.IsNullOrWhiteSpace(projectTimezone) ? "UTC" : projectTimezone.Trim();
        PhasesJson = string.IsNullOrWhiteSpace(phasesJson) ? "[]" : phasesJson;
        DeliveryCriteriaJson = string.IsNullOrWhiteSpace(deliveryCriteriaJson) ? "[]" : deliveryCriteriaJson;
        AcceptanceCriteriaJson = string.IsNullOrWhiteSpace(acceptanceCriteriaJson) ? "[]" : acceptanceCriteriaJson;
        Assumptions = assumptions?.Trim() ?? string.Empty;
        CurrentVersionNumber++;
        UpdatedBy = updatedBy;
        Version++;
        UpdatedAt = now;
    }

    public void MarkApprovedBaseline(int versionNumber, Guid approvedBy, DateTimeOffset now)
    {
        ApprovedBaselineVersionNumber = versionNumber;
        ApprovedBaselineAt = now;
        ApprovedBaselineBy = approvedBy;
        Version++;
        UpdatedAt = now;
    }
}

public sealed class ProjectPlanVersion : BaseEntity
{
    public Guid ProjectPlanId { get; private set; }
    public Guid ProjectId { get; private set; }
    public int VersionNumber { get; private set; }
    public bool IsApprovedBaseline { get; private set; }
    public string ChangeSummary { get; private set; } = default!;
    public string ChangeReason { get; private set; } = default!;
    public string SnapshotJson { get; private set; } = "{}";
    public decimal TotalPlannedEffort { get; private set; }
    public int WorkItemCount { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private ProjectPlanVersion() { }

    public static ProjectPlanVersion Create(
        Guid projectPlanId,
        Guid projectId,
        int versionNumber,
        bool isApprovedBaseline,
        string changeSummary,
        string changeReason,
        string snapshotJson,
        decimal totalPlannedEffort,
        int workItemCount,
        Guid createdBy,
        DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectPlanId = projectPlanId,
            ProjectId = projectId,
            VersionNumber = versionNumber,
            IsApprovedBaseline = isApprovedBaseline,
            ChangeSummary = string.IsNullOrWhiteSpace(changeSummary) ? $"Plan v{versionNumber}" : changeSummary.Trim(),
            ChangeReason = string.IsNullOrWhiteSpace(changeReason) ? "Initial plan" : changeReason.Trim(),
            SnapshotJson = string.IsNullOrWhiteSpace(snapshotJson) ? "{}" : snapshotJson,
            TotalPlannedEffort = totalPlannedEffort,
            WorkItemCount = workItemCount,
            CreatedBy = createdBy,
            CreatedAt = now
        };
}

public sealed class Milestone : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid? ProjectPlanId { get; private set; }
    public string Title { get; private set; } = default!;
    public string Description { get; private set; } = string.Empty;
    public DateOnly? StartDate { get; private set; }
    public DateOnly? TargetDate { get; private set; }
    public Guid? OwnerUserId { get; private set; }
    public MilestoneStatus Status { get; private set; } = MilestoneStatus.Planned;
    public string DeliveryCriteriaJson { get; private set; } = "[]";
    public decimal? PlannedWeight { get; private set; }
    public string RelatedMilestoneIdsJson { get; private set; } = "[]";
    public DateTimeOffset? AcceptedAt { get; private set; }
    public Guid? AcceptedBy { get; private set; }
    public string? AcceptanceNotes { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }
    public int SortOrder { get; private set; }
    public int Version { get; private set; } = 1;

    private Milestone() { }

    public static Milestone Create(
        Guid projectId,
        Guid? projectPlanId,
        string title,
        string? description,
        DateOnly? startDate,
        DateOnly? targetDate,
        Guid? ownerUserId,
        string? deliveryCriteriaJson,
        decimal? plannedWeight,
        string? relatedMilestoneIdsJson,
        int sortOrder,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (startDate.HasValue && targetDate.HasValue && targetDate.Value < startDate.Value)
            throw new ArgumentException("Target date cannot precede start date.");

        return new Milestone
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            ProjectPlanId = projectPlanId,
            Title = title.Trim(),
            Description = description?.Trim() ?? string.Empty,
            StartDate = startDate,
            TargetDate = targetDate,
            OwnerUserId = ownerUserId,
            Status = MilestoneStatus.Planned,
            DeliveryCriteriaJson = string.IsNullOrWhiteSpace(deliveryCriteriaJson) ? "[]" : deliveryCriteriaJson,
            PlannedWeight = plannedWeight is > 0 ? plannedWeight : null,
            RelatedMilestoneIdsJson = string.IsNullOrWhiteSpace(relatedMilestoneIdsJson) ? "[]" : relatedMilestoneIdsJson,
            SortOrder = sortOrder,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(
        string title,
        string? description,
        DateOnly? startDate,
        DateOnly? targetDate,
        Guid? ownerUserId,
        MilestoneStatus? status,
        string? deliveryCriteriaJson,
        decimal? plannedWeight,
        string? relatedMilestoneIdsJson,
        int? sortOrder,
        int expectedVersion,
        DateTimeOffset now)
    {
        if (Version != expectedVersion)
            throw new InvalidOperationException("Concurrency conflict on milestone.");
        if (startDate.HasValue && targetDate.HasValue && targetDate.Value < startDate.Value)
            throw new ArgumentException("Target date cannot precede start date.");

        if (!string.IsNullOrWhiteSpace(title)) Title = title.Trim();
        if (description is not null) Description = description.Trim();
        StartDate = startDate;
        TargetDate = targetDate;
        OwnerUserId = ownerUserId;
        if (status.HasValue && status.Value is MilestoneStatus.Planned or MilestoneStatus.Active or MilestoneStatus.AwaitingAcceptance)
            Status = status.Value;
        if (deliveryCriteriaJson is not null) DeliveryCriteriaJson = string.IsNullOrWhiteSpace(deliveryCriteriaJson) ? "[]" : deliveryCriteriaJson;
        PlannedWeight = plannedWeight is > 0 ? plannedWeight : null;
        if (relatedMilestoneIdsJson is not null) RelatedMilestoneIdsJson = string.IsNullOrWhiteSpace(relatedMilestoneIdsJson) ? "[]" : relatedMilestoneIdsJson;
        if (sortOrder.HasValue) SortOrder = sortOrder.Value;
        Version++;
        UpdatedAt = now;
    }

    public void Accept(Guid actorId, string? notes, DateTimeOffset now)
    {
        Status = MilestoneStatus.Accepted;
        AcceptedBy = actorId;
        AcceptedAt = now;
        AcceptanceNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Version++;
        UpdatedAt = now;
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Status = MilestoneStatus.Cancelled;
        CancelledAt = now;
        CancelReason = reason.Trim();
        Version++;
        UpdatedAt = now;
    }

    public void Reopen(DateTimeOffset now)
    {
        Status = MilestoneStatus.Active;
        Version++;
        UpdatedAt = now;
    }
}

public sealed class MilestoneAcceptanceRecord : BaseEntity
{
    public Guid MilestoneId { get; private set; }
    public Guid ProjectId { get; private set; }
    public AcceptanceAction Action { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string EvidenceJson { get; private set; } = "{}";
    public string? Notes { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private MilestoneAcceptanceRecord() { }

    public static MilestoneAcceptanceRecord Create(
        Guid milestoneId,
        Guid projectId,
        AcceptanceAction action,
        Guid actorUserId,
        string evidenceJson,
        string? notes,
        DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            MilestoneId = milestoneId,
            ProjectId = projectId,
            Action = action,
            ActorUserId = actorUserId,
            EvidenceJson = string.IsNullOrWhiteSpace(evidenceJson) ? "{}" : evidenceJson,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            CreatedAt = now
        };
}

public sealed class Sprint : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid? MilestoneId { get; private set; }
    public string Name { get; private set; } = default!;
    public string Goal { get; private set; } = string.Empty;
    public DateOnly? StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public SprintStatus Status { get; private set; } = SprintStatus.Planned;
    public decimal? CapacityEffort { get; private set; }
    public int Version { get; private set; } = 1;

    private Sprint() { }

    public static Sprint Create(
        Guid projectId,
        Guid? milestoneId,
        string name,
        string? goal,
        DateOnly? startDate,
        DateOnly? endDate,
        decimal? capacityEffort,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (startDate.HasValue && endDate.HasValue && endDate.Value < startDate.Value)
            throw new ArgumentException("Sprint end date cannot precede start date.");
        return new Sprint
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            MilestoneId = milestoneId,
            Name = name.Trim(),
            Goal = goal?.Trim() ?? string.Empty,
            StartDate = startDate,
            EndDate = endDate,
            Status = SprintStatus.Planned,
            CapacityEffort = capacityEffort is > 0 ? capacityEffort : null,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(
        string name,
        string? goal,
        Guid? milestoneId,
        DateOnly? startDate,
        DateOnly? endDate,
        SprintStatus status,
        decimal? capacityEffort,
        int expectedVersion,
        DateTimeOffset now)
    {
        if (Version != expectedVersion)
            throw new InvalidOperationException("Concurrency conflict on sprint.");
        if (startDate.HasValue && endDate.HasValue && endDate.Value < startDate.Value)
            throw new ArgumentException("Sprint end date cannot precede start date.");
        EnumGuard.ThrowIfUndefined(status, nameof(status));
        if (!string.IsNullOrWhiteSpace(name)) Name = name.Trim();
        Goal = goal?.Trim() ?? string.Empty;
        MilestoneId = milestoneId;
        StartDate = startDate;
        EndDate = endDate;
        Status = status;
        CapacityEffort = capacityEffort is > 0 ? capacityEffort : null;
        Version++;
        UpdatedAt = now;
    }
}

public sealed class ProjectProgressSnapshot : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public DateOnly SnapshotDate { get; private set; }
    public string ProjectTimezone { get; private set; } = "UTC";
    public string EstimationMethod { get; private set; } = "points";
    public decimal TotalPlannedEffort { get; private set; }
    public decimal AcceptedEffort { get; private set; }
    public decimal InProgressEffort { get; private set; }
    public decimal InReviewEffort { get; private set; }
    public decimal AwaitingAcceptanceEffort { get; private set; }
    public decimal BlockedEffort { get; private set; }
    public decimal OverdueEffort { get; private set; }
    public decimal BaselinePlannedEffort { get; private set; }
    public decimal AddedScopeEffort { get; private set; }
    public decimal RemovedScopeEffort { get; private set; }
    public decimal ReopenedEffort { get; private set; }
    public decimal RemainingEffort { get; private set; }
    public decimal? PlannedProgressPercent { get; private set; }
    public decimal? OfficialProgressPercent { get; private set; }
    public decimal? ScheduleVariancePercent { get; private set; }
    public string MilestoneSummaryJson { get; private set; } = "[]";
    public DateTimeOffset CreatedAt { get; private set; }

    private ProjectProgressSnapshot() { }

    public static ProjectProgressSnapshot Create(
        Guid projectId,
        DateOnly snapshotDate,
        string projectTimezone,
        string estimationMethod,
        decimal totalPlannedEffort,
        decimal acceptedEffort,
        decimal inProgressEffort,
        decimal inReviewEffort,
        decimal awaitingAcceptanceEffort,
        decimal blockedEffort,
        decimal overdueEffort,
        decimal baselinePlannedEffort,
        decimal addedScopeEffort,
        decimal removedScopeEffort,
        decimal reopenedEffort,
        decimal remainingEffort,
        decimal? plannedProgressPercent,
        decimal? officialProgressPercent,
        decimal? scheduleVariancePercent,
        string milestoneSummaryJson,
        DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            SnapshotDate = snapshotDate,
            ProjectTimezone = projectTimezone,
            EstimationMethod = estimationMethod,
            TotalPlannedEffort = totalPlannedEffort,
            AcceptedEffort = acceptedEffort,
            InProgressEffort = inProgressEffort,
            InReviewEffort = inReviewEffort,
            AwaitingAcceptanceEffort = awaitingAcceptanceEffort,
            BlockedEffort = blockedEffort,
            OverdueEffort = overdueEffort,
            BaselinePlannedEffort = baselinePlannedEffort,
            AddedScopeEffort = addedScopeEffort,
            RemovedScopeEffort = removedScopeEffort,
            ReopenedEffort = reopenedEffort,
            RemainingEffort = remainingEffort,
            PlannedProgressPercent = plannedProgressPercent,
            OfficialProgressPercent = officialProgressPercent,
            ScheduleVariancePercent = scheduleVariancePercent,
            MilestoneSummaryJson = string.IsNullOrWhiteSpace(milestoneSummaryJson) ? "[]" : milestoneSummaryJson,
            CreatedAt = now
        };

    public void Refresh(
        string estimationMethod,
        decimal totalPlannedEffort,
        decimal acceptedEffort,
        decimal inProgressEffort,
        decimal inReviewEffort,
        decimal awaitingAcceptanceEffort,
        decimal blockedEffort,
        decimal overdueEffort,
        decimal baselinePlannedEffort,
        decimal addedScopeEffort,
        decimal removedScopeEffort,
        decimal reopenedEffort,
        decimal remainingEffort,
        decimal? plannedProgressPercent,
        decimal? officialProgressPercent,
        decimal? scheduleVariancePercent,
        string milestoneSummaryJson,
        DateTimeOffset now)
    {
        EstimationMethod = estimationMethod;
        TotalPlannedEffort = totalPlannedEffort;
        AcceptedEffort = acceptedEffort;
        InProgressEffort = inProgressEffort;
        InReviewEffort = inReviewEffort;
        AwaitingAcceptanceEffort = awaitingAcceptanceEffort;
        BlockedEffort = blockedEffort;
        OverdueEffort = overdueEffort;
        BaselinePlannedEffort = baselinePlannedEffort;
        AddedScopeEffort = addedScopeEffort;
        RemovedScopeEffort = removedScopeEffort;
        ReopenedEffort = reopenedEffort;
        RemainingEffort = remainingEffort;
        PlannedProgressPercent = plannedProgressPercent;
        OfficialProgressPercent = officialProgressPercent;
        ScheduleVariancePercent = scheduleVariancePercent;
        MilestoneSummaryJson = string.IsNullOrWhiteSpace(milestoneSummaryJson) ? "[]" : milestoneSummaryJson;
        CreatedAt = now;
    }
}

public sealed class ProjectMemberCapacity : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid UserId { get; private set; }
    public decimal WeeklyCapacityEffort { get; private set; }
    public string Unit { get; private set; } = "points";
    public string SkillsJson { get; private set; } = "[]";
    public string AvailabilityStatus { get; private set; } = "available";
    public decimal AvailabilityPercent { get; private set; } = 100m;
    public int Version { get; private set; } = 1;
    public Guid UpdatedBy { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private ProjectMemberCapacity() { }

    public static ProjectMemberCapacity Create(
        Guid projectId,
        Guid userId,
        decimal weeklyCapacityEffort,
        string unit,
        Guid updatedBy,
        DateTimeOffset now,
        string? skillsJson = null,
        string? availabilityStatus = null,
        decimal? availabilityPercent = null)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            UserId = userId,
            WeeklyCapacityEffort = Math.Max(0, weeklyCapacityEffort),
            Unit = ProjectDeliveryPolicy.NormalizeEstimationUnit(unit),
            SkillsJson = string.IsNullOrWhiteSpace(skillsJson) ? "[]" : skillsJson.Trim(),
            AvailabilityStatus = NormalizeAvailabilityStatus(availabilityStatus),
            AvailabilityPercent = Math.Clamp(availabilityPercent ?? 100m, 0m, 100m),
            Version = 1,
            UpdatedBy = updatedBy,
            UpdatedAt = now
        };

    public void Update(
        decimal weeklyCapacityEffort,
        string unit,
        Guid updatedBy,
        DateTimeOffset now,
        string? skillsJson = null,
        string? availabilityStatus = null,
        decimal? availabilityPercent = null,
        int? expectedVersion = null)
    {
        if (expectedVersion.HasValue && Version != expectedVersion.Value)
            throw new InvalidOperationException("Concurrency conflict on member capacity.");
        WeeklyCapacityEffort = Math.Max(0, weeklyCapacityEffort);
        Unit = ProjectDeliveryPolicy.NormalizeEstimationUnit(unit);
        if (skillsJson is not null) SkillsJson = string.IsNullOrWhiteSpace(skillsJson) ? "[]" : skillsJson.Trim();
        if (availabilityStatus is not null) AvailabilityStatus = NormalizeAvailabilityStatus(availabilityStatus);
        if (availabilityPercent.HasValue) AvailabilityPercent = Math.Clamp(availabilityPercent.Value, 0m, 100m);
        Version++;
        UpdatedBy = updatedBy;
        UpdatedAt = now;
    }

    public static string NormalizeAvailabilityStatus(string? value) => (value ?? "available").Trim().ToLowerInvariant() switch
    {
        "available" => "available",
        "limited" => "limited",
        "away" => "away",
        "unavailable" => "away",
        _ => "available"
    };
}
