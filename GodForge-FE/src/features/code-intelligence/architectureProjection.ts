import type { CodeModule, CodeModuleEdge } from '@/api/codeIntelligence.api';

/**
 * The architecture projection of the Code Intelligence Studio.
 *
 * <para>
 * The architecture view is a <em>projection</em> of the canonical module
 * table. It never invents a module and never invents an edge: every node and
 * every edge of the rendered graph corresponds to a persisted
 * {@link CodeModule} or {@link CodeModuleEdge}.
 * </para>
 */

/** The visual kind of an architecture node. */
export type ArchitectureNodeKind = 'module';

/** A node of the architecture graph. */
export interface ArchitectureNode {
    /** Stable identity: the module key. */
    id: string;
    kind: ArchitectureNodeKind;
    label: string;
    module: CodeModule;
}

/** An edge of the architecture graph. */
export interface ArchitectureEdge {
    id: string;
    source: string;
    target: string;
    relationKind: string;
    /** The number of underlying references that establish this edge. */
    referenceCount: number;
    /** The number of underlying file-level relationships. */
    fileEdgeCount: number;
}

/** The complete, bounded architecture projection. */
export interface ArchitectureProjection {
    nodes: ArchitectureNode[];
    edges: ArchitectureEdge[];
}

/**
 * The maximum number of modules rendered at once.
 *
 * The architecture view must stay readable. When a project exceeds the
 * budget, the projection is truncated explicitly and the UI reports the
 * truncation instead of silently hiding relationships.
 */
export const MAX_ARCHITECTURE_NODES = 250;

/** The maximum number of edges rendered at once. */
export const MAX_ARCHITECTURE_EDGES = 800;

/**
 * Projects the architecture overview into renderable nodes and edges.
 *
 * <para>
 * Modules are ordered by their key so the layout is deterministic and stable
 * across reloads. Edges whose endpoints are outside the rendered node set are
 * dropped, because an edge to an invisible module would be a dangling
 * relationship the user could not inspect.
 * </para>
 */
export function projectArchitecture(
    modules: readonly CodeModule[],
    edges: readonly CodeModuleEdge[],
    maxNodes = MAX_ARCHITECTURE_NODES,
    maxEdges = MAX_ARCHITECTURE_EDGES,
): ArchitectureProjection & { isTruncated: boolean; totalModules: number } {
    const sortedModules = [...modules].sort((a, b) => a.moduleKey.localeCompare(b.moduleKey));
    const visible = sortedModules.slice(0, maxNodes);
    const visibleKeys = new Set(visible.map(m => m.moduleKey));

    const sortedEdges = [...edges].sort((a, b) =>
        a.sourceModuleKey.localeCompare(b.sourceModuleKey) ||
        a.targetModuleKey.localeCompare(b.targetModuleKey) ||
        a.relationKind.localeCompare(b.relationKind));

    const nodes: ArchitectureNode[] = visible.map(module => ({
        id: module.moduleKey,
        kind: 'module' as const,
        label: module.label,
        module,
    }));

    const projectedEdges: ArchitectureEdge[] = [];
    for (const edge of sortedEdges) {
        if (projectedEdges.length >= maxEdges) break;
        if (!visibleKeys.has(edge.sourceModuleKey) || !visibleKeys.has(edge.targetModuleKey)) continue;
        if (edge.sourceModuleKey === edge.targetModuleKey) continue;
        projectedEdges.push({
            id: `${edge.sourceModuleKey}->${edge.targetModuleKey}:${edge.relationKind}`,
            source: edge.sourceModuleKey,
            target: edge.targetModuleKey,
            relationKind: edge.relationKind,
            referenceCount: edge.referenceCount,
            fileEdgeCount: edge.fileEdgeCount,
        });
    }

    return {
        nodes,
        edges: projectedEdges,
        isTruncated: sortedModules.length > visible.length || projectedEdges.length < sortedEdges.filter(
            e => visibleKeys.has(e.sourceModuleKey) && visibleKeys.has(e.targetModuleKey)).length,
        totalModules: sortedModules.length,
    };
}

/**
 * Groups the modules of a revision into a deterministic module tree.
 *
 * The tree mirrors the module key hierarchy, so a module always appears
 * beneath its parent directory. Modules without a parent are returned as
 * roots.
 */
export interface ModuleTreeNode {
    key: string;
    label: string;
    module: CodeModule | null;
    children: ModuleTreeNode[];
    fileCount: number;
    scriptCount: number;
    sceneCount: number;
    symbolCount: number;
    referenceCount: number;
}

export function buildModuleTree(modules: readonly CodeModule[]): ModuleTreeNode[] {
    const byKey = new Map(modules.map(m => [m.moduleKey, m]));
    const nodes = new Map<string, ModuleTreeNode>();
    /** The parent key of every node that has a parent. */
    const parentOf = new Map<string, string>();

    const ensure = (key: string): ModuleTreeNode => {
        const existing = nodes.get(key);
        if (existing) return existing;
        const module = byKey.get(key) ?? null;
        const node: ModuleTreeNode = {
            key,
            label: module?.label ?? key,
            module,
            children: [],
            fileCount: module?.fileCount ?? 0,
            scriptCount: module?.scriptCount ?? 0,
            sceneCount: module?.sceneCount ?? 0,
            symbolCount: module?.symbolCount ?? 0,
            referenceCount: module?.referenceCount ?? 0,
        };
        nodes.set(key, node);
        return node;
    };

    const sorted = [...modules].sort((a, b) => a.moduleKey.localeCompare(b.moduleKey));
    for (const module of sorted) {
        const node = ensure(module.moduleKey);
        const separator = module.moduleKey.lastIndexOf('/');
        if (separator <= 0) continue;

        const parentKey = module.moduleKey.slice(0, separator);
        const parent = ensure(parentKey);
        parentOf.set(module.moduleKey, parentKey);
        if (!parent.children.includes(node)) parent.children.push(node);
    }

    // Every node that has no parent is a root. A placeholder parent — a
    // directory that is not itself a module — is a root as well, so the tree
    // never loses a subtree that the caller cannot reach.
    const roots = [...nodes.values()]
        .filter(node => !parentOf.has(node.key))
        .sort((a, b) => a.key.localeCompare(b.key));

    // Roll the counts of the descendants into their parents so the tree shows
    // the real, aggregated size of a directory.
    const rollUp = (node: ModuleTreeNode): { files: number; scripts: number; scenes: number; symbols: number; references: number } => {
        let files = node.module?.fileCount ?? 0;
        let scripts = node.module?.scriptCount ?? 0;
        let scenes = node.module?.sceneCount ?? 0;
        let symbols = node.module?.symbolCount ?? 0;
        let references = node.module?.referenceCount ?? 0;
        for (const child of node.children) {
            const totals = rollUp(child);
            files += totals.files;
            scripts += totals.scripts;
            scenes += totals.scenes;
            symbols += totals.symbols;
            references += totals.references;
        }
        node.fileCount = files;
        node.scriptCount = scripts;
        node.sceneCount = scenes;
        node.symbolCount = symbols;
        node.referenceCount = references;
        return { files, scripts, scenes, symbols, references };
    };

    for (const root of roots) rollUp(root);
    return roots;
}

/**
 * Aggregates the module edges by their target module.
 *
 * The architecture node of a module shows how many relationships leave it
 * and how many enter it. The counts come from the persisted module edges, so
 * they are real reference counts and not an estimate.
 */
export interface ModuleDegree {
    moduleKey: string;
    incoming: number;
    outgoing: number;
    incomingReferences: number;
    outgoingReferences: number;
}

export function computeModuleDegrees(edges: readonly CodeModuleEdge[]): Map<string, ModuleDegree> {
    const degrees = new Map<string, ModuleDegree>();
    const ensure = (key: string): ModuleDegree => {
        let degree = degrees.get(key);
        if (!degree) {
            degree = { moduleKey: key, incoming: 0, outgoing: 0, incomingReferences: 0, outgoingReferences: 0 };
            degrees.set(key, degree);
        }
        return degree;
    };

    for (const edge of edges) {
        const source = ensure(edge.sourceModuleKey);
        source.outgoing += 1;
        source.outgoingReferences += edge.referenceCount;
        const target = ensure(edge.targetModuleKey);
        target.incoming += 1;
        target.incomingReferences += edge.referenceCount;
    }

    return degrees;
}
