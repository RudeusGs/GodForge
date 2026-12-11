import axiosClient from './axiosClient';
import type { ApiResponse } from './api.models';
import { normalizeRepoPath } from '@/utils/codeTokenizer';

export type MediaThumbnailSize = 64 | 128 | 256 | 512;

export interface GodotImportInfo {
    importer: string | null;
    importType: string | null;
    uid: string | null;
    params: Record<string, string>;
}

export interface SpriteFrameRegion {
    x: number;
    y: number;
    width: number;
    height: number;
    duration: number;
}

export interface GodotSpriteAnimation {
    name: string;
    fps: number;
    loop: boolean;
    sourceResourcePath: string;
    frames: SpriteFrameRegion[];
}

export interface GodotSpriteSheetHint {
    sourcePath: string;
    hFrames: number;
    vFrames: number;
    regionX: number | null;
    regionY: number | null;
    regionWidth: number | null;
    regionHeight: number | null;
}

export interface GodotTileSetAtlas {
    sourceResourcePath: string;
    tileWidth: number;
    tileHeight: number;
    marginX: number;
    marginY: number;
    separationX: number;
    separationY: number;
    tileCoords: string[];
}

export interface GodotMediaIntelligence {
    importInfo: GodotImportInfo | null;
    spriteSheetHints: GodotSpriteSheetHint[];
    animations: GodotSpriteAnimation[];
    tileSetAtlases: GodotTileSetAtlas[];
    isPixelArtSuggested: boolean;
}

export interface MediaMetadata {
    commitSha: string;
    path: string;
    fileName: string;
    source: 'git' | 'vault';
    mediaKind: 'image' | 'svg' | 'audio' | 'unsupported';
    verifiedMimeType: string;
    fileSizeBytes: number;
    contentSha256: string;
    width: number | null;
    height: number | null;
    hasAlpha: boolean;
    previewSupported: boolean;
    originalSupported: boolean;
    isProtectedAsset: boolean;
    vaultAssetId: string | null;
    vaultVersionNumber: number | null;
    quarantineStatus: string | null;
    godot: GodotMediaIntelligence;
}

export interface MediaRevisionSide {
    commitSha: string;
    path: string;
    exists: boolean;
    source: string | null;
    verifiedMimeType: string | null;
    fileSizeBytes: number | null;
    contentSha256: string | null;
    width: number | null;
    height: number | null;
    vaultAssetId: string | null;
    vaultVersionNumber: number | null;
}

export interface MediaComparison {
    status: 'unchanged' | 'modified' | 'added' | 'removed' | 'renamed';
    base: MediaRevisionSide;
    head: MediaRevisionSide;
    contentHashChanged: boolean;
    pixelsIdentical: boolean | null;
    dimensionsChanged: boolean;
    widthDelta: number | null;
    heightDelta: number | null;
    fileSizeDeltaBytes: number | null;
    note: string;
}

export interface MediaBlobResponse {
    blob: Blob;
    contentType: string;
    width: number | null;
    height: number | null;
    source: string | null;
    contentSha256: string | null;
    cacheHit: boolean;
}

const IMAGE_EXTENSIONS = new Set([
    '.png', '.jpg', '.jpeg', '.webp', '.gif', '.bmp', '.svg',
]);

const AUDIO_EXTENSIONS = new Set([
    '.wav', '.ogg', '.mp3', '.flac',
]);

function getExtension(path: string | null | undefined): string {
    if (!path) return '';
    const clean = normalizeRepoPath(path);
    const dot = clean.lastIndexOf('.');
    return dot >= 0 ? clean.slice(dot).toLowerCase() : '';
}

export function isPreviewableImagePath(path: string | null | undefined): boolean {
    return IMAGE_EXTENSIONS.has(getExtension(path));
}

export function isPreviewableAudioPath(path: string | null | undefined): boolean {
    return AUDIO_EXTENSIONS.has(getExtension(path));
}

export function isPreviewableMediaPath(path: string | null | undefined): boolean {
    const ext = getExtension(path);
    return IMAGE_EXTENSIONS.has(ext) || AUDIO_EXTENSIONS.has(ext);
}

function parseIntHeader(value: unknown): number | null {
    if (typeof value === 'string' && value.trim()) {
        const n = Number.parseInt(value, 10);
        return Number.isFinite(n) ? n : null;
    }
    return null;
}

export const mediaApi = {
    async fetchThumbnailBlob(
        projectId: string,
        commitSha: string,
        path: string,
        size: MediaThumbnailSize = 256,
        pixelArt = false,
        signal?: AbortSignal,
    ): Promise<MediaBlobResponse> {
        const res = await axiosClient.get<Blob>(
            `/projects/${projectId}/repository/media/preview`,
            {
                params: { commitSha, path: normalizeRepoPath(path), size, pixelArt },
                responseType: 'blob',
                signal,
            },
        );
        return {
            blob: res.data,
            contentType: String(res.headers['content-type'] ?? res.data.type ?? 'image/png'),
            width: parseIntHeader(res.headers['x-godforge-media-width']),
            height: parseIntHeader(res.headers['x-godforge-media-height']),
            source: typeof res.headers['x-godforge-media-source'] === 'string' ? res.headers['x-godforge-media-source'] : null,
            contentSha256: typeof res.headers['x-godforge-content-sha256'] === 'string' ? res.headers['x-godforge-content-sha256'] : null,
            cacheHit: String(res.headers['x-godforge-cache-hit'] ?? '') === 'true',
        };
    },

    async fetchOriginalBlob(
        projectId: string,
        commitSha: string,
        path: string,
        signal?: AbortSignal,
    ): Promise<MediaBlobResponse> {
        const res = await axiosClient.get<Blob>(
            `/projects/${projectId}/repository/media/original`,
            {
                params: { commitSha, path: normalizeRepoPath(path), download: false },
                responseType: 'blob',
                signal,
            },
        );
        return {
            blob: res.data,
            contentType: String(res.headers['content-type'] ?? res.data.type ?? 'application/octet-stream'),
            width: parseIntHeader(res.headers['x-godforge-media-width']),
            height: parseIntHeader(res.headers['x-godforge-media-height']),
            source: typeof res.headers['x-godforge-media-source'] === 'string' ? res.headers['x-godforge-media-source'] : null,
            contentSha256: typeof res.headers['x-godforge-content-sha256'] === 'string' ? res.headers['x-godforge-content-sha256'] : null,
            cacheHit: false,
        };
    },

    async downloadOriginal(projectId: string, commitSha: string, path: string, fileName?: string): Promise<void> {
        const cleanPath = normalizeRepoPath(path);
        const res = await axiosClient.get<Blob>(
            `/projects/${projectId}/repository/media/original`,
            {
                params: { commitSha, path: cleanPath, download: true },
                responseType: 'blob',
            },
        );
        const objectUrl = URL.createObjectURL(res.data);
        const link = document.createElement('a');
        link.href = objectUrl;
        link.download = fileName || cleanPath.split('/').pop() || 'asset';
        link.rel = 'noopener noreferrer';
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(objectUrl), 1500);
    },

    async getMetadata(
        projectId: string,
        commitSha: string,
        path: string,
        signal?: AbortSignal,
    ): Promise<ApiResponse<MediaMetadata>> {
        const res = await axiosClient.get<ApiResponse<MediaMetadata>>(
            `/projects/${projectId}/repository/media/metadata`,
            {
                params: { commitSha, path: normalizeRepoPath(path) },
                signal,
            },
        );
        return res.data;
    },

    async compareRevisions(
        projectId: string,
        baseCommitSha: string,
        headCommitSha: string,
        path: string,
        basePath?: string | null,
        signal?: AbortSignal,
    ): Promise<ApiResponse<MediaComparison>> {
        const res = await axiosClient.get<ApiResponse<MediaComparison>>(
            `/projects/${projectId}/repository/media/compare`,
            {
                params: {
                    baseCommitSha,
                    headCommitSha,
                    path: normalizeRepoPath(path),
                    basePath: basePath ? normalizeRepoPath(basePath) : undefined,
                },
                signal,
            },
        );
        return res.data;
    },
};
