using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Delivery;

public sealed class ProjectDeliveryPolicyConfiguration : IEntityTypeConfiguration<ProjectDeliveryPolicy>
{
    public void Configure(EntityTypeBuilder<ProjectDeliveryPolicy> builder)
    {
        builder.ToTable("project_delivery_policies", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RequiredApprovals).HasColumnName("required_approvals").HasDefaultValue(1);
        builder.Property(x => x.RequiredReviewerRolesJson).HasColumnName("required_reviewer_roles_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.PreventSelfApproval).HasColumnName("prevent_self_approval").HasDefaultValue(true);
        builder.Property(x => x.RequireResolvedDiscussions).HasColumnName("require_resolved_discussions").HasDefaultValue(true);
        builder.Property(x => x.RequireAnalysisChecks).HasColumnName("require_analysis_checks").HasDefaultValue(true);
        builder.Property(x => x.BlockOnCriticalFindings).HasColumnName("block_on_critical_findings").HasDefaultValue(true);
        builder.Property(x => x.RequireTargetBranchProtection).HasColumnName("require_target_branch_protection").HasDefaultValue(false);
        builder.Property(x => x.InvalidateApprovalsOnPush).HasColumnName("invalidate_approvals_on_push").HasDefaultValue(true);
        builder.Property(x => x.AutoAnalyzeBranchesJson).HasColumnName("auto_analyze_branches_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.AutoAnalyzePullRequests).HasColumnName("auto_analyze_pull_requests").HasDefaultValue(true);
        builder.Property(x => x.DefaultCodeAcceptancePolicyJson).HasColumnName("default_code_acceptance_policy_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.DefaultNonCodeAcceptancePolicyJson).HasColumnName("default_non_code_acceptance_policy_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ProjectTimezone).HasColumnName("project_timezone").HasMaxLength(64).IsRequired();
        builder.Property(x => x.EstimationUnit).HasColumnName("estimation_unit").HasMaxLength(32).IsRequired();
        builder.Property(x => x.WorkItemKeyPrefix).HasColumnName("work_item_key_prefix").HasMaxLength(16).IsRequired();
        builder.Property(x => x.DueSoonWindowDays).HasColumnName("due_soon_window_days").HasDefaultValue(3);
        builder.Property(x => x.AllowSingleMemberSelfAcceptance).HasColumnName("allow_single_member_self_acceptance").HasDefaultValue(false);
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ProjectId).IsUnique().HasDatabaseName("ux_project_delivery_policies_project");
    }
}

public sealed class ProjectMemberDelegationConfiguration : IEntityTypeConfiguration<ProjectMemberDelegation>
{
    public void Configure(EntityTypeBuilder<ProjectMemberDelegation> builder)
    {
        builder.ToTable("project_member_delegations", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.PermissionKey).HasColumnName("permission_key").HasMaxLength(80).IsRequired();
        builder.Property(x => x.GrantedBy).HasColumnName("granted_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.GrantedAt).HasColumnName("granted_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.RevokedAt).HasColumnName("revoked_at").HasColumnType("timestamptz");
        builder.Property(x => x.RevokedBy).HasColumnName("revoked_by").HasColumnType("uuid");

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.UserId, x.PermissionKey }).HasDatabaseName("ix_project_member_delegations_lookup");
    }
}

public sealed class PullRequestProjectionConfiguration : IEntityTypeConfiguration<PullRequestProjection>
{
    public void Configure(EntityTypeBuilder<PullRequestProjection> builder)
    {
        builder.ToTable("pull_requests", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProviderPrNumber).HasColumnName("provider_pr_number").IsRequired();
        builder.Property(x => x.ProviderPrId).HasColumnName("provider_pr_id");
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(300).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasColumnType("text").IsRequired();
        builder.Property(x => x.State).HasColumnName("state").HasCamelCaseEnumConversion().HasMaxLength(24).IsRequired();
        builder.Property(x => x.IsDraft).HasColumnName("is_draft");
        builder.Property(x => x.SourceBranch).HasColumnName("source_branch").HasMaxLength(200).IsRequired();
        builder.Property(x => x.TargetBranch).HasColumnName("target_branch").HasMaxLength(200).IsRequired();
        builder.Property(x => x.HeadCommitSha).HasColumnName("head_commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.BaseCommitSha).HasColumnName("base_commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.MergeCommitSha).HasColumnName("merge_commit_sha").HasMaxLength(64);
        builder.Property(x => x.AuthorUserId).HasColumnName("author_user_id").HasColumnType("uuid");
        builder.Property(x => x.AuthorExternalLogin).HasColumnName("author_external_login").HasMaxLength(120);
        builder.Property(x => x.ProviderUrl).HasColumnName("provider_url").HasMaxLength(500);
        builder.Property(x => x.MergeableState).HasColumnName("mergeable_state").HasCamelCaseEnumConversion().HasMaxLength(24).IsRequired();
        builder.Property(x => x.SyncState).HasColumnName("sync_state").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.LastSyncError).HasColumnName("last_sync_error").HasMaxLength(500);
        builder.Property(x => x.LastSyncedAt).HasColumnName("last_synced_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.ProviderUpdatedAt).HasColumnName("provider_updated_at").HasColumnType("timestamptz");
        builder.Property(x => x.MergedByUserId).HasColumnName("merged_by_user_id").HasColumnType("uuid");
        builder.Property(x => x.MergedAt).HasColumnName("merged_at").HasColumnType("timestamptz");
        builder.Property(x => x.ClosedAt).HasColumnName("closed_at").HasColumnType("timestamptz");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GitRepository>().WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.RepositoryId, x.ProviderPrNumber }).IsUnique().HasDatabaseName("ux_pull_requests_repo_number");
        builder.HasIndex(x => new { x.ProjectId, x.State, x.UpdatedAt }).HasDatabaseName("ix_pull_requests_project_state");
    }
}

public sealed class PullRequestReviewerConfiguration : IEntityTypeConfiguration<PullRequestReviewer>
{
    public void Configure(EntityTypeBuilder<PullRequestReviewer> builder)
    {
        builder.ToTable("pull_request_reviewers", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.PullRequestId).HasColumnName("pull_request_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RequestedBy).HasColumnName("requested_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Status)
            .HasColumnName("status")
            .HasMaxLength(32)
            .HasConversion(v => PullRequestReviewer.ToApiStatus(v), v => PullRequestReviewer.FromApiStatus(v))
            .IsRequired();
        builder.Property(x => x.RequestedAt).HasColumnName("requested_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.RespondedAt).HasColumnName("responded_at").HasColumnType("timestamptz");

        builder.HasOne<PullRequestProjection>().WithMany().HasForeignKey(x => x.PullRequestId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.PullRequestId, x.UserId }).IsUnique().HasDatabaseName("ux_pr_reviewers_pr_user");
        builder.HasIndex(x => new { x.UserId, x.Status }).HasDatabaseName("ix_pr_reviewers_user_status");
    }
}

public sealed class PullRequestReviewConfiguration : IEntityTypeConfiguration<PullRequestReview>
{
    public void Configure(EntityTypeBuilder<PullRequestReview> builder)
    {
        builder.ToTable("pull_request_reviews", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.PullRequestId).HasColumnName("pull_request_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ReviewerUserId).HasColumnName("reviewer_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Decision).HasColumnName("decision").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ReviewedHeadSha).HasColumnName("reviewed_head_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Body).HasColumnName("body").HasColumnType("text");
        builder.Property(x => x.IsStale).HasColumnName("is_stale");
        builder.Property(x => x.InvalidatedByCommitSha).HasColumnName("invalidated_by_commit_sha").HasMaxLength(64);
        builder.Property(x => x.InvalidatedAt).HasColumnName("invalidated_at").HasColumnType("timestamptz");
        builder.Property(x => x.ProviderReviewId).HasColumnName("provider_review_id");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<PullRequestProjection>().WithMany().HasForeignKey(x => x.PullRequestId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.PullRequestId, x.CreatedAt }).HasDatabaseName("ix_pr_reviews_pr_time");
    }
}

public sealed class ProjectPlanConfiguration : IEntityTypeConfiguration<ProjectPlan>
{
    public void Configure(EntityTypeBuilder<ProjectPlan> builder)
    {
        builder.ToTable("project_plans", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Objectives).HasColumnName("objectives").HasColumnType("text").IsRequired();
        builder.Property(x => x.PlannedStartDate).HasColumnName("planned_start_date").HasColumnType("date");
        builder.Property(x => x.PlannedEndDate).HasColumnName("planned_end_date").HasColumnType("date");
        builder.Property(x => x.ProjectTimezone).HasColumnName("project_timezone").HasMaxLength(64).IsRequired();
        builder.Property(x => x.PhasesJson).HasColumnName("phases_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.DeliveryCriteriaJson).HasColumnName("delivery_criteria_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.AcceptanceCriteriaJson).HasColumnName("acceptance_criteria_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.Assumptions).HasColumnName("assumptions").HasColumnType("text").IsRequired();
        builder.Property(x => x.CurrentVersionNumber).HasColumnName("current_version_number").HasDefaultValue(1);
        builder.Property(x => x.ApprovedBaselineVersionNumber).HasColumnName("approved_baseline_version_number");
        builder.Property(x => x.ApprovedBaselineAt).HasColumnName("approved_baseline_at").HasColumnType("timestamptz");
        builder.Property(x => x.ApprovedBaselineBy).HasColumnName("approved_baseline_by").HasColumnType("uuid");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ProjectId).IsUnique().HasDatabaseName("ux_project_plans_project");
    }
}

public sealed class ProjectPlanVersionConfiguration : IEntityTypeConfiguration<ProjectPlanVersion>
{
    public void Configure(EntityTypeBuilder<ProjectPlanVersion> builder)
    {
        builder.ToTable("project_plan_versions", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectPlanId).HasColumnName("project_plan_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.VersionNumber).HasColumnName("version_number").IsRequired();
        builder.Property(x => x.IsApprovedBaseline).HasColumnName("is_approved_baseline");
        builder.Property(x => x.ChangeSummary).HasColumnName("change_summary").HasMaxLength(300).IsRequired();
        builder.Property(x => x.ChangeReason).HasColumnName("change_reason").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.SnapshotJson).HasColumnName("snapshot_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.TotalPlannedEffort).HasColumnName("total_planned_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.WorkItemCount).HasColumnName("work_item_count");
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<ProjectPlan>().WithMany().HasForeignKey(x => x.ProjectPlanId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.ProjectPlanId, x.VersionNumber }).IsUnique().HasDatabaseName("ux_project_plan_versions_plan_ver");
    }
}

public sealed class MilestoneConfiguration : IEntityTypeConfiguration<Milestone>
{
    public void Configure(EntityTypeBuilder<Milestone> builder)
    {
        builder.ToTable("milestones", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectPlanId).HasColumnName("project_plan_id").HasColumnType("uuid");
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasColumnType("text").IsRequired();
        builder.Property(x => x.StartDate).HasColumnName("start_date").HasColumnType("date");
        builder.Property(x => x.TargetDate).HasColumnName("target_date").HasColumnType("date");
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").HasColumnType("uuid");
        builder.Property(x => x.Status).HasColumnName("status").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.DeliveryCriteriaJson).HasColumnName("delivery_criteria_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.PlannedWeight).HasColumnName("planned_weight").HasColumnType("numeric(10,2)");
        builder.Property(x => x.RelatedMilestoneIdsJson).HasColumnName("related_milestone_ids_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.AcceptedAt).HasColumnName("accepted_at").HasColumnType("timestamptz");
        builder.Property(x => x.AcceptedBy).HasColumnName("accepted_by").HasColumnType("uuid");
        builder.Property(x => x.AcceptanceNotes).HasColumnName("acceptance_notes").HasMaxLength(1000);
        builder.Property(x => x.CancelledAt).HasColumnName("cancelled_at").HasColumnType("timestamptz");
        builder.Property(x => x.CancelReason).HasColumnName("cancel_reason").HasMaxLength(1000);
        builder.Property(x => x.SortOrder).HasColumnName("sort_order");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.Status, x.TargetDate }).HasDatabaseName("ix_milestones_project_status_date");
    }
}

public sealed class MilestoneAcceptanceRecordConfiguration : IEntityTypeConfiguration<MilestoneAcceptanceRecord>
{
    public void Configure(EntityTypeBuilder<MilestoneAcceptanceRecord> builder)
    {
        builder.ToTable("milestone_acceptance_records", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.MilestoneId).HasColumnName("milestone_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Action).HasColumnName("action").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.EvidenceJson).HasColumnName("evidence_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Milestone>().WithMany().HasForeignKey(x => x.MilestoneId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.MilestoneId, x.CreatedAt }).HasDatabaseName("ix_milestone_acceptances_milestone_time");
    }
}

public sealed class SprintConfiguration : IEntityTypeConfiguration<Sprint>
{
    public void Configure(EntityTypeBuilder<Sprint> builder)
    {
        builder.ToTable("sprints", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.MilestoneId).HasColumnName("milestone_id").HasColumnType("uuid");
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.Goal).HasColumnName("goal").HasColumnType("text").IsRequired();
        builder.Property(x => x.StartDate).HasColumnName("start_date").HasColumnType("date");
        builder.Property(x => x.EndDate).HasColumnName("end_date").HasColumnType("date");
        builder.Property(x => x.Status).HasColumnName("status").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CapacityEffort).HasColumnName("capacity_effort").HasColumnType("numeric(10,2)");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.Status }).HasDatabaseName("ix_sprints_project_status");
    }
}

public sealed class ProjectWorkItemSequenceConfiguration : IEntityTypeConfiguration<ProjectWorkItemSequence>
{
    public void Configure(EntityTypeBuilder<ProjectWorkItemSequence> builder)
    {
        builder.ToTable("project_work_item_sequences", "delivery");
        builder.HasKey(x => x.ProjectId);
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid");
        builder.Property(x => x.Prefix).HasColumnName("prefix").HasMaxLength(16).IsRequired();
        builder.Property(x => x.NextNumber).HasColumnName("next_number").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class WorkItemConfiguration : IEntityTypeConfiguration<WorkItem>
{
    public void Configure(EntityTypeBuilder<WorkItem> builder)
    {
        builder.ToTable("work_items", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SequenceNumber).HasColumnName("sequence_number").IsRequired();
        builder.Property(x => x.Key).HasColumnName("key").HasMaxLength(32).IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(300).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasColumnType("text").IsRequired();
        builder.Property(x => x.Type).HasColumnName("type").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(24).IsRequired();
        builder.Property(x => x.WorkflowMode).HasColumnName("workflow_mode").HasCamelCaseEnumConversion().HasMaxLength(24).IsRequired();
        builder.Property(x => x.ReporterUserId).HasColumnName("reporter_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.PrimaryAssigneeUserId).HasColumnName("primary_assignee_user_id").HasColumnType("uuid");
        builder.Property(x => x.ReviewerUserId).HasColumnName("reviewer_user_id").HasColumnType("uuid");
        builder.Property(x => x.AcceptanceOwnerUserId).HasColumnName("acceptance_owner_user_id").HasColumnType("uuid");
        builder.Property(x => x.NeedsReassignment).HasColumnName("needs_reassignment");
        builder.Property(x => x.ReassignmentReason).HasColumnName("reassignment_reason").HasMaxLength(300);
        builder.Property(x => x.StartDate).HasColumnName("start_date").HasColumnType("date");
        builder.Property(x => x.DueDate).HasColumnName("due_date").HasColumnType("date");
        builder.Property(x => x.EstimatedEffort).HasColumnName("estimated_effort").HasColumnType("numeric(10,2)");
        builder.Property(x => x.EstimatedDurationDays).HasColumnName("estimated_duration_days").HasColumnType("numeric(6,2)");
        builder.Property(x => x.EstimationUnit).HasColumnName("estimation_unit").HasMaxLength(32).IsRequired();
        builder.Property(x => x.MilestoneId).HasColumnName("milestone_id").HasColumnType("uuid");
        builder.Property(x => x.SprintId).HasColumnName("sprint_id").HasColumnType("uuid");
        builder.Property(x => x.ParentWorkItemId).HasColumnName("parent_work_item_id").HasColumnType("uuid");
        builder.Property(x => x.LabelsJson).HasColumnName("labels_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.RequiredSkillsJson).HasColumnName("required_skills_json").HasColumnType("jsonb").HasDefaultValue("[]").IsRequired();
        builder.Property(x => x.RelatedModuleKeysJson).HasColumnName("related_module_keys_json").HasColumnType("jsonb").HasDefaultValue("[]").IsRequired();
        builder.Property(x => x.AcceptanceCriteriaJson).HasColumnName("acceptance_criteria_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.IsBlocked).HasColumnName("is_blocked");
        builder.Property(x => x.BlockedReason).HasColumnName("blocked_reason").HasMaxLength(500);
        builder.Property(x => x.ExcludeFromProgress).HasColumnName("exclude_from_progress");
        builder.Property(x => x.IsInApprovedPlan).HasColumnName("is_in_approved_plan").HasDefaultValue(true);
        builder.Property(x => x.WasReopened).HasColumnName("was_reopened");
        builder.Property(x => x.SortOrder).HasColumnName("sort_order");
        builder.Property(x => x.BoardColumnOrder).HasColumnName("board_column_order");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");
        builder.Property(x => x.AcceptedAt).HasColumnName("accepted_at").HasColumnType("timestamptz");
        builder.Property(x => x.AcceptedBy).HasColumnName("accepted_by").HasColumnType("uuid");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Milestone>().WithMany().HasForeignKey(x => x.MilestoneId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Sprint>().WithMany().HasForeignKey(x => x.SprintId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.ParentWorkItemId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique().HasDatabaseName("ux_work_items_project_key");
        builder.HasIndex(x => new { x.ProjectId, x.SequenceNumber }).IsUnique().HasDatabaseName("ux_work_items_project_seq");
        builder.HasIndex(x => new { x.ProjectId, x.Status, x.BoardColumnOrder }).HasDatabaseName("ix_work_items_project_status");
        builder.HasIndex(x => new { x.ProjectId, x.PrimaryAssigneeUserId }).HasDatabaseName("ix_work_items_project_assignee");
        builder.HasIndex(x => new { x.ProjectId, x.MilestoneId }).HasDatabaseName("ix_work_items_project_milestone");
        builder.HasIndex(x => new { x.ProjectId, x.ParentWorkItemId }).HasDatabaseName("ix_work_items_project_parent");
        builder.HasIndex(x => new { x.ProjectId, x.DueDate }).HasDatabaseName("ix_work_items_project_due_date");
        builder.HasIndex(x => new { x.ProjectId, x.SprintId }).HasDatabaseName("ix_work_items_project_sprint");
    }
}

public sealed class WorkItemCollaboratorConfiguration : IEntityTypeConfiguration<WorkItemCollaborator>
{
    public void Configure(EntityTypeBuilder<WorkItemCollaborator> builder)
    {
        builder.ToTable("work_item_collaborators", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Role).HasColumnName("role").HasMaxLength(32).IsRequired();
        builder.Property(x => x.AddedAt).HasColumnName("added_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkItemId, x.UserId }).IsUnique().HasDatabaseName("ux_work_item_collaborators_item_user");
    }
}

public sealed class WorkItemEffortLogConfiguration : IEntityTypeConfiguration<WorkItemEffortLog>
{
    public void Configure(EntityTypeBuilder<WorkItemEffortLog> builder)
    {
        builder.ToTable("work_item_effort_logs", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Amount).HasColumnName("amount").HasColumnType("numeric(10,2)");
        builder.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(32).IsRequired();
        builder.Property(x => x.LoggedDate).HasColumnName("logged_date").HasColumnType("date");
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkItemId, x.LoggedDate }).HasDatabaseName("ix_work_item_effort_logs_item_date");
    }
}

public sealed class WorkItemChecklistItemConfiguration : IEntityTypeConfiguration<WorkItemChecklistItem>
{
    public void Configure(EntityTypeBuilder<WorkItemChecklistItem> builder)
    {
        builder.ToTable("work_item_checklist_items", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(300).IsRequired();
        builder.Property(x => x.IsCompleted).HasColumnName("is_completed");
        builder.Property(x => x.CompletedBy).HasColumnName("completed_by").HasColumnType("uuid");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamptz");
        builder.Property(x => x.SortOrder).HasColumnName("sort_order");

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkItemId, x.SortOrder }).HasDatabaseName("ix_work_item_checklist_item_order");
    }
}

public sealed class WorkItemDependencyConfiguration : IEntityTypeConfiguration<WorkItemDependency>
{
    public void Configure(EntityTypeBuilder<WorkItemDependency> builder)
    {
        builder.ToTable("work_item_dependencies", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SourceWorkItemId).HasColumnName("source_work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.TargetWorkItemId).HasColumnName("target_work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RelationType).HasColumnName("relation_type").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.SourceWorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.TargetWorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.SourceWorkItemId, x.TargetWorkItemId, x.RelationType }).IsUnique().HasDatabaseName("ux_work_item_dependencies_triple");
        builder.HasIndex(x => x.TargetWorkItemId).HasDatabaseName("ix_work_item_dependencies_target");
        builder.HasIndex(x => new { x.ProjectId, x.RelationType }).HasDatabaseName("ix_work_item_dependencies_project_rel");
    }
}

public sealed class WorkItemStatusHistoryConfiguration : IEntityTypeConfiguration<WorkItemStatusHistory>
{
    public void Configure(EntityTypeBuilder<WorkItemStatusHistory> builder)
    {
        builder.ToTable("work_item_status_history", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.FromStatus).HasColumnName("from_status").HasMaxLength(32).IsRequired();
        builder.Property(x => x.ToStatus).HasColumnName("to_status").HasMaxLength(32).IsRequired();
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkItemId, x.CreatedAt }).HasDatabaseName("ix_work_item_status_history_item_time");
    }
}

public sealed class WorkItemGitLinkConfiguration : IEntityTypeConfiguration<WorkItemGitLink>
{
    public void Configure(EntityTypeBuilder<WorkItemGitLink> builder)
    {
        builder.ToTable("work_item_git_links", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.TargetType).HasColumnName("target_type").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.BranchName).HasColumnName("branch_name").HasMaxLength(200);
        builder.Property(x => x.CommitSha).HasColumnName("commit_sha").HasMaxLength(64);
        builder.Property(x => x.PullRequestId).HasColumnName("pull_request_id").HasColumnType("uuid");
        builder.Property(x => x.LinkMethod).HasColumnName("link_method").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ProvenanceText).HasColumnName("provenance_text").HasMaxLength(300);
        builder.Property(x => x.IsDeliveryEvidence).HasColumnName("is_delivery_evidence").HasDefaultValue(true);
        builder.Property(x => x.LinkedByUserId).HasColumnName("linked_by_user_id").HasColumnType("uuid");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.WorkItemId).HasDatabaseName("ix_work_item_git_links_item");
        builder.HasIndex(x => new { x.RepositoryId, x.CommitSha }).HasDatabaseName("ix_work_item_git_links_repo_commit");
        builder.HasIndex(x => x.PullRequestId).HasDatabaseName("ix_work_item_git_links_pr");
    }
}

public sealed class WorkItemFindingLinkConfiguration : IEntityTypeConfiguration<WorkItemFindingLink>
{
    public void Configure(EntityTypeBuilder<WorkItemFindingLink> builder)
    {
        builder.ToTable("work_item_finding_links", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.FindingStateId).HasColumnName("finding_state_id").HasColumnType("uuid");
        builder.Property(x => x.StableFindingKey).HasColumnName("stable_finding_key").HasMaxLength(128).IsRequired();
        builder.Property(x => x.BranchName).HasColumnName("branch_name").HasMaxLength(200);
        builder.Property(x => x.LinkedByUserId).HasColumnName("linked_by_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkItemId, x.StableFindingKey }).IsUnique().HasDatabaseName("ux_work_item_finding_links_item_key");
        builder.HasIndex(x => new { x.ProjectId, x.StableFindingKey }).HasDatabaseName("ix_work_item_finding_links_project_key");
    }
}

public sealed class WorkItemAttachmentConfiguration : IEntityTypeConfiguration<WorkItemAttachment>
{
    public void Configure(EntityTypeBuilder<WorkItemAttachment> builder)
    {
        builder.ToTable("work_item_attachments", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.VaultAssetId).HasColumnName("vault_asset_id").HasColumnType("uuid");
        builder.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(260).IsRequired();
        builder.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(120).IsRequired();
        builder.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        builder.Property(x => x.ExternalReference).HasColumnName("external_reference").HasMaxLength(500);
        builder.Property(x => x.UploadedBy).HasColumnName("uploaded_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.WorkItemId).HasDatabaseName("ix_work_item_attachments_item");
    }
}

public sealed class WorkItemAcceptanceConfiguration : IEntityTypeConfiguration<WorkItemAcceptance>
{
    public void Configure(EntityTypeBuilder<WorkItemAcceptance> builder)
    {
        builder.ToTable("work_item_acceptances", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.WorkItemId).HasColumnName("work_item_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Action).HasColumnName("action").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.TargetCommitSha).HasColumnName("target_commit_sha").HasMaxLength(64);
        builder.Property(x => x.PullRequestId).HasColumnName("pull_request_id").HasColumnType("uuid");
        builder.Property(x => x.EvidenceJson).HasColumnName("evidence_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(1000);
        builder.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkItemId, x.CreatedAt }).HasDatabaseName("ix_work_item_acceptances_item_time");
        builder.HasIndex(x => new { x.ProjectId, x.WorkItemId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName("ux_work_item_acceptances_idempotency");
    }
}

public sealed class WorkItemSavedFilterConfiguration : IEntityTypeConfiguration<WorkItemSavedFilter>
{
    public void Configure(EntityTypeBuilder<WorkItemSavedFilter> builder)
    {
        builder.ToTable("work_item_saved_filters", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(120).IsRequired();
        builder.Property(x => x.IsShared).HasColumnName("is_shared");
        builder.Property(x => x.FilterJson).HasColumnName("filter_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.OwnerUserId }).HasDatabaseName("ix_work_item_saved_filters_project_owner");
    }
}

public sealed class ProjectProgressSnapshotConfiguration : IEntityTypeConfiguration<ProjectProgressSnapshot>
{
    public void Configure(EntityTypeBuilder<ProjectProgressSnapshot> builder)
    {
        builder.ToTable("project_progress_snapshots", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SnapshotDate).HasColumnName("snapshot_date").HasColumnType("date").IsRequired();
        builder.Property(x => x.ProjectTimezone).HasColumnName("project_timezone").HasMaxLength(64).IsRequired();
        builder.Property(x => x.EstimationMethod).HasColumnName("estimation_method").HasMaxLength(32).IsRequired();
        builder.Property(x => x.TotalPlannedEffort).HasColumnName("total_planned_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.AcceptedEffort).HasColumnName("accepted_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.InProgressEffort).HasColumnName("in_progress_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.InReviewEffort).HasColumnName("in_review_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.AwaitingAcceptanceEffort).HasColumnName("awaiting_acceptance_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.BlockedEffort).HasColumnName("blocked_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.OverdueEffort).HasColumnName("overdue_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.BaselinePlannedEffort).HasColumnName("baseline_planned_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.AddedScopeEffort).HasColumnName("added_scope_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.RemovedScopeEffort).HasColumnName("removed_scope_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.ReopenedEffort).HasColumnName("reopened_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.RemainingEffort).HasColumnName("remaining_effort").HasColumnType("numeric(12,2)");
        builder.Property(x => x.PlannedProgressPercent).HasColumnName("planned_progress_percent").HasColumnType("numeric(6,2)");
        builder.Property(x => x.OfficialProgressPercent).HasColumnName("official_progress_percent").HasColumnType("numeric(6,2)");
        builder.Property(x => x.ScheduleVariancePercent).HasColumnName("schedule_variance_percent").HasColumnType("numeric(6,2)");
        builder.Property(x => x.MilestoneSummaryJson).HasColumnName("milestone_summary_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.SnapshotDate }).IsUnique().HasDatabaseName("ux_project_progress_snapshots_project_date");
    }
}

public sealed class ProjectMemberCapacityConfiguration : IEntityTypeConfiguration<ProjectMemberCapacity>
{
    public void Configure(EntityTypeBuilder<ProjectMemberCapacity> builder)
    {
        builder.ToTable("project_member_capacities", "delivery");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.WeeklyCapacityEffort).HasColumnName("weekly_capacity_effort").HasColumnType("numeric(10,2)");
        builder.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(32).IsRequired();
        builder.Property(x => x.SkillsJson).HasColumnName("skills_json").HasColumnType("jsonb").HasDefaultValue("[]").IsRequired();
        builder.Property(x => x.AvailabilityStatus).HasColumnName("availability_status").HasMaxLength(24).HasDefaultValue("available").IsRequired();
        builder.Property(x => x.AvailabilityPercent).HasColumnName("availability_percent").HasColumnType("numeric(5,2)").HasDefaultValue(100m);
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.UserId }).IsUnique().HasDatabaseName("ux_project_member_capacities_project_user");
    }
}
