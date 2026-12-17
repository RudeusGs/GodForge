import type { BoundedDependencyGraph, GraphEdgeItem, GraphNodeItem } from '@/api/intelligence.api';
import { normalizeRepoPath } from '@/utils/codeTokenizer';

const nonModule = new Set(['addons', '.godot', '.import', 'assets', 'resources', 'media', 'third_party', 'vendor']);

export function moduleForPath(raw: string, root: string | null | undefined): string {
    let path = normalizeRepoPath(raw);
    const prefix = normalizeRepoPath(root).replace(/\/$/, '');
    if (prefix && prefix !== '.' && path.toLowerCase().startsWith(prefix.toLowerCase() + '/')) path = path.slice(prefix.length + 1);
    const directories = path.split('/').filter(Boolean).slice(0, -1);
    return directories.filter(part => !nonModule.has(part.toLowerCase())).slice(0, 2).join('/') || 'root';
}

/** Project the existing bounded graph; never infer edges from file names. */
export function projectFeature(graph: BoundedDependencyGraph, moduleKey: string, root?: string | null): {
    files: GraphNodeItem[]; relationships: { edge: GraphEdgeItem; source: GraphNodeItem; target: GraphNodeItem }[];
} {
    const files = graph.nodes.filter(n => moduleForPath(n.filePath, root) === moduleKey);
    const keys = new Set(files.map(n => n.nodeKey));
    const byKey = new Map(graph.nodes.map(n => [n.nodeKey, n]));
    const relationships = graph.edges.flatMap(edge => {
        const source = byKey.get(edge.sourceNodeKey);
        const target = byKey.get(edge.targetNodeKey);
        return source && target && (keys.has(source.nodeKey) || keys.has(target.nodeKey)) ? [{ edge, source, target }] : [];
    });
    return { files, relationships };
}
