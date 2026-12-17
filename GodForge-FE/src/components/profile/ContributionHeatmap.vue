<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ContributionCalendar, ContributionDay } from '@/api/profile.api';
import { formatLocaleDate, formatLocaleNumber } from '@/i18n';
import type { UserFacingError } from '@/i18n/errors';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';
import ContributionYearSelector from './ContributionYearSelector.vue';

const props = defineProps<{
    calendar: ContributionCalendar | null;
    loading?: boolean;
    error?: UserFacingError | null;
    selectedDate?: string | null;
}>();

const emit = defineEmits<{
    selectRange: [payload: { range: 'last_12_months' | 'year'; year: number | null }];
    selectDate: [date: string | null];
    retry: [];
}>();

const { t, locale } = useI18n();
const gridRef = ref<HTMLElement | null>(null);

const weeks = computed<Array<Array<ContributionDay | null>>>(() => {
    const days = props.calendar?.days ?? [];
    if (!days.length) return [];

    const firstDate = new Date(days[0]!.date + 'T00:00:00Z');
    const leadingBlanks = firstDate.getUTCDay(); // 0 = Sunday
    const padded: Array<ContributionDay | null> = [
        ...Array.from({ length: leadingBlanks }, () => null),
        ...days,
    ];

    const cols: Array<Array<ContributionDay | null>> = [];
    for (let i = 0; i < padded.length; i += 7) {
        const col = padded.slice(i, i + 7);
        while (col.length < 7) col.push(null);
        cols.push(col);
    }
    return cols;
});

const monthHeaders = computed<Array<{ label: string; colIndex: number }>>(() => {
    const cols = weeks.value;
    if (!cols.length) return [];
    const fmt = new Intl.DateTimeFormat(locale.value === 'vi-VN' ? 'vi-VN' : 'en-US', { month: 'numeric', timeZone: 'UTC' });
    const labels: Array<{ label: string; colIndex: number }> = [];
    let lastMonth = -1;

    for (let w = 0; w < cols.length; w++) {
        const firstDayInCol = cols[w]!.find((d): d is ContributionDay => d !== null);
        if (!firstDayInCol) continue;
        const dt = new Date(firstDayInCol.date + 'T00:00:00Z');
        const m = dt.getUTCMonth();
        if (m !== lastMonth) {
            // Avoid overlapping labels on very close adjacent columns
            if (labels.length === 0 || w - labels[labels.length - 1]!.colIndex >= 2) {
                labels.push({ label: fmt.format(dt), colIndex: w });
            }
            lastMonth = m;
        }
    }
    return labels;
});

const weekdayLabels = computed(() => {
    const fmt = new Intl.DateTimeFormat(locale.value === 'vi-VN' ? 'vi-VN' : 'en-US', { weekday: 'short', timeZone: 'UTC' });
    // Fixed Sunday = 2026-01-04 UTC
    return [0, 1, 2, 3, 4, 5, 6].map((offset) => {
        if (offset !== 1 && offset !== 3 && offset !== 5) return '';
        const dt = new Date(Date.UTC(2026, 0, 4 + offset));
        return fmt.format(dt);
    });
});

function cellColor(level: number): string {
    switch (level) {
        case 1: return 'bg-emerald-500/25 border-emerald-500/35 dark:bg-emerald-500/30';
        case 2: return 'bg-emerald-500/50 border-emerald-500/60 dark:bg-emerald-500/55';
        case 3: return 'bg-emerald-500/75 border-emerald-500/80';
        case 4: return 'bg-emerald-600 border-emerald-500 dark:bg-emerald-400 dark:border-emerald-300';
        default: return 'bg-[var(--gf-surface-secondary)] border-[var(--gf-border)]';
    }
}

function toggleDay(day: ContributionDay | null) {
    if (!day) return;
    emit('selectDate', props.selectedDate === day.date ? null : day.date);
}

function onCellKeydown(event: KeyboardEvent, wIdx: number, dIdx: number) {
    let nextW = wIdx;
    let nextD = dIdx;
    if (event.key === 'ArrowRight') nextW += 1;
    else if (event.key === 'ArrowLeft') nextW -= 1;
    else if (event.key === 'ArrowDown') nextD += 1;
    else if (event.key === 'ArrowUp') nextD -= 1;
    else if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        toggleDay(weeks.value[wIdx]?.[dIdx] ?? null);
        return;
    } else {
        return;
    }

    event.preventDefault();
    const target = gridRef.value?.querySelector<HTMLButtonElement>(`[data-cell="${nextW}-${nextD}"]`);
    target?.focus();
}

const headingText = computed(() => {
    const count = formatLocaleNumber(props.calendar?.totalContributions ?? 0);
    if (!props.calendar || props.calendar.rangeMode === 'last_12_months') {
        return t('workspace.profile.contributionsLast12Title', { count });
    }
    return t('workspace.profile.contributionsTitle', { count, year: props.calendar.year });
});
</script>

<template>
    <section class="gf-card-elevated min-w-0 space-y-4 p-5">
        <div class="flex flex-wrap items-start justify-between gap-3">
            <div class="space-y-1">
                <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ headingText }}</h2>
                <div v-if="calendar" class="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-[var(--gf-text-muted)]">
                    <span>{{ t('workspace.profile.currentStreak', { days: calendar.currentStreak }) }}</span>
                    <span>· {{ t('workspace.profile.longestStreak', { days: calendar.longestStreak }) }}</span>
                    <span>· {{ t('workspace.profile.timezoneBadge', { tz: calendar.timezone }) }}</span>
                    <span
                        v-if="calendar.historySync.partialRepositories > 0 || calendar.historySync.pendingRepositories > 0"
                        class="rounded bg-[var(--gf-surface-secondary)] px-1.5 py-0.5 text-[11px]"
                    >
                        {{ t('workspace.profile.historySyncPartial', {
                            done: calendar.historySync.completedRepositories,
                            total: calendar.historySync.totalRepositories,
                        }) }}
                    </span>
                </div>
            </div>

            <ContributionYearSelector
                v-if="calendar"
                :available-years="calendar.availableYears"
                :range-mode="calendar.rangeMode"
                :selected-year="calendar.year ?? null"
                @select-range="payload => emit('selectRange', payload)"
            />
        </div>

        <GfErrorBanner v-if="error" :error="error" @retry="emit('retry')" />

        <div v-else-if="loading" class="space-y-2 py-4">
            <div class="h-24 animate-pulse rounded-lg bg-[var(--gf-surface-secondary)]" />
            <p class="text-xs text-[var(--gf-text-muted)]">{{ t('common.shell.loading') }}</p>
        </div>

        <div v-else-if="weeks.length" class="space-y-2.5">
            <div class="contribution-calendar pb-1" :style="{ '--week-count': weeks.length }">
                <div class="w-full min-w-0">
                    <!-- Month Labels Row -->
                    <div class="heatmap-months mb-1 text-[10px] font-medium text-[var(--gf-text-muted)]">
                        <div class="relative h-3.5 w-full">
                            <span
                                v-for="m in monthHeaders"
                                :key="`${m.label}-${m.colIndex}`"
                                class="absolute top-0 whitespace-nowrap" :class="m.colIndex > weeks.length - 4 ? 'month-end' : ''"
                                :style="{ left: `${m.colIndex / weeks.length * 100}%` }"
                            >
                                {{ m.label }}
                            </span>
                        </div>
                    </div>

                    <!-- Weekday Labels + Heatmap Grid -->
                    <div ref="gridRef" class="heatmap-body" role="grid" :aria-label="t('workspace.profile.heatmapAria')">
                        <div class="heatmap-labels text-right text-[10px] text-[var(--gf-text-muted)]">
                            <span v-for="(label, idx) in weekdayLabels" :key="idx" class="heatmap-label">{{ label }}</span>
                        </div>
                        <div class="heatmap-weeks">
                            <div v-for="(week, wIdx) in weeks" :key="wIdx" class="heatmap-week" role="row">
                                <template v-for="(day, dIdx) in week" :key="dIdx">
                                    <button
                                        v-if="day"
                                        type="button"
                                        role="gridcell"
                                        :data-cell="`${wIdx}-${dIdx}`"
                                        class="heatmap-cell rounded-[2px] border focus:outline-none focus:ring-2 focus:ring-[var(--gf-brand)]"
                                        :class="[
                                            cellColor(day.level),
                                            selectedDate === day.date ? 'ring-2 ring-[var(--gf-brand)] ring-offset-1 ring-offset-[var(--gf-surface)]' : '',
                                        ]"
                                        :title="t('workspace.profile.dayTooltip', { count: day.count, date: formatLocaleDate(day.date) })"
                                        :aria-label="t('workspace.profile.dayTooltip', { count: day.count, date: formatLocaleDate(day.date) })"
                                        :aria-pressed="selectedDate === day.date"
                                        @click="toggleDay(day)"
                                        @keydown="e => onCellKeydown(e, wIdx, dIdx)"
                                    />
                                    <span v-else class="heatmap-cell" aria-hidden="true" />
                                </template>
                            </div>
                        </div>
                    </div>
                </div>
            </div>

            <div class="flex flex-wrap items-center justify-between gap-2 text-[11px] text-[var(--gf-text-muted)]">
                <div class="flex items-center gap-2">
                    <span v-if="selectedDate" class="inline-flex items-center gap-1.5 rounded-full border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2.5 py-0.5 text-[var(--gf-brand)]">
                        <span>{{ t('workspace.profile.filteredByDay', { date: formatLocaleDate(selectedDate) }) }}</span>
                        <button type="button" class="font-bold hover:underline" @click="emit('selectDate', null)">×</button>
                    </span>
                    <span v-else>{{ t('workspace.profile.heatmapClickHint') }}</span>
                </div>
                <div class="flex items-center gap-1.5">
                    <span>{{ t('workspace.profile.less') }}</span>
                    <span v-for="lvl in [0, 1, 2, 3, 4]" :key="lvl" class="inline-block h-[10px] w-[10px] rounded-[2px] border" :class="cellColor(lvl)" />
                    <span>{{ t('workspace.profile.more') }}</span>
                </div>
            </div>
        </div>
    </section>
</template>

<style scoped>
.contribution-calendar { container-type: inline-size; --label-width: 32px; --cell-gap: clamp(1px, .35cqw, 3px); }
.heatmap-months { margin-left: var(--label-width); }
.heatmap-body { display: grid; grid-template-columns: var(--label-width) minmax(0, 1fr); align-items: start; }
.heatmap-weeks { display: grid; grid-template-columns: repeat(var(--week-count), minmax(0, 1fr)); gap: var(--cell-gap); min-width: 0; }
.heatmap-week, .heatmap-labels { display: grid; grid-template-rows: repeat(7, minmax(0, 1fr)); gap: var(--cell-gap); min-width: 0; }
.heatmap-cell { display:block; width:100%; aspect-ratio:1; min-width:0; padding:0; }
.heatmap-label { height: calc((100cqw - var(--label-width) - (var(--week-count) - 1) * var(--cell-gap)) / var(--week-count)); line-height: 1; padding-right: 5px; display:flex; justify-content:flex-end; align-items:center; white-space:nowrap; }
.month-end { transform: translateX(-65%); }
@container (max-width: 460px) { .heatmap-months span:nth-child(even) { display:none; } .heatmap-labels { font-size: 8px; } }
</style>
