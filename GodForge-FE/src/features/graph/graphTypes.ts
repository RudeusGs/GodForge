/**
 * Shared type contracts for the Dependency Canvas visual architecture explorer.
 *
 * These types are intentionally dependency-free (no Vue, no API client) so that
 * they can be unit tested in isolation and reused by layout, visual and
 * component layers without creating import cycles.
 */

import type { GraphNodeItem, HealthFindingItem } from '@/api/intelligence.api';
import type { FilteredGraphEdge } from '@/api/codeIntelligence.api';

/** Semantic classification of a graph node (mirrors `SemanticNodeKind` in graphLayout). */
export type GraphNodeKind =
    | 'scene'
    | 'script'
    | 'resource'
    | 'shader'
    | 'texture'
    | 'audio'
    | 'asset'
    | 'missing';

/** Visual exploration modes offered by the Dependency Canvas. */
export type GraphMode = 'architecture' | 'module' | 'focus' | 'scene' | 'health';

/** Controls how visual game assets are rendered on canvas nodes. */
export type AssetVisualMode = 'icons' | 'hover' | 'thumbnails';

/** Zoom detail tiers used to switch node rendering density. */
export type ZoomTier = 'low' | 'normal' | 'high';

/** The seven semantic relation kinds emitted by the deterministic parser. */
export type GraphRelationKind =
    | 'instances'
    | 'attaches'
    | 'uses'
    | 'references'
    | 'extends'
    | 'preload'
    | 'load';

/** Severity buckets used by Health Mode colouring. */
export type HealthSeverity = 'critical' | 'warning' | 'info' | 'none';

/** Detail tier rendered for a node at a given zoom tier. */
export type NodeDetailLevel = 'icon' | 'summary' | 'full';

/**
 * Metadata attached to a node, loaded lazily through authorized APIs.
 *
 * Every field is optional because the backing endpoints are paginated and
 * bounded — an absent value means "not available", never "zero".
 */
export interface GraphNodeDetail {
    nodeKey: string;
    /** Scene-only: number of scene nodes (undefined when not loaded). */
    sceneNodeCount?: number;
    /** Scene-only: number of signal connections (undefined when not loaded). */
    sceneConnectionCount?: number;
    /** Script-only: number of public methods (undefined when not loaded). */
    publicMethodCount?: number;
    /** Script-only: number of signals (undefined when not loaded). */
    signalCount?: number;
    /** Script-only: number of exported properties (undefined when not loaded). */
    exportedPropertyCount?: number;
    /** Script-only: base class this script extends (undefined when not loaded). */
    extendsType?: string;
    /** Script-only: script line count (undefined when not loaded). */
    lineCount?: number;
    /** Asset-only: file size in bytes (undefined when not loaded). */
    assetSizeBytes?: number;
    /** Asset-only: catalogued asset type (undefined when not loaded). */
    assetType?: string;
    /** True when the metadata payload was actually resolved from the API. */
    loaded: boolean;
}

/** Health findings scoped to a single node (Health Mode). */
export interface GraphNodeHealth {
    nodeKey: string;
    findings: HealthFindingItem[];
    /** Highest severity present for this node. */
    severity: HealthSeverity;
}

/** Module assignment derived from a node's repository path. */
export interface ModuleAssignment {
    /** Stable, lexicographically sortable module key (e.g. `scripts/player`). */
    moduleKey: string;
    /** Human-readable module label (last path segment). */
    moduleLabel: string;
    /** Full module path segments. */
    segments: string[];
}

/** One relationship bucket inside an aggregated directional edge. */
export interface AggregatedRelationEntry {
    relation: string;
    relationKind: GraphRelationKind;
    layer: 'file' | 'symbol';
    count: number;
    resolutionStatus?: string;
}

/** Data payload carried by a rendered flow node. */
export interface GraphFlowNodeData {
    node: GraphNodeItem;
    selected: boolean;
    dimmed: boolean;
    impacted: boolean;
    /** Current zoom tier — replaces the previous per-node numeric zoom. */
    zoomTier: ZoomTier;
    /** Whether node labels should be visible on the canvas. */
    showLabel?: boolean;
    /** Optional role indicator in Focus / Module modes. */
    roleBadge?: 'center' | 'incoming' | 'outgoing' | 'external' | null;
    /** Optional module assignment (Module Mode). */
    module?: ModuleAssignment;
    /** Optional aggregated health state (Health Mode). */
    health?: GraphNodeHealth;
    /** Optional media preview context for asset nodes. */
    projectId?: string;
    commitSha?: string;
    assetVisualMode?: AssetVisualMode;
}

/** Data payload carried by a rendered module summary / collapsed module card. */
export interface GraphModuleNodeData {
    moduleKey: string;
    moduleLabel: string;
    nodeCount: number;
    sceneCount: number;
    scriptCount: number;
    assetCount: number;
    inModuleCount: number;
    outModuleCount: number;
    collapsed: boolean;
    selected: boolean;
    dimmed: boolean;
    inCycle: boolean;
    findingCount: number;
    worstSeverity: HealthSeverity;
    zoomTier: ZoomTier;
    /** When true, represents an external module flanking the focused module. */
    isExternal?: boolean;
    /** Direction relative to the focused module when external. */
    externalDirection?: 'incoming' | 'outgoing' | 'both' | null;
    /** Number of relationships linking this external module to the active module. */
    linkCount?: number;
    /** Whether node labels are enabled. */
    showLabel?: boolean;
}

/** Data payload carried by a rendered flow edge. */
export interface GraphFlowEdgeData {
    relation: string;
    relationKind: GraphRelationKind;
    /** True when the edge target resource is missing from the revision. */
    missing: boolean;
    /** True when both endpoints participate in a dependency cycle. */
    cycle: boolean;
    /** True when the edge touches the currently selected node or is selected itself. */
    connected: boolean;
    /** True when the edge itself is selected. */
    selected?: boolean;
    /** True when the edge is dimmed by the active focus/selection/impact filter. */
    dimmed: boolean;
    /** Exact total number of relationships aggregated in this directional edge. */
    totalCount?: number;
    /** Breakdown of distinct relationship types in this directional edge. */
    relations?: AggregatedRelationEntry[];
    /** True when a reverse directional edge (target -> source) also exists. */
    isBidirectional?: boolean;
    /** Perpendicular bezier offset (px) to separate bidirectional or parallel curves. */
    curveOffset?: number;
    /** Whether edge label is globally toggled on. */
    showLabel?: boolean;
    /** Current zoom tier for semantic label suppression at low zoom. */
    zoomTier?: ZoomTier;
    /** True when this edge connects two module nodes (or module <-> file). */
    isModuleEdge?: boolean;
    sourceModuleKey?: string;
    targetModuleKey?: string;
    sourceNodeKey?: string;
    targetNodeKey?: string;
    resolutionStatus?: string;
    /** Optional rich server metadata from FilteredGraphEdge. */
    filteredEdges?: FilteredGraphEdge[];
}

/** Selection payload when the user selects a canvas relationship edge. */
export interface SelectedGraphRelationship {
    edgeId: string;
    sourceKey: string;
    targetKey: string;
    sourceLabel: string;
    targetLabel: string;
    sourceFilePath: string | null;
    targetFilePath: string | null;
    isModuleEdge: boolean;
    sourceModuleKey?: string;
    targetModuleKey?: string;
    totalCount: number;
    relations: AggregatedRelationEntry[];
    resolutionStatus: string;
    missing: boolean;
    cycle: boolean;
    filteredEdges: FilteredGraphEdge[];
}

/** Viewport rectangle in flow coordinates used for culling. */
export interface ViewportBounds {
    x: number;
    y: number;
    width: number;
    height: number;
}
