import { describe, expect, it } from 'vitest';
import type { CodeRange } from '@/api/codeIntelligence.api';
import {
    describeRelationship,
    fragmentLine,
    inlineHighlight,
    isUsableRange,
    parseResolutionEvidence,
    resolutionStatusTone,
    roleForReferenceKind,
    sliceRange,
    splitSourceLines,
} from './sourceRanges';

function range(startLine: number, startColumn: number, endLine: number, endColumn: number): CodeRange {
    return { startLine, startColumn, endLine, endColumn };
}

describe('sourceRanges — line splitting', () => {
    it('normalizes CRLF and CR to LF', () => {
        expect(splitSourceLines('a\r\nb\rc')).toEqual(['a', 'b', 'c']);
    });

    it('does not produce a phantom trailing line', () => {
        expect(splitSourceLines('a\nb\n')).toEqual(['a', 'b']);
        expect(splitSourceLines('a\nb')).toEqual(['a', 'b']);
    });

    it('returns an empty array for empty content', () => {
        expect(splitSourceLines('')).toEqual([]);
    });

    it('preserves the exact characters of each line', () => {
        expect(splitSourceLines('  indented\tvalue  ')).toEqual(['  indented\tvalue  ']);
    });
});

describe('sourceRanges — range validation', () => {
    it('accepts a well-formed range', () => {
        expect(isUsableRange(range(1, 1, 1, 5))).toBe(true);
    });

    it('rejects missing and non-positive ranges', () => {
        expect(isUsableRange(null)).toBe(false);
        expect(isUsableRange(undefined)).toBe(false);
        expect(isUsableRange(range(0, 1, 1, 5))).toBe(false);
        expect(isUsableRange(range(1, 0, 1, 5))).toBe(false);
        expect(isUsableRange(range(1, 1, 1, 0))).toBe(false);
    });
});

describe('sourceRanges — range slicing', () => {
    const lines = splitSourceLines('func _ready():\n\tprint("hi")\n\tpass');

    it('slices a single-line range verbatim', () => {
        expect(sliceRange(lines, range(1, 6, 1, 12))).toBe('_ready');
    });

    it('slices a multi-line range verbatim', () => {
        expect(sliceRange(lines, range(1, 6, 2, 6))).toBe('_ready():\n\tprin');
    });

    it('clamps the end line to the available lines', () => {
        expect(sliceRange(lines, range(1, 1, 99, 1))).toBe('func _ready():\n\tprint("hi")\n');
    });

    it('returns an empty string for an unusable range', () => {
        expect(sliceRange(lines, null)).toBe('');
        expect(sliceRange(lines, range(0, 0, 0, 0))).toBe('');
    });

    it('returns an empty string when the start line is past the end of the file', () => {
        expect(sliceRange(lines, range(99, 1, 99, 2))).toBe('');
    });
});

describe('sourceRanges — inline highlights', () => {
    it('produces a 0-based, end-exclusive offset inside the line', () => {
        expect(inlineHighlight(range(1, 6, 1, 12), 'call')).toEqual([
            { start: 5, end: 11, role: 'call' },
        ]);
    });

    it('ignores a range that belongs to another line', () => {
        expect(inlineHighlight(range(2, 1, 2, 4), 'call', 1)).toEqual([]);
    });

    it('ignores multi-line ranges', () => {
        expect(inlineHighlight(range(1, 1, 2, 4), 'call')).toEqual([]);
    });

    it('ignores an empty range', () => {
        expect(inlineHighlight(range(1, 5, 1, 5), 'call')).toEqual([]);
    });

    it('ignores an unusable range', () => {
        expect(inlineHighlight(null, 'call')).toEqual([]);
    });
});

describe('sourceRanges — line fragmentation', () => {
    const tokens = [
        { kind: 'keyword', text: 'func' },
        { kind: 'text', text: ' ' },
        { kind: 'identifier', text: '_ready' },
        { kind: 'text', text: '()' },
    ];

    it('returns one fragment per token when nothing is highlighted', () => {
        expect(fragmentLine(tokens, [])).toEqual([
            { text: 'func', tokenKind: 'keyword', role: null },
            { text: ' ', tokenKind: 'text', role: null },
            { text: '_ready', tokenKind: 'identifier', role: null },
            { text: '()', tokenKind: 'text', role: null },
        ]);
    });

    it('splits a token into highlighted and non-highlighted fragments', () => {
        const fragments = fragmentLine(tokens, [{ start: 5, end: 11, role: 'call' }]);
        expect(fragments.map(f => f.text).join('')).toBe('func _ready()');
        const highlighted = fragments.filter(f => f.role === 'call');
        expect(highlighted).toHaveLength(1);
        expect(highlighted[0]!.text).toBe('_ready');
    });

    it('merges overlapping highlights so no fragment is covered twice', () => {
        const fragments = fragmentLine(tokens, [
            { start: 5, end: 11, role: 'call' },
            { start: 7, end: 13, role: 'read' },
        ]);
        expect(fragments.map(f => f.text).join('')).toBe('func _ready()');
        expect(fragments.filter(f => f.role !== null)).toHaveLength(2);
    });

    it('ignores an out-of-bounds highlight instead of corrupting the line', () => {
        const fragments = fragmentLine(tokens, [{ start: 100, end: 200, role: 'call' }]);
        expect(fragments.map(f => f.text).join('')).toBe('func _ready()');
        expect(fragments.every(f => f.role === null)).toBe(true);
    });

    it('returns an empty array for an empty token list', () => {
        expect(fragmentLine([], [{ start: 0, end: 1, role: 'call' }])).toEqual([]);
    });
});

describe('sourceRanges — reference kind mapping', () => {
    it('maps the call kinds onto the call role', () => {
        expect(roleForReferenceKind('method_call')).toBe('call');
        expect(roleForReferenceKind('function_call')).toBe('call');
    });

    it('maps the property kinds onto the read and write roles', () => {
        expect(roleForReferenceKind('property_read')).toBe('read');
        expect(roleForReferenceKind('property_write')).toBe('write');
        expect(roleForReferenceKind('property_read_write')).toBe('read-write');
    });

    it('maps the signal kinds onto the signal roles', () => {
        expect(roleForReferenceKind('signal_emit')).toBe('signal-emit');
        expect(roleForReferenceKind('signal_connect')).toBe('signal-subscription');
    });

    it('never invents a role for an unknown kind', () => {
        expect(roleForReferenceKind('something_new')).toBe('unresolved');
        expect(roleForReferenceKind(null)).toBe('unresolved');
    });

    it('only falls back to the call role for a resolved reference', () => {
        expect(roleForReferenceKind('class_reference', 'resolved')).toBe('call');
        expect(roleForReferenceKind('class_reference', 'unresolved')).toBe('unresolved');
    });
});

describe('sourceRanges — resolution status tone', () => {
    it('maps the resolved status onto the success tone', () => {
        expect(resolutionStatusTone('resolved')).toBe('success');
    });

    it('maps the ambiguous statuses onto the warning tone', () => {
        expect(resolutionStatusTone('inferred')).toBe('warning');
        expect(resolutionStatusTone('multiple_candidates')).toBe('warning');
        expect(resolutionStatusTone('dynamic')).toBe('warning');
    });

    it('maps the unresolved status onto the danger tone', () => {
        expect(resolutionStatusTone('unresolved')).toBe('danger');
    });

    it('falls back to the neutral tone for an unknown status', () => {
        expect(resolutionStatusTone('external')).toBe('neutral');
        expect(resolutionStatusTone(null)).toBe('neutral');
        expect(resolutionStatusTone('nonsense')).toBe('neutral');
    });
});

describe('sourceRanges — resolution evidence parsing', () => {
    it('parses a well-formed evidence object', () => {
        expect(parseResolutionEvidence('{"kind":"declared_type","detail":"Player"}')).toEqual({
            kind: 'declared_type',
            detail: 'Player',
        });
    });

    it('returns null for absent evidence', () => {
        expect(parseResolutionEvidence(null)).toBeNull();
        expect(parseResolutionEvidence('')).toBeNull();
    });

    it('returns null for a malformed payload instead of throwing', () => {
        expect(parseResolutionEvidence('{not json')).toBeNull();
    });

    it('returns null for a non-object payload', () => {
        expect(parseResolutionEvidence('[1,2]')).toBeNull();
        expect(parseResolutionEvidence('"text"')).toBeNull();
    });
});

describe('sourceRanges — relationship description', () => {
    it('describes a resolved call', () => {
        expect(describeRelationship('Player._ready', 'Enemy.take_damage', 'method_call', 'resolved'))
            .toBe('Player._ready calls Enemy.take_damage.');
    });

    it('names the unresolved case explicitly', () => {
        expect(describeRelationship('Player._ready', 'Enemy.take_damage', 'method_call', 'unresolved'))
            .toContain('could not be resolved deterministically');
    });

    it('describes the property accesses', () => {
        expect(describeRelationship('Player', 'Player.health', 'property_read', 'resolved')).toBe('Player reads Player.health.');
        expect(describeRelationship('Player', 'Player.health', 'property_write', 'resolved')).toBe('Player writes Player.health.');
        expect(describeRelationship('Player', 'Player.health', 'property_read_write', 'resolved')).toBe('Player both reads and writes Player.health.');
    });

    it('describes the signal relationships', () => {
        expect(describeRelationship('Player', 'Player.died', 'signal_emit', 'resolved')).toBe('Player emits the signal Player.died.');
        expect(describeRelationship('Player', 'Player.died', 'signal_connect', 'resolved')).toBe('Player connects to the signal Player.died.');
    });

    it('describes a class reference', () => {
        expect(describeRelationship('Player', 'Enemy', 'class_reference', 'resolved')).toBe('Player references the class Enemy.');
    });

    it('uses an honest fallback when the names are missing', () => {
        expect(describeRelationship(null, null, 'class_reference', 'resolved'))
            .toBe('the referencing symbol references the class the referenced symbol.');
    });
});
