import type { GraphEdgeItem, GraphNodeItem, HealthFindingItem } from '@/api/intelligence.api';
import type { FilteredGraphEdge } from '@/api/codeIntelligence.api';
import { normalizeRepoPath } from '@/utils/codeTokenizer';
import { deriveModuleAssignment } from './modulePaths';
import { classifyGraphNodeKind, worstSeverity } from './nodeVisuals';
import { normalizeRelationKind } from './relationLabels';
import type {
    AggregatedRelationEntry,
    HealthSeverity,
} from './graphTypes';

export interface AggregatedDirectionalEdge {
    id: string;
    source: string;
    target: string;
    primaryRelation: string;
    totalCount: number;
    relations: AggregatedRelationEntry[];
    isBidirectional: boolean;
    curveOffset: number;
    missing: boolean;
    cycle: boolean;
    isModuleEdge: boolean;
    sourceModuleKey?: string;
    targetModuleKey?: string;
    resolutionStatus: string;
    filteredEdges: FilteredGraphEdge[];
}

export interface ProjectedModuleSummary {
    id: string;
    moduleKey: string;
    moduleLabel: string;
    nodeKeys: string[];
    nodeCount: number;
    sceneCount: number;
    scriptCount: number;
    assetCount: number;
    inModuleCount: number;
    outModuleCount: number;
    inCycle: boolean;
    findingCount: number;
    worstSeverity: HealthSeverity;
    isExternal?: boolean;
    externalDirection?: 'incoming' | 'outgoing' | 'both' | null;
    linkCount?: number;
}

export interface ArchitectureProjection {
    modules: ProjectedModuleSummary[];
    edges: AggregatedDirectionalEdge[];
}

export interface ModuleExplorationProjection {
    activeModuleKey: string;
    internalNodes: GraphNodeItem[];
    externalNodes: GraphNodeItem[];
    collapsedExternalModules: ProjectedModuleSummary[];
    edges: AggregatedDirectionalEdge[];
    nodeRoles: Map<string, 'center' | 'incoming' | 'outgoing' | 'external'>;
}

export interface FileFocusProjection {
    centerNode: GraphNodeItem | null;
    incomingNodes: GraphNodeItem[];
    outgoingNodes: GraphNodeItem[];
    bidirectionalNodes: GraphNodeItem[];
    edges: AggregatedDirectionalEdge[];
    nodeRoles: Map<string, 'center' | 'incoming' | 'outgoing' | 'external'>;
}

export interface SceneExplorationProjection {
    sceneNodes: GraphNodeItem[];
    scriptNodes: GraphNodeItem[];
    assetNodes: GraphNodeItem[];
    otherNodes: GraphNodeItem[];
    edges: AggregatedDirectionalEdge[];
    /** Maps a script or asset nodeKey to its primary owning scene nodeKey for cohesive placement. */
    ownerSceneByNodeKey: Map<string, string>;
}

export const MODULE_NODE_PREFIX = 'module:';

export function moduleNodeId(moduleKey: string): string {
    return `${MODULE_NODE_PREFIX}${moduleKey}`;
}

export function isModuleNodeId(id: string): boolean {
    return id.startsWith(MODULE_NODE_PREFIX);
}

export function extractModuleKey(id: string): string {
    return id.startsWith(MODULE_NODE_PREFIX) ? id.slice(MODULE_NODE_PREFIX.length) : id;
}

/**
 * Aggregates parallel edges that share the EXACT same directed `(source, target)`
 * pair while strictly preserving opposite directions (`A -> B` and `B -> A` remain
 * two separate edges with symmetric curve offsets so they never collide or merge).
 */
export function aggregateDirectionalEdges(
    edges: readonly GraphEdgeItem[],
    nodeLookup: ReadonlyMap<string, GraphNodeItem>,
    filteredEdges?: readonly FilteredGraphEdge[],
): AggregatedDirectionalEdge[] {
    const filteredByPair = new Map<string, FilteredGraphEdge[]>();
    if (filteredEdges) {
        for (const fe of filteredEdges) {
            const pairKey = `${fe.sourceNodeKey}=>${fe.targetNodeKey}`;
            const list = filteredByPair.get(pairKey);
            if (list) list.push(fe);
            else filteredByPair.set(pairKey, [fe]);
        }
    }

    const buckets = new Map<string, {
        source: string;
        target: string;
        relationMap: Map<string, AggregatedRelationEntry>;
        totalCount: number;
        missing: boolean;
        cycle: boolean;
        resolutionStatuses: Set<string>;
    }>();

    for (const edge of edges) {
        if (edge.sourceNodeKey === edge.targetNodeKey) continue;
        const pairKey = `${edge.sourceNodeKey}=>${edge.targetNodeKey}`;
        const src = nodeLookup.get(edge.sourceNodeKey);
        const tgt = nodeLookup.get(edge.targetNodeKey);
        const missing = Boolean(tgt?.isMissing);
        const cycle = Boolean(src?.inCycle && tgt?.inCycle);
        const weight = Math.max(1, Number(edge.weight) || 1);
        const relKind = normalizeRelationKind(edge.relation);
        const relKey = `file:${edge.relation || relKind}`;

        let bucket = buckets.get(pairKey);
        if (!bucket) {
            bucket = {
                source: edge.sourceNodeKey,
                target: edge.targetNodeKey,
                relationMap: new Map(),
                totalCount: 0,
                missing: false,
                cycle: false,
                resolutionStatuses: new Set(),
            };
            buckets.set(pairKey, bucket);
        }

        bucket.missing = bucket.missing || missing;
        bucket.cycle = bucket.cycle || cycle;
        bucket.totalCount += weight;
        bucket.resolutionStatuses.add(missing ? 'unresolved' : 'resolved');

        const existingRel = bucket.relationMap.get(relKey);
        if (existingRel) {
            existingRel.count += weight;
        } else {
            bucket.relationMap.set(relKey, {
                relation: edge.relation || relKind,
                relationKind: relKind,
                layer: 'file',
                count: weight,
                resolutionStatus: missing ? 'unresolved' : 'resolved',
            });
        }
    }

    // Enrich with FilteredGraphEdge symbol-level counts & resolution states when available.
    for (const [pairKey, bucket] of buckets.entries()) {
        const matchedFiltered = filteredByPair.get(pairKey);
        if (!matchedFiltered?.length) continue;

        bucket.relationMap.clear();
        bucket.resolutionStatuses.clear();
        let total = 0;
        for (const fe of matchedFiltered) {
            const count = fe.relationshipLayer === 'symbol'
                ? Math.max(1, fe.symbolReferenceCount)
                : Math.max(1, fe.fileEdgeCount);
            total += count;
            bucket.resolutionStatuses.add(fe.resolutionStatus || 'resolved');
            const rKey = `${fe.relationshipLayer}:${fe.relationKind}`;
            const prev = bucket.relationMap.get(rKey);
            if (prev) {
                prev.count += count;
            } else {
                bucket.relationMap.set(rKey, {
                    relation: fe.relationKind,
                    relationKind: normalizeRelationKind(fe.relationKind),
                    layer: fe.relationshipLayer,
                    count,
                    resolutionStatus: fe.resolutionStatus,
                });
            }
        }
        bucket.totalCount = total;
    }

    const result: AggregatedDirectionalEdge[] = [];
    const sortedKeys = [...buckets.keys()].sort((a, b) => a.localeCompare(b));

    for (const pairKey of sortedKeys) {
        const bucket = buckets.get(pairKey)!;
        const reverseKey = `${bucket.target}=>${bucket.source}`;
        const isBidirectional = buckets.has(reverseKey);
        const relations = [...bucket.relationMap.values()].sort(
            (a, b) => b.count - a.count || a.relation.localeCompare(b.relation),
        );
        const primaryRelation = relations[0]?.relation ?? 'references';
        const resStatuses = [...bucket.resolutionStatuses];
        const resolutionStatus = resStatuses.length === 1 ? resStatuses[0]! : 'mixed';

        result.push({
            id: `edge:${bucket.source}=>${bucket.target}`,
            source: bucket.source,
            target: bucket.target,
            primaryRelation,
            totalCount: bucket.totalCount,
            relations,
            isBidirectional,
            curveOffset: isBidirectional ? 28 : 0,
            missing: bucket.missing,
            cycle: bucket.cycle,
            isModuleEdge: false,
            resolutionStatus,
            filteredEdges: filteredByPair.get(pairKey) ?? [],
        });
    }

    return result;
}

/**
 * Projects a file-level dependency graph into a collapsed Project Architecture
 * module graph. Modules are ordered lexicographically, inter-module edges are
 * aggregated strictly per direction with exact relationship counts, and
 * bidirectional module cycles are preserved as two separated opposite curves.
 */
export function buildArchitectureProjection(
    nodes: readonly GraphNodeItem[],
    edges: readonly GraphEdgeItem[],
    healthFindingsByPath: ReadonlyMap<string, HealthFindingItem[]> = new Map(),
    filteredEdges?: readonly FilteredGraphEdge[],
): ArchitectureProjection {
    const nodeToModule = new Map<string, { moduleKey: string; moduleLabel: string }>();
    const moduleBuckets = new Map<string, {
        moduleKey: string;
        moduleLabel: string;
        nodes: GraphNodeItem[];
    }>();

    for (const node of nodes) {
        const assignment = deriveModuleAssignment(node.filePath || node.nodeKey);
        nodeToModule.set(node.nodeKey, {
            moduleKey: assignment.moduleKey,
            moduleLabel: assignment.moduleLabel,
        });
        let bucket = moduleBuckets.get(assignment.moduleKey);
        if (!bucket) {
            bucket = {
                moduleKey: assignment.moduleKey,
                moduleLabel: assignment.moduleLabel,
                nodes: [],
            };
            moduleBuckets.set(assignment.moduleKey, bucket);
        }
        bucket.nodes.push(node);
    }

    const filteredLookup = new Map<string, FilteredGraphEdge[]>();
    if (filteredEdges) {
        for (const fe of filteredEdges) {
            const key = `${fe.sourceNodeKey}=>${fe.targetNodeKey}`;
            const list = filteredLookup.get(key);
            if (list) list.push(fe);
            else filteredLookup.set(key, [fe]);
        }
    }

    const nodeLookup = new Map(nodes.map(n => [n.nodeKey, n]));
    const moduleEdgeBuckets = new Map<string, {
        sourceModuleKey: string;
        targetModuleKey: string;
        relationMap: Map<string, AggregatedRelationEntry>;
        totalCount: number;
        missing: boolean;
        cycle: boolean;
        filteredEdges: FilteredGraphEdge[];
    }>();

    const incomingModules = new Map<string, Set<string>>();
    const outgoingModules = new Map<string, Set<string>>();

    for (const edge of edges) {
        const srcMod = nodeToModule.get(edge.sourceNodeKey);
        const tgtMod = nodeToModule.get(edge.targetNodeKey);
        if (!srcMod || !tgtMod) continue;
        if (srcMod.moduleKey === tgtMod.moduleKey) continue;

        const pairKey = `${srcMod.moduleKey}=>${tgtMod.moduleKey}`;
        let bucket = moduleEdgeBuckets.get(pairKey);
        if (!bucket) {
            bucket = {
                sourceModuleKey: srcMod.moduleKey,
                targetModuleKey: tgtMod.moduleKey,
                relationMap: new Map(),
                totalCount: 0,
                missing: false,
                cycle: false,
                filteredEdges: [],
            };
            moduleEdgeBuckets.set(pairKey, bucket);
        }

        const srcNode = nodeLookup.get(edge.sourceNodeKey);
        const tgtNode = nodeLookup.get(edge.targetNodeKey);
        const weight = Math.max(1, Number(edge.weight) || 1);
        const relKind = normalizeRelationKind(edge.relation);
        const relKey = `file:${edge.relation || relKind}`;

        bucket.totalCount += weight;
        bucket.missing = bucket.missing || Boolean(tgtNode?.isMissing);
        bucket.cycle = bucket.cycle || Boolean(srcNode?.inCycle && tgtNode?.inCycle);

        const matchedFe = filteredLookup.get(`${edge.sourceNodeKey}=>${edge.targetNodeKey}`);
        if (matchedFe) bucket.filteredEdges.push(...matchedFe);

        const existingRel = bucket.relationMap.get(relKey);
        if (existingRel) existingRel.count += weight;
        else {
            bucket.relationMap.set(relKey, {
                relation: edge.relation || relKind,
                relationKind: relKind,
                layer: 'file',
                count: weight,
            });
        }

        if (!outgoingModules.has(srcMod.moduleKey)) outgoingModules.set(srcMod.moduleKey, new Set());
        outgoingModules.get(srcMod.moduleKey)!.add(tgtMod.moduleKey);
        if (!incomingModules.has(tgtMod.moduleKey)) incomingModules.set(tgtMod.moduleKey, new Set());
        incomingModules.get(tgtMod.moduleKey)!.add(srcMod.moduleKey);
    }

    const sortedModuleKeys = [...moduleBuckets.keys()].sort((a, b) => a.localeCompare(b));
    const modules: ProjectedModuleSummary[] = sortedModuleKeys.map(moduleKey => {
        const bucket = moduleBuckets.get(moduleKey)!;
        let sceneCount = 0;
        let scriptCount = 0;
        let assetCount = 0;
        let inCycle = false;
        const findings: HealthFindingItem[] = [];

        for (const n of bucket.nodes) {
            const kind = classifyGraphNodeKind(n);
            if (kind === 'scene') sceneCount++;
            else if (kind === 'script') scriptCount++;
            else assetCount++;
            if (n.inCycle) inCycle = true;
            const normPath = normalizeRepoPath(n.filePath || n.nodeKey);
            const nodeFindings = healthFindingsByPath.get(normPath);
            if (nodeFindings?.length) findings.push(...nodeFindings);
        }

        // Also mark cycle if bidirectional inter-module edge exists
        const outs = outgoingModules.get(moduleKey);
        if (outs) {
            for (const targetMod of outs) {
                if (outgoingModules.get(targetMod)?.has(moduleKey)) {
                    inCycle = true;
                    break;
                }
            }
        }

        return {
            id: moduleNodeId(moduleKey),
            moduleKey,
            moduleLabel: bucket.moduleLabel,
            nodeKeys: bucket.nodes.map(n => n.nodeKey).sort((a, b) => a.localeCompare(b)),
            nodeCount: bucket.nodes.length,
            sceneCount,
            scriptCount,
            assetCount,
            inModuleCount: incomingModules.get(moduleKey)?.size ?? 0,
            outModuleCount: outgoingModules.get(moduleKey)?.size ?? 0,
            inCycle,
            findingCount: findings.length,
            worstSeverity: worstSeverity(findings),
        };
    });

    const sortedEdgeKeys = [...moduleEdgeBuckets.keys()].sort((a, b) => a.localeCompare(b));
    const aggregatedEdges: AggregatedDirectionalEdge[] = sortedEdgeKeys.map(pairKey => {
        const bucket = moduleEdgeBuckets.get(pairKey)!;
        const reverseKey = `${bucket.targetModuleKey}=>${bucket.sourceModuleKey}`;
        const isBidirectional = moduleEdgeBuckets.has(reverseKey);
        const relations = [...bucket.relationMap.values()].sort(
            (a, b) => b.count - a.count || a.relation.localeCompare(b.relation),
        );

        return {
            id: `mod-edge:${bucket.sourceModuleKey}=>${bucket.targetModuleKey}`,
            source: moduleNodeId(bucket.sourceModuleKey),
            target: moduleNodeId(bucket.targetModuleKey),
            primaryRelation: relations[0]?.relation ?? 'references',
            totalCount: bucket.totalCount,
            relations,
            isBidirectional,
            curveOffset: isBidirectional ? 32 : 0,
            missing: bucket.missing,
            cycle: bucket.cycle || isBidirectional,
            isModuleEdge: true,
            sourceModuleKey: bucket.sourceModuleKey,
            targetModuleKey: bucket.targetModuleKey,
            resolutionStatus: bucket.missing ? 'unresolved' : 'resolved',
            filteredEdges: bucket.filteredEdges,
        };
    });

    return { modules, edges: aggregatedEdges };
}

/**
 * Projects Module Exploration view for a selected module:
 * - Displays all internal files belonging to `activeModuleKey`.
 * - Collapses connected external modules into compact external module nodes
 *   on the incoming (left) or outgoing (right) side.
 * - Any external module present in `expandedExternalModules` is expanded on
 *   demand into the specific external files that touch `activeModuleKey`.
 */
export function buildModuleExplorationProjection(
    nodes: readonly GraphNodeItem[],
    edges: readonly GraphEdgeItem[],
    activeModuleKey: string,
    expandedExternalModules: ReadonlySet<string> = new Set(),
    healthFindingsByPath: ReadonlyMap<string, HealthFindingItem[]> = new Map(),
    filteredEdges?: readonly FilteredGraphEdge[],
): ModuleExplorationProjection {
    const nodeLookup = new Map(nodes.map(n => [n.nodeKey, n]));
    const moduleByNode = new Map<string, { moduleKey: string; moduleLabel: string }>();
    for (const n of nodes) {
        const a = deriveModuleAssignment(n.filePath || n.nodeKey);
        moduleByNode.set(n.nodeKey, { moduleKey: a.moduleKey, moduleLabel: a.moduleLabel });
    }

    const internalNodes = nodes
        .filter(n => moduleByNode.get(n.nodeKey)?.moduleKey === activeModuleKey)
        .sort((a, b) => a.nodeKey.localeCompare(b.nodeKey));
    const internalKeySet = new Set(internalNodes.map(n => n.nodeKey));

    const nodeRoles = new Map<string, 'center' | 'incoming' | 'outgoing' | 'external'>();
    for (const n of internalNodes) nodeRoles.set(n.nodeKey, 'center');

    // Find external nodes touching the active module
    const externalModuleStats = new Map<string, {
        moduleKey: string;
        moduleLabel: string;
        touchedNodes: Set<string>;
        hasIncomingToActive: boolean;
        hasOutgoingFromActive: boolean;
        linkCount: number;
    }>();

    const expandedExternalKeySet = new Set<string>();
    const rawProjectedEdges: GraphEdgeItem[] = [];

    for (const edge of edges) {
        const srcInternal = internalKeySet.has(edge.sourceNodeKey);
        const tgtInternal = internalKeySet.has(edge.targetNodeKey);
        if (!srcInternal && !tgtInternal) continue;

        if (srcInternal && tgtInternal) {
            rawProjectedEdges.push(edge);
            continue;
        }

        const extKey = srcInternal ? edge.targetNodeKey : edge.sourceNodeKey;
        const extMod = moduleByNode.get(extKey);
        if (!extMod) continue;

        let stats = externalModuleStats.get(extMod.moduleKey);
        if (!stats) {
            stats = {
                moduleKey: extMod.moduleKey,
                moduleLabel: extMod.moduleLabel,
                touchedNodes: new Set(),
                hasIncomingToActive: false,
                hasOutgoingFromActive: false,
                linkCount: 0,
            };
            externalModuleStats.set(extMod.moduleKey, stats);
        }
        stats.touchedNodes.add(extKey);
        stats.linkCount += Math.max(1, Number(edge.weight) || 1);
        if (srcInternal) stats.hasOutgoingFromActive = true;
        else stats.hasIncomingToActive = true;

        if (expandedExternalModules.has(extMod.moduleKey)) {
            expandedExternalKeySet.add(extKey);
            rawProjectedEdges.push(edge);
        } else {
            const modId = moduleNodeId(extMod.moduleKey);
            rawProjectedEdges.push({
                sourceNodeKey: srcInternal ? edge.sourceNodeKey : modId,
                targetNodeKey: tgtInternal ? edge.targetNodeKey : modId,
                relation: edge.relation,
                weight: edge.weight,
            });
        }
    }

    const externalNodes = [...expandedExternalKeySet]
        .map(k => nodeLookup.get(k))
        .filter((n): n is GraphNodeItem => Boolean(n))
        .sort((a, b) => a.nodeKey.localeCompare(b.nodeKey));

    for (const extNode of externalNodes) {
        nodeRoles.set(extNode.nodeKey, 'external');
    }

    const collapsedExternalModules: ProjectedModuleSummary[] = [...externalModuleStats.values()]
        .filter(s => !expandedExternalModules.has(s.moduleKey))
        .sort((a, b) => a.moduleKey.localeCompare(b.moduleKey))
        .map(s => {
            const modNodes = [...s.touchedNodes]
                .map(k => nodeLookup.get(k))
                .filter((n): n is GraphNodeItem => Boolean(n));
            let sceneCount = 0;
            let scriptCount = 0;
            let assetCount = 0;
            let inCycle = false;
            const findings: HealthFindingItem[] = [];
            for (const n of modNodes) {
                const kind = classifyGraphNodeKind(n);
                if (kind === 'scene') sceneCount++;
                else if (kind === 'script') scriptCount++;
                else assetCount++;
                if (n.inCycle) inCycle = true;
                const fs = healthFindingsByPath.get(normalizeRepoPath(n.filePath || n.nodeKey));
                if (fs?.length) findings.push(...fs);
            }
            const externalDirection: 'incoming' | 'outgoing' | 'both' =
                s.hasIncomingToActive && s.hasOutgoingFromActive
                    ? 'both'
                    : s.hasIncomingToActive
                        ? 'incoming'
                        : 'outgoing';

            return {
                id: moduleNodeId(s.moduleKey),
                moduleKey: s.moduleKey,
                moduleLabel: s.moduleLabel,
                nodeKeys: [...s.touchedNodes].sort(),
                nodeCount: s.touchedNodes.size,
                sceneCount,
                scriptCount,
                assetCount,
                inModuleCount: s.hasOutgoingFromActive ? 1 : 0,
                outModuleCount: s.hasIncomingToActive ? 1 : 0,
                inCycle: inCycle || (s.hasIncomingToActive && s.hasOutgoingFromActive),
                findingCount: findings.length,
                worstSeverity: worstSeverity(findings),
                isExternal: true,
                externalDirection,
                linkCount: s.linkCount,
            };
        });

    const aggregatedEdges = aggregateDirectionalEdges(rawProjectedEdges, nodeLookup, filteredEdges).map(e => {
        const isMod = isModuleNodeId(e.source) || isModuleNodeId(e.target);
        return {
            ...e,
            isModuleEdge: isMod,
            sourceModuleKey: isModuleNodeId(e.source) ? extractModuleKey(e.source) : activeModuleKey,
            targetModuleKey: isModuleNodeId(e.target) ? extractModuleKey(e.target) : activeModuleKey,
        };
    });

    return {
        activeModuleKey,
        internalNodes,
        externalNodes,
        collapsedExternalModules,
        edges: aggregatedEdges,
        nodeRoles,
    };
}

/**
 * Projects File Focus view:
 * Selected file in the center, incoming dependencies on the left, outgoing
 * dependencies on the right, preserving distinct relationship types.
 */
export function buildFileFocusProjection(
    nodes: readonly GraphNodeItem[],
    edges: readonly GraphEdgeItem[],
    focusNodeKey: string | null,
    filteredEdges?: readonly FilteredGraphEdge[],
): FileFocusProjection {
    const nodeLookup = new Map(nodes.map(n => [n.nodeKey, n]));
    const centerNode = (focusNodeKey ? nodeLookup.get(focusNodeKey) : null) ?? nodes[0] ?? null;
    const nodeRoles = new Map<string, 'center' | 'incoming' | 'outgoing' | 'external'>();

    if (!centerNode) {
        return {
            centerNode: null,
            incomingNodes: [],
            outgoingNodes: [],
            bidirectionalNodes: [],
            edges: [],
            nodeRoles,
        };
    }

    nodeRoles.set(centerNode.nodeKey, 'center');

    const incomingKeys = new Set<string>();
    const outgoingKeys = new Set<string>();
    const directEdges: GraphEdgeItem[] = [];

    for (const edge of edges) {
        if (edge.sourceNodeKey === centerNode.nodeKey && edge.targetNodeKey !== centerNode.nodeKey) {
            if (nodeLookup.has(edge.targetNodeKey)) {
                outgoingKeys.add(edge.targetNodeKey);
                directEdges.push(edge);
            }
        } else if (edge.targetNodeKey === centerNode.nodeKey && edge.sourceNodeKey !== centerNode.nodeKey) {
            if (nodeLookup.has(edge.sourceNodeKey)) {
                incomingKeys.add(edge.sourceNodeKey);
                directEdges.push(edge);
            }
        }
    }

    const bidirectionalKeys = new Set<string>();
    for (const k of incomingKeys) {
        if (outgoingKeys.has(k)) bidirectionalKeys.add(k);
    }

    const incomingNodes = [...incomingKeys]
        .filter(k => !bidirectionalKeys.has(k))
        .map(k => nodeLookup.get(k)!)
        .sort((a, b) => a.label.localeCompare(b.label) || a.nodeKey.localeCompare(b.nodeKey));

    const outgoingNodes = [...outgoingKeys]
        .filter(k => !bidirectionalKeys.has(k))
        .map(k => nodeLookup.get(k)!)
        .sort((a, b) => a.label.localeCompare(b.label) || a.nodeKey.localeCompare(b.nodeKey));

    const bidirectionalNodes = [...bidirectionalKeys]
        .map(k => nodeLookup.get(k)!)
        .sort((a, b) => a.label.localeCompare(b.label) || a.nodeKey.localeCompare(b.nodeKey));

    for (const n of incomingNodes) nodeRoles.set(n.nodeKey, 'incoming');
    for (const n of outgoingNodes) nodeRoles.set(n.nodeKey, 'outgoing');
    for (const n of bidirectionalNodes) nodeRoles.set(n.nodeKey, 'incoming');

    const aggregatedEdges = aggregateDirectionalEdges(directEdges, nodeLookup, filteredEdges);

    return {
        centerNode,
        incomingNodes,
        outgoingNodes,
        bidirectionalNodes,
        edges: aggregatedEdges,
        nodeRoles,
    };
}

/**
 * Projects Scene Exploration view:
 * Focuses on hierarchical `.tscn` scene composition, attached `.gd`/`.cs` scripts,
 * and directly referenced assets.
 */
export function buildSceneExplorationProjection(
    nodes: readonly GraphNodeItem[],
    edges: readonly GraphEdgeItem[],
    filteredEdges?: readonly FilteredGraphEdge[],
): SceneExplorationProjection {
    const nodeLookup = new Map(nodes.map(n => [n.nodeKey, n]));
    const sceneKeySet = new Set<string>();
    const sceneNodes: GraphNodeItem[] = [];

    for (const n of nodes) {
        if (classifyGraphNodeKind(n) === 'scene') {
            sceneKeySet.add(n.nodeKey);
            sceneNodes.push(n);
        }
    }

    const ownerSceneByNodeKey = new Map<string, string>();
    const relatedScriptKeys = new Set<string>();
    const relatedAssetKeys = new Set<string>();
    const relevantEdges: GraphEdgeItem[] = [];

    // Sort edges deterministically so owner assignment is always stable
    const sortedEdges = [...edges].sort(
        (a, b) => a.sourceNodeKey.localeCompare(b.sourceNodeKey) || a.targetNodeKey.localeCompare(b.targetNodeKey),
    );

    for (const edge of sortedEdges) {
        const srcIsScene = sceneKeySet.has(edge.sourceNodeKey);
        const tgtIsScene = sceneKeySet.has(edge.targetNodeKey);
        if (!srcIsScene && !tgtIsScene) continue;

        relevantEdges.push(edge);

        if (srcIsScene && !tgtIsScene) {
            const target = nodeLookup.get(edge.targetNodeKey);
            if (!target) continue;
            const kind = classifyGraphNodeKind(target);
            if (!ownerSceneByNodeKey.has(target.nodeKey)) {
                ownerSceneByNodeKey.set(target.nodeKey, edge.sourceNodeKey);
            }
            if (kind === 'script') relatedScriptKeys.add(target.nodeKey);
            else relatedAssetKeys.add(target.nodeKey);
        }
    }

    const scriptNodes = [...relatedScriptKeys]
        .map(k => nodeLookup.get(k)!)
        .sort((a, b) => a.nodeKey.localeCompare(b.nodeKey));
    const assetNodes = [...relatedAssetKeys]
        .map(k => nodeLookup.get(k)!)
        .sort((a, b) => a.nodeKey.localeCompare(b.nodeKey));

    // If a repo has no scenes at all, gracefully fall back to showing all nodes
    const otherNodes = sceneNodes.length === 0 ? [...nodes] : [];
    const edgesToAggregate = sceneNodes.length === 0 ? edges : relevantEdges;

    return {
        sceneNodes: sceneNodes.sort((a, b) => a.nodeKey.localeCompare(b.nodeKey)),
        scriptNodes,
        assetNodes,
        otherNodes,
        edges: aggregateDirectionalEdges(edgesToAggregate, nodeLookup, filteredEdges),
        ownerSceneByNodeKey,
    };
}
