<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { RadarAxis } from '@/api/profile.api';
import { formatLocaleNumber } from '@/i18n';

const props = defineProps<{
    axes: RadarAxis[];
}>();

const { t } = useI18n();

const axisMap = computed(() => {
    const map: Record<string, RadarAxis> = {};
    for (const ax of props.axes) map[ax.key] = ax;
    return map;
});

const cx = 110;
const cy = 95;
const maxRadius = 58;

function radiusFor(key: string): number {
    const ax = axisMap.value[key];
    if (!ax || !ax.supported || !ax.count) return 6;
    const pct = Math.max(15, Math.min(100, ax.percentage ?? 100));
    return Math.round((pct / 100) * maxRadius);
}

const polygonPoints = computed(() => {
    // Top: code_reviews, Right: issues, Bottom: pull_requests, Left: commits
    const top = `${cx},${cy - radiusFor('code_reviews')}`;
    const right = `${cx + radiusFor('issues')},${cy}`;
    const bottom = `${cx},${cy + radiusFor('pull_requests')}`;
    const left = `${cx - radiusFor('commits')},${cy}`;
    return `${top} ${right} ${bottom} ${left}`;
});

function axisLabel(key: string): string {
    return t(`workspace.profile.radar.${key}`);
}

function axisValueText(key: string): string {
    const ax = axisMap.value[key];
    if (!ax || !ax.supported) return t('workspace.profile.radar.unavailable');
    return `${formatLocaleNumber(ax.count ?? 0)} (${Math.round(ax.percentage ?? 0)}%)`;
}
</script>

<template>
    <div class="flex flex-col items-center justify-center gap-3">
        <svg viewBox="0 0 220 190" class="h-44 w-full max-w-[230px]" role="img" :aria-label="t('workspace.profile.radar.aria')">
            <!-- Crosshair Axes -->
            <line :x1="cx" :y1="cy - maxRadius" :x2="cx" :y2="cy + maxRadius" stroke="var(--gf-border-strong)" stroke-width="1.2" stroke-dasharray="3 3" />
            <line :x1="cx - maxRadius" :y1="cy" :x2="cx + maxRadius" :y2="cy" stroke="var(--gf-border-strong)" stroke-width="1.2" />

            <!-- Reference Diamond -->
            <polygon
                :points="`${cx},${cy - maxRadius} ${cx + maxRadius},${cy} ${cx},${cy + maxRadius} ${cx - maxRadius},${cy}`"
                fill="none"
                stroke="var(--gf-border)"
                stroke-width="1"
            />

            <!-- Authoritative Data Polygon -->
            <polygon
                :points="polygonPoints"
                fill="var(--gf-brand)"
                fill-opacity="0.22"
                stroke="var(--gf-brand)"
                stroke-width="2"
            />

            <!-- Center dot & Commits dot -->
            <circle :cx="cx" :cy="cy" r="3" fill="var(--gf-brand)" />
            <circle :cx="cx - radiusFor('commits')" :cy="cy" r="4" fill="var(--gf-brand)" />

            <!-- Axis Labels -->
            <text :x="cx" :y="cy - maxRadius - 10" text-anchor="middle" class="fill-[var(--gf-text-muted)] text-[9px]">
                {{ axisLabel('code_reviews') }}
            </text>
            <text :x="cx + maxRadius + 6" :y="cy + 3" text-anchor="start" class="fill-[var(--gf-text-muted)] text-[9px]">
                {{ axisLabel('issues') }}
            </text>
            <text :x="cx" :y="cy + maxRadius + 15" text-anchor="middle" class="fill-[var(--gf-text-muted)] text-[9px]">
                {{ axisLabel('pull_requests') }}
            </text>
            <text :x="cx - maxRadius - 6" :y="cy + 3" text-anchor="end" class="fill-[var(--gf-text)] text-[10px] font-semibold">
                {{ axisLabel('commits') }}
            </text>
        </svg>

        <ul class="grid w-full grid-cols-2 gap-1.5 text-[11px]">
            <li
                v-for="key in ['commits', 'pull_requests', 'issues', 'code_reviews']"
                :key="key"
                class="flex items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1"
            >
                <span class="truncate text-[var(--gf-text-secondary)]">{{ axisLabel(key) }}</span>
                <span
                    class="shrink-0 font-mono text-[10px]"
                    :class="axisMap[key]?.supported ? 'font-semibold text-[var(--gf-text)]' : 'italic text-[var(--gf-text-muted)]'"
                >
                    {{ axisValueText(key) }}
                </span>
            </li>
        </ul>
    </div>
</template>
