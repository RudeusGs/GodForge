import { computed } from 'vue';
import {
    permissionsForRole,
    projectPermissions,
    roleHasPermission,
    type ProjectPermission,
} from './permissions';

/**
 * Centralized frontend authorization.
 *
 * Every view that renders a role-gated affordance must derive it from this composable
 * instead of hand-rolling role checks. The composable answers a single question:
 * "given the project role the server told us about, may this user perform this
 * action right now?"
 *
 * Two orthogonal conditions are combined, matching the backend's effective-permission
 * rule (platform minimum ∩ organization policy ∩ project role ∩ resource policy):
 *
 * 1. The role must grant the permission (see `permissions.ts`, which mirrors the
 *    backend `RolePermissions` table).
 * 2. The tenant must be mutable — a suspended or archived organization/project
 *    forbids mutations regardless of role. Read-only access is unaffected.
 *
 * This is an affordance layer only. The API remains the sole authority; a stale client
 * can never escalate because every mutation is re-authorized server-side.
 */
export function useProjectPermissions(options: {
    role: () => string | undefined | null;
    /** True only when BOTH the organization and the project are active. */
    mutable?: () => boolean;
}) {
    const granted = computed(() => permissionsForRole(options.role()));
    const mutable = computed(() => options.mutable?.() ?? true);

    /**
     * Permission check that also requires a mutable tenant.
     * Use for actions that WRITE (upload, resolve, push, generate, export).
     */
    const can = computed(() => (permission: ProjectPermission) =>
        mutable.value && granted.value.has(permission));

    /**
     * Permission check that ignores tenant mutability.
     * Use for actions that READ or that must remain available for audit purposes.
     */
    const canRead = computed(() => (permission: ProjectPermission) => granted.value.has(permission));

    const canManageMembers = computed(() => can.value(projectPermissions.projectMembersAdd));
    const canManageRepository = computed(() => can.value(projectPermissions.repositoryManage));
    const canPush = computed(() => can.value(projectPermissions.repositoryPush));
    const canSync = computed(() => can.value(projectPermissions.repositorySync));
    const canTriggerAnalysis = computed(() => can.value(projectPermissions.analysisTrigger));
    const canManageAnalysis = computed(() => can.value(projectPermissions.analysisManage));
    const canUploadAssets = computed(() => can.value(projectPermissions.assetsUpload));
    const canManageAssetPolicy = computed(() => can.value(projectPermissions.assetsManagePolicy));
    const canResolveFindings = computed(() => can.value(projectPermissions.findingsResolve));
    const canAssignFindings = computed(() => can.value(projectPermissions.findingsAssign));
    const canCommentFindings = computed(() => can.value(projectPermissions.findingsComment));
    const canSuppressFindings = computed(() => can.value(projectPermissions.findingsSuppress));
    const canExportReports = computed(() => can.value(projectPermissions.reportsExport));
    const canCancelJobs = computed(() => can.value(projectPermissions.jobsCancel));
    const canUpdateProject = computed(() => can.value(projectPermissions.projectsUpdate));
    const canDeleteProject = computed(() => can.value(projectPermissions.projectsDelete));
    const canTransferProjectOwnership = computed(() => can.value(projectPermissions.projectMembersTransferOwnership));
    const canReadProjectAudit = computed(() => can.value(projectPermissions.projectAuditRead));
    const canReadProtectedAssets = computed(() => can.value(projectPermissions.assetsReadProtected));
    const canCreateWorkItems = computed(() => can.value(projectPermissions.workItemsCreate));
    const canUpdateWorkItems = computed(() => can.value(projectPermissions.workItemsUpdate));
    const canAssignWorkItems = computed(() => can.value(projectPermissions.workItemsAssign));
    const canSelectReviewer = computed(() => can.value(projectPermissions.workItemsSelectReviewer));
    const canSelectAcceptanceOwner = computed(() => can.value(projectPermissions.workItemsSelectAcceptanceOwner));
    const canManageEstimates = computed(() => can.value(projectPermissions.workItemsManageEstimates));
    const canManagePlanScope = computed(() => can.value(projectPermissions.workItemsManagePlanScope));
    const canManageGovernance = computed(() => can.value(projectPermissions.workItemsManageGovernance));
    const canCancelWorkItems = computed(() => can.value(projectPermissions.workItemsCancel));
    const canTransitionWorkItems = computed(() => can.value(projectPermissions.workItemsTransition));
    const canAcceptWorkItems = computed(() => can.value(projectPermissions.workItemsAccept));
    const canManagePlans = computed(() => can.value(projectPermissions.plansManage));
    const canManageMilestones = computed(() => can.value(projectPermissions.milestonesManage));
    const canReadWorkload = computed(() => canRead.value(projectPermissions.workloadRead));
    const canCreateDiscussions = computed(() => can.value(projectPermissions.discussionsCreate));
    const canModerateDiscussions = computed(() => can.value(projectPermissions.discussionsModerate));
    const canCreateReviews = computed(() => can.value(projectPermissions.reviewsCreate));
    const canApproveReviews = computed(() => can.value(projectPermissions.reviewsApprove));
    const canCreatePullRequests = computed(() => can.value(projectPermissions.pullRequestsCreate));
    const canMergePullRequests = computed(() => can.value(projectPermissions.pullRequestsMerge));
    const canCreateBranches = computed(() => can.value(projectPermissions.branchesCreate));

    return {
        granted,
        mutable,
        can,
        canRead,
        canManageMembers,
        canManageRepository,
        canPush,
        canSync,
        canTriggerAnalysis,
        canManageAnalysis,
        canUploadAssets,
        canManageAssetPolicy,
        canResolveFindings,
        canAssignFindings,
        canCommentFindings,
        canSuppressFindings,
        canExportReports,
        canCancelJobs,
        canUpdateProject,
        canDeleteProject,
        canTransferProjectOwnership,
        canReadProjectAudit,
        canReadProtectedAssets,
        canCreateWorkItems,
        canUpdateWorkItems,
        canAssignWorkItems,
        canSelectReviewer,
        canSelectAcceptanceOwner,
        canManageEstimates,
        canManagePlanScope,
        canManageGovernance,
        canCancelWorkItems,
        canTransitionWorkItems,
        canAcceptWorkItems,
        canManagePlans,
        canManageMilestones,
        canReadWorkload,
        canCreateDiscussions,
        canModerateDiscussions,
        canCreateReviews,
        canApproveReviews,
        canCreatePullRequests,
        canMergePullRequests,
        canCreateBranches,
    };
}

/** Non-reactive helper for one-off checks outside of a component setup. */
export function hasProjectPermission(role: string | undefined | null, permission: ProjectPermission): boolean {
    return roleHasPermission(role, permission);
}
