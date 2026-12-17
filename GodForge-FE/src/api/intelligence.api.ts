import baseApi from './baseApi';
import type { ApiResponse } from './api.models';

export interface RevisionSummary {
    snapshotId: string;
    commitSha: string;
    shortSha: string;
    branch: string;
    branchName?: string | null;
    status: string;
    validationStatus?: string | null;
    godotVersion?: string | null;
    overallHealthScore?: number | null;
    healthScore?: number | null;
    parserVersion?: string | null;
    ruleSetVersion?: string | null;
    sceneCount: number;
    scriptCount: number;
    assetCount: number;
    findingCount: number;
    createdAt: string;
}

export interface ValidationDiagnostic {
    id?: string;
    filePath: string;
    severity: string;
    code: string;
    message: string;
    line?: number | null;
    column?: number | null;
    lineNumber?: number | null;
    columnNumber?: number | null;
}

export interface RevisionValidation {
    commitSha: string;
    validationStatus: string;
    hasProjectGodot?: boolean;
    projectName?: string | null;
    godotProjectName?: string | null;
    godotVersion?: string | null;
    mainScene?: string | null;
    parserVersion: string;
    fileCount?: number;
    totalFileCount?: number;
    totalBytes?: number;
    diagnostics: ValidationDiagnostic[];
}

export interface SceneSummary {
    id: string;
    filePath: string;
    sceneName: string;
    rootNodeName?: string | null;
    rootNodeType?: string | null;
    nodeCount: number;
    connectionCount: number;
    findingCount?: number;
    warningCount?: number;
    uid?: string | null;
}

export interface SceneNodeReference {
    propertyName: string;
    referenceType: string;
    targetPath?: string | null;
    targetUid?: string | null;
    targetExists: boolean;
}

export interface SceneNode {
    id: string;
    nodePath: string;
    nodeName: string;
    nodeType: string;
    parentPath: string;
    depth: number;
    nodeOrder: number;
    scriptPath?: string | null;
    groups: string[];
    properties: Record<string, string>;
    references: SceneNodeReference[];
    warningCount: number;
}

export interface SceneConnection {
    id: string;
    signalName: string;
    fromNodePath: string;
    toNodePath: string;
    methodName: string;
    flags?: number | null;
}

export interface HealthFindingItem {
    id: string;
    stableFindingKey: string;
    ruleCode: string;
    category: string;
    severity: string;
    filePath?: string | null;
    nodePath?: string | null;
    message: string;
    recommendation?: string | null;
    isSuppressed: boolean;
    collaborationStatus: string;
    priority: string;
    assigneeUserId?: string | null;
    dueDate?: string | null;
    createdAt: string;
}

export interface SceneDetail {
    scene: SceneSummary;
    nodes: SceneNode[];
    connections: SceneConnection[];
    relatedFindings: HealthFindingItem[];
}

export interface ScriptSummary {
    id: string;
    filePath: string;
    className?: string | null;
    extendsType?: string | null;
    lineCount: number;
    publicMethodCount: number;
    signalCount: number;
    exportedPropertyCount: number;
    symbols: { symbolType: string; name: string; signature?: string | null; lineNumber?: number | null }[];
}

export interface ProjectAssetItem {
    id: string;
    filePath: string;
    fileName: string;
    assetType: string;
    fileSizeBytes: number;
    mimeType?: string | null;
    fileHash: string;
    usageCount: number;
    referencedBy: string[];
    isDuplicate: boolean;
    isOrphan: boolean;
    vaultAssetId?: string | null;
    vaultVisibility?: string | null;
    width?: number | null;
    height?: number | null;
    moduleKey?: string | null;
    findingCount?: number;
}

export interface GraphNodeItem {
    nodeKey: string;
    nodeType: string;
    filePath: string;
    label: string;
    inDegree: number;
    outDegree: number;
    isMissing: boolean;
    inCycle: boolean;
}

export interface GraphEdgeItem {
    sourceNodeKey: string;
    targetNodeKey: string;
    relation: string;
    weight: number;
}

export interface BoundedDependencyGraph {
    graphSnapshotId: string;
    commitSha: string;
    graphHash: string;
    totalNodes: number;
    totalEdges: number;
    cycleCount: number;
    isTruncated: boolean;
    focusNodeKey?: string | null;
    impactMode: boolean;
    nodes: GraphNodeItem[];
    edges: GraphEdgeItem[];
    impactedNodeKeys: string[];
}

export interface RevisionHealth {
    reportId: string;
    commitSha: string;
    overallScore: number;
    structureScore: number;
    dependencyScore: number;
    assetScore: number;
    securityScore: number;
    maintainabilityScore: number;
    totalIssues: number;
    criticalCount: number;
    warningCount: number;
    infoCount: number;
    parserVersion: string;
    ruleSetVersion: string;
    analysisProfileKey: string;
    executionMode: string;
    createdAt: string;
    findings: HealthFindingItem[];
    reparsedFileCount?: number | null;
    reusedFileCount?: number | null;
    parseDurationMs?: number | null;
    fallbackReason?: string | null;
}

export interface AiAdvisoryDto {
    id: string;
    projectId: string;
    repositoryId: string;
    commitSha: string;
    provider: string;
    model: string;
    status: string;
    summary?: string | null;
    startedAt: string;
    completedAt?: string | null;
    promptVersion?: string | null;
    inputTokenCount?: number | null;
    outputTokenCount?: number | null;
    errorCode?: string | null;
    outputLocale?: string | null;
    isLegacyLocale?: boolean;
}

export interface AiFindingItem {
    id: string;
    category: string;
    severity: string;
    title: string;
    description: string;
    recommendation?: string | null;
    confidence?: number | null;
    evidenceRefsJson: string;
    status: string;
    createdAt: string;
}

export interface AiAdvisoryResponse {
    advisory: AiAdvisoryDto | null;
    findings: AiFindingItem[];
    requestedLocale?: string | null;
    matchedRequestedLocale?: boolean;
    availableLocales?: string[];
    hasLegacyAdvisory?: boolean;
    alternateAdvisory?: AiAdvisoryDto | null;
    alternateFindings?: AiFindingItem[] | null;
}

export interface SceneDiffEntry {
    scenePath: string;
    changeType: string;
    addedNodes: string[];
    removedNodes: string[];
    modifiedNodes: string[];
    addedConnections: string[];
    removedConnections: string[];
}

export interface RevisionComparison {
    comparisonId: string;
    baseCommitSha: string;
    headCommitSha: string;
    baseHealthScore?: number | null;
    headHealthScore?: number | null;
    healthScoreDelta: number;
    sceneChanges: SceneDiffEntry[];
    addedFiles: string[];
    removedFiles: string[];
    addedDependencies: string[];
    removedDependencies: string[];
    newFindings: HealthFindingItem[];
    resolvedFindings: HealthFindingItem[];
    baseRuleSetVersion?: string | null;
    headRuleSetVersion?: string | null;
    baseParserVersion?: string | null;
    headParserVersion?: string | null;
    ruleSetCompatible?: boolean;
    compatibilityWarning?: string | null;
}

export interface GlobalSearchResult {
    entityType: string;
    projectId: string;
    organizationId?: string | null;
    projectName?: string | null;
    title: string;
    subtitle?: string | null;
    path?: string | null;
    routeHint?: string | null;
}

export const intelligenceApi = {
    async listRevisions(projectId: string, params?: { page?: number; pageSize?: number }) {
        const res = await baseApi.get<ApiResponse<RevisionSummary[]>>(`/projects/${projectId}/revisions`, { params });
        if (Array.isArray(res.data)) {
            res.data = res.data.map(r => ({
                ...r,
                branch: r.branch || r.branchName || '',
                overallHealthScore: r.overallHealthScore ?? r.healthScore ?? null,
            }));
        }
        return res;
    },
    getValidation(projectId: string, commitSha: string) {
        return baseApi.get<ApiResponse<RevisionValidation>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/validation`);
    },
    listScenes(projectId: string, commitSha: string, params?: { search?: string; page?: number; pageSize?: number }) {
        return baseApi.get<ApiResponse<SceneSummary[]>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/scenes`, { params });
    },
    getSceneDetail(projectId: string, commitSha: string, sceneId: string) {
        return baseApi.get<ApiResponse<SceneDetail>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/scenes/${sceneId}`);
    },
    listScripts(projectId: string, commitSha: string, params?: { search?: string }) {
        return baseApi.get<ApiResponse<ScriptSummary[]>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/scripts`, { params });
    },
    listAssets(
        projectId: string,
        commitSha: string,
        params?: {
            assetType?: string;
            search?: string;
            onlyOrphans?: boolean;
            onlyDuplicates?: boolean;
            moduleKey?: string;
            folderPrefix?: string;
            minSizeBytes?: number;
            maxSizeBytes?: number;
            minWidth?: number;
            maxWidth?: number;
            minHeight?: number;
            maxHeight?: number;
            sortBy?: string;
            page?: number;
            pageSize?: number;
        },
    ) {
        return baseApi.get<ApiResponse<ProjectAssetItem[]>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/assets`, { params });
    },
    getGraph(projectId: string, commitSha: string, params?: { nodeType?: string; search?: string; rootNodeKey?: string; depth?: number; impact?: boolean }) {
        return baseApi.get<ApiResponse<BoundedDependencyGraph>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/graph`, { params });
    },
    getHealth(projectId: string, commitSha: string) {
        return baseApi.get<ApiResponse<RevisionHealth>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/health`);
    },
    compareRevisions(projectId: string, baseCommitSha: string, headCommitSha: string) {
        return baseApi.post<ApiResponse<RevisionComparison>>(`/projects/${projectId}/revisions/compare`, { baseCommitSha, headCommitSha });
    },
    getComparison(projectId: string, comparisonId: string) {
        return baseApi.get<ApiResponse<RevisionComparison>>(`/projects/${projectId}/comparisons/${comparisonId}`);
    },
    suppressFinding(projectId: string, findingKey: string, payload: { ruleCode: string; filePath?: string | null; nodePath?: string | null; reason: string; suppressedUntil?: string | null }) {
        return baseApi.post<ApiResponse<{ id: string }>>(`/projects/${projectId}/findings/${encodeURIComponent(findingKey)}/suppressions`, payload);
    },
    getAiAdvisory(projectId: string, commitSha: string, locale?: string, allowEmpty?: boolean) {
        const params: Record<string, string | boolean> = {};
        if (locale) params.locale = locale;
        if (allowEmpty) params.allowEmpty = true;
        return baseApi.get<ApiResponse<AiAdvisoryResponse>>(
            `/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/ai-advisory`,
            { params: Object.keys(params).length > 0 ? params : undefined },
        );
    },
    triggerAiAdvisory(projectId: string, commitSha: string, payload?: { branch?: string; analysisProfile?: string; outputLocale?: string }) {
        return baseApi.post<ApiResponse<{ jobId: string }>>(`/projects/${projectId}/revisions/${encodeURIComponent(commitSha)}/ai-advisory`, payload ?? {});
    },
    searchGlobal(q: string, projectId?: string, type?: string) {
        return baseApi.get<ApiResponse<GlobalSearchResult[]>>('/search', { params: { q, projectId, type } });
    },
};
