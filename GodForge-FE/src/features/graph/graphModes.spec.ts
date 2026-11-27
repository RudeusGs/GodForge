import { describe, expect, it } from 'vitest';
import {
    DEFAULT_GRAPH_MODE,
    GRAPH_MODES,
    graphModeDescriptionKey,
    graphModeIconClass,
    graphModeLabelKey,
    modeChangeRequiresRefetch,
    modeRequiresHealthData,
    modeRequiresRootedGraph,
    modeUsesModuleGrouping,
    normalizeGraphMode,
} from './graphModes';
import { i18n, setAppLocale } from '@/i18n';

describe('graphModes — mode definitions', () => {
    it('declares the four visualization modes in a stable order', () => {
        expect([...GRAPH_MODES]).toEqual(['hierarchy', 'module', 'focus', 'health']);
        expect(DEFAULT_GRAPH_MODE).toBe('hierarchy');
    });

    it('maps each mode to its data requirements', () => {
        expect(modeRequiresRootedGraph('focus')).toBe(true);
        expect(modeRequiresRootedGraph('hierarchy')).toBe(false);
        expect(modeRequiresRootedGraph('module')).toBe(false);
        expect(modeRequiresRootedGraph('health')).toBe(false);

        expect(modeRequiresHealthData('health')).toBe(true);
        expect(modeRequiresHealthData('hierarchy')).toBe(false);

        expect(modeUsesModuleGrouping('module')).toBe(true);
        expect(modeUsesModuleGrouping('hierarchy')).toBe(false);
    });

    it('only refetches for modes that change the backend payload', () => {
        expect(modeChangeRequiresRefetch('focus')).toBe(true);
        expect(modeChangeRequiresRefetch('hierarchy')).toBe(false);
        expect(modeChangeRequiresRefetch('module')).toBe(false);
        expect(modeChangeRequiresRefetch('health')).toBe(false);
    });

    it('builds i18n keys for each mode', () => {
        expect(graphModeLabelKey('module')).toBe('intelligence.graph.modes.module');
        expect(graphModeDescriptionKey('module')).toBe('intelligence.graph.modes.moduleDesc');
    });

    it('assigns a distinct icon to each mode', () => {
        const icons = new Set(GRAPH_MODES.map(graphModeIconClass));
        expect(icons.size).toBe(GRAPH_MODES.length);
    });

    it('normalizes arbitrary values to a known mode', () => {
        expect(normalizeGraphMode('module')).toBe('module');
        expect(normalizeGraphMode('MODULE')).toBe('module');
        expect(normalizeGraphMode('nonsense')).toBe('hierarchy');
        expect(normalizeGraphMode(undefined)).toBe('hierarchy');
        expect(normalizeGraphMode(null)).toBe('hierarchy');
    });

    it('exposes a non-empty localized label and description for every mode in both locales', () => {
        const en: string[] = [];
        const vi: string[] = [];

        setAppLocale('en-US');
        for (const mode of GRAPH_MODES) {
            en.push(i18n.global.t(graphModeLabelKey(mode)));
            en.push(i18n.global.t(graphModeDescriptionKey(mode)));
        }

        setAppLocale('vi-VN');
        for (const mode of GRAPH_MODES) {
            vi.push(i18n.global.t(graphModeLabelKey(mode)));
            vi.push(i18n.global.t(graphModeDescriptionKey(mode)));
        }

        setAppLocale('en-US');

        for (const value of en) expect(value).toBeTruthy();
        for (const value of vi) expect(value).toBeTruthy();
        // The mode labels and descriptions must not be raw i18n keys.
        for (const value of [...en, ...vi]) {
            expect(value).not.toMatch(/^intelligence\./);
        }
        // Descriptions are prose and must differ between the two locales.
        for (let i = 1; i < en.length; i += 2) {
            expect(en[i]).not.toBe(vi[i]);
        }
    });
});
