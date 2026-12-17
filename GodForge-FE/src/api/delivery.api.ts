import baseApi from './baseApi';
import type { ApiResponse } from './api.models';
import type { PageResponse } from './workspace/workspace.models';
import type { RepositoryBranch, RepositoryCommit } from './repository/repository.models';

export interface EnrichedRepositoryBranch extends RepositoryBranch {
    lastSyncedAt?: string | null;
    latestAnalyzedCommitSha?: string | null;
    analysisFreshness: 'fresh' | 'stale' | 'not_analyzed' | string;
    aheadBy?: number | null;
    behindBy?: number | null;
    openPullRequestCount: number;
    unresolvedThreadCount: number;
}

export interface DiffLine {
    kind: 'add' | 'delete' | 'context' | string;
    oldLineNumber?: number | null;
    newLineNumber?: number | null;
    content: string;
}

export interface DiffHunk {
    header: string;
    oldStart: number;
    oldCount: number;
    newStart: number;
    newCount: number;
    lines: DiffLine[];
}

export interface DiffFile {
    filePath: string;
    previousFilePath?: string | null;
    status: string;
    isBinary: boolean;
    additions: number;
    deletions: number;
    hunks: DiffHunk[];
}

export interface ParsedUnifiedDiff {
    baseCommitSha: string;
    headCommitSha: string;
    truncated: boolean;
    files: DiffFile[];
}

export interface ReviewCommentEdit {
    id: string;
    previousContent: string;
    editedBy: string;
    editedByDisplayName: string;
    editedAt: string;
}

export interface ReviewThreadComment {
    id: string;
    threadId: string;
    authorId: string;
    authorDisplayName: string;
    parentCommentId?: string | null;
    content: string;
    editedAt?: string | null;
    editedBy?: string | null;
    editCount: number;
    isDeleted: boolean;
    deletedAt?: string | null;
    moderationReason?: string | null;
    mentionedUserIds: string[];
    version: number;
    createdAt: string;
    editHistory: ReviewCommentEdit[];
}

export interface ReviewAnchorMapping {
    id: string;
    targetCommitSha: string;
    mappedFilePath?: string | null;
    mappedStartLine?: number | null;
    mappedEndLine?: number | null;
    mappingStatus: 'current' | 'mapped' | 'outdated' | 'ambiguous' | 'original_unavailable' | string;
    explanation: string;
    createdAt: string;
}

export interface ReviewThread {
    id: string;
    projectId: string;
    repositoryId?: string | null;
    contextType: 'branch' | 'commit' | 'file' | 'source_range' | 'pull_request' | 'finding' | 'work_item' | string;
    targetId: string;
    title?: string | null;
    branchName?: string | null;
    commitSha?: string | null;
    filePath?: string | null;
    startLine?: number | null;
    endLine?: number | null;
    startColumn?: number | null;
    endColumn?: number | null;
    diffSide?: string | null;
    contextSnippet?: string | null;
    contextFingerprint?: string | null;
    pullRequestId?: string | null;
    reviewRevisionSha?: string | null;
    anchorStatus: 'current' | 'mapped' | 'outdated' | 'ambiguous' | 'original_unavailable' | string;
    status: 'open' | 'resolved' | 'closed' | string;
    createdBy: string;
    createdByDisplayName: string;
    resolvedBy?: string | null;
    resolvedAt?: string | null;
    commentCount: number;
    permalink: string;
    version: number;
    createdAt: string;
    updatedAt: string;
    latestMapping?: ReviewAnchorMapping | null;
}

export interface ReviewThreadDetail {
    thread: ReviewThread;
    comments: ReviewThreadComment[];
    anchorMappings: ReviewAnchorMapping[];
}

export interface PullRequestReviewer {
    userId: string;
    displayName: string;
    role: string;
    status: string;
    requestedAt: string;
    respondedAt?: string | null;
}

export interface PullRequestReview {
    id: string;
    reviewerUserId: string;
    reviewerDisplayName: string;
    decision: 'comment' | 'approve' | 'requestchanges' | 'request_changes' | string;
    reviewedHeadSha: string;
    body?: string | null;
    isStale: boolean;
    invalidatedByCommitSha?: string | null;
    invalidatedAt?: string | null;
    createdAt: string;
}

export interface PullRequestMergeGateItem {
    gate: string;
    passed: boolean;
    reason: string;
}

export interface PullRequestMergeReadiness {
    canMerge: boolean;
    providerWriteSupported: boolean;
    validApprovals: number;
    requiredApprovals: number;
    activeChangeRequests: number;
    unresolvedThreads: number;
    gates: PullRequestMergeGateItem[];
    blockerReasons: string[];
}

export interface PullRequestAnalysisComparison {
    baseAnalyzed: boolean;
    headAnalyzed: boolean;
    baseCommitSha?: string | null;
    headCommitSha?: string | null;
    baseHealthScore?: number | null;
    headHealthScore?: number | null;
    healthScoreDelta?: number | null;
    newFindingCount: number;
    newCriticalFindingCount: number;
    resolvedFindingCount: number;
    newCycleCount: number;
    addedSceneOrResourceCount: number;
    removedSceneOrResourceCount: number;
    changedDependencyCount: number;
    qualityGatePassed: boolean;
    coverageNote: string;
    newFindingsSummary: string[];
    resolvedFindingsSummary: string[];
}

export interface PullRequestFile {
    filePath: string;
    previousFilePath?: string | null;
    status: string;
    additions: number;
    deletions: number;
    changes: number;
}

export interface PullRequestSummary {
    id: string;
    projectId: string;
    repositoryId: string;
    number: number;
    title: string;
    state: 'open' | 'closed' | 'merged' | string;
    isDraft: boolean;
    sourceBranch: string;
    targetBranch: string;
    headCommitSha: string;
    baseCommitSha: string;
    mergeCommitSha?: string | null;
    authorUserId?: string | null;
    authorDisplayName?: string | null;
    authorExternalLogin?: string | null;
    providerUrl?: string | null;
    mergeableState: string;
    syncState: string;
    approvalCount: number;
    unresolvedThreadCount: number;
    linkedWorkItemCount: number;
    updatedAt: string;
    mergedAt?: string | null;
}

export interface PullRequestDetail {
    pullRequest: PullRequestSummary;
    description: string;
    lastSyncError?: string | null;
    lastSyncedAt: string;
    providerWriteSupported: boolean;
    reviewers: PullRequestReviewer[];
    reviews: PullRequestReview[];
    files: PullRequestFile[];
    diff?: ParsedUnifiedDiff | null;
    commits: RepositoryCommit[];
    linkedWorkItems: WorkItemSummary[];
    linkedFindingKeys: string[];
    threads: ReviewThread[];
    analysis: PullRequestAnalysisComparison;
    mergeReadiness: PullRequestMergeReadiness;
    filesComplete?: boolean;
    commitsComplete?: boolean;
    maxRetrievedFiles?: number | null;
    maxRetrievedCommits?: number | null;
    retrievalCompletenessNote?: string | null;
}

export interface BranchFindingState {
    id: string;
    branchName: string;
    stableFindingKey: string;
    status: string;
    firstObservedCommitSha: string;
    lastObservedCommitSha: string;
    lastEvaluatedCommitSha: string;
    verifiedFixedCommitSha?: string | null;
    verifiedRuleSetVersion?: string | null;
    fixCommitSha?: string | null;
    linkedPullRequestId?: string | null;
    suppressionScope?: string | null;
    reason?: string | null;
    reappearanceCount: number;
    updatedAt: string;
}

export interface FindingOccurrence {
    id: string;
    commitSha: string;
    branchName?: string | null;
    ruleCode: string;
    ruleVersion: string;
    ruleSetVersion: string;
    severity: string;
    category: string;
    filePath?: string | null;
    nodePath?: string | null;
    lineNumber?: number | null;
    message: string;
    isSuppressed: boolean;
    observedAt: string;
}

export interface FindingBranchesSummary {
    stableFindingKey: string;
    branches: BranchFindingState[];
    occurrences: FindingOccurrence[];
    linkedWorkItems: WorkItemSummary[];
}

export interface WorkItemSummary {
    id: string;
    projectId: string;
    key: string;
    title: string;
    type: string;
    status: string;
    priority: string;
    workflowMode: string;
    reporterUserId: string;
    reporterDisplayName: string;
    primaryAssigneeUserId?: string | null;
    primaryAssigneeDisplayName?: string | null;
    reviewerUserId?: string | null;
    reviewerDisplayName?: string | null;
    acceptanceOwnerUserId?: string | null;
    needsReassignment: boolean;
    reassignmentReason?: string | null;
    startDate?: string | null;
    dueDate?: string | null;
    estimatedEffort?: number | null;
    estimationUnit: string;
    milestoneId?: string | null;
    milestoneTitle?: string | null;
    sprintId?: string | null;
    parentWorkItemId?: string | null;
    parentWorkItemKey?: string | null;
    labels: string[];
    isBlocked: boolean;
    blockedReason?: string | null;
    excludeFromProgress: boolean;
    isInApprovedPlan?: boolean;
    checklistCompleted: number;
    checklistTotal: number;
    linkedPrCount: number;
    linkedFindingCount: number;
    discussionCount: number;
    boardColumnOrder: number;
    version: number;
    updatedAt: string;
    estimatedDurationDays?: number | null;
    requiredSkills?: string[];
    relatedModuleKeys?: string[];
    subtaskCount?: number;
    subtaskCompletedCount?: number;
    linkedPrStatus?: string | null;
    deadlineBucket?: string | null;
    daysUntilDue?: number | null;
}

export interface WorkItemChecklist {
    id: string;
    title: string;
    isCompleted: boolean;
    completedBy?: string | null;
    completedAt?: string | null;
    sortOrder: number;
}

export interface WorkItemDependency {
    id: string;
    otherWorkItemId: string;
    otherWorkItemKey: string;
    otherWorkItemTitle: string;
    otherWorkItemStatus: string;
    direction: string;
    relationType: string;
}

export interface WorkItemEffortLog {
    id: string;
    userId: string;
    userDisplayName: string;
    amount: number;
    unit: string;
    loggedDate: string;
    notes?: string | null;
    createdAt: string;
}

export interface WorkItemStatusHistory {
    id: string;
    fromStatus: string;
    toStatus: string;
    actorUserId: string;
    actorDisplayName: string;
    reason?: string | null;
    createdAt: string;
}

export interface WorkItemGitLink {
    id: string;
    targetType: string;
    branchName?: string | null;
    commitSha?: string | null;
    pullRequestId?: string | null;
    pullRequestNumber?: number | null;
    pullRequestState?: string | null;
    linkMethod: string;
    provenanceText?: string | null;
    isDeliveryEvidence?: boolean;
    createdAt: string;
}

export interface WorkItemFindingLink {
    id: string;
    stableFindingKey: string;
    branchName?: string | null;
    ruleCode?: string | null;
    severity?: string | null;
    findingStatus?: string | null;
    createdAt: string;
}

export interface WorkItemAttachment {
    id: string;
    vaultAssetId?: string | null;
    fileName: string;
    contentType: string;
    sizeBytes: number;
    externalReference?: string | null;
    uploadedBy: string;
    uploadedByDisplayName: string;
    createdAt: string;
}

export interface WorkItemAcceptance {
    id: string;
    action: string;
    actorUserId: string;
    actorDisplayName: string;
    targetCommitSha?: string | null;
    pullRequestId?: string | null;
    evidenceJson: string;
    notes?: string | null;
    createdAt: string;
}

export interface WorkItemAcceptanceGateCheck {
    gate: string;
    required: boolean;
    satisfied: boolean;
    detail: string;
}

export interface WorkItemDevelopmentPanel {
    workItemKey: string;
    suggestedBranchName: string;
    canCreateHostedBranch: boolean;
    branches: WorkItemGitLink[];
    commits: WorkItemGitLink[];
    pullRequests: PullRequestSummary[];
    findings: WorkItemFindingLink[];
    discussions: ReviewThread[];
    acceptanceGates: WorkItemAcceptanceGateCheck[];
    readyForAcceptance: boolean;
}

export interface WorkItemDetail {
    workItem: WorkItemSummary;
    description: string;
    acceptanceCriteria: string[];
    subtasks: WorkItemSummary[];
    checklist: WorkItemChecklist[];
    dependencies: WorkItemDependency[];
    effortLogs: WorkItemEffortLog[];
    statusHistory: WorkItemStatusHistory[];
    gitLinks: WorkItemGitLink[];
    findingLinks: WorkItemFindingLink[];
    attachments: WorkItemAttachment[];
    acceptances: WorkItemAcceptance[];
    discussions: ReviewThread[];
    acceptanceGates: WorkItemAcceptanceGateCheck[];
    totalActualEffort: number;
}

export interface WorkItemSavedFilter {
    id: string;
    name: string;
    isShared: boolean;
    filterJson: string;
    ownerUserId: string;
    updatedAt: string;
}

export interface PlanPhase {
    name: string;
    startDate?: string | null;
    endDate?: string | null;
    goal?: string | null;
}

export interface ProjectPlan {
    id: string;
    projectId: string;
    title: string;
    objectives: string;
    plannedStartDate?: string | null;
    plannedEndDate?: string | null;
    projectTimezone: string;
    phases: PlanPhase[];
    deliveryCriteria: string[];
    acceptanceCriteria: string[];
    assumptions: string;
    currentVersionNumber: number;
    approvedBaselineVersionNumber?: number | null;
    approvedBaselineAt?: string | null;
    version: number;
    updatedAt: string;
}

export interface ProjectPlanVersion {
    id: string;
    versionNumber: number;
    isApprovedBaseline: boolean;
    changeSummary: string;
    changeReason: string;
    totalPlannedEffort: number;
    workItemCount: number;
    createdBy: string;
    createdByDisplayName: string;
    createdAt: string;
    snapshotJson: string;
}

export interface MilestoneAcceptance {
    id: string;
    action: string;
    actorUserId: string;
    actorDisplayName: string;
    evidenceJson: string;
    notes?: string | null;
    createdAt: string;
}

export interface Milestone {
    id: string;
    projectId: string;
    title: string;
    description: string;
    startDate?: string | null;
    targetDate?: string | null;
    ownerUserId?: string | null;
    ownerDisplayName?: string | null;
    status: string;
    deliveryCriteria: string[];
    plannedWeight?: number | null;
    relatedMilestoneIds: string[];
    plannedEffort: number;
    acceptedEffort: number;
    totalItems: number;
    acceptedItems: number;
    blockedItems: number;
    overdueItems: number;
    progressPercent?: number | null;
    acceptedAt?: string | null;
    acceptanceNotes?: string | null;
    cancelledAt?: string | null;
    cancelReason?: string | null;
    sortOrder: number;
    version: number;
    acceptanceHistory: MilestoneAcceptance[];
}

export interface Sprint {
    id: string;
    projectId: string;
    milestoneId?: string | null;
    name: string;
    goal: string;
    startDate?: string | null;
    endDate?: string | null;
    status: string;
    capacityEffort?: number | null;
    workItemCount: number;
    plannedEffort: number;
    acceptedEffort: number;
    version: number;
}

export interface MilestoneProgress {
    milestoneId: string;
    title: string;
    status: string;
    startDate?: string | null;
    targetDate?: string | null;
    plannedEffort: number;
    acceptedEffort: number;
    inProgressEffort: number;
    blockedEffort: number;
    totalItems: number;
    acceptedItems: number;
    blockedItems: number;
    overdueItems: number;
    officialProgressPercent?: number | null;
    progressState: string;
}

export interface ExecutionProgressBreakdown {
    backlogEffort: number;
    readyEffort: number;
    inProgressEffort: number;
    pendingReviewEffort: number;
    changesRequestedEffort: number;
    pendingAcceptanceEffort: number;
    acceptedEffort: number;
    backlogCount: number;
    readyCount: number;
    inProgressCount: number;
    pendingReviewCount: number;
    changesRequestedCount: number;
    pendingAcceptanceCount: number;
    acceptedCount: number;
    executionActivityPercent?: number | null;
}

export interface ProjectProgress {
    progressState: 'tracked' | 'not_planned' | string;
    estimationMethod: string;
    estimationDisclosure: string;
    projectTimezone: string;
    asOfDate: string;
    totalCurrentPlannedEffort: number;
    acceptedPlannedEffort: number;
    inProgressEffort: number;
    reviewPendingEffort: number;
    awaitingAcceptanceEffort: number;
    blockedEffort: number;
    overdueEffort: number;
    remainingEffort: number;
    reopenedEffort: number;
    baselinePlannedEffort: number;
    addedScopeEffort: number;
    removedScopeEffort: number;
    officialProgressPercent?: number | null;
    baselineProgressPercent?: number | null;
    plannedProgressPercent?: number | null;
    scheduleVariancePercent?: number | null;
    eligibleItemCount: number;
    unestimatedItemCount: number;
    excludedItemCount: number;
    cancelledItemCount: number;
    deduplicatedParentCount: number;
    overdueItemCount: number;
    blockedItemCount: number;
    milestones: MilestoneProgress[];
    unapprovedBacklogCount?: number;
    executionBreakdown?: ExecutionProgressBreakdown | null;
}

export interface ProgressSnapshotPoint {
    snapshotDate: string;
    estimationMethod: string;
    totalPlannedEffort: number;
    acceptedEffort: number;
    inProgressEffort: number;
    inReviewEffort: number;
    awaitingAcceptanceEffort: number;
    blockedEffort: number;
    overdueEffort: number;
    baselinePlannedEffort: number;
    addedScopeEffort: number;
    removedScopeEffort: number;
    reopenedEffort: number;
    remainingEffort: number;
    plannedProgressPercent?: number | null;
    officialProgressPercent?: number | null;
    scheduleVariancePercent?: number | null;
}

export interface MemberWorkload {
    userId: string;
    displayName: string;
    role: string;
    weeklyCapacityEffort?: number | null;
    capacityUnit: string;
    capacityConfigured: boolean;
    activeEffort: number;
    completedEffort: number;
    pendingReviewEffort: number;
    blockedEffort: number;
    activeItemCount: number;
    overdueItemCount: number;
    pendingReviewRequestCount: number;
    capacityState?: 'unconfigured' | 'zero' | 'available' | 'fully_allocated' | 'overallocated' | string;
    windowCapacityEffort?: number | null;
    remainingCapacityEffort?: number | null;
    utilizationPercent?: number | null;
    skills?: string[];
    availabilityStatus?: string;
    availabilityPercent?: number;
    version?: number;
    unestimatedActiveCount?: number;
}

export interface TeamWorkload {
    projectId: string;
    estimationUnit: string;
    capacityDisclosure: string;
    members: MemberWorkload[];
    windowMode?: string;
    windowStartDate?: string | null;
    windowEndDate?: string | null;
    windowWeeks?: number;
    windowTargetId?: string | null;
    windowTargetName?: string | null;
    deduplicatedParentCount?: number;
}

export interface MyWorkItemEntry {
    projectId: string;
    projectName: string;
    organizationId: string;
    workItem: WorkItemSummary;
    actionReason: string;
    actionReasonKey?: string;
    deadlineBucket?: string;
    daysUntilDue?: number | null;
    projectTimezone?: string;
    isCollaborator?: boolean;
}

export interface MyWorkReviewEntry {
    projectId: string;
    projectName: string;
    organizationId: string;
    pullRequest: PullRequestSummary;
    reviewerStatus: string;
}

export interface MyWorkMentionEntry {
    projectId: string;
    projectName: string;
    organizationId: string;
    thread: ReviewThread;
    target?: import('./collaboration.api').NotificationTarget | null;
}

export interface MyWorkCounts {
    assignedTotal: number;
    dueSoonTotal: number;
    overdueTotal: number;
    blockedTotal: number;
    actionRequiredTotal: number;
    requestedReviewsTotal: number;
    mentionedDiscussionsTotal: number;
}

export interface MyWorkSummary {
    assignedWork: MyWorkItemEntry[];
    dueSoon: MyWorkItemEntry[];
    overdue: MyWorkItemEntry[];
    blocked: MyWorkItemEntry[];
    actionRequired: MyWorkItemEntry[];
    requestedReviews: MyWorkReviewEntry[];
    mentionedDiscussions: ReviewThread[];
    counts?: MyWorkCounts | null;
    mentionEntries?: MyWorkMentionEntry[] | null;
    page?: number;
    pageSize?: number;
    hasMoreAssigned?: boolean;
    hasMoreReviews?: boolean;
    hasMoreMentions?: boolean;
}

export interface ProjectDeliveryPolicy {
    projectId: string;
    requiredApprovals: number;
    requiredReviewerRoles: string[];
    preventSelfApproval: boolean;
    requireResolvedDiscussions: boolean;
    requireAnalysisChecks: boolean;
    blockOnCriticalFindings: boolean;
    requireTargetBranchProtection: boolean;
    invalidateApprovalsOnPush: boolean;
    autoAnalyzeBranches: string[];
    autoAnalyzePullRequests: boolean;
    defaultCodeAcceptancePolicyJson: string;
    defaultNonCodeAcceptancePolicyJson: string;
    projectTimezone: string;
    estimationUnit: string;
    workItemKeyPrefix: string;
    version: number;
    allowSingleMemberSelfAcceptance?: boolean;
    dueSoonWindowDays?: number;
}

export interface ProjectMemberDelegation {
    id: string;
    userId: string;
    userDisplayName: string;
    permissionKey: string;
    grantedBy: string;
    grantedAt: string;
    isActive: boolean;
}

export interface ProjectRiskItem {
    riskId: string;
    category: string;
    priorityRank: number;
    severity: 'critical' | 'warning' | 'info' | string;
    whatKey: string;
    whyKey: string;
    impactKey: string;
    actionKey: string;
    params: Record<string, string>;
    ownerUserId?: string | null;
    ownerDisplayName?: string | null;
    target: import('./collaboration.api').NotificationTarget;
}

export interface OwnerDeliveryDashboardSummary {
    progressState: string;
    currentMilestoneTitle?: string | null;
    currentMilestoneId?: string | null;
    currentMilestoneTargetDate?: string | null;
    officialProgressPercent?: number | null;
    plannedProgressPercent?: number | null;
    scheduleVariancePercent?: number | null;
    upcomingDeadlineCount: number;
    overdueWorkItemCount: number;
    blockedWorkItemCount: number;
    awaitingReviewCount: number;
    awaitingAcceptanceCount: number;
    needsReassignmentCount: number;
    openPullRequestCount: number;
    unresolvedCriticalFindings: number;
    activeTeamMembersWithWork: number;
    baselinePlannedEffort?: number;
    currentPlannedEffort?: number;
    acceptedEffort?: number;
    unapprovedBacklogCount?: number;
    recentlyMergedPrCount?: number;
    branchUnresolvedFindingCount?: number;
    remainingEffort?: number;
    blockedEffort?: number;
    overdueEffort?: number;
    addedScopeEffort?: number;
    removedScopeEffort?: number;
    activeSprintName?: string | null;
    activeSprintProgressPercent?: number | null;
    executionBreakdown?: ExecutionProgressBreakdown | null;
    risks?: ProjectRiskItem[] | null;
}

export interface ScoreExplanation {
    key: string;
    params: Record<string, string>;
}

export interface AssignmentCandidate {
    userId: string;
    displayName: string;
    role: string;
    totalScore: number;
    dataCompletenessPercent: number;
    confidenceLevel: 'high' | 'medium' | 'low' | string;
    capacityFitScore: number;
    skillMatchScore: number;
    moduleFamiliarityScore: number;
    scheduleAvailabilityScore: number;
    capacityConfigured: boolean;
    capacityState: string;
    currentActiveEffort: number;
    projectedEffortAfterAssign: number;
    effectiveWindowCapacity?: number | null;
    capacityUnit: string;
    availabilityStatus: string;
    availabilityPercent: number;
    matchedSkills: string[];
    missingSkills: string[];
    explanations: ScoreExplanation[];
}

export interface ReviewerCandidate {
    userId: string;
    displayName: string;
    role: string;
    totalScore: number;
    dataCompletenessPercent: number;
    pendingReviewCount: number;
    reviewsInRelatedModules: number;
    availabilityStatus: string;
    explanations: ScoreExplanation[];
}

export interface WorkItemRecommendations {
    workItemId: string;
    workItemKey: string;
    windowLabel: string;
    methodologyDisclosure: string;
    assigneeRecommendations: AssignmentCandidate[];
    reviewerRecommendations: ReviewerCandidate[];
}

export interface TaskDependencyGraphNode {
    workItemId: string;
    key: string;
    title: string;
    type: string;
    status: string;
    priority: string;
    assigneeUserId?: string | null;
    assigneeDisplayName?: string | null;
    milestoneId?: string | null;
    milestoneTitle?: string | null;
    startDate?: string | null;
    dueDate?: string | null;
    durationDays?: number | null;
    durationSource: string;
    hasDuration: boolean;
    isBlocked: boolean;
    earliestStartDay?: number | null;
    earliestFinishDay?: number | null;
    latestStartDay?: number | null;
    latestFinishDay?: number | null;
    totalFloatDays?: number | null;
    freeFloatDays?: number | null;
    isCritical: boolean;
    projectedStartDate?: string | null;
    projectedFinishDate?: string | null;
    upstreamBlockerCount: number;
    downstreamDependentCount: number;
    affectedMilestoneIds: string[];
}

export interface TaskDependencyGraphEdge {
    dependencyId: string;
    sourceWorkItemId: string;
    sourceKey: string;
    targetWorkItemId: string;
    targetKey: string;
    relationType: string;
    isBlocking: boolean;
    isCriticalEdge: boolean;
}

export interface MilestoneScheduleSummary {
    milestoneId: string;
    title: string;
    targetDate?: string | null;
    projectedFinishDate?: string | null;
    projectedFinishDay?: number | null;
    slipDays?: number | null;
    isAtRisk: boolean;
    criticalWorkItemKeys: string[];
}

export interface TaskDependencyGraph {
    cpmStatus: string;
    isCpmReliable: boolean;
    methodologyDisclosure: string;
    scheduleAnchorDate: string;
    projectMinimumDurationDays?: number | null;
    projectedProjectFinishDate?: string | null;
    totalActiveNodes: number;
    nodesWithDuration: number;
    nodesMissingDuration: number;
    deduplicatedParentCount: number;
    excludedCancelledCount: number;
    hasCycle: boolean;
    cycleWorkItemKeys: string[];
    criticalPaths: string[][];
    nodes: TaskDependencyGraphNode[];
    edges: TaskDependencyGraphEdge[];
    milestoneSchedules: MilestoneScheduleSummary[];
}

export interface ScheduleImpactMilestoneDelta {
    milestoneId: string;
    title: string;
    targetDate?: string | null;
    baselineProjectedFinishDate?: string | null;
    simulatedProjectedFinishDate?: string | null;
    slipDeltaDays?: number | null;
    breachesTargetDate: boolean;
}

export interface ScheduleImpactPreview {
    workItemKey: string;
    baselineDurationDays: number;
    simulatedDurationDays: number;
    delayDays: number;
    wasCritical: boolean;
    becomesCritical: boolean;
    baselineProjectDurationDays?: number | null;
    simulatedProjectDurationDays?: number | null;
    projectDurationDeltaDays: number;
    baselineProjectFinishDate?: string | null;
    simulatedProjectFinishDate?: string | null;
    affectedDownstreamKeys: string[];
    impactedMilestones: ScheduleImpactMilestoneDelta[];
    methodologyDisclosure: string;
}

export interface BulkAssignWorkItemsResult {
    succeededCount: number;
    failedCount: number;
    results: { key: string; succeeded: boolean; errorCode?: string | null; errorMessage?: string | null; newVersion?: number | null }[];
}

export interface NotificationPreferenceItem {
    eventType: string;
    inApp: boolean;
    email: boolean;
}

export const deliveryApi = {
    // Branches & Diffs
    listEnrichedBranches(projectId: string, page = 1, pageSize = 50): Promise<ApiResponse<EnrichedRepositoryBranch[]>> {
        return baseApi.get(`/projects/${projectId}/repository/branches`, { params: { page, pageSize, enriched: true } });
    },
    createBranch(projectId: string, payload: { name: string; baseRevision: string; linkedWorkItemKey?: string | null }): Promise<ApiResponse<EnrichedRepositoryBranch>> {
        return baseApi.post(`/projects/${projectId}/repository/branches`, payload);
    },
    getDiff(projectId: string, baseSha: string, headSha: string): Promise<ApiResponse<ParsedUnifiedDiff>> {
        return baseApi.get(`/projects/${projectId}/repository/diff`, { params: { baseSha, headSha } });
    },

    // Unified Discussions & Inline Source Review
    listDiscussions(projectId: string, params?: {
        contextType?: string;
        targetId?: string;
        branchName?: string;
        commitSha?: string;
        filePath?: string;
        pullRequestId?: string;
        status?: string;
        page?: number;
        pageSize?: number;
    }): Promise<PageResponse<ReviewThread>> {
        return baseApi.get(`/projects/${projectId}/discussions`, { params });
    },
    getDiscussion(projectId: string, threadId: string): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.get(`/projects/${projectId}/discussions/${threadId}`);
    },
    createDiscussion(projectId: string, payload: {
        contextType: string;
        targetId: string;
        content: string;
        title?: string | null;
        branchName?: string | null;
        commitSha?: string | null;
        filePath?: string | null;
        startLine?: number | null;
        endLine?: number | null;
        startColumn?: number | null;
        endColumn?: number | null;
        diffSide?: string | null;
        pullRequestId?: string | null;
        reviewRevisionSha?: string | null;
    }): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.post(`/projects/${projectId}/discussions`, payload);
    },
    addComment(projectId: string, threadId: string, payload: { content: string; parentCommentId?: string | null }): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.post(`/projects/${projectId}/discussions/${threadId}/comments`, payload);
    },
    editComment(projectId: string, threadId: string, commentId: string, payload: { content: string; expectedVersion?: number }): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.patch(`/projects/${projectId}/discussions/${threadId}/comments/${commentId}`, payload);
    },
    deleteComment(projectId: string, threadId: string, commentId: string): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.delete(`/projects/${projectId}/discussions/${threadId}/comments/${commentId}`);
    },
    resolveDiscussion(projectId: string, threadId: string): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.post(`/projects/${projectId}/discussions/${threadId}/resolve`, {});
    },
    reopenDiscussion(projectId: string, threadId: string): Promise<ApiResponse<ReviewThreadDetail>> {
        return baseApi.post(`/projects/${projectId}/discussions/${threadId}/reopen`, {});
    },
    evaluateAnchor(projectId: string, threadId: string, targetCommitSha: string): Promise<ApiResponse<ReviewAnchorMapping>> {
        return baseApi.post(`/projects/${projectId}/discussions/${threadId}/evaluate-anchor`, { targetCommitSha });
    },

    // Pull Requests & Code Review
    listPullRequests(projectId: string, params?: { state?: string; branch?: string; page?: number; pageSize?: number }): Promise<PageResponse<PullRequestSummary>> {
        return baseApi.get(`/projects/${projectId}/pull-requests`, { params });
    },
    syncPullRequests(projectId: string): Promise<ApiResponse<PullRequestSummary[]> & {
        meta?: {
            isComplete?: boolean;
            pagesFetched?: number;
            maxPages?: number;
            syncedCount?: number;
            completenessNote?: string | null;
        };
    }> {
        return baseApi.post(`/projects/${projectId}/pull-requests/sync`, {});
    },
    createPullRequest(projectId: string, payload: {
        title: string;
        description?: string;
        sourceBranch: string;
        targetBranch: string;
        isDraft?: boolean;
        reviewerUserIds?: string[];
        workItemKeys?: string[];
        findingKeys?: string[];
    }): Promise<ApiResponse<PullRequestDetail>> {
        return baseApi.post(`/projects/${projectId}/pull-requests`, payload);
    },
    getPullRequest(projectId: string, pullRequestId: string): Promise<ApiResponse<PullRequestDetail>> {
        return baseApi.get(`/projects/${projectId}/pull-requests/${pullRequestId}`);
    },
    assignPullRequestReviewers(projectId: string, pullRequestId: string, reviewerUserIds: string[]): Promise<ApiResponse<PullRequestDetail>> {
        return baseApi.post(`/projects/${projectId}/pull-requests/${pullRequestId}/reviewers`, { reviewerUserIds });
    },
    submitPullRequestReview(projectId: string, pullRequestId: string, payload: { decision: 'comment' | 'approve' | 'request_changes'; body?: string; expectedHeadCommitSha: string }): Promise<ApiResponse<PullRequestDetail>> {
        return baseApi.post(`/projects/${projectId}/pull-requests/${pullRequestId}/reviews`, payload);
    },
    mergePullRequest(projectId: string, pullRequestId: string, payload?: { mergeMethod?: string; mergeTitle?: string; mergeMessage?: string; deleteSourceBranch?: boolean; expectedHeadCommitSha?: string | null }): Promise<ApiResponse<PullRequestDetail>> {
        return baseApi.post(`/projects/${projectId}/pull-requests/${pullRequestId}/merge`, payload ?? {});
    },

    // Branch-Aware Findings
    getFindingBranches(projectId: string, findingKey: string): Promise<ApiResponse<FindingBranchesSummary>> {
        return baseApi.get(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/branches`);
    },
    convertFindingToWorkItem(projectId: string, findingKey: string, payload?: {
        title?: string;
        branchName?: string | null;
        milestoneId?: string | null;
        assigneeUserId?: string | null;
        priority?: string;
        estimatedEffort?: number | null;
    }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/convert-to-work-item`, payload ?? {});
    },
    linkFindingToWorkItem(projectId: string, findingKey: string, workItemKey: string, branchName?: string | null): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/link-work-item`, { workItemKey, branchName });
    },

    // Work Items
    listWorkItems(projectId: string, params?: {
        status?: string;
        type?: string;
        priority?: string;
        assigneeId?: string;
        milestoneId?: string;
        sprintId?: string;
        blocked?: boolean;
        needsReassignment?: boolean;
        search?: string;
        sort?: string;
        page?: number;
        pageSize?: number;
    }): Promise<PageResponse<WorkItemSummary>> {
        return baseApi.get(`/projects/${projectId}/work-items`, { params });
    },
    getWorkItem(projectId: string, key: string): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.get(`/projects/${projectId}/work-items/${encodeURIComponent(key)}`);
    },
    createWorkItem(projectId: string, payload: {
        title: string;
        description?: string;
        type?: string;
        priority?: string;
        workflowMode?: string;
        primaryAssigneeUserId?: string | null;
        reviewerUserId?: string | null;
        acceptanceOwnerUserId?: string | null;
        startDate?: string | null;
        dueDate?: string | null;
        estimatedEffort?: number | null;
        estimationUnit?: string | null;
        milestoneId?: string | null;
        sprintId?: string | null;
        parentWorkItemId?: string | null;
        labels?: string[];
        acceptanceCriteria?: string[];
        isInApprovedPlan?: boolean | null;
        estimatedDurationDays?: number | null;
        requiredSkills?: string[];
        relatedModuleKeys?: string[];
    }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items`, payload);
    },
    updateWorkItem(projectId: string, key: string, payload: Record<string, unknown>): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.patch(`/projects/${projectId}/work-items/${encodeURIComponent(key)}`, payload);
    },
    transitionWorkItem(projectId: string, key: string, payload: { toStatus: string; expectedVersion: number; reason?: string | null; boardColumnOrder?: number | null }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/transition`, payload);
    },
    addDependency(projectId: string, key: string, targetWorkItemKey: string, relationType: string): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/dependencies`, { targetWorkItemKey, relationType });
    },
    removeDependency(projectId: string, key: string, dependencyId: string, params?: { reason?: string; expectedVersion?: number }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.delete(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/dependencies/${dependencyId}`, { params });
    },
    addChecklistItem(projectId: string, key: string, title: string, expectedVersion?: number): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/checklist`, { title, expectedVersion });
    },
    updateChecklistItem(projectId: string, key: string, itemId: string, payload: { title?: string; isCompleted?: boolean; expectedVersion?: number; reason?: string }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.patch(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/checklist/${itemId}`, payload);
    },
    deleteChecklistItem(projectId: string, key: string, itemId: string, params?: { reason?: string; expectedVersion?: number }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.delete(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/checklist/${itemId}`, { params });
    },
    logEffort(projectId: string, key: string, payload: { amount: number; unit: string; loggedDate?: string; notes?: string }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/effort`, payload);
    },
    addGitLink(projectId: string, key: string, payload: { targetType: string; branchName?: string; commitSha?: string; pullRequestId?: string; isDeliveryEvidence?: boolean; expectedVersion?: number; reason?: string }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/git-links`, payload);
    },
    getDevelopmentPanel(projectId: string, key: string): Promise<ApiResponse<WorkItemDevelopmentPanel>> {
        return baseApi.get(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/development`);
    },
    createBranchFromTask(projectId: string, key: string, payload: { baseBranch: string; branchName?: string }): Promise<ApiResponse<EnrichedRepositoryBranch>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/branches`, payload);
    },
    acceptWorkItem(projectId: string, key: string, payload?: { targetCommitSha?: string; pullRequestId?: string; testingEvidence?: string; deliverablesSummary?: string; notes?: string; expectedVersion?: number | null; idempotencyKey?: string | null }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/accept`, payload ?? {});
    },
    rejectWorkItem(projectId: string, key: string, payload: { notes: string; expectedVersion?: number | null; idempotencyKey?: string | null }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/reject`, payload);
    },
    reopenWorkItem(projectId: string, key: string, payload: { notes: string; expectedVersion?: number | null; idempotencyKey?: string | null }): Promise<ApiResponse<WorkItemDetail>> {
        return baseApi.post(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/reopen`, payload);
    },
    listSavedFilters(projectId: string): Promise<ApiResponse<WorkItemSavedFilter[]>> {
        return baseApi.get(`/projects/${projectId}/work-items/saved-filters`);
    },
    getWorkItemDependencyGraph(projectId: string): Promise<ApiResponse<TaskDependencyGraph>> {
        return baseApi.get(`/projects/${projectId}/work-items/dependency-graph`);
    },
    getWorkItemRecommendations(projectId: string, key: string, params?: { windowMode?: string; targetId?: string }): Promise<ApiResponse<WorkItemRecommendations>> {
        return baseApi.get(`/projects/${projectId}/work-items/${encodeURIComponent(key)}/recommendations`, { params });
    },
    bulkAssignWorkItems(projectId: string, payload: { items: { key: string; expectedVersion: number }[]; primaryAssigneeUserId?: string | null; changeReason?: string | null }): Promise<ApiResponse<BulkAssignWorkItemsResult>> {
        return baseApi.post(`/projects/${projectId}/work-items/bulk-assign`, payload);
    },
    previewScheduleImpact(projectId: string, payload: { workItemKey: string; delayDays?: number | null; simulatedDurationDays?: number | null }): Promise<ApiResponse<ScheduleImpactPreview>> {
        return baseApi.post(`/projects/${projectId}/planning/schedule-impact-preview`, payload);
    },
    getProjectRisks(projectId: string): Promise<ApiResponse<ProjectRiskItem[]>> {
        return baseApi.get(`/projects/${projectId}/risks`);
    },
    createSavedFilter(projectId: string, payload: { name: string; isShared: boolean; filterJson: string }): Promise<ApiResponse<WorkItemSavedFilter>> {
        return baseApi.post(`/projects/${projectId}/work-items/saved-filters`, payload);
    },
    deleteSavedFilter(projectId: string, filterId: string): Promise<void> {
        return baseApi.delete(`/projects/${projectId}/work-items/saved-filters/${filterId}`);
    },

    // Planning, Milestones, Sprints, Progress, Workload, My Work & Policy
    getPlan(projectId: string): Promise<ApiResponse<ProjectPlan>> {
        return baseApi.get(`/projects/${projectId}/plan`);
    },
    upsertPlan(projectId: string, payload: Record<string, unknown>): Promise<ApiResponse<ProjectPlan>> {
        return baseApi.put(`/projects/${projectId}/plan`, payload);
    },
    approveBaseline(projectId: string, payload: { changeSummary: string; changeReason: string }): Promise<ApiResponse<ProjectPlanVersion>> {
        return baseApi.post(`/projects/${projectId}/plan/baseline`, payload);
    },
    listPlanVersions(projectId: string): Promise<ApiResponse<ProjectPlanVersion[]>> {
        return baseApi.get(`/projects/${projectId}/plan/versions`);
    },
    listMilestones(projectId: string): Promise<ApiResponse<Milestone[]>> {
        return baseApi.get(`/projects/${projectId}/milestones`);
    },
    createMilestone(projectId: string, payload: Record<string, unknown>): Promise<ApiResponse<Milestone>> {
        return baseApi.post(`/projects/${projectId}/milestones`, payload);
    },
    updateMilestone(projectId: string, milestoneId: string, payload: Record<string, unknown>): Promise<ApiResponse<Milestone>> {
        return baseApi.patch(`/projects/${projectId}/milestones/${milestoneId}`, payload);
    },
    acceptMilestone(projectId: string, milestoneId: string, notes?: string): Promise<ApiResponse<Milestone>> {
        return baseApi.post(`/projects/${projectId}/milestones/${milestoneId}/accept`, { notes });
    },
    cancelMilestone(projectId: string, milestoneId: string, reason: string): Promise<ApiResponse<Milestone>> {
        return baseApi.post(`/projects/${projectId}/milestones/${milestoneId}/cancel`, { reason });
    },
    reopenMilestone(projectId: string, milestoneId: string, notes?: string): Promise<ApiResponse<Milestone>> {
        return baseApi.post(`/projects/${projectId}/milestones/${milestoneId}/reopen`, { notes });
    },
    listSprints(projectId: string): Promise<ApiResponse<Sprint[]>> {
        return baseApi.get(`/projects/${projectId}/sprints`);
    },
    createSprint(projectId: string, payload: Record<string, unknown>): Promise<ApiResponse<Sprint>> {
        return baseApi.post(`/projects/${projectId}/sprints`, payload);
    },
    updateSprint(projectId: string, sprintId: string, payload: Record<string, unknown>): Promise<ApiResponse<Sprint>> {
        return baseApi.patch(`/projects/${projectId}/sprints/${sprintId}`, payload);
    },
    getProgress(projectId: string): Promise<ApiResponse<ProjectProgress>> {
        return baseApi.get(`/projects/${projectId}/progress`);
    },
    getProgressHistory(projectId: string, days = 90): Promise<ApiResponse<ProgressSnapshotPoint[]>> {
        return baseApi.get(`/projects/${projectId}/progress/history`, { params: { days } });
    },
    captureProgressSnapshot(projectId: string): Promise<ApiResponse<ProgressSnapshotPoint>> {
        return baseApi.post(`/projects/${projectId}/progress/snapshot`, {});
    },
    getWorkload(projectId: string, params?: { windowMode?: string; targetId?: string; startDate?: string; endDate?: string }): Promise<ApiResponse<TeamWorkload>> {
        return baseApi.get(`/projects/${projectId}/workload`, { params });
    },
    setMemberCapacity(projectId: string, userId: string, payload: {
        weeklyCapacityEffort: number;
        unit: string;
        skills?: string[];
        availabilityStatus?: string;
        availabilityPercent?: number;
        expectedVersion?: number;
    }): Promise<ApiResponse<MemberWorkload>> {
        return baseApi.put(`/projects/${projectId}/workload/capacity/${userId}`, payload);
    },
    getGlobalMyWork(params?: { status?: string; priority?: string; deadlineBucket?: string; search?: string; page?: number; pageSize?: number }): Promise<ApiResponse<MyWorkSummary>> {
        return baseApi.get('/my-work', { params });
    },
    getProjectMyWork(projectId: string, params?: { status?: string; priority?: string; deadlineBucket?: string; search?: string; page?: number; pageSize?: number }): Promise<ApiResponse<MyWorkSummary>> {
        return baseApi.get(`/projects/${projectId}/my-work`, { params });
    },
    getDeliveryPolicy(projectId: string): Promise<ApiResponse<ProjectDeliveryPolicy>> {
        return baseApi.get(`/projects/${projectId}/delivery-policy`);
    },
    updateDeliveryPolicy(projectId: string, payload: Record<string, unknown>): Promise<ApiResponse<ProjectDeliveryPolicy>> {
        return baseApi.put(`/projects/${projectId}/delivery-policy`, payload);
    },
    listDelegations(projectId: string): Promise<ApiResponse<ProjectMemberDelegation[]>> {
        return baseApi.get(`/projects/${projectId}/delegations`);
    },
    grantDelegation(projectId: string, payload: { userId: string; permissionKey: string }): Promise<ApiResponse<ProjectMemberDelegation>> {
        return baseApi.post(`/projects/${projectId}/delegations`, payload);
    },
    revokeDelegation(projectId: string, delegationId: string): Promise<void> {
        return baseApi.delete(`/projects/${projectId}/delegations/${delegationId}`);
    },
    getNotificationPreferences(): Promise<ApiResponse<NotificationPreferenceItem[]>> {
        return baseApi.get('/users/me/notification-preferences');
    },
    updateNotificationPreferences(preferences: NotificationPreferenceItem[]): Promise<ApiResponse<NotificationPreferenceItem[]>> {
        return baseApi.put('/users/me/notification-preferences', { preferences });
    },
};
