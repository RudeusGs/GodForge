import axiosClient from '../axiosClient';
import type { ApiResponse } from '../api.models';
import type {
  GitCredentialsDto,
  GitIdentityStatusDto,
  GitSshKeyDto,
  RecoverHostedRepositoryResult,
  RepositoryBlob,
  RepositoryBranch,
  RepositoryCommit,
  RepositoryDto,
  RepositoryTree,
} from './repository.models';

export const repositoryApi = {
  get(projectId: string): Promise<ApiResponse<RepositoryDto>> {
    return axiosClient.get(`/projects/${projectId}/repository`).then(r => r.data);
  },
  provision(projectId: string, body: { name: string; defaultBranch: string; isPrivate: boolean; autoAnalyzeEnabled: boolean }): Promise<ApiResponse<{ jobId: string }>> {
    return axiosClient.post(`/projects/${projectId}/repository/hosted`, body).then(r => r.data);
  },
  reconfigureHosted(projectId: string, body: { name: string; defaultBranch: string; isPrivate: boolean; autoAnalyzeEnabled: boolean }): Promise<ApiResponse<{ jobId: string }>> {
    return axiosClient.put(`/projects/${projectId}/repository/hosted`, body).then(r => r.data);
  },
  abandonFailedHosted(projectId: string): Promise<void> {
    return axiosClient.delete(`/projects/${projectId}/repository/hosted/failed`).then(() => undefined);
  },
  recoverHosted(projectId: string): Promise<ApiResponse<RecoverHostedRepositoryResult>> {
    return axiosClient.post(`/projects/${projectId}/repository/hosted/recover`).then(r => r.data);
  },
  operation(projectId: string, jobId: string): Promise<ApiResponse<{ status: string; errorCode?: string; progress?: number }>> {
    return axiosClient.get(`/projects/${projectId}/jobs/${jobId}`).then(r => r.data);
  },
  synchronize(projectId: string): Promise<ApiResponse<{ jobId: string }>> {
    return axiosClient.post(`/projects/${projectId}/repository/sync`).then(r => r.data);
  },
  backfillHistory(projectId: string): Promise<ApiResponse<{ jobId: string }>> {
    return axiosClient.post(`/projects/${projectId}/repository/backfill-history`).then(r => r.data);
  },
  link(projectId: string, body: { remoteUrl: string; provider: string; defaultBranch: string; autoAnalyzeEnabled: boolean }): Promise<ApiResponse<RepositoryDto>> {
    return axiosClient.post(`/projects/${projectId}/repository/link`, body).then(r => r.data);
  },
  gitIdentity(): Promise<ApiResponse<GitIdentityStatusDto>> {
    return axiosClient.get('/users/me/git-identity').then(r => r.data);
  },
  provisionGitIdentity(): Promise<ApiResponse<GitIdentityStatusDto>> {
    return axiosClient.post('/users/me/git-identity/provision').then(r => r.data);
  },
  listSshKeys(): Promise<ApiResponse<GitSshKeyDto[]>> {
    return axiosClient.get('/users/me/git-ssh-keys').then(r => r.data);
  },
  addSshKey(body: { title: string; publicKey: string }): Promise<ApiResponse<GitSshKeyDto>> {
    return axiosClient.post('/users/me/git-ssh-keys', body).then(r => r.data);
  },
  deleteSshKey(keyId: number): Promise<void> {
    return axiosClient.delete(`/users/me/git-ssh-keys/${keyId}`).then(() => undefined);
  },
  generateGitCredentials(): Promise<ApiResponse<GitCredentialsDto>> {
    return axiosClient.post('/users/me/git-credentials').then(r => r.data);
  },
  bindIdentity(personalToken: string): Promise<ApiResponse<{ id: number; login: string }>> {
    return axiosClient.post('/users/me/forgejo-identity', { personalToken }).then(r => r.data);
  },
  protection(projectId: string, branch: string): Promise<ApiResponse<{ branch: string; enabled: boolean }>> {
    return axiosClient.get(`/projects/${projectId}/repository/branch-protection`, { params: { branch } }).then(r => r.data);
  },
  protect(projectId: string, branch: string, enabled: boolean): Promise<ApiResponse<{ branch: string; enabled: boolean }>> {
    return axiosClient.put(`/projects/${projectId}/repository/branch-protection`, { enabled }, { params: { branch } }).then(r => r.data);
  },
  branches(projectId: string, page = 1): Promise<ApiResponse<RepositoryBranch[]>> {
    return axiosClient.get(`/projects/${projectId}/repository/branches`, { params: { page, pageSize: 100 } }).then(r => r.data);
  },
  commits(projectId: string, branch: string, page = 1): Promise<ApiResponse<RepositoryCommit[]>> {
    return axiosClient.get(`/projects/${projectId}/repository/commits`, { params: { branch, page, pageSize: 20 } }).then(r => r.data);
  },
  tree(projectId: string, commitSha: string, path = ''): Promise<ApiResponse<RepositoryTree>> {
    return axiosClient.get(`/projects/${projectId}/repository/tree`, { params: { commitSha, path } }).then(r => r.data);
  },
  blob(projectId: string, commitSha: string, path: string): Promise<ApiResponse<RepositoryBlob>> {
    return axiosClient.get(`/projects/${projectId}/repository/blob`, { params: { commitSha, path } }).then(r => r.data);
  },
};
