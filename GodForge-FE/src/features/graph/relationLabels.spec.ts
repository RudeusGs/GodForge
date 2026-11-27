import { describe, expect, it } from 'vitest';
import { i18n, setAppLocale } from '@/i18n';
import {
    GRAPH_RELATION_KINDS,
    isKnownRelationKind,
    normalizeRelationKind,
    RELATION_LABEL_KEY_PREFIX,
    relationColorVar,
    relationIconClass,
    relationLabelKey,
    relationLabelKeyFor,
    relationLegendEntries,
} from './relationLabels';

describe('relationLabels — canonical relation coverage', () => {
    it('declares exactly the seven parser-emitted relations', () => {
        expect([...GRAPH_RELATION_KINDS]).toEqual([
            'instances',
            'attaches',
            'uses',
            'references',
            'extends',
            'preload',
            'load',
        ]);
    });

    it('maps every canonical relation onto a stable relation kind', () => {
        for (const kind of GRAPH_RELATION_KINDS) {
            expect(normalizeRelationKind(kind)).toBe(kind);
            expect(isKnownRelationKind(kind)).toBe(true);
        }
    });

    it('accepts singular aliases emitted by older parser versions', () => {
        expect(normalizeRelationKind('instance')).toBe('instances');
        expect(normalizeRelationKind('attach')).toBe('attaches');
        expect(normalizeRelationKind('use')).toBe('uses');
        expect(normalizeRelationKind('reference')).toBe('references');
        expect(normalizeRelationKind('extend')).toBe('extends');
    });

    it('is case and whitespace insensitive', () => {
        expect(normalizeRelationKind('  INSTANCES ')).toBe('instances');
        expect(normalizeRelationKind('Preload')).toBe('preload');
    });

    it('falls back to references for unknown relations instead of throwing', () => {
        expect(normalizeRelationKind('totally-unknown')).toBe('references');
        expect(normalizeRelationKind(undefined)).toBe('references');
        expect(normalizeRelationKind(null)).toBe('references');
        expect(isKnownRelationKind('totally-unknown')).toBe(false);
    });
});

describe('relationLabels — i18n key mapping', () => {
    it('builds a stable i18n key per relation kind', () => {
        expect(relationLabelKey('instances')).toBe(`${RELATION_LABEL_KEY_PREFIX}.instances`);
        expect(relationLabelKey('load')).toBe(`${RELATION_LABEL_KEY_PREFIX}.load`);
    });

    it('resolves an i18n key for a raw relation string', () => {
        expect(relationLabelKeyFor('preload')).toBe(`${RELATION_LABEL_KEY_PREFIX}.preload`);
        expect(relationLabelKeyFor('unknown')).toBe(`${RELATION_LABEL_KEY_PREFIX}.references`);
    });

    it('exposes a non-empty localized label for every relation in both locales', () => {
        const enLabels: Record<string, string> = {};
        const viLabels: Record<string, string> = {};

        setAppLocale('en-US');
        for (const kind of GRAPH_RELATION_KINDS) {
            const key = relationLabelKey(kind);
            enLabels[kind] = i18n.global.t(key);
        }

        setAppLocale('vi-VN');
        for (const kind of GRAPH_RELATION_KINDS) {
            const key = relationLabelKey(kind);
            viLabels[kind] = i18n.global.t(key);
        }

        setAppLocale('en-US');

        for (const kind of GRAPH_RELATION_KINDS) {
            const key = relationLabelKey(kind);
            expect(enLabels[kind], `missing EN label for ${kind}`).toBeTruthy();
            expect(viLabels[kind], `missing VI label for ${kind}`).toBeTruthy();
            expect(enLabels[kind]).not.toBe(key);
            expect(viLabels[kind]).not.toBe(key);
            expect(enLabels[kind], `EN and VI labels identical for ${kind}`).not.toBe(viLabels[kind]);
        }
    });

    it('produces seven legend entries in canonical order', () => {
        const entries = relationLegendEntries();
        expect(entries).toHaveLength(7);
        expect(entries.map(e => e.kind)).toEqual([...GRAPH_RELATION_KINDS]);
        for (const entry of entries) {
            expect(entry.colorVar).toMatch(/^var\(--gf-/);
            expect(entry.iconClass).toMatch(/^bi-/);
        }
    });

    it('assigns a distinct colour and icon to each relation kind', () => {
        const colors = new Set(GRAPH_RELATION_KINDS.map(relationColorVar));
        expect(colors.size).toBe(GRAPH_RELATION_KINDS.length);

        const icons = new Set(GRAPH_RELATION_KINDS.map(relationIconClass));
        expect(icons.size).toBe(GRAPH_RELATION_KINDS.length);
    });
});
