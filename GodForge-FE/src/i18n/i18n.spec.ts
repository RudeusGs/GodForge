import { describe, expect, it } from 'vitest';
import { formatLocaleBytes, formatLocaleNumber, i18n, messages, setAppLocale, translateBackendError } from './index';

function collectKeys(obj: Record<string, unknown>, prefix = ''): string[] {
    const keys: string[] = [];
    for (const [k, v] of Object.entries(obj)) {
        const next = prefix ? `${prefix}.${k}` : k;
        if (v && typeof v === 'object' && !Array.isArray(v)) {
            keys.push(...collectKeys(v as Record<string, unknown>, next));
        } else {
            keys.push(next);
        }
    }
    return keys.sort();
}

describe('Bilingual i18n catalog parity and runtime switching (en-US / vi-VN)', () => {
    it('maintains 100% key parity between English and Vietnamese catalogs with non-empty values', () => {
        const enKeys = collectKeys(messages['en-US'] as unknown as Record<string, unknown>);
        const viKeys = collectKeys(messages['vi-VN'] as unknown as Record<string, unknown>);
        expect(viKeys).toEqual(enKeys);
        expect(enKeys.length).toBeGreaterThan(200);

        for (const locale of ['en-US', 'vi-VN'] as const) {
            setAppLocale(locale);
            for (const key of enKeys) {
                const value = i18n.global.t(key);
                expect(value).toBeTruthy();
                expect(value).not.toBe(key);
            }
        }
        setAppLocale('en-US');
    });

    it('switches locale immediately, updates document metadata, persists locally, and formats numbers/errors', () => {
        setAppLocale('vi-VN');
        expect(document.documentElement.lang).toBe('vi');
        expect(window.localStorage.getItem('godforge-locale')).toBe('vi-VN');
        expect(i18n.global.t('intelligence.graph.title')).toBe('Bản đồ phụ thuộc');
        expect(translateBackendError('SECURITY_FORBIDDEN')).toContain('quyền');
        expect(formatLocaleNumber(1234)).toBeTruthy();
        expect(formatLocaleBytes(2048)).toContain('KiB');

        setAppLocale('en-US');
        expect(document.documentElement.lang).toBe('en');
        expect(i18n.global.t('intelligence.graph.title')).toBe('Dependency Canvas');
        expect(translateBackendError('ANALYSIS_INCOMPLETE')).toContain('deterministic analysis');
    });
});
