import baseApi from './baseApi';
import type { ApiResponse } from './api.models';

export interface ProjectJobItem {
    id: string;
    projectId: string;
    type: string;
    status: string;
    progress: number;
    currentStage?: string | null;
    errorMessage?: string | null;
    errorCode?: string | null;
    attemptCount?: number;
    maxAttempts?: number;
    commitSha?: string | null;
    branch?: string | null;
    triggeredBy?: string | null;
    repositoryId?: string | null;
    queueName?: string | null;
    createdAt: string;
    startedAt?: string | null;
    completedAt?: string | null;
}

export interface JobEventItem {
    id: string;
    eventType: string;
    stage?: string | null;
    message?: string | null;
    progress?: number | null;
    createdAt: string;
}

export interface JobAttemptItem {
    id: string;
    attemptNumber: number;
    workerId: string;
    status: string;
    errorCode?: string | null;
    errorMessage?: string | null;
    startedAt: string;
    completedAt?: string | null;
}

export interface JobTimeline {
    job: ProjectJobItem;
    attempts: JobAttemptItem[];
    events: JobEventItem[];
}

export const jobsOpsApi = {
    listProjectJobs(projectId: string, params?: { page?: number; pageSize?: number; status?: string; type?: string }) {
        return baseApi.get<ApiResponse<ProjectJobItem[]>>(`/projects/${projectId}/jobs`, { params });
    },
    getTimeline(projectId: string, jobId: string) {
        return baseApi.get<ApiResponse<JobTimeline>>(`/projects/${projectId}/jobs/${jobId}/timeline`);
    },
    cancel(projectId: string, jobId: string, reason?: string) {
        return baseApi.post<ApiResponse<ProjectJobItem>>(`/projects/${projectId}/jobs/${jobId}/cancel`, { reason });
    },
    retry(projectId: string, jobId: string) {
        return baseApi.post<ApiResponse<ProjectJobItem>>(`/projects/${projectId}/jobs/${jobId}/retry`, {});
    },
    triggerAnalysis(projectId: string, payload?: { branch?: string; analysisProfile?: string; includeAi?: boolean }) {
        return baseApi.post<ApiResponse<{ jobId: string }>>(`/projects/${projectId}/repository/analyze`, payload ?? {});
    },
};
