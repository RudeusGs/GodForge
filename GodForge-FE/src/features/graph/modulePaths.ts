import type { GraphNodeItem } from '@/api/intelligence.api';
import type { ModuleAssignment } from './graphTypes';

/**
 * Maximum number of path segments used to derive a module key.
 *
 * Deeply nested folders are truncated to keep module grouping readable and
 * bounded. The truncation is deterministic and applied to the *tail* of the
 * path so the deepest (most specific) folders always remain visible.
 */
export const MAX_MODULE_DEPTH = 2;

/** Prefix used when a node has no usable path at all. */
export const ROOT_MODULE_KEY = '(root)';

/**
 * Normalizes a repository path into path segments.
 *
 * Handles `res://` prefixes, backslashes, leading/trailing separators and
 * duplicate separators. Returns an empty array for unusable input.
 */
export function toPathSegments(rawPath: string | null | undefined): string[] {
    if (!rawPath) return [];
    let path = rawPath.trim().replace(/\\/g, '/');
    if (path.toLowerCase().startsWith('res://')) path = path.slice('res://'.length);
    path = path.replace(/^\/+/, '');
    return path
        .split('/')
        .map(segment => segment.trim())
        .filter(segment => segment.length > 0 && segment !== '.');
}

/**
 * Derives the module assignment for a node from its repository path.
 *
 * The module key is the directory portion of the path (truncated to
 * `MAX_MODULE_DEPTH` segments from the tail), so `res://src/scripts/player.gd`
 * maps to the `scripts` module and `res://src/systems/movement/gd` maps to
 * `systems/movement`.
 *
 * Deterministic: the same path always yields the same assignment.
 */
export function deriveModuleAssignment(rawPath: string | null | undefined): ModuleAssignment {
    const segments = toPathSegments(rawPath);
    if (segments.length === 0) {
        return { moduleKey: ROOT_MODULE_KEY, moduleLabel: ROOT_MODULE_KEY, segments: [] };
    }

    // The last segment is the file name for file-backed nodes. When the path
    // has no directory part at all, the file itself forms the module.
    const dirSegments = segments.length > 1 ? segments.slice(0, -1) : segments;
    const truncated = dirSegments.length > MAX_MODULE_DEPTH
        ? dirSegments.slice(dirSegments.length - MAX_MODULE_DEPTH)
        : dirSegments;

    if (truncated.length === 0) {
        return { moduleKey: ROOT_MODULE_KEY, moduleLabel: ROOT_MODULE_KEY, segments: [] };
    }

    return {
        moduleKey: truncated.join('/'),
        moduleLabel: truncated[truncated.length - 1]!,
        segments: truncated,
    };
}

/**
 * Derives module assignments for a batch of nodes.
 *
 * Returns a map keyed by node key. Ordering of the returned map is insertion
 * ordered (node input order), but callers that need deterministic module
 * ordering must use {@link sortedModuleKeys}.
 */
export function deriveModuleAssignments(
    nodes: readonly Pick<GraphNodeItem, 'nodeKey' | 'filePath'>[],
): Map<string, ModuleAssignment> {
    const result = new Map<string, ModuleAssignment>();
    for (const node of nodes) {
        result.set(node.nodeKey, deriveModuleAssignment(node.filePath || node.nodeKey));
    }
    return result;
}

/**
 * Returns the module keys of a node set in lexicographic order.
 *
 * Lexicographic (not insertion) ordering guarantees a stable module layout
 * across reloads and filter changes.
 */
export function sortedModuleKeys(
    nodes: readonly Pick<GraphNodeItem, 'nodeKey' | 'filePath'>[],
): string[] {
    const keys = new Set<string>();
    for (const node of nodes) {
        keys.add(deriveModuleAssignment(node.filePath || node.nodeKey).moduleKey);
    }
    return [...keys].sort((a, b) => a.localeCompare(b));
}

/**
 * Projects a node set onto its module buckets, in lexicographic module order.
 */
export function groupNodesByModule(
    nodes: readonly Pick<GraphNodeItem, 'nodeKey' | 'filePath'>[],
): Map<string, string[]> {
    const groups = new Map<string, string[]>();
    for (const node of nodes) {
        const assignment = deriveModuleAssignment(node.filePath || node.nodeKey);
        const bucket = groups.get(assignment.moduleKey);
        if (bucket) bucket.push(node.nodeKey);
        else groups.set(assignment.moduleKey, [node.nodeKey]);
    }
    // Rebuild with lexicographic module ordering.
    const ordered = new Map<string, string[]>();
    for (const key of [...groups.keys()].sort((a, b) => a.localeCompare(b))) {
        const bucket = groups.get(key)!;
        ordered.set(key, [...bucket].sort((a, b) => a.localeCompare(b)));
    }
    return ordered;
}

/**
 * Projects a node set according to the set of collapsed modules.
 *
 * Nodes belonging to a collapsed module are removed; every other node is kept.
 * The result preserves the input node order.
 */
export function applyModuleCollapse<T extends Pick<GraphNodeItem, 'nodeKey' | 'filePath'>>(
    nodes: readonly T[],
    collapsedModules: ReadonlySet<string>,
): T[] {
    if (collapsedModules.size === 0) return [...nodes];
    return nodes.filter(node => {
        const assignment = deriveModuleAssignment(node.filePath || node.nodeKey);
        return !collapsedModules.has(assignment.moduleKey);
    });
}
