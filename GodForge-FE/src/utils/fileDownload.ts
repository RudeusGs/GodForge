import { i18n as messageCatalog } from '@/i18n';
import axiosClient from '@/api/axiosClient';

export class DownloadAccessError extends Error {
    constructor(message: string) {
        super(message);
        this.name = 'DownloadAccessError';
    }
}

export interface DownloadDescriptor {
    downloadUrl: string;
    isExternalSignedUrl: boolean;
    fileName: string;
}

/**
 * Safely downloads an authorized file from either:
 * 1. An external short-lived SigV4 presigned MinIO URL (using clean browser anchor or CORS-safe fetch), OR
 * 2. An internal authenticated API endpoint (/api/v1/...) fetched with the in-memory Bearer token via axiosClient
 *    as a Blob (NEVER placing access tokens in URL query parameters!).
 */
export async function downloadAuthorizedFile(descriptor: DownloadDescriptor): Promise<void> {
    if (descriptor.isExternalSignedUrl) {
        // Fetch directly from presigned MinIO URL (no Authorization header — SigV4 query signature authenticates it).
        // If CORS prevents reading bytes in JS, fall back to a clean anchor navigation (still zero Bearer token leakage).
        try {
            const response = await fetch(descriptor.downloadUrl, { method: 'GET', credentials: 'omit' });
            if (response.ok) {
                const blob = await response.blob();
                triggerBlobSave(blob, descriptor.fileName);
                return;
            }
            if (response.status === 403 || response.status === 404) {
                throw new DownloadAccessError(messageCatalog.global.t('feedback.downloadLinkHasExpiredOrAccessWas'));
            }
        } catch (err) {
            if (err instanceof DownloadAccessError) throw err;
            // Fallback anchor download for cross-origin presigned S3/MinIO URLs
            const link = document.createElement('a');
            link.href = descriptor.downloadUrl;
            link.download = descriptor.fileName;
            link.rel = 'noopener noreferrer';
            document.body.appendChild(link);
            link.click();
            link.remove();
            return;
        }
    }

    // Internal authenticated API download: strip /api/v1 prefix if present because axiosClient already has baseURL=/api/v1
    const normalizedPath = descriptor.downloadUrl.startsWith('/api/v1/')
        ? descriptor.downloadUrl.slice('/api/v1'.length)
        : descriptor.downloadUrl;

    const response = await axiosClient.get<Blob>(normalizedPath, { responseType: 'blob' });
    triggerBlobSave(response.data, descriptor.fileName);
}

function triggerBlobSave(blob: Blob, fileName: string): void {
    const objectUrl = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = objectUrl;
    link.download = fileName;
    link.rel = 'noopener noreferrer';
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(objectUrl), 1500);
}
