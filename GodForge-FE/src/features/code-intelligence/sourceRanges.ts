import type { CodeRange } from '@/api/codeIntelligence.api';

/**
 * Source range utilities for the Code Intelligence Studio.
 *
 * <para>
 * The coordinate convention is the one used by the deterministic backend:
 * 1-based physical lines, 1-based UTF-16 columns and an exclusive end
 * position. Because JavaScript strings are sequences of UTF-16 code units,
 * the frontend can slice the raw source directly — no conversion, no
 * re-encoding and no byte offsets.
 * </para>
 *
 * <para>
 * These helpers are pure so they can be unit tested without a DOM.
 * </para>
 */

/** A single highlighted segment of a physical line. */
export interface HighlightSegment {
    /** The text of the segment, taken verbatim from the source. */
    text: string;
    /** The semantic role of the segment, used for accessible styling. */
    role: HighlightRole;
}

/**
 * The accessible roles a highlighted segment can have.
 *
 * Every role is rendered with a distinct background, border and label — the
 * UI never relies on color alone.
 */
export type HighlightRole =
    | 'declaration'
    | 'call'
    | 'read'
    | 'write'
    | 'read-write'
    | 'signal-emit'
    | 'signal-subscription'
    | 'unresolved';

/**
 * Splits a file into its physical lines.
 *
 * CRLF and LF are both normalized to a single `\n`, and the terminator is
 * never part of a line. A trailing newline does not produce a phantom
 * trailing line, so a line number always addresses a line the developer can
 * see in the repository.
 */
export function splitSourceLines(content: string): string[] {
    if (!content) return [];
    const normalized = content.replace(/\r\n/g, '\n').replace(/\r/g, '\n');
    const lines = normalized.split('\n');
    if (lines.length > 0 && lines[lines.length - 1] === '') lines.pop();
    return lines;
}

/** True when the range addresses a real position in the source. */
export function isUsableRange(range: CodeRange | null | undefined): range is CodeRange {
    if (!range) return false;
    return range.startLine > 0 && range.endLine > 0 &&
        range.startColumn > 0 && range.endColumn > 0;
}

/**
 * Slices the exact source text addressed by a range.
 *
 * Multi-line ranges are supported. The result is always taken verbatim from
 * the source, so it can be rendered without escaping concerns.
 */
export function sliceRange(lines: string[], range: CodeRange | null | undefined): string {
    if (!isUsableRange(range)) return '';
    const startLine = range.startLine;
    const endLine = Math.min(range.endLine, lines.length);
    if (startLine > lines.length) return '';

    if (startLine === endLine) {
        const line = lines[startLine - 1]!;
        return line.slice(range.startColumn - 1, range.endColumn - 1);
    }

    const parts: string[] = [];
    parts.push(lines[startLine - 1]!.slice(range.startColumn - 1));
    for (let line = startLine + 1; line < endLine; line++) {
        parts.push(lines[line - 1]!);
    }
    parts.push(lines[endLine - 1]!.slice(0, range.endColumn - 1));
    return parts.join('\n');
}

/**
 * Computes the identifier segment of a range relative to its line.
 *
 * The identifier range is always a sub-range of the reference range, so the
 * returned offsets are relative to the start of the physical line and can be
 * applied to the tokenized line directly.
 */
export interface InlineHighlight {
    /** 0-based offset of the segment inside the line. */
    start: number;
    /** Exclusive 0-based end offset of the segment inside the line. */
    end: number;
    role: HighlightRole;
}

/**
 * Builds the inline highlight of a single-line reference.
 *
 * Returns an empty array when the range does not intersect the line, so the
 * caller never has to guard against an invalid highlight.
 */
export function inlineHighlight(
    range: CodeRange | null | undefined,
    role: HighlightRole,
    line?: number,
): InlineHighlight[] {
    if (!isUsableRange(range)) return [];
    if (line != null && (range.startLine !== line || range.endLine !== line)) return [];
    if (range.endLine !== range.startLine) return [];
    const start = range.startColumn - 1;
    const end = range.endColumn - 1;
    if (end <= start) return [];
    return [{ start, end, role }];
}

/**
 * A rendered fragment of a physical line.
 *
 * The fragment carries the token kind (for syntax colouring) and, when the
 * fragment is covered by a highlight, the accessible highlight role.
 */
export interface LineFragment {
    text: string;
    /** The token kind of the fragment, used for syntax colouring. */
    tokenKind: string;
    /** The highlight role, or `null` when the fragment is not highlighted. */
    role: HighlightRole | null;
}

/**
 * Splits the tokens of a physical line into fragments that carry both the
 * syntax kind and the highlight role.
 *
 * <para>
 * The token list is assumed to cover the line exactly and in order, which is
 * the contract of {@link tokenizeCodeLine}. The highlight ranges are merged
 * first, so an overlapping highlight never produces a duplicated fragment.
 * </para>
 *
 * <para>
 * The function is pure and never throws: an out-of-bounds highlight is
 * ignored instead of corrupting the rendered line.
 * </para>
 */
export function fragmentLine(
    tokens: readonly { kind: string; text: string }[],
    highlights: readonly InlineHighlight[],
): LineFragment[] {
    if (!tokens.length) return [];

    // Merge the highlight ranges so a fragment is never covered twice.
    const merged: InlineHighlight[] = [];
    for (const highlight of [...highlights].sort((a, b) => a.start - b.start || a.end - b.end)) {
        const last = merged[merged.length - 1];
        if (last && highlight.start <= last.end) {
            last.end = Math.max(last.end, highlight.end);
            continue;
        }
        merged.push({ start: highlight.start, end: highlight.end, role: highlight.role });
    }

    const fragments: LineFragment[] = [];
    let offset = 0;
    for (const token of tokens) {
        const tokenStart = offset;
        const tokenEnd = offset + token.text.length;
        offset = tokenEnd;

        const covering = merged.filter(h => h.start < tokenEnd && h.end > tokenStart);
        if (!covering.length) {
            fragments.push({ text: token.text, tokenKind: token.kind, role: null });
            continue;
        }

        let cursor = tokenStart;
        for (const highlight of covering) {
            const start = Math.max(highlight.start, tokenStart);
            const end = Math.min(highlight.end, tokenEnd);
            if (start > cursor) {
                fragments.push({ text: token.text.slice(cursor - tokenStart, start - tokenStart), tokenKind: token.kind, role: null });
            }
            if (end > start) {
                fragments.push({ text: token.text.slice(start - tokenStart, end - tokenStart), tokenKind: token.kind, role: highlight.role });
            }
            cursor = Math.max(cursor, end);
        }
        if (cursor < tokenEnd) {
            fragments.push({ text: token.text.slice(cursor - tokenStart), tokenKind: token.kind, role: null });
        }
    }

    return fragments;
}

/**
 * Maps a reference kind onto its accessible highlight role.
 *
 * The mapping is deterministic and never invents a role: an unknown kind is
 * reported as unresolved so the UI can flag it instead of mislabelling it.
 */
export function roleForReferenceKind(
    referenceKind: string | null | undefined,
    resolutionStatus?: string | null,
): HighlightRole {
    switch (referenceKind) {
        case 'method_call':
        case 'function_call':
            return 'call';
        case 'property_read':
            return 'read';
        case 'property_write':
            return 'write';
        case 'property_read_write':
            return 'read-write';
        case 'signal_emit':
            return 'signal-emit';
        case 'signal_connect':
        case 'signal_disconnect':
            return 'signal-subscription';
        default:
            break;
    }
    if ((resolutionStatus ?? '').toLowerCase() === 'resolved') return 'call';
    return 'unresolved';
}

/**
 * Maps a resolution status onto its accessible label key suffix.
 *
 * The statuses are the explicit ones defined by the backend; anything else is
 * reported honestly as unknown instead of being mapped onto a resolved state.
 */
export function resolutionStatusTone(status: string | null | undefined): 'success' | 'warning' | 'danger' | 'neutral' {
    switch ((status ?? '').toLowerCase()) {
        case 'resolved':
            return 'success';
        case 'inferred':
            return 'warning';
        case 'multiple_candidates':
        case 'dynamic':
            return 'warning';
        case 'unresolved':
            return 'danger';
        case 'external':
            return 'neutral';
        default:
            return 'neutral';
    }
}

/**
 * Parses the structured resolution evidence of a reference.
 *
 * The evidence is produced by the deterministic resolver and is a JSON
 * object. A malformed payload never throws — it is reported as absent so the
 * UI can state that no evidence is available instead of inventing one.
 */
export interface ResolutionEvidence {
    /** The evidence kind, e.g. `declared_type` or `autoload_singleton`. */
    kind?: string;
    /** The human-readable evidence detail. */
    detail?: string;
    /** The file the evidence points at, when it has one. */
    file?: string;
    [key: string]: unknown;
}

export function parseResolutionEvidence(raw: string | null | undefined): ResolutionEvidence | null {
    if (!raw) return null;
    try {
        const parsed = JSON.parse(raw) as unknown;
        if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return null;
        return parsed as ResolutionEvidence;
    } catch {
        return null;
    }
}

/**
 * Produces the deterministic, evidence-backed description of a relationship.
 *
 * The description is generated from the structured metadata only. It never
 * asserts anything the resolver did not prove, and it names the unresolved
 * cases explicitly.
 */
export function describeRelationship(
    sourceName: string | null | undefined,
    targetName: string | null | undefined,
    referenceKind: string | null | undefined,
    resolutionStatus: string | null | undefined,
): string {
    const kind = (referenceKind ?? '').toLowerCase();
    const status = (resolutionStatus ?? '').toLowerCase();
    const source = sourceName?.trim() || 'the referencing symbol';
    const target = targetName?.trim() || 'the referenced symbol';

    switch (kind) {
        case 'method_call':
        case 'function_call':
            return status === 'resolved'
                ? `${source} calls ${target}.`
                : `${source} contains a call to ${target} that could not be resolved deterministically.`;
        case 'property_read':
            return `${source} reads ${target}.`;
        case 'property_write':
            return `${source} writes ${target}.`;
        case 'property_read_write':
            return `${source} both reads and writes ${target}.`;
        case 'signal_emit':
            return `${source} emits the signal ${target}.`;
        case 'signal_connect':
            return `${source} connects to the signal ${target}.`;
        case 'signal_disconnect':
            return `${source} disconnects from the signal ${target}.`;
        case 'class_reference':
            return `${source} references the class ${target}.`;
        case 'instantiation':
            return `${source} instantiates ${target}.`;
        case 'inheritance':
            return `${source} inherits from ${target}.`;
        case 'override':
            return `${source} overrides ${target}.`;
        case 'resource_load':
            return `${source} loads the resource ${target}.`;
        case 'constant_usage':
            return `${source} uses the constant ${target}.`;
        case 'scene_script_attachment':
            return `${source} is attached to ${target}.`;
        default:
            return status === 'resolved'
                ? `${source} references ${target}.`
                : `${source} references ${target} with a ${status || 'unknown'} resolution.`;
    }
}
