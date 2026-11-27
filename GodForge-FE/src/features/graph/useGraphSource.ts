import { ref, type Ref } from 'vue';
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

    /**
     * Cancellation generations, one per request class.
     *
     * Each class is independent so that a slow source blob can never cancel a
     * metadata lookup (or vice versa). This preserves the existing race
     * safety guarantees while allowing metadata and health loads to run in
     * parallel with the source fetch.
     */
    let blobRequestGen = 0;
    let metadataRequestGen = 0;
    let healthRequestGen = 0;

    /**
     * Node detail cache keyed by node key.
     *
     * The cache survives locale switches (the payload is locale independent)
     * and is only cleared when the project or revision changes.
     */
    const nodeDetailCache = new Map<string, GraphNodeDetail>();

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
        nodeDetail.value = null;
        healthFindings.value = [];
        healthLoading.value = false;
    }

    /** Clears the cached node metadata for a specific node (or all nodes). */
    function invalidateNodeDetail(nodeKey?: string) {
        if (nodeKey) nodeDetailCache.delete(nodeKey);
        else nodeDetailCache.clear();
    }

    async function openSourceFile(rawPath: string) {
        if (!project.value || !selectedCommit.value) return;
        const normalized = normalizeRepoPath(rawPath);
        if (!normalized || isBinaryAssetPath(normalized) || !isTextSourcePath(normalized)) {
            currentSource.value = null;
            sourceError.value = null;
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
            if (gen !== blobRequestGen || project.value?.id !== projectId || selectedCommit.value !== commitSha) {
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
            if (gen !== blobRequestGen) return;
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

    async function loadSupplementalNodeMetadata(node: GraphNodeItem) {
        sceneDetail.value = null;
        scriptMeta.value = null;
        if (!project.value || !selectedCommit.value || node.isMissing) return;
        const targetPath = normalizeRepoPath(node.filePath || node.nodeKey);
        const commitSha = selectedCommit.value;
        const projectId = project.value.id;
        const gen = ++metadataRequestGen;

        try {
            if (node.nodeType === 'scene') {
                const listRes = await intelligenceApi.listScenes(projectId, commitSha, {
                    search: node.label,
                    page: 1,
                    pageSize: METADATA_PAGE_SIZE,
                });
                if (gen !== metadataRequestGen) return;
                const matched = (listRes.data ?? []).find(s => normalizeRepoPath(s.filePath) === targetPath);
                if (matched && selectedNode.value?.nodeKey === node.nodeKey) {
                    const detailRes = await intelligenceApi.getSceneDetail(projectId, commitSha, matched.id);
                    if (gen !== metadataRequestGen) return;
                    if (selectedNode.value?.nodeKey === node.nodeKey) {
                        sceneDetail.value = detailRes.data;
                    }
                }
            } else if (node.nodeType === 'script') {
                const listRes = await intelligenceApi.listScripts(projectId, commitSha, { search: node.label });
                if (gen !== metadataRequestGen) return;
                const matched = (listRes.data ?? []).find(s => normalizeRepoPath(s.filePath) === targetPath);
                if (matched && selectedNode.value?.nodeKey === node.nodeKey) {
                    scriptMeta.value = matched;
                }
            }
        } catch {
            // Supplemental metadata is optional; primary source view and graph still function
        }
    }

    /**
     * Loads the compact metadata summary for a node.
     *
     * Every value comes from an already-authorized project-scoped endpoint.
     * When the backend cannot provide a count, the field stays `undefined` so
     * the UI renders an em dash instead of a fabricated zero.
     */
    async function loadNodeDetail(node: GraphNodeItem): Promise<GraphNodeDetail | null> {
        if (!project.value || !selectedCommit.value || node.isMissing) {
            nodeDetail.value = null;
            return null;
        }

        const cached = nodeDetailCache.get(node.nodeKey);
        if (cached) {
            nodeDetail.value = cached;
            return cached;
        }

        const commitSha = selectedCommit.value;
        const projectId = project.value.id;
        const targetPath = normalizeRepoPath(node.filePath || node.nodeKey);
        const gen = ++metadataRequestGen;

        const detail: GraphNodeDetail = { nodeKey: node.nodeKey, loaded: false };

        try {
            if (node.nodeType === 'scene') {
                const listRes = await intelligenceApi.listScenes(projectId, commitSha, {
                    search: node.label,
                    page: 1,
                    pageSize: METADATA_PAGE_SIZE,
                });
                if (gen !== metadataRequestGen) return null;
                const matched = (listRes.data ?? []).find(s => normalizeRepoPath(s.filePath) === targetPath);
                if (matched) {
                    const detailRes = await intelligenceApi.getSceneDetail(projectId, commitSha, matched.id);
                    if (gen !== metadataRequestGen) return null;
                    const scene = detailRes.data?.scene;
                    detail.sceneNodeCount = scene?.nodeCount;
                    detail.sceneConnectionCount = scene?.connectionCount;
                    detail.loaded = true;
                }
            } else if (node.nodeType === 'script') {
                const listRes = await intelligenceApi.listScripts(projectId, commitSha, { search: node.label });
                if (gen !== metadataRequestGen) return null;
                const matched = (listRes.data ?? []).find(s => normalizeRepoPath(s.filePath) === targetPath);
                if (matched) {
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
                if (gen !== metadataRequestGen) return null;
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
            // Metadata is optional — the graph and source view remain functional.
            return null;
        }

        nodeDetailCache.set(node.nodeKey, detail);
        nodeDetail.value = detail;
        return detail;
    }

    /**
     * Loads the deterministic health report findings for the current revision.
     * Used by Health Mode to colour nodes by severity.
     */
    async function loadHealthFindings(): Promise<HealthFindingItem[]> {
        if (!project.value || !selectedCommit.value) {
            healthFindings.value = [];
            return [];
        }
        const commitSha = selectedCommit.value;
        const projectId = project.value.id;
        const gen = ++healthRequestGen;
        healthLoading.value = true;

        try {
            const res = await intelligenceApi.getHealth(projectId, commitSha);
            if (gen !== healthRequestGen) return healthFindings.value;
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
            currentSource.value = cached;
            sourceError.value = null;
        } else {
            void openSourceFile(tab.path);
        }
    }

    function closeCodeTab(tabId: string) {
        codeTabs.value = codeTabs.value.filter(item => item.id !== tabId);
        sourceCache.delete(tabId);
        if (activeCodeTabId.value === tabId) {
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
        clearSourceWorkspace,
        openSourceFile,
        loadSupplementalNodeMetadata,
        loadNodeDetail,
        loadHealthFindings,
        invalidateNodeDetail,
        selectCodeTab,
        closeCodeTab,
        closeOtherCodeTabs,
    };
}
