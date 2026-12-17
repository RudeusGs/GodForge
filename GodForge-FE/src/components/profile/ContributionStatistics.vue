<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ContributionStatistics, DeveloperInsights } from '@/api/profile.api';
import { formatLocaleNumber } from '@/i18n';

const props = defineProps<{
    statistics: ContributionStatistics;
    insights: DeveloperInsights;
}>();

const { t, locale } = useI18n();

const maxWeekday = computed(() => Math.max(1, ...props.statistics.weekdayDistribution.map(w => w.count)));
const maxMonthly = computed(() => Math.max(1, ...props.statistics.monthlyContributions.map(m => m.count)));

function weekdayName(dayOfWeek: number): string {
    const fmt = new Intl.DateTimeFormat(locale.value === 'vi-VN' ? 'vi-VN' : 'en-US', { weekday: 'short', timeZone: 'UTC' });
    return fmt.format(new Date(Date.UTC(2026, 0, 4 + dayOfWeek)));
}
</script>

<template>
    <div class="grid gap-4 lg:grid-cols-2">
        <!-- Git Contribution Statistics -->
        <section class="gf-card-elevated space-y-4 p-5">
            <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('workspace.profile.stats.title') }}
            </h3>

            <div class="grid grid-cols-2 gap-2.5 sm:grid-cols-4">
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.stats.activeDays') }}</div>
                    <div class="mt-0.5 text-base font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(statistics.activeDays) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.stats.longestStreak') }}</div>
                    <div class="mt-0.5 text-base font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(statistics.longestStreak) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.stats.repos') }}</div>
                    <div class="mt-0.5 text-base font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(statistics.contributedRepositoriesCount) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.stats.projects') }}</div>
                    <div class="mt-0.5 text-base font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(statistics.contributedProjectsCount) }}</div>
                </div>
            </div>

            <!-- Weekday Distribution -->
            <div class="space-y-1.5">
                <div class="flex items-center justify-between text-[11px] text-[var(--gf-text-muted)]">
                    <span>{{ t('workspace.profile.stats.weekdayDistribution') }}</span>
                    <span v-if="statistics.mostActiveMonth">{{ t('workspace.profile.stats.mostActiveMonth', { month: statistics.mostActiveMonth }) }}</span>
                </div>
                <div class="grid grid-cols-7 items-end gap-1.5 pt-1">
                    <div v-for="w in statistics.weekdayDistribution" :key="w.dayOfWeek" class="flex flex-col items-center gap-1">
                        <div class="flex h-12 w-full items-end justify-center rounded bg-[var(--gf-canvas)] p-0.5">
                            <div
                                v-if="w.count > 0"
                                class="w-full rounded-sm bg-emerald-500/75 transition-all"
                                :style="{ height: `${Math.max(4, Math.round((w.count / maxWeekday) * 100))}%` }"
                                :title="`${weekdayName(w.dayOfWeek)}: ${w.count}`"
                            />
                        </div>
                        <span class="text-[10px] text-[var(--gf-text-muted)]">{{ weekdayName(w.dayOfWeek) }}</span>
                    </div>
                </div>
            </div>

            <!-- Monthly Distribution -->
            <div v-if="statistics.monthlyContributions.length" class="space-y-1.5">
                <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.stats.monthlyBreakdown') }}</div>
                <div class="flex items-end gap-1 overflow-x-auto pb-1">
                    <div
                        v-for="m in statistics.monthlyContributions"
                        :key="m.month"
                        class="flex min-w-[28px] flex-1 flex-col items-center gap-1"
                    >
                        <div class="flex h-10 w-full items-end rounded bg-[var(--gf-canvas)] p-0.5">
                            <div
                                v-if="m.count > 0"
                                class="w-full rounded-sm bg-[var(--gf-brand)]/75"
                                :style="{ height: `${Math.max(4, Math.round((m.count / maxMonthly) * 100))}%` }"
                                :title="`${m.month}: ${m.count}`"
                            />
                        </div>
                        <span class="font-mono text-[9px] text-[var(--gf-text-muted)]">{{ m.month.slice(5) }}</span>
                    </div>
                </div>
            </div>
        </section>

        <!-- Separate GodForge Developer Insights Section (Never mixed into Git heatmap!) -->
        <section class="gf-card-elevated space-y-4 p-5">
            <div class="space-y-1">
                <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('workspace.profile.insights.title') }}
                </h3>
                <p class="text-[11px] text-[var(--gf-text-secondary)]">
                    {{ t('workspace.profile.insights.subtitle') }}
                </p>
            </div>

            <div class="grid grid-cols-2 gap-2.5 sm:grid-cols-3">
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.insights.analyses') }}</div>
                    <div class="mt-1 text-lg font-bold text-[var(--gf-brand)]">{{ formatLocaleNumber(insights.analysesTriggered) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.insights.findingsResolved') }}</div>
                    <div class="mt-1 text-lg font-bold text-emerald-600 dark:text-emerald-400">{{ formatLocaleNumber(insights.findingsResolved) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.insights.reviews') }}</div>
                    <div class="mt-1 text-lg font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(insights.reviewCommentsCreated) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.insights.reports') }}</div>
                    <div class="mt-1 text-lg font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(insights.reportsExported) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.insights.assets') }}</div>
                    <div class="mt-1 text-lg font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(insights.assetsUploaded) }}</div>
                </div>
                <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ t('workspace.profile.insights.projectsCreated') }}</div>
                    <div class="mt-1 text-lg font-bold text-[var(--gf-text)]">{{ formatLocaleNumber(insights.projectsCreated) }}</div>
                </div>
            </div>
        </section>
    </div>
</template>
