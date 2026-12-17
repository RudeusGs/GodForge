import dagre from '@dagrejs/dagre';
import type { ArchitectureEdge, ArchitectureNode } from './architectureProjection';

/**
 * The layout of the architecture graph.
 *
 * <para>
 * The architecture view uses a hierarchical layered layout, so the modules
 * are ordered by their real dependency direction instead of being scattered
 * radially. The layout is derived from the persisted module edges, so the
 * position of a module reflects the actual architecture.
 * </para>
 *
 * <para>
 * The layout is deterministic: the same module set and edge set always
 * produce the same positions, so the canvas does not jump between reloads.
 * </para>
 */

/** The width of an architecture node. */
export const ARCH_NODE_WIDTH = 236;

/** The height of an architecture node. */
export const ARCH_NODE_HEIGHT = 132;

/** A position of an architecture node in flow coordinates. */
export interface ArchitecturePosition {
    x: number;
    y: number;
}

/** The supported architecture layout directions. */
export type ArchitectureLayoutMode = 'LR' | 'TB';

/**
 * Computes the hierarchical layout of the architecture graph.
 *
 * <para>
 * The implementation is cycle-safe. Godot projects legitimately contain
 * dependency cycles, so the layout never relies on a topological order: the
 * dagre layered ranker handles cycles itself and every module keeps a
 * position.
 * </para>
 */
export function computeArchitectureLayout(
    nodes: readonly ArchitectureNode[],
    edges: readonly ArchitectureEdge[],
    mode: ArchitectureLayoutMode = 'LR',
    savedPositions?: Record<string, ArchitecturePosition>,
): Map<string, ArchitecturePosition> {
    const result = new Map<string, ArchitecturePosition>();
    if (!nodes.length) return result;

    const graph = new dagre.graphlib.Graph({ multigraph: false, compound: false });
    graph.setDefaultEdgeLabel(() => ({}));
    graph.setGraph({
        rankdir: mode,
        ranker: 'network-simplex',
        nodesep: 64,
        ranksep: 150,
        edgesep: 24,
        marginx: 40,
        marginy: 40,
    });

    const nodeKeys = new Set<string>();
    for (const node of nodes) {
        nodeKeys.add(node.id);
        graph.setNode(node.id, { width: ARCH_NODE_WIDTH, height: ARCH_NODE_HEIGHT });
    }

    // Deduplicate the edges: several reference kinds can connect the same
    // pair of modules, but the layout must only contain one edge per pair.
    const seen = new Set<string>();
    for (const edge of edges) {
        if (!nodeKeys.has(edge.source) || !nodeKeys.has(edge.target)) continue;
        if (edge.source === edge.target) continue;
        const pair = `${edge.source}->${edge.target}`;
        if (seen.has(pair)) continue;
        seen.add(pair);
        graph.setEdge(edge.source, edge.target);
    }

    dagre.layout(graph);

    for (const node of nodes) {
        const saved = savedPositions?.[node.id];
        if (saved) {
            result.set(node.id, saved);
            continue;
        }
        const placed = graph.node(node.id);
        if (placed && Number.isFinite(placed.x) && Number.isFinite(placed.y)) {
            result.set(node.id, {
                x: Math.round(placed.x - ARCH_NODE_WIDTH / 2),
                y: Math.round(placed.y - ARCH_NODE_HEIGHT / 2),
            });
        } else {
            result.set(node.id, { x: 0, y: 0 });
        }
    }

    return result;
}

/**
 * Detects the modules that participate in a dependency cycle.
 *
 * <para>
 * The detection runs on the module graph, so a cycle in the aggregated graph
 * does not necessarily prove a cycle in the original file graph. The UI
 * labels it as a module-level cycle for exactly that reason.
 * </para>
 */
export function findModuleCycles(edges: readonly ArchitectureEdge[]): Set<string> {
    const adjacency = new Map<string, string[]>();
    for (const edge of edges) {
        const bucket = adjacency.get(edge.source);
        if (bucket) bucket.push(edge.target);
        else adjacency.set(edge.source, [edge.target]);
    }

    const state = new Map<string, number>();
    const inCycle = new Set<string>();
    const stack: string[] = [];

    const visit = (node: string): void => {
        state.set(node, 1);
        stack.push(node);
        for (const next of adjacency.get(node) ?? []) {
            const nextState = state.get(next) ?? 0;
            if (nextState === 0) {
                visit(next);
            } else if (nextState === 1) {
                const start = stack.indexOf(next);
                if (start >= 0) {
                    for (const member of stack.slice(start)) inCycle.add(member);
                }
            }
        }
        stack.pop();
        state.set(node, 2);
    };

    for (const node of adjacency.keys()) {
        if ((state.get(node) ?? 0) === 0) visit(node);
    }

    return inCycle;
}
