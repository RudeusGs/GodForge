import type { GraphNodeItem, GraphEdgeItem } from '@/api/intelligence.api';
import baseApi from './baseApi';
import type { ApiResponse } from './api.models';

/**
 * The Code Intelligence API of an analyzed revision.
 *
 * <para>
 * Every endpoint is bound to a single immutable revision. The revision is
 * either named explicitly through `commitSha` or resolved to the latest
 * analyzed snapshot of the project, so a graph, its symbols and its source
 * always describe the same commit.
 * </para>
 *
 * <para>
 * The endpoints are read-only projections of the canonical analysis. They
 * never recompute the analysis on the request path and never return the
 * complete symbol graph of a project.
 * </para>
 */

/**
 * An exact source range expressed in 1-based lines and 1-based UTF-16 columns.
 *
 * The end position is exclusive and the column convention matches the
 * JavaScript string model, so the frontend can slice the raw source without a
 * coordinate conversion.
 */
export interface CodeRange {
    startLine: number;
    startColumn: number;
    endLine: number;
    endColumn: number;
}

/** A symbol declaration of an analyzed revision. */
export interface CodeSymbol {
    symbolId: string;
    filePath: string;
    symbolKind: string;
    name: string;
    qualifiedName: string;
    parentSymbolId: string | null;
    scopePath: string;
    declaredType: string | null;
    signature: string | null;
    declarationRange: CodeRange;
    identifierRange: CodeRange;
    moduleKey: string | null;
}

/** A symbol usage of an analyzed revision. */
export interface CodeReference {
    referenceId: string;
    sourceFilePath: string;
    sourceSymbolId: string | null;
    targetSymbolId: string | null;
    targetFilePath: string | null;
    targetName: string | null;
    referenceKind: string;
    resolutionStatus: string;
    evidenceJson: string | null;
    candidateCount: number;
    range: CodeRange;
    identifierRange: CodeRange;
    moduleKey: string | null;
}

/** A derived architecture module of an analyzed revision. */
export interface CodeModule {
    moduleKey: string;
    label: string;
    detectionBasis: string;
    fileCount: number;
    sceneCount: number;
    scriptCount: number;
    resourceCount: number;
    assetCount: number;
    symbolCount: number;
    referenceCount: number;
}

/** An aggregated relationship between two derived architecture modules. */
export interface CodeModuleEdge {
    sourceModuleKey: string;
    targetModuleKey: string;
    relationKind: string;
    referenceCount: number;
    fileEdgeCount: number;
}

/** The architecture overview of an analyzed revision. */
export interface ArchitectureOverview {
    commitSha: string;
    projectRootPath: string | null;
    projectName: string | null;
    mainScene: string | null;
    autoloadNames: string[];
    parserVersion: string;
    resolverVersion: string;
    modules: CodeModule[];
    edges: CodeModuleEdge[];
    symbolCount: number;
    referenceCount: number;
    unresolvedReferenceCount: number;
}

/** The evidence of a single relationship between two files. */
export interface RelationshipEvidence {
    sourceFilePath: string;
    targetFilePath: string;
    relationKind: string;
    referenceCount: number;
    resolutionStatus: string;
    references: CodeReference[];
    sourceSymbols: CodeSymbol[];
    targetSymbols: CodeSymbol[];
    page: number;
    pageSize: number;
    kindFilter: string | null;
    resolvedOnly: boolean;
}

/** A symbol together with its declaration site and its navigation targets. */
export interface SymbolDefinition {
    symbol: CodeSymbol;
    candidates: CodeSymbol[];
}

/** The result of a "find all references" query. */
export interface SymbolReferences {
    symbolId: string;
    symbolName: string;
    qualifiedName: string;
    symbolKind: string;
    filePath: string;
    identifierRange: CodeRange;
    references: CodeReference[];
    isTruncated: boolean;
    totalCount: number;
}

/** One node of a bounded function call hierarchy. */
export interface CallHierarchyNode {
    symbolId: string;
    name: string;
    qualifiedName: string;
    symbolKind: string;
    filePath: string;
    moduleKey: string | null;
    declaredType: string | null;
    resolutionStatus: string;
    depth: number;
    identifierRange: CodeRange;
}

/** The bounded call hierarchy of a function. */
export interface CallHierarchy {
    rootSymbolId: string;
    rootName: string;
    qualifiedName: string;
    filePath: string;
    depth: number;
    isTruncated: boolean;
    callers: CallHierarchyNode[];
    callees: CallHierarchyNode[];
}

/** One file-level relationship that underlies an aggregated module edge. */
export interface ModuleFileRelationship {
    sourceFilePath: string;
    targetFilePath: string;
    relationKind: string;
    referenceCount: number;
    resolutionStatus: string;
}

/** The underlying file relationships of an aggregated module edge. */
export interface FeatureGraph {
    commitSha: string;
    moduleKey: string;
    filePage: number;
    filePageSize: number;
    totalFiles: number;
    focusNodeKey: string | null;
    relationshipPage: number;
    relationshipPageSize: number;
    totalRelationships: number;
    files: GraphNodeItem[];
    nodes: GraphNodeItem[];
    edges: GraphEdgeItem[];
}

export interface ModuleRelationshipEvidence {
    sourceModuleKey: string;
    targetModuleKey: string;
    relationKind: string;
    totalReferenceCount: number;
    fileRelationshipCount: number;
    isTruncated: boolean;
    fileRelationships: ModuleFileRelationship[];
    kindCounts: { relationKind: string; referenceCount: number; fileRelationshipCount: number }[];
    totalFilePairs: number;
    page: number;
    pageSize: number;
}

/** A signal declaration together with its emission and connection evidence. */
export interface SignalRelationship {
    signalName: string;
    declaringFilePath: string | null;
    declaringSymbolId: string | null;
    declaredParameters: string | null;
    emissions: CodeReference[];
    connections: CodeReference[];
    callbacks: CodeReference[];
    receiverFilePaths: string[];
    emissionCount: number;
    connectionCount: number;
    isTruncated: boolean;
}

/** The usages of a variable or property, split by access kind. */
export interface VariableUsage {
    symbolId: string;
    name: string;
    qualifiedName: string;
    symbolKind: string;
    declaredType: string | null;
    filePath: string;
    identifierRange: CodeRange;
    reads: CodeReference[];
    writes: CodeReference[];
    readWrites: CodeReference[];
    accessorFilePaths: string[];
    readCount: number;
    writeCount: number;
    readWriteCount: number;
    totalCount: number;
    page: number;
    pageSize: number;
}

/** The canonical symbol kinds produced by the deterministic pipeline. */
export const CODE_SYMBOL_KINDS = [
    'class',
    'inner_class',
    'function',
    'method',
    'static_method',
    'parameter',
    'member_variable',
    'local_variable',
    'constant',
    'exported_property',
    'signal',
    'enum',
    'enum_member',
    'autoload',
] as const;

export type CodeSymbolKind = (typeof CODE_SYMBOL_KINDS)[number];

/** The canonical reference kinds produced by the deterministic pipeline. */
export const CODE_REFERENCE_KINDS = [
    'method_call',
    'function_call',
    'property_read',
    'property_write',
    'property_read_write',
    'class_reference',
    'instantiation',
    'signal_emit',
    'signal_connect',
    'signal_disconnect',
    'callback_reference',
    'inheritance',
    'override',
    'scene_script_attachment',
    'resource_load',
    'constant_usage',
] as const;

export type CodeReferenceKind = (typeof CODE_REFERENCE_KINDS)[number];

/** The explicit resolution states of a reference. */
export const CODE_RESOLUTION_STATUSES = [
    'resolved',
    'multiple_candidates',
    'inferred',
    'dynamic',
    'unresolved',
    'external',
] as const;

export type CodeResolutionStatus = (typeof CODE_RESOLUTION_STATUSES)[number];

// --- Large-Scale Exploration, Unified Graph Filtering & AI Context Export ---

export const GRAPH_NODE_SUBTYPES = [
    'project',
    'scene',
    'gdscript',
    'csharp',
    'resource',
    'texture',
    'shader',
    'audio',
    'font',
    'animation',
    'asset',
    'other',
] as const;

export type GraphNodeSubtype = (typeof GRAPH_NODE_SUBTYPES)[number];

export const FILE_RELATION_TYPES = [
    'instances',
    'attaches',
    'uses',
    'references',
    'extends',
    'preload',
    'load',
] as const;

export type FileRelationType = (typeof FILE_RELATION_TYPES)[number];

export const MATRIX_METRICS = [
    'file_dependencies',
    'symbol_references',
    'method_calls',
    'property_reads',
    'property_writes',
    'property_read_write',
    'signal_relationships',
] as const;

export type MatrixMetric = (typeof MATRIX_METRICS)[number];

export interface FilteredGraphFilterSpec {
    commitSha?: string | null;
    moduleKeys?: string[] | null;
    sourceModuleKeys?: string[] | null;
    targetModuleKeys?: string[] | null;
    directoryPrefixes?: string[] | null;
    filePaths?: string[] | null;
    focusNodeKey?: string | null;
    focusSymbolId?: string | null;
    scopeMode?: 'all' | 'internal_only' | 'cross_module_only';
    sourceNodeTypes?: string[] | null;
    targetNodeTypes?: string[] | null;
    fileExtensions?: string[] | null;
    fileRelationKinds?: string[] | null;
    symbolReferenceKinds?: string[] | null;
    symbolKinds?: string[] | null;
    resolutionStatuses?: string[] | null;
    direction?: 'both' | 'outgoing' | 'incoming';
    depth?: number;
    findingSeverities?: string[] | null;
    missingOnly?: boolean;
    cyclesOnly?: boolean;
    baseCommitSha?: string | null;
    revisionChangeFilter?: string | null;
    search?: string | null;
    page?: number;
    pageSize?: number;
}

export interface FilteredGraphNode {
    nodeKey: string;
    nodeType: string;
    nodeSubtype: string;
    filePath: string | null;
    label: string;
    moduleKey: string;
    inDegree: number;
    outDegree: number;
    isMissing: boolean;
    inCycle: boolean;
    findingCount: number;
    criticalFindingCount: number;
    isExternalToScope: boolean;
    isFocus: boolean;
}

export interface FilteredGraphEdge {
    sourceNodeKey: string;
    targetNodeKey: string;
    relationshipLayer: 'file' | 'symbol';
    relationKind: string;
    fileEdgeCount: number;
    symbolReferenceCount: number;
    methodCallCount: number;
    functionCallCount: number;
    propertyReadCount: number;
    propertyWriteCount: number;
    propertyReadWriteCount: number;
    signalCount: number;
    resolutionStatus: string;
    sampleSourceFilePath: string | null;
    sampleStartLine: number | null;
    isMissingTarget: boolean;
    inCycle: boolean;
    isCrossModule: boolean;
}

export interface FilteredGraphFacet {
    key: string;
    count: number;
}

export interface FilteredGraphResult {
    graphSnapshotId: string;
    commitSha: string;
    graphHash: string;
    totalIndexedNodes: number;
    totalIndexedFileEdges: number;
    totalIndexedSymbolReferences: number;
    totalMatchingNodes: number;
    totalMatchingFileEdges: number;
    totalMatchingSymbolReferences: number;
    totalMatchingRelationships: number;
    displayedNodes: number;
    displayedRelationships: number;
    hiddenMatchingRelationships: number;
    traversalDepth: number;
    direction: string;
    page: number;
    pageSize: number;
    isPaginated: boolean;
    nodes: FilteredGraphNode[];
    edges: FilteredGraphEdge[];
    unresolvedReferences: CodeReference[];
    sourceTypeFacets: FilteredGraphFacet[];
    targetTypeFacets: FilteredGraphFacet[];
    relationKindFacets: FilteredGraphFacet[];
    moduleFacets: FilteredGraphFacet[];
}

export interface ArchitectureStats {
    indexedFiles: number;
    moduleCount: number;
    sceneCount: number;
    scriptCount: number;
    resourceCount: number;
    assetCount: number;
    functionCount: number;
    classCount: number;
    variableCount: number;
    signalCount: number;
    symbolCount: number;
    referenceCount: number;
    resolvedReferenceCount: number;
    unresolvedReferenceCount: number;
    fileDependencyCount: number;
    cycleCount: number;
    findingCount: number;
    criticalFindingCount: number;
    warningFindingCount: number;
    infoFindingCount: number;
    resolutionCoveragePercent: number;
    analysisMode: string | null;
}

export interface AutoloadSummary {
    name: string;
    filePath: string;
    symbolId: string;
    moduleKey: string;
}

export interface ModuleHierarchyItem {
    moduleKey: string;
    label: string;
    parentModuleKey: string | null;
    detectionBasis: string;
    fileCount: number;
    sceneCount: number;
    scriptCount: number;
    resourceCount: number;
    assetCount: number;
    symbolCount: number;
    referenceCount: number;
    incomingModuleCount: number;
    outgoingModuleCount: number;
    inCycle: boolean;
    criticalFindingCount: number;
}

export interface RankedScriptRef {
    filePath: string;
    moduleKey: string;
    incomingReferenceCount: number;
    incomingFileDependencyCount: number;
    symbolCount: number;
}

export interface SharedResourceSummary {
    filePath: string;
    nodeSubtype: string;
    moduleKey: string;
    referencingFileCount: number;
    sampleReferencingModules: string[];
}

export interface CycleGroupSummary {
    groupIndex: number;
    nodeKeys: string[];
    filePaths: string[];
    modules: string[];
}

export interface ArchitectureSummary {
    commitSha: string;
    projectRootPath: string | null;
    projectName: string | null;
    mainScene: string | null;
    godotVersion: string | null;
    parserVersion: string | null;
    resolverVersion: string | null;
    ruleSetVersion: string | null;
    stats: ArchitectureStats;
    autoloads: AutoloadSummary[];
    moduleHierarchy: ModuleHierarchyItem[];
    largestModules: ModuleHierarchyItem[];
    mostReferencedScripts: RankedScriptRef[];
    majorCrossModuleDependencies: CodeModuleEdge[];
    sharedResources: SharedResourceSummary[];
    circularDependencyGroups: CycleGroupSummary[];
    importantFindings: import('@/api/intelligence.api').HealthFindingItem[];
    limitations: string[];
}

export interface MatrixModuleAxis {
    moduleKey: string;
    label: string;
    detectionBasis: string;
    fileCount: number;
    symbolCount: number;
    outgoingTotal: number;
    incomingTotal: number;
    inCycle: boolean;
}

export interface MatrixCell {
    sourceModuleKey: string;
    targetModuleKey: string;
    primaryCount: number;
    fileDependencyCount: number;
    totalSymbolReferences: number;
    methodCallCount: number;
    functionCallCount: number;
    propertyReadCount: number;
    propertyWriteCount: number;
    propertyReadWriteCount: number;
    signalCount: number;
}

export interface DependencyMatrix {
    commitSha: string;
    metric: MatrixMetric;
    metricLayer: 'file' | 'symbol';
    appliedResolutionStatuses: string[];
    totalModules: number;
    page: number;
    pageSize: number;
    totalDirectionalRelationships: number;
    modules: MatrixModuleAxis[];
    cells: MatrixCell[];
}

export interface DependencyPathEdge {
    sourceKey: string;
    targetKey: string;
    sourceLabel: string;
    targetLabel: string;
    relationshipLayer: 'file' | 'symbol';
    relationKind: string;
    resolutionStatus: string;
    sourceFilePath: string | null;
    sourceRange: CodeRange | null;
}

export interface DependencyPath {
    hops: number;
    edges: DependencyPathEdge[];
}

export interface DependencyPathResult {
    commitSha: string;
    status: 'found' | 'not_found' | 'search_incomplete';
    reason: string | null;
    sourceType: string;
    sourceId: string;
    targetType: string;
    targetId: string;
    maxDepth: number;
    visitedNodeCount: number;
    traversalBudget: number;
    paths: DependencyPath[];
    reverseStatus: string | null;
    reversePaths: DependencyPath[];
}

export interface HotspotFile {
    nodeKey: string;
    filePath: string;
    nodeSubtype: string;
    moduleKey: string;
    metricCount: number;
    inDegree: number;
    outDegree: number;
    inCycle: boolean;
}

export interface HotspotSymbol {
    symbolId: string;
    name: string;
    qualifiedName: string;
    symbolKind: string;
    filePath: string;
    moduleKey: string;
    referenceCount: number;
    readCount: number;
    writeCount: number;
    readWriteCount: number;
}

export interface HotspotModule {
    moduleKey: string;
    label: string;
    metricCount: number;
    fileCount: number;
    inCycle: boolean;
    criticalFindingCount: number;
}

export interface ArchitectureHotspots {
    commitSha: string;
    baseCommitSha: string | null;
    observationDisclaimer: string;
    highestFileFanIn: HotspotFile[];
    highestFileFanOut: HotspotFile[];
    mostReferencedFunctions: HotspotSymbol[];
    mostAccessedVariables: HotspotSymbol[];
    sharedResources: SharedResourceSummary[];
    circularDependencyModules: HotspotModule[];
    criticalFindingModules: HotspotModule[];
    frequentlyChangedFiles: HotspotFile[];
    potentiallyAffectedModules: HotspotModule[];
}

export interface AiContextExportSections {
    projectMetadata?: boolean;
    directoryTree?: boolean;
    modules?: boolean;
    sceneHierarchy?: boolean;
    fileDependencyGraph?: boolean;
    moduleDependencyGraph?: boolean;
    symbols?: boolean;
    references?: boolean;
    signals?: boolean;
    sourceEvidence?: boolean;
    healthReport?: boolean;
    findings?: boolean;
    diagnostics?: boolean;
    aiAdvisory?: boolean;
    revisionChanges?: boolean;
}

export type AiContextExportFormat = 'json' | 'xml' | 'markdown' | 'zip';
export type AiContextExportScope =
    | 'full_project'
    | 'modules'
    | 'file'
    | 'symbol'
    | 'neighborhood'
    | 'filtered_graph'
    | 'change_impact'
    | 'findings'
    | 'revision_comparison';

export interface AiContextExportRequest {
    commitSha?: string | null;
    baseCommitSha?: string | null;
    format?: AiContextExportFormat;
    scope?: AiContextExportScope;
    preset?: 'compact' | 'detailed';
    outputLocale?: string | null;
    moduleKeys?: string[] | null;
    filePaths?: string[] | null;
    symbolIds?: string[] | null;
    findingIds?: string[] | null;
    focusNodeKey?: string | null;
    direction?: 'both' | 'outgoing' | 'incoming';
    traversalDepth?: number;
    graphFilter?: FilteredGraphFilterSpec | null;
    sections?: AiContextExportSections | null;
    includeSourceExcerpts?: boolean;
    includeFullSource?: boolean;
    maxBytes?: number | null;
    maxRecords?: number | null;
}

export interface AiContextExportEstimate {
    commitSha: string;
    scope: string;
    format: string;
    estimatedRecords: number;
    estimatedFiles: number;
    estimatedBytes: number;
    estimatedTokens: number;
    isEstimate: boolean;
    recommendsZipPack: boolean;
    warnings: string[];
}

export interface AiContextExportItem {
    id: string;
    projectId: string;
    format: AiContextExportFormat;
    scope: AiContextExportScope;
    preset: string;
    status: string;
    commitSha: string | null;
    baseCommitSha: string | null;
    outputLocale: string;
    includeFullSource: boolean;
    completenessStatus: string | null;
    jobId: string | null;
    fileName: string | null;
    sizeBytes: number | null;
    sha256Checksum: string | null;
    expiresAt: string | null;
    createdAt: string;
    provenanceJson: string | null;
}

export interface AiContextExportDownload {
    exportId: string;
    format: string;
    fileName: string;
    downloadUrl: string;
    expiresAt: string;
    isExternalSignedUrl: boolean;
}

export const codeIntelligenceApi = {
    getFeature(projectId: string, params: { commitSha: string; moduleKey: string; filePage: number; focusNodeKey?: string; relationshipPage: number }) {
        return baseApi.get<ApiResponse<FeatureGraph>>(`/projects/${projectId}/code-intelligence/feature`, { params });
    },
    /** The derived architecture modules and their aggregated relationships. */
    getArchitecture(projectId: string, commitSha?: string) {
        return baseApi.get<ApiResponse<ArchitectureOverview>>(
            `/projects/${projectId}/code-intelligence/architecture`,
            { params: { commitSha: commitSha || undefined } },
        );
    },

    /** Searches the symbol table of the revision. */
    searchSymbols(
        projectId: string,
        params: {
            commitSha?: string;
            q?: string;
            kind?: string;
            moduleKey?: string;
            page?: number;
            pageSize?: number;
        },
    ) {
        return baseApi.get<ApiResponse<CodeSymbol[]>>(
            `/projects/${projectId}/code-intelligence/symbols`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** Resolves the declaration(s) of a symbol ("go to definition"). */
    getDefinition(
        projectId: string,
        params: { commitSha?: string; symbolId?: string; qualifiedName?: string },
    ) {
        return baseApi.get<ApiResponse<SymbolDefinition>>(
            `/projects/${projectId}/code-intelligence/symbols/definition`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** Finds all indexed references to a symbol within the revision. */
    getReferences(
        projectId: string,
        symbolId: string,
        params: { commitSha?: string; kind?: string; page?: number; pageSize?: number },
    ) {
        return baseApi.get<ApiResponse<SymbolReferences>>(
            `/projects/${projectId}/code-intelligence/symbols/${encodeURIComponent(symbolId)}/references`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** Loads the evidence of the relationship between two files. */
    getRelationshipEvidence(
        projectId: string,
        params: { commitSha?: string; sourceFilePath: string; targetFilePath: string; kind?: string; resolvedOnly?: boolean; page?: number },
    ) {
        return baseApi.get<ApiResponse<RelationshipEvidence>>(
            `/projects/${projectId}/code-intelligence/relationships/evidence`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /**
     * Loads the underlying file relationships of an aggregated module edge.
     *
     * A module edge is a projection of real file-level relationships. This
     * endpoint makes the projection reversible, so a module relationship can
     * always be drilled down to the file relationships it summarizes.
     */
    getModuleRelationshipEvidence(
        projectId: string,
        sourceModuleKey: string,
        targetModuleKey: string,
        params: { commitSha?: string; page?: number } = {},
    ) {
        return baseApi.get<ApiResponse<ModuleRelationshipEvidence>>(
            `/projects/${projectId}/code-intelligence/relationships/modules`,
            { params: { sourceModuleKey, targetModuleKey, ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** The bounded call hierarchy of a function. */
    getCallHierarchy(
        projectId: string,
        symbolId: string,
        params: { commitSha?: string; depth?: number },
    ) {
        return baseApi.get<ApiResponse<CallHierarchy>>(
            `/projects/${projectId}/code-intelligence/call-hierarchy`,
            { params: { symbolId, ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** The signal relationships of the revision. */
    getSignals(projectId: string, params: { commitSha?: string; signalName?: string; page?: number } = {}) {
        return baseApi.get<ApiResponse<SignalRelationship[]>>(
            `/projects/${projectId}/code-intelligence/signals`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** The usages of a variable or property. */
    getVariableUsage(projectId: string, symbolId: string, params: { commitSha?: string; page?: number } = {}) {
        return baseApi.get<ApiResponse<VariableUsage>>(
            `/projects/${projectId}/code-intelligence/variables/${encodeURIComponent(symbolId)}/usage`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** Server-side filtered dependency graph query (filtering runs strictly before pagination). */
    queryFilteredGraph(projectId: string, filter: FilteredGraphFilterSpec) {
        return baseApi.post<ApiResponse<FilteredGraphResult>>(
            `/projects/${projectId}/code-intelligence/graph/query`,
            filter,
        );
    },

    /** Deterministic revision-bound architecture summary (real totals independent of UI pagination). */
    getArchitectureSummary(projectId: string, commitSha?: string) {
        return baseApi.get<ApiResponse<ArchitectureSummary>>(
            `/projects/${projectId}/code-intelligence/summary`,
            { params: { commitSha: commitSha || undefined } },
        );
    },

    /** Module-by-module Dependency Structure Matrix (DSM) with strict per-metric separation. */
    getDependencyMatrix(
        projectId: string,
        params: {
            commitSha?: string;
            metric?: MatrixMetric;
            referenceKinds?: string[];
            resolutionStatuses?: string[];
            search?: string;
            sort?: string;
            page?: number;
            pageSize?: number;
        } = {},
    ) {
        return baseApi.get<ApiResponse<DependencyMatrix>>(
            `/projects/${projectId}/code-intelligence/matrix`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** Bounded shortest directed dependency path finder across files, modules, or symbols. */
    findDependencyPaths(
        projectId: string,
        params: {
            sourceType: 'file' | 'module' | 'symbol';
            sourceId: string;
            targetType: 'file' | 'module' | 'symbol';
            targetId: string;
            commitSha?: string;
            maxDepth?: number;
            maxPaths?: number;
            includeReverse?: boolean;
            relationKinds?: string[];
            includeSymbolRefs?: boolean;
        },
    ) {
        return baseApi.get<ApiResponse<DependencyPathResult>>(
            `/projects/${projectId}/code-intelligence/paths`,
            { params: { ...params, commitSha: params.commitSha || undefined } },
        );
    },

    /** Factual architecture hotspots derived from deterministic analysis. */
    getArchitectureHotspots(
        projectId: string,
        params: { commitSha?: string; limit?: number; baseCommitSha?: string } = {},
    ) {
        return baseApi.get<ApiResponse<ArchitectureHotspots>>(
            `/projects/${projectId}/code-intelligence/hotspots`,
            { params: { ...params, commitSha: params.commitSha || undefined, baseCommitSha: params.baseCommitSha || undefined } },
        );
    },

    /** Server-computed size & approximate token estimate for an AI Context Export. */
    estimateContextExport(projectId: string, request: AiContextExportRequest) {
        return baseApi.post<ApiResponse<AiContextExportEstimate>>(
            `/projects/${projectId}/code-intelligence/context-exports/estimate`,
            request,
        );
    },

    /** Queues a durable async AI Context Export job (returns 202 Accepted). */
    createContextExport(projectId: string, request: AiContextExportRequest, idempotencyKey?: string) {
        return baseApi.post<ApiResponse<AiContextExportItem>>(
            `/projects/${projectId}/code-intelligence/context-exports`,
            request,
            idempotencyKey ? { headers: { 'Idempotency-Key': idempotencyKey } } : undefined,
        );
    },

    /** Lists AI Context Export history for the project. */
    listContextExports(projectId: string, page = 1, pageSize = 20) {
        return baseApi.get<ApiResponse<AiContextExportItem[]>>(
            `/projects/${projectId}/code-intelligence/context-exports`,
            { params: { page, pageSize } },
        );
    },

    /** Fetches status and metadata of a single AI Context Export. */
    getContextExport(projectId: string, exportId: string) {
        return baseApi.get<ApiResponse<AiContextExportItem>>(
            `/projects/${projectId}/code-intelligence/context-exports/${exportId}`,
        );
    },

    /** Requests a short-lived authorized download URL for a completed AI Context Export. */
    requestContextExportDownload(projectId: string, exportId: string) {
        return baseApi.post<ApiResponse<AiContextExportDownload>>(
            `/projects/${projectId}/code-intelligence/context-exports/${exportId}/download`,
        );
    },
};
