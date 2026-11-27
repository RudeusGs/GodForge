import type { ZoomTier } from './graphTypes';

/**
 * Zoom thresholds (as a fraction of the 100% viewport zoom) that separate the
 * three detail tiers.
 *
 * - `low`    : zoom <  LOW_EXIT     (icon-only rendering)
 * - `normal` : LOW_EXIT  .. HIGH_ENTER
 * - `high`   : zoom >= HIGH_ENTER   (full detail rendering)
 */
export const ZOOM_LOW_THRESHOLD = 0.52;
export const ZOOM_HIGH_THRESHOLD = 1.32;

/**
 * Hysteresis dead-band.
 *
 * A tier change requires the zoom to travel past the *opposite* boundary by
 * this margin. Without it, a user parked exactly on a threshold would see the
 * node body flip between two tiers on every viewport event (flicker).
 */
export const ZOOM_HYSTERESIS_MARGIN = 0.06;

/** Minimum zoom delta that still counts as a meaningful tier transition. */
export const ZOOM_MIN_DELTA = 0.001;

export interface ZoomTierState {
    tier: ZoomTier;
    /** Current zoom that produced this tier (used to enforce the dead-band). */
    zoom: number;
}

/**
 * Resolves the zoom tier for a given zoom factor, honouring a hysteresis
 * dead-band relative to the previously resolved tier.
 *
 * Hysteresis semantics: a transition between two neighbouring tiers requires
 * the zoom to clear the shared boundary **by the margin, in the direction of
 * travel**. Inside the dead-band the previous tier is preserved, so a user
 * parked on a threshold never sees the node body flip back and forth.
 *
 * - `normal -> low`    needs `zoom <  LOW - margin`
 * - `low -> normal`    needs `zoom >= LOW + margin`
 * - `normal -> high`   needs `zoom >= HIGH + margin`
 * - `high -> normal`   needs `zoom <  HIGH - margin`
 *
 * Deterministic: the same `(zoom, previousTier)` pair always yields the same
 * result.
 *
 * @param zoom        Current viewport zoom factor.
 * @param previous    Previously resolved tier (defaults to `normal`).
 */
export function resolveZoomTier(zoom: number, previous: ZoomTier = 'normal'): ZoomTier {
    if (!Number.isFinite(zoom) || zoom <= 0) return previous;

    const lowExit = ZOOM_LOW_THRESHOLD - ZOOM_HYSTERESIS_MARGIN;
    const lowEnter = ZOOM_LOW_THRESHOLD + ZOOM_HYSTERESIS_MARGIN;
    const highEnter = ZOOM_HIGH_THRESHOLD + ZOOM_HYSTERESIS_MARGIN;
    const highExit = ZOOM_HIGH_THRESHOLD - ZOOM_HYSTERESIS_MARGIN;

    if (previous === 'low') {
        if (zoom >= highEnter) return 'high';
        if (zoom >= lowEnter) return 'normal';
        return 'low';
    }

    if (previous === 'high') {
        if (zoom < lowExit) return 'low';
        if (zoom < highExit) return 'normal';
        return 'high';
    }

    // previous === 'normal'
    if (zoom < lowExit) return 'low';
    if (zoom >= highEnter) return 'high';
    return 'normal';
}

/**
 * Stateful zoom-tier resolver that keeps the current tier stable while the
 * zoom oscillates inside the hysteresis dead-band.
 */
export function createZoomTierResolver(initialZoom = 1): {
    getTier: () => ZoomTier;
    getZoom: () => number;
    update: (zoom: number) => ZoomTier;
    reset: (zoom?: number) => ZoomTier;
} {
    let zoom = Number.isFinite(initialZoom) && initialZoom > 0 ? initialZoom : 1;
    let tier: ZoomTier = resolveZoomTier(zoom, 'normal');

    return {
        getTier: () => tier,
        getZoom: () => zoom,
        update(nextZoom: number): ZoomTier {
            if (!Number.isFinite(nextZoom) || nextZoom <= 0) return tier;
            if (Math.abs(nextZoom - zoom) < ZOOM_MIN_DELTA) return tier;
            zoom = nextZoom;
            const resolved = resolveZoomTier(zoom, tier);
            tier = resolved;
            return tier;
        },
        reset(nextZoom = 1): ZoomTier {
            zoom = Number.isFinite(nextZoom) && nextZoom > 0 ? nextZoom : 1;
            tier = resolveZoomTier(zoom, 'normal');
            return tier;
        },
    };
}

/**
 * Returns true when the zoom change crosses a tier boundary given the
 * previous tier. Used to decide whether a node rebuild is required.
 */
export function tierChanged(previous: ZoomTier, next: ZoomTier): boolean {
    return previous !== next;
}
