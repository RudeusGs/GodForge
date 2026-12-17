import { describe, expect, it } from 'vitest';
import {
    createZoomTierResolver,
    resolveZoomTier,
    tierChanged,
    ZOOM_HYSTERESIS_MARGIN,
    ZOOM_HIGH_THRESHOLD,
    ZOOM_LOW_THRESHOLD,
} from './zoomHysteresis';

describe('zoomHysteresis — tier resolution', () => {
    it('classifies a fresh zoom factor against the canonical thresholds', () => {
        expect(resolveZoomTier(0.2)).toBe('low');
        expect(resolveZoomTier(ZOOM_LOW_THRESHOLD - ZOOM_HYSTERESIS_MARGIN - 0.01)).toBe('low');
        expect(resolveZoomTier(1)).toBe('normal');
        expect(resolveZoomTier(ZOOM_HIGH_THRESHOLD + ZOOM_HYSTERESIS_MARGIN + 0.01)).toBe('high');
    });

    it('keeps the previous tier for invalid input', () => {
        expect(resolveZoomTier(Number.NaN, 'high')).toBe('high');
        expect(resolveZoomTier(0, 'low')).toBe('low');
        expect(resolveZoomTier(-1, 'normal')).toBe('normal');
        expect(resolveZoomTier(Number.POSITIVE_INFINITY, 'normal')).toBe('normal');
    });

    it('requires the dead-band margin before leaving the high tier', () => {
        // Inside the dead-band below the upper boundary -> stays high.
        expect(resolveZoomTier(ZOOM_HIGH_THRESHOLD - 0.01, 'high')).toBe('high');
        // Past the dead-band -> drops to normal.
        expect(resolveZoomTier(ZOOM_HIGH_THRESHOLD - ZOOM_HYSTERESIS_MARGIN - 0.01, 'high')).toBe('normal');
        // Below the lower boundary -> low.
        expect(resolveZoomTier(ZOOM_LOW_THRESHOLD - ZOOM_HYSTERESIS_MARGIN - 0.01, 'high')).toBe('low');
    });

    it('requires the dead-band margin before leaving the low tier', () => {
        // Inside the dead-band above the lower boundary -> stays low.
        expect(resolveZoomTier(ZOOM_LOW_THRESHOLD + 0.01, 'low')).toBe('low');
        // Past the dead-band -> normal.
        expect(resolveZoomTier(ZOOM_LOW_THRESHOLD + ZOOM_HYSTERESIS_MARGIN + 0.01, 'low')).toBe('normal');
        // Well above the upper boundary -> high.
        expect(resolveZoomTier(ZOOM_HIGH_THRESHOLD + ZOOM_HYSTERESIS_MARGIN + 0.01, 'low')).toBe('high');
    });

    it('requires the dead-band margin before leaving the normal tier', () => {
        expect(resolveZoomTier(ZOOM_LOW_THRESHOLD - 0.01, 'normal')).toBe('normal');
        expect(resolveZoomTier(ZOOM_LOW_THRESHOLD - ZOOM_HYSTERESIS_MARGIN - 0.01, 'normal')).toBe('low');
        expect(resolveZoomTier(ZOOM_HIGH_THRESHOLD + 0.01, 'normal')).toBe('normal');
        expect(resolveZoomTier(ZOOM_HIGH_THRESHOLD + ZOOM_HYSTERESIS_MARGIN + 0.01, 'normal')).toBe('high');
    });

    it('transitions low -> normal -> high -> normal -> low without oscillation', () => {
        expect(resolveZoomTier(0.4, 'low')).toBe('low');
        expect(resolveZoomTier(0.7, 'low')).toBe('normal');
        expect(resolveZoomTier(1.5, 'normal')).toBe('high');
        expect(resolveZoomTier(1.0, 'high')).toBe('normal');
        expect(resolveZoomTier(0.4, 'normal')).toBe('low');
    });
});

describe('zoomHysteresis — oscillation prevention', () => {
    it('never flips tier while the zoom oscillates around a boundary', () => {
        const resolver = createZoomTierResolver(1);
        expect(resolver.getTier()).toBe('normal');

        // Park exactly on the low boundary and jitter around it.
        const jitter = [
            ZOOM_LOW_THRESHOLD, ZOOM_LOW_THRESHOLD - 0.005, ZOOM_LOW_THRESHOLD + 0.005,
            ZOOM_LOW_THRESHOLD - 0.01, ZOOM_LOW_THRESHOLD + 0.002,
        ];
        for (const zoom of jitter) {
            resolver.update(zoom);
        }
        // The tier must have settled on one side, never oscillated.
        expect(resolver.getTier()).toBe('normal');
    });

    it('never flips tier while the zoom oscillates around the high boundary', () => {
        const resolver = createZoomTierResolver(1.5);
        expect(resolver.getTier()).toBe('high');

        const jitter = [
            ZOOM_HIGH_THRESHOLD, ZOOM_HIGH_THRESHOLD + 0.005, ZOOM_HIGH_THRESHOLD - 0.005,
            ZOOM_HIGH_THRESHOLD + 0.01, ZOOM_HIGH_THRESHOLD - 0.002,
        ];
        for (const zoom of jitter) resolver.update(zoom);
        expect(resolver.getTier()).toBe('high');
    });

    it('never flips tier while the zoom oscillates around the low boundary from low', () => {
        const resolver = createZoomTierResolver(0.3);
        expect(resolver.getTier()).toBe('low');

        const jitter = [
            ZOOM_LOW_THRESHOLD + 0.005, ZOOM_LOW_THRESHOLD - 0.005,
            ZOOM_LOW_THRESHOLD + 0.01, ZOOM_LOW_THRESHOLD,
        ];
        for (const zoom of jitter) resolver.update(zoom);
        expect(resolver.getTier()).toBe('low');
    });

    it('produces a single transition for a monotone zoom ramp through the dead-band', () => {
        const resolver = createZoomTierResolver(1);
        const tiers = new Set<string>();
        for (let zoom = 1.5; zoom >= 1.2; zoom -= 0.005) {
            tiers.add(resolver.update(zoom));
        }
        expect(tiers.has('high')).toBe(true);
        expect(tiers.has('normal')).toBe(true);
        expect(resolver.getTier()).toBe('normal');
    });
});

describe('zoomHysteresis — stateful resolver', () => {
    it('ignores sub-threshold zoom noise', () => {
        const resolver = createZoomTierResolver(1);
        expect(resolver.update(1.0001)).toBe('normal');
        expect(resolver.getZoom()).toBe(1);
    });

    it('tracks zoom changes and reports the tier', () => {
        const resolver = createZoomTierResolver(1);
        expect(resolver.update(0.3)).toBe('low');
        expect(resolver.getZoom()).toBe(0.3);
        expect(resolver.update(2)).toBe('high');
        expect(resolver.getZoom()).toBe(2);
    });

    it('resets to the normal tier', () => {
        const resolver = createZoomTierResolver(0.2);
        expect(resolver.getTier()).toBe('low');
        expect(resolver.reset(1)).toBe('normal');
        expect(resolver.getTier()).toBe('normal');
    });

    it('ignores invalid zoom input', () => {
        const resolver = createZoomTierResolver(1);
        expect(resolver.update(Number.NaN)).toBe('normal');
        expect(resolver.update(-3)).toBe('normal');
        expect(resolver.getZoom()).toBe(1);
    });

    it('detects tier changes', () => {
        expect(tierChanged('low', 'normal')).toBe(true);
        expect(tierChanged('normal', 'normal')).toBe(false);
    });
});
