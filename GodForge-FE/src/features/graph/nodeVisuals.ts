import type { GraphNodeItem, HealthFindingItem } from '@/api/intelligence.api';
import { normalizeRepoPath } from '@/utils/codeTokenizer';
import type {
    GraphNodeDetail,
    GraphNodeHealth,
    GraphNodeKind,
    HealthSeverity,
    NodeDetailLevel,
    ZoomTier,
} from './graphTypes';

/**
 * Deterministic semantic classification of a dependency-graph node.
 *
 * Order matters: `.gdshader` is checked before `.tres`/`.res` and before the
 * generic resource branch so that shader files are never misclassified as
 * generic resources. `.res` is treated as a binary resource (Godot compiled
 * resource) and therefore classified as `resource`, not `asset`.
 */
export function classifyGraphNodeKind(node: Pick<GraphNodeItem, 'isMissing' | 'filePath' | 'nodeKey' | 'nodeType'>): GraphNodeKind {
    if (node.isMissing) return 'missing';
    const path = (node.filePath || node.nodeKey || '').toLowerCase();
    const type = (node.nodeType || '').toLowerCase();
    if (path.endsWith('.tscn') || path.endsWith('.scn') || type === 'scene') return 'scene';
    if (path.endsWith('.gd') || path.endsWith('.cs') || type === 'script') return 'script';
    if (path.endsWith('.gdshader') || path.endsWith('.shader') || type === 'shader') return 'shader';
    if (path.endsWith('.tres') || path.endsWith('.res') || type === 'resource') return 'resource';
    if (/\.(png|jpg|jpeg|webp|svg|tga|bmp|exr|hdr)$/.test(path)) return 'texture';
    if (/\.(wav|ogg|mp3|flac)$/.test(path)) return 'audio';
    return 'asset';
}

export function nodeAccentColorVar(kind: GraphNodeKind): string {
    switch (kind) {
        case 'scene': return 'var(--gf-node-scene)';
        case 'script': return 'var(--gf-node-script)';
        case 'resource': return 'var(--gf-node-resource)';
        case 'shader': return 'var(--gf-node-shader)';
        case 'texture': return 'var(--gf-node-texture)';
        case 'audio': return 'var(--gf-node-audio)';
        case 'missing': return 'var(--gf-node-missing)';
        default: return 'var(--gf-text-muted)';
    }
}

export function nodeSoftBgVar(kind: GraphNodeKind): string {
    switch (kind) {
        case 'scene': return 'var(--gf-node-scene-soft)';
        case 'script': return 'var(--gf-node-script-soft)';
        case 'resource': return 'var(--gf-node-resource-soft)';
        case 'shader': return 'var(--gf-node-shader-soft)';
        case 'texture': return 'var(--gf-node-texture-soft)';
        case 'audio': return 'var(--gf-node-audio-soft)';
        case 'missing': return 'var(--gf-node-missing-soft)';
        default: return 'var(--gf-surface-secondary)';
    }
}

export function nodeIconClass(kind: GraphNodeKind): string {
    switch (kind) {
        case 'scene': return 'bi-boxes';
        case 'script': return 'bi-file-earmark-code';
        case 'resource': return 'bi-box-seam';
        case 'shader': return 'bi-stars';
        case 'texture': return 'bi-image';
        case 'audio': return 'bi-volume-up';
        case 'missing': return 'bi-exclamation-octagon';
        default: return 'bi-file-earmark';
    }
}

/**
 * Detail level rendered for a node given the current zoom tier.
 *
 * `low`     -> icon only
 * `normal`  -> icon + label + degree summary
 * `high`    -> icon + label + degree summary + file path
 */
export function nodeDetailLevel(tier: ZoomTier): NodeDetailLevel {
    switch (tier) {
        case 'low': return 'icon';
        case 'high': return 'full';
        default: return 'summary';
    }
}

/** True when the node body should render its secondary summary line. */
export function showsNodeSummary(tier: ZoomTier): boolean {
    return nodeDetailLevel(tier) !== 'icon';
}

/** True when the node body should render the file path footer. */
export function showsNodePath(tier: ZoomTier): boolean {
    return nodeDetailLevel(tier) === 'full';
}

/**
 * Maps a loaded metadata payload onto the compact summary shown on the node.
 *
 * Returns `undefined` when nothing is known yet so that the UI can render an
 * em dash instead of a fabricated `0`.
 */
export function summarizeNodeDetail(detail: GraphNodeDetail | null | undefined): string | undefined {
    if (!detail || !detail.loaded) return undefined;
    const parts: string[] = [];
    if (typeof detail.publicMethodCount === 'number') parts.push(String(detail.publicMethodCount));
    if (typeof detail.signalCount === 'number') parts.push(String(detail.signalCount));
    if (typeof detail.sceneNodeCount === 'number') parts.push(String(detail.sceneNodeCount));
    if (typeof detail.assetSizeBytes === 'number') parts.push(String(detail.assetSizeBytes));
    if (parts.length === 0) return undefined;
    return parts.join(' / ');
}

/** Normalizes a raw severity string to a known bucket. */
export function normalizeSeverity(raw: string | null | undefined): HealthSeverity {
    switch ((raw || '').toLowerCase()) {
        case 'critical':
        case 'error':
        case 'fatal':
            return 'critical';
        case 'warning':
        case 'warn':
        case 'high':
        case 'medium':
            return 'warning';
        case 'info':
        case 'information':
        case 'low':
            return 'info';
        default:
            return 'none';
    }
}

/** Returns the most severe bucket present in a finding collection. */
export function worstSeverity(findings: readonly HealthFindingItem[]): HealthSeverity {
    let worst: HealthSeverity = 'none';
    for (const f of findings) {
        const sev = normalizeSeverity(f.severity);
        if (sev === 'critical') return 'critical';
        if (sev === 'warning') worst = 'warning';
        else if (sev === 'info' && worst === 'none') worst = 'info';
    }
    return worst;
}

/** CSS variable for a health severity accent. */
export function healthSeverityColorVar(severity: HealthSeverity): string {
    switch (severity) {
        case 'critical': return 'var(--gf-danger)';
        case 'warning': return 'var(--gf-warning)';
        case 'info': return 'var(--gf-brand)';
        default: return 'var(--gf-text-muted)';
    }
}

/**
 * Groups health findings by the repository path they belong to.
 *
 * The deterministic health report scopes findings by `filePath`; nodes are
 * identified by `filePath`/`nodeKey`, so matching is done on the normalized
 * path with a suffix-tolerant comparison.
 */
export function groupHealthFindingsByPath(
    findings: readonly HealthFindingItem[],
): Map<string, HealthFindingItem[]> {
    const result = new Map<string, HealthFindingItem[]>();
    for (const finding of findings) {
        // The report scopes findings by a plain repository path while nodes are
        // identified by a `res://` key, so both sides are normalized before
        // they are compared.
        const path = normalizeRepoPath(finding.filePath);
        if (!path) continue;
        const bucket = result.get(path);
        if (bucket) bucket.push(finding);
        else result.set(path, [finding]);
    }
    return result;
}

/** Builds the per-node health aggregate for Health Mode. */
export function buildNodeHealth(
    nodeKey: string,
    findings: readonly HealthFindingItem[],
): GraphNodeHealth {
    return { nodeKey, findings: [...findings], severity: worstSeverity(findings) };
}
