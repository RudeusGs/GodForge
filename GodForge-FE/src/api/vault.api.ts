import baseApi from './baseApi';
import type { ApiResponse } from './api.models';

export interface VaultAssetItem {
    id: string;
    projectId: string;
    logicalPath: string;
    displayName: string;
    visibility: 'public' | 'project' | 'organization' | 'selected' | 'owner' | string;
    ownerUserId: string;
    currentVersionNumber: number;
    status: string;
    licenseSpdx?: string | null;
    description?: string | null;
    latestSizeBytes?: number | null;
    latestMimeType?: string | null;
    latestSha256?: string | null;
    latestQuarantineStatus?: string | null;
    version: number;
    createdAt: string;
    updatedAt: string;
}

export interface VaultAssetVersionItem {
    id: string;
    versionNumber: number;
    /** The API exposes the stored byte count as `sizeBytes`. */
    sizeBytes: number;
    mimeType: string;
    sha256Hash: string;
    quarantineStatus: string;
    uploadedBy: string;
    createdAt: string;
}

export interface VaultAssetPermissionItem {
    id: string;
    subjectType: string;
    subjectId: string;
    permission: string;
    expiresAt?: string | null;
    createdAt: string;
}

export interface VaultDownloadAuditItem {
    id: string;
    /** The API exposes the acting user as `actorUserId`. */
    actorUserId: string;
    outcome: string;
    reason?: string | null;
    createdAt: string;
}

export interface VaultAssetDetail {
    asset: VaultAssetItem;
    versions: VaultAssetVersionItem[];
    /** The API exposes per-asset access grants as `grants`. */
    grants: VaultAssetPermissionItem[];
    recentDownloads: VaultDownloadAuditItem[];
}

export interface VaultDownloadGrant {
    assetId: string;
    versionNumber: number;
    downloadUrl: string;
    expiresAt: string;
    isExternalSignedUrl: boolean;
}

export interface VaultManifestEntry {
    logicalPath: string;
    vaultAssetId: string;
    versionNumber: number;
    sha256Hash: string;
    updatedAt: string;
}

export interface VaultManifestValidation {
    isValid: boolean;
    totalEntries: number;
    errors: string[];
}

export const vaultApi = {
    list(projectId: string, params?: { visibility?: string; search?: string; page?: number; pageSize?: number }) {
        return baseApi.get<ApiResponse<VaultAssetItem[]>>(`/projects/${projectId}/assets`, { params });
    },
    getDetail(projectId: string, assetId: string) {
        return baseApi.get<ApiResponse<VaultAssetDetail>>(`/projects/${projectId}/assets/${assetId}`);
    },
    upload(projectId: string, formData: FormData) {
        return baseApi.post<ApiResponse<VaultAssetItem>>(`/projects/${projectId}/assets`, formData, {
            headers: { 'Content-Type': 'multipart/form-data' },
        });
    },
    updatePermissions(projectId: string, assetId: string, payload: { visibility: string; licenseSpdx?: string | null; description?: string | null; grantedUserIds?: string[] }) {
        return baseApi.put<ApiResponse<VaultAssetItem>>(`/projects/${projectId}/assets/${assetId}/permissions`, payload);
    },
    requestDownload(projectId: string, assetId: string, versionNumber?: number) {
        return baseApi.post<ApiResponse<VaultDownloadGrant>>(`/projects/${projectId}/assets/${assetId}/download`, { versionNumber });
    },
    remove(projectId: string, assetId: string) {
        return baseApi.delete(`/projects/${projectId}/assets/${assetId}`);
    },
    getRevisionManifest(projectId: string, commitSha: string) {
        return baseApi.get<ApiResponse<VaultManifestEntry[]>>('/projects/' + projectId + '/repository/asset-manifest', { params: { commitSha } });
    },
    getManifest(projectId: string) {
        return baseApi.get<ApiResponse<VaultManifestEntry[]>>(`/projects/${projectId}/asset-manifest`);
    },
    validateManifest(projectId: string) {
        return baseApi.post<ApiResponse<VaultManifestValidation>>(`/projects/${projectId}/asset-manifest/validate`, {});
    },
};
