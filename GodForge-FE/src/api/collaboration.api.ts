import baseApi from './baseApi';
import type { ApiResponse } from './api.models';
import type { PageResponse } from './workspace/workspace.models';
import type { ProjectJobItem } from './jobs.api';
import type { OwnerDeliveryDashboardSummary } from './delivery.api';

export interface FindingWorkflowItem {
    id: string;
    stableFindingKey: string;
    ruleCode: string;
    severity: string;
    category: string;
    filePath?: string | null;
    nodePath?: string | null;
    message: string;
    recommendation?: string | null;
    status: string;
    priority: string;
    assigneeUserId?: string | null;
    assigneeDisplayName?: string | null;
    dueDate?: string | null;
    resolutionCommitSha?: string | null;
    resolutionReason?: string | null;
    firstSeenCommitSha?: string | null;
    lastSeenCommitSha?: string | null;
    version: number;
    commentCount: number;
    updatedAt: string;
}

export interface FindingCommentItem {
    id: string;
    authorId: string;
    authorDisplayName: string;
    content: string;
    createdAt: string;
}

export interface FindingStatusHistoryItem {
    id: string;
    fromStatus: string;
    toStatus: string;
    changedBy: string;
    reason?: string | null;
    commitSha?: string | null;
    createdAt: string;
}

export interface FindingDetail {
    finding: FindingWorkflowItem;
    comments: FindingCommentItem[];
    history: FindingStatusHistoryItem[];
}

export interface NotificationTarget {
    targetType: string;
    organizationId?: string | null;
    projectId?: string | null;
    resourceId?: string | null;
    resourceKey?: string | null;
    branchName?: string | null;
    commitSha?: string | null;
    filePath?: string | null;
    startLine?: number | null;
    endLine?: number | null;
    threadId?: string | null;
    tab?: string | null;
}

export interface NotificationPayload {
    titleKey?: string;
    messageKey?: string;
    params?: Record<string, string>;
    target?: NotificationTarget | null;
    actionType?: string | null;
}

export interface NotificationItem {
    id: string;
    projectId?: string | null;
    type: string;
    title: string;
    message: string;
    link?: string | null;
    isRead: boolean;
    createdAt: string;
    category?: string;
    severity?: 'info' | 'success' | 'warning' | 'critical' | string;
    payloadJson?: string;
    actorUserId?: string | null;
    actorDisplayName?: string | null;
    isArchived?: boolean;
    readAt?: string | null;
    organizationId?: string | null;
    projectName?: string | null;
}

export interface ActionRequiredItem {
    id: string;
    actionType: string;
    severity: 'critical' | 'warning' | 'info' | string;
    organizationId: string;
    projectId: string;
    projectName: string;
    titleKey: string;
    reasonKey: string;
    params: Record<string, string>;
    dueOrUpdatedAt?: string | null;
    target: NotificationTarget;
}

export interface ActionRequiredSummary {
    totalCount: number;
    pendingReviewCount: number;
    awaitingAcceptanceCount: number;
    changesRequestedCount: number;
    overdueOrDueTodayCount: number;
    blockedWorkCount: number;
    items: ActionRequiredItem[];
}

export interface HealthTrendPoint {
    commitSha: string;
    shortSha: string;
    score: number;
    criticalCount: number;
    warningCount: number;
    infoCount: number;
    analyzedAt: string;
}

export interface ProjectDashboardData {
    projectId: string;
    projectName: string;
    projectSlug: string;
    godotVersion?: string | null;
    repositoryMode?: string | null;
    repositoryStatus?: string | null;
    defaultBranch?: string | null;
    latestCommitSha?: string | null;
    lastSyncedAt?: string | null;
    latestHealthScore?: number | null;
    structureScore: number;
    dependencyScore: number;
    assetScore: number;
    securityScore: number;
    maintainabilityScore: number;
    criticalFindings: number;
    warningFindings: number;
    infoFindings: number;
    openFindings: number;
    resolvedFindings: number;
    sceneCount: number;
    scriptCount: number;
    assetCount: number;
    dependencyCount: number;
    cycleCount: number;
    vaultAssetCount: number;
    healthTrend: HealthTrendPoint[];
    recentJobs: ProjectJobItem[];
    recentActivities?: { id: string; action: string; targetType?: string; targetId?: string | null; status: string; actorDisplayName?: string | null; createdAt: string }[];
    recentActivity?: { id: string; action: string; status: string; actorDisplayName?: string | null; createdAt: string }[];
    deliverySummary?: OwnerDeliveryDashboardSummary | null;
}

export interface ReportExportItem {
    id: string;
    format: string;
    status: string;
    baseCommitSha?: string | null;
    headCommitSha?: string | null;
    provenanceJson?: string | null;
    expiresAt?: string | null;
    createdAt: string;
    completedAt?: string | null;
    jobId?: string | null;
    sha256Checksum?: string | null;
    outputLocale?: string | null;
    includeAiAdvisory?: boolean;
}

export const collaborationApi = {
    listFindings(projectId: string, params?: { status?: string; severity?: string; assigneeId?: string; search?: string; page?: number; pageSize?: number }) {
        return baseApi.get<PageResponse<FindingWorkflowItem>>(`/projects/${projectId}/findings`, { params });
    },
    getFinding(projectId: string, findingKey: string) {
        return baseApi.get<ApiResponse<FindingDetail>>(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}`);
    },
    assignFinding(projectId: string, findingKey: string, payload: { assigneeUserId?: string | null; priority?: string | null; dueDate?: string | null }) {
        return baseApi.post<ApiResponse<FindingWorkflowItem>>(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/assignment`, payload);
    },
    updateFindingStatus(projectId: string, findingKey: string, payload: { status: string; reason?: string | null; resolutionCommitSha?: string | null; expectedVersion?: number }) {
        return baseApi.patch<ApiResponse<FindingWorkflowItem>>(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/status`, payload);
    },
    addFindingComment(projectId: string, findingKey: string, content: string) {
        return baseApi.post<ApiResponse<FindingCommentItem>>(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/comments`, { content });
    },
    listNotifications(params?: { unreadOnly?: boolean; page?: number; pageSize?: number; category?: string; projectId?: string; includeArchived?: boolean }) {
        return baseApi.get<PageResponse<NotificationItem>>('/notifications', { params });
    },
    getActionRequired(params?: { projectId?: string; limit?: number }) {
        return baseApi.get<ApiResponse<ActionRequiredSummary>>('/notifications/action-required', { params });
    },
    markNotificationRead(notificationId: string) {
        return baseApi.post(`/notifications/${notificationId}/read`, {});
    },
    markNotificationUnread(notificationId: string) {
        return baseApi.post(`/notifications/${notificationId}/unread`, {});
    },
    archiveNotification(notificationId: string) {
        return baseApi.post(`/notifications/${notificationId}/archive`, {});
    },
    markAllNotificationsRead() {
        return baseApi.post('/notifications/read-all', {});
    },
    getDashboard(projectId: string) {
        return baseApi.get<ApiResponse<ProjectDashboardData>>(`/projects/${projectId}/dashboard`);
    },
    listReports(projectId: string, params?: { page?: number; pageSize?: number }) {
        return baseApi.get<ApiResponse<ReportExportItem[]>>(`/projects/${projectId}/reports`, { params });
    },
    getReport(projectId: string, reportId: string) {
        return baseApi.get<ApiResponse<ReportExportItem>>(`/projects/${projectId}/reports/${reportId}`);
    },
    createReport(
        projectId: string,
        payload: { format: 'pdf' | 'json' | 'csv'; baseCommitSha?: string | null; headCommitSha?: string | null; outputLocale?: string; includeAiAdvisory?: boolean },
        idempotencyKey?: string,
    ) {
        return baseApi.post<ApiResponse<ReportExportItem>>(`/projects/${projectId}/reports`, payload, idempotencyKey ? { headers: { 'Idempotency-Key': idempotencyKey } } : undefined);
    },
    requestReportDownload(projectId: string, reportId: string) {
        return baseApi.post<ApiResponse<{ reportId: string; format: string; fileName?: string; downloadUrl: string; expiresAt: string; isExternalSignedUrl: boolean }>>(`/projects/${projectId}/reports/${reportId}/download`, {});
    },
};
