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
};
