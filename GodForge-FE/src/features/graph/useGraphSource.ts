import { getCurrentScope, onScopeDispose, ref, type Ref } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    intelligenceApi,
    type GraphNodeItem,
    type HealthFindingItem,
    type ProjectAssetItem,
    type SceneDetail,
    type ScriptSummary,
} from '@/api/intelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import type { Project } from '@/api/workspace/workspace.models';
import type { CodeViewerTab } from '@/components/studio/StudioCodeViewer.vue';
import { isBinaryAssetPath, isTextSourcePath, normalizeRepoPath } from '@/utils/codeTokenizer';
import type { GraphNodeDetail } from './graphTypes';

const MAX_CODE_TABS = 8;

/** Maximum number of catalog entries requested per metadata lookup page. */
const METADATA_PAGE_SIZE = 50;

export interface CachedSourceEntry {
    path: string;
    commitSha: string;
    content: string;
    sizeBytes: number;
}

interface CachedNodeMetadata {
    detail: GraphNodeDetail;
    sceneDetail: SceneDetail | null;
    scriptMeta: ScriptSummary | null;
}

export function useGraphSource(
    project: Ref<Project | null | undefined>,
    selectedCommit: Ref<string>,
    selectedNode: Ref<GraphNodeItem | null>,
) {
    const { t } = useI18n();

    const codeTabs = ref<CodeViewerTab[]>([]);
    const activeCodeTabId = ref<string | null>(null);
    const sourceCache = new Map<string, CachedSourceEntry>();
    const sourceLoading = ref(false);
    const sourceError = ref<string | null>(null);
    const currentSource = ref<CachedSourceEntry | null>(null);
    const sceneDetail = ref<SceneDetail | null>(null);
    const scriptMeta = ref<ScriptSummary | null>(null);
    const nodeDetail = ref<GraphNodeDetail | null>(null);
    const healthFindings = ref<HealthFindingItem[]>([]);
    const healthLoading = ref(false);

    let blobRequestGen = 0;
    let metadataRequestGen = 0;
    let healthRequestGen = 0;

    /**
     * Node detail cache keyed by node key (maintained alongside full per-SHA metadata cache).
     */
    const nodeDetailCache = new Map<string, GraphNodeDetail>();
    const nodeMetadataCache = new Map<string, CachedNodeMetadata>();
    const inFlightMetadata = new Map<string, Promise<CachedNodeMetadata | null>>();

    function invalidateBlobLoad() {
        blobRequestGen++;
        sourceLoading.value = false;
        sourceError.value = null;
    }

    function clearSourceWorkspace() {
        blobRequestGen++;
        metadataRequestGen++;
        healthRequestGen++;
        sourceCache.clear();
        codeTabs.value = [];
        activeCodeTabId.value = null;
        currentSource.value = null;
        sourceError.value = null;
        sourceLoading.value = false;
        sceneDetail.value = null;
        scriptMeta.value = null;
        nodeDetailCache.clear();
        nodeMetadataCache.clear();
        inFlightMetadata.clear();
        nodeDetail.value = null;
        healthFindings.value = [];
        healthLoading.value = false;
    }

    /** Clears the cached node metadata for a specific node (or all nodes). */
    function invalidateNodeDetail(nodeKey?: string) {
        if (nodeKey) {
            nodeDetailCache.delete(nodeKey);
            const norm = normalizeRepoPath(nodeKey);
            for (const key of [...nodeMetadataCache.keys()]) {
                if (key.endsWith(`:${norm}`)) nodeMetadataCache.delete(key);
            }
            for (const key of [...inFlightMetadata.keys()]) {
                if (key.endsWith(`:${norm}`)) inFlightMetadata.delete(key);
            }
        } else {
            nodeDetailCache.clear();
            nodeMetadataCache.clear();
            inFlightMetadata.clear();
        }
    }

    async function openSourceFile(rawPath: string) {
        if (!project.value || !selectedCommit.value) {
            invalidateBlobLoad();
            currentSource.value = null;
            return;
        }
        const normalized = normalizeRepoPath(rawPath);
        if (!normalized || isBinaryAssetPath(normalized) || !isTextSourcePath(normalized)) {
            invalidateBlobLoad();
            currentSource.value = null;
            return;
        }

        const commitSha = selectedCommit.value;
        const projectId = project.value.id;
        const cacheKey = `${projectId}:${commitSha}:${normalized}`;
        const label = normalized.split('/').pop() || normalized;

        if (!codeTabs.value.some(tab => tab.id === cacheKey)) {
            codeTabs.value = [...codeTabs.value, { id: cacheKey, path: normalized, label }].slice(-MAX_CODE_TABS);
        }
        activeCodeTabId.value = cacheKey;

        const cached = sourceCache.get(cacheKey);
        if (cached) {
            // Invalidate any pending slower blob load before returning the cached entry.
            blobRequestGen++;
            currentSource.value = cached;
            sourceError.value = null;
            sourceLoading.value = false;
            return;
        }

        const gen = ++blobRequestGen;
        sourceLoading.value = true;
        sourceError.value = null;
        currentSource.value = null;

        try {
            const res = await repositoryApi.blob(projectId, commitSha, normalized);
            if (
                gen !== blobRequestGen ||
                project.value?.id !== projectId ||
                selectedCommit.value !== commitSha ||
                activeCodeTabId.value !== cacheKey
            ) {
                return;
            }
            const blob = res.data;
            const entry: CachedSourceEntry = {
                path: normalizeRepoPath(blob.path) || normalized,
                commitSha: blob.commitSha || commitSha,
                content: blob.content,
                sizeBytes: blob.size,
            };
            while (sourceCache.size >= MAX_CODE_TABS) {
                const oldestKey = sourceCache.keys().next().value;
                if (!oldestKey) break;
                sourceCache.delete(oldestKey);
            }
            sourceCache.set(cacheKey, entry);
            currentSource.value = entry;
        } catch (err: unknown) {
            if (
                gen !== blobRequestGen ||
                project.value?.id !== projectId ||
                selectedCommit.value !== commitSha ||
                activeCodeTabId.value !== cacheKey
            ) {
                return;
            }
            const status = (err as { response?: { status?: number } })?.response?.status;
            sourceError.value = status === 403
                ? t('intelligence.codeViewer.errorForbidden')
                : status === 404
                    ? t('intelligence.codeViewer.errorMissing', { sha: commitSha.slice(0, 8) })
                    : t('intelligence.codeViewer.errorLoad');
        } finally {
            if (gen === blobRequestGen) sourceLoading.value = false;
        }
    }

    async function fetchNodeMetadataShared(
        projectId: string,
        commitSha: string,
        targetPath: string,
        node: GraphNodeItem,
    ): Promise<CachedNodeMetadata | null> {
        const lookupKey = `${projectId}:${commitSha}:${targetPath}`;
        const cached = nodeMetadataCache.get(lookupKey);
        if (cached) return cached;

        const existingFlight = inFlightMetadata.get(lookupKey);
        if (existingFlight) return existingFlight;

        const promise = (async (): Promise<CachedNodeMetadata | null> => {
            const detail: GraphNodeDetail = { nodeKey: node.nodeKey, loaded: false };
            let loadedScene: SceneDetail | null = null;
            let loadedScript: ScriptSummary | null = null;

            try {
                if (node.nodeType === 'scene') {
                    const listRes = await intelligenceApi.listScenes(projectId, commitSha, {
                        search: node.label,
                        page: 1,
                        pageSize: METADATA_PAGE_SIZE,
                    });
                    const matched = (listRes.data ?? []).find(s => normalizeRepoPath(s.filePath) === targetPath);
                    if (matched) {
                        const detailRes = await intelligenceApi.getSceneDetail(projectId, commitSha, matched.id);
                        loadedScene = detailRes.data ?? null;
                        const scene = loadedScene?.scene;
                        detail.sceneNodeCount = scene?.nodeCount;
                        detail.sceneConnectionCount = scene?.connectionCount;
                        detail.loaded = true;
                    }
                } else if (node.nodeType === 'script') {
                    const listRes = await intelligenceApi.listScripts(projectId, commitSha, { search: node.label });
                    const matched = (listRes.data ?? []).find(s => normalizeRepoPath(s.filePath) === targetPath);
                    if (matched) {
                        loadedScript = matched;
                        detail.publicMethodCount = matched.publicMethodCount;
                        detail.signalCount = matched.signalCount;
                        detail.exportedPropertyCount = matched.exportedPropertyCount;
                        detail.extendsType = matched.extendsType ?? undefined;
                        detail.lineCount = matched.lineCount;
                        detail.loaded = true;
                    }
                } else {
                    const assetRes = await intelligenceApi.listAssets(projectId, commitSha, {
                        search: targetPath,
                        page: 1,
                        pageSize: METADATA_PAGE_SIZE,
                    });
                    const matched = (assetRes.data ?? []).find(
                        (a: ProjectAssetItem) => normalizeRepoPath(a.filePath) === targetPath,
                    );
                    if (matched) {
                        detail.assetSizeBytes = matched.fileSizeBytes;
                        detail.assetType = matched.assetType;
                        detail.loaded = true;
                    }
                }
            } catch {
                // Metadata is optional — graph and source view remain functional.
                return null;
            }

            const entry: CachedNodeMetadata = {
                detail,
                sceneDetail: loadedScene,
                scriptMeta: loadedScript,
            };
            if (project.value?.id === projectId && selectedCommit.value === commitSha) {
                nodeMetadataCache.set(lookupKey, entry);
                nodeDetailCache.set(node.nodeKey, detail);
            }
            return entry;
        })();

        inFlightMetadata.set(lookupKey, promise);
        void promise.finally(() => {
            if (inFlightMetadata.get(lookupKey) === promise) {
                inFlightMetadata.delete(lookupKey);
            }
        });
        return promise;
    }

    /**
     * Unified node metadata lookup shared across inspector details (sceneDetail / scriptMeta)
     * and compact summary (nodeDetail). Populates both on the FIRST click without racing.
     */
    async function loadNodeMetadata(node: GraphNodeItem): Promise<GraphNodeDetail | null> {
        if (!project.value || !selectedCommit.value || node.isMissing) {
            metadataRequestGen++;
            sceneDetail.value = null;
            scriptMeta.value = null;
            nodeDetail.value = null;
            return null;
        }

        const projectId = project.value.id;
        const commitSha = selectedCommit.value;
        const targetPath = normalizeRepoPath(node.filePath || node.nodeKey);
        const lookupKey = `${projectId}:${commitSha}:${targetPath}`;

        const cached = nodeMetadataCache.get(lookupKey);
        if (cached) {
            metadataRequestGen++;
            nodeDetail.value = cached.detail;
            sceneDetail.value = cached.sceneDetail;
            scriptMeta.value = cached.scriptMeta;
            return cached.detail;
        }

        const gen = ++metadataRequestGen;
        sceneDetail.value = null;
        scriptMeta.value = null;

        const entry = await fetchNodeMetadataShared(projectId, commitSha, targetPath, node);
        if (
            gen !== metadataRequestGen ||
            project.value?.id !== projectId ||
            selectedCommit.value !== commitSha
        ) {
            return null;
        }

        if (!entry) {
            nodeDetail.value = null;
            sceneDetail.value = null;
            scriptMeta.value = null;
            return null;
        }

        nodeDetail.value = entry.detail;
        if (!selectedNode.value || selectedNode.value.nodeKey === node.nodeKey) {
            sceneDetail.value = entry.sceneDetail;
            scriptMeta.value = entry.scriptMeta;
        }
        return entry.detail;
    }

    async function loadSupplementalNodeMetadata(node: GraphNodeItem) {
        await loadNodeMetadata(node);
    }

    async function loadNodeDetail(node: GraphNodeItem): Promise<GraphNodeDetail | null> {
        return loadNodeMetadata(node);
    }

    /**
     * Loads the deterministic health report findings for the current revision.
     * Used by Health Mode to colour nodes by severity.
     */
    async function loadHealthFindings(): Promise<HealthFindingItem[]> {
        if (!project.value || !selectedCommit.value) {
            healthRequestGen++;
            healthFindings.value = [];
            healthLoading.value = false;
            return [];
        }
        const commitSha = selectedCommit.value;
        const projectId = project.value.id;
        const gen = ++healthRequestGen;
        healthLoading.value = true;

        try {
            const res = await intelligenceApi.getHealth(projectId, commitSha);
            if (gen !== healthRequestGen || project.value?.id !== projectId || selectedCommit.value !== commitSha) {
                return healthFindings.value;
            }
            healthFindings.value = res.data?.findings ?? [];
            return healthFindings.value;
        } catch {
            if (gen === healthRequestGen) healthFindings.value = [];
            return [];
        } finally {
            if (gen === healthRequestGen) healthLoading.value = false;
        }
    }

    function selectCodeTab(tabId: string) {
        const tab = codeTabs.value.find(item => item.id === tabId);
        if (!tab) return;
        activeCodeTabId.value = tabId;
        const cached = sourceCache.get(tabId);
        if (cached) {
            blobRequestGen++;
            currentSource.value = cached;
            sourceError.value = null;
            sourceLoading.value = false;
        } else {
            void openSourceFile(tab.path);
        }
    }

    function closeCodeTab(tabId: string) {
        const wasActive = activeCodeTabId.value === tabId;
        codeTabs.value = codeTabs.value.filter(item => item.id !== tabId);
        sourceCache.delete(tabId);
        if (wasActive) {
            invalidateBlobLoad();
            const next = codeTabs.value[codeTabs.value.length - 1];
            if (next) selectCodeTab(next.id);
            else {
                activeCodeTabId.value = null;
                currentSource.value = null;
            }
        }
    }

    function closeOtherCodeTabs(keepId: string) {
        codeTabs.value = codeTabs.value.filter(item => item.id === keepId);
        for (const key of [...sourceCache.keys()]) {
            if (key !== keepId) sourceCache.delete(key);
        }
        selectCodeTab(keepId);
    }

    if (getCurrentScope()) {
        onScopeDispose(() => {
            clearSourceWorkspace();
        });
    }

    return {
        codeTabs,
        activeCodeTabId,
        sourceLoading,
        sourceError,
        currentSource,
        sceneDetail,
        scriptMeta,
        nodeDetail,
        nodeDetailCache,
        healthFindings,
        healthLoading,
        invalidateBlobLoad,
        clearSourceWorkspace,
        openSourceFile,
        loadNodeMetadata,
        loadSupplementalNodeMetadata,
        loadNodeDetail,
        loadHealthFindings,
        invalidateNodeDetail,
        selectCodeTab,
        closeCodeTab,
        closeOtherCodeTabs,
    };
}
