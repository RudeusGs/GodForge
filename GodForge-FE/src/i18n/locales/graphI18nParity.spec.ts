import { describe, expect, it } from 'vitest';
import { i18n, setAppLocale } from '@/i18n';
import { intelligenceEn } from '@/i18n/locales/en/intelligence';
import { intelligenceVi } from '@/i18n/locales/vi/intelligence';

function flatten(value: unknown, prefix = ''): string[] {
    if (value === null || typeof value !== 'object') return [prefix];
    const out: string[] = [];
    for (const [key, child] of Object.entries(value as Record<string, unknown>)) {
        out.push(...flatten(child, prefix ? `${prefix}.${key}` : key));
    }
    return out;
}

describe('graph i18n key parity (EN <-> VI)', () => {
    it('declares the same leaf keys in both locales', () => {
        const enKeys = flatten(intelligenceEn).sort();
        const viKeys = flatten(intelligenceVi).sort();

        expect(enKeys.length).toBeGreaterThan(0);
        expect(viKeys).toEqual(enKeys);
    });

    it('never leaves a Vietnamese value empty', () => {
        const missing: string[] = [];

        function walk(a: unknown, b: unknown, prefix = ''): void {
            if (a === null || typeof a !== 'object') {
                const text = typeof b === 'string' ? b.trim() : '';
                if (!text) missing.push(prefix);
                return;
            }
            for (const key of Object.keys(a as Record<string, unknown>)) {
                walk(
                    (a as Record<string, unknown>)[key],
                    (b as Record<string, unknown> | undefined)?.[key],
                    prefix ? `${prefix}.${key}` : key,
                );
            }
        }

        walk(intelligenceEn, intelligenceVi);
        expect(missing).toEqual([]);
    });

    it('resolves every graph key through the running i18n instance in both locales', () => {
        const keys = [
            'intelligence.graph.relations.instances',
            'intelligence.graph.relations.attaches',
            'intelligence.graph.relations.uses',
            'intelligence.graph.relations.references',
            'intelligence.graph.relations.extends',
            'intelligence.graph.relations.preload',
            'intelligence.graph.relations.load',
            'intelligence.graph.modes.architecture',
            'intelligence.graph.modes.hierarchy',
            'intelligence.graph.modes.module',
            'intelligence.graph.modes.focus',
            'intelligence.graph.modes.scene',
            'intelligence.graph.modes.health',
            'intelligence.graph.zoomTierLow',
            'intelligence.graph.zoomTierNormal',
            'intelligence.graph.zoomTierHigh',
        ];

        setAppLocale('en-US');
        const enValues = keys.map(k => i18n.global.t(k));
        setAppLocale('vi-VN');
        const viValues = keys.map(k => i18n.global.t(k));
        setAppLocale('en-US');

        for (const value of [...enValues, ...viValues]) {
            expect(value).toBeTruthy();
            expect(value).not.toContain('intelligence.graph');
        }
    });
});
