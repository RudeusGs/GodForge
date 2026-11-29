<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ContributionMonthGroup } from '@/api/profile.api';
import { formatLocaleDate, formatLocaleNumber } from '@/i18n';
import type { UserFacingError } from '@/i18n/errors';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';

defineProps<{
    groups: ContributionMonthGroup[];
    loading?: boolean;
    loadingMore?: boolean;
    hasMore?: boolean;
    error?: UserFacingError | null;
    selectedDate?: string | null;
    category: 'all' | 'git' | 'godforge';
}>();

const emit = defineEmits<{
    changeCategory: [category: 'all' | 'git' | 'godforge'];
    clearDate: [];
    loadMore: [];
    retry: [];
}>();

const { t, locale } = useI18n();
const collapsedMonths = ref<Record<string, boolean>>({});

function toggleMonth(month: string) {
    collapsedMonths.value[month] = !collapsedMonths.value[month];
}

function formatMonthHeading(yyyyMm: string): string {
    const [yr, mo] = yyyyMm.split('-').map(Number);
    if (!yr || !mo) return yyyyMm;
    const dt = new Date(Date.UTC(yr, mo - 1, 1));
    return new Intl.DateTimeFormat(locale.value === 'vi-VN' ? 'vi-VN' : 'en-US', {
        month: 'long',
        year: 'numeric',
        timeZone: 'UTC',
    }).format(dt);
}

function activityLabel(type: string): string {
    const key = `workspace.profile.activityTypes.${type}`;
    return t(key) !== key ? t(key) : t('workspace.profile.activityTypes.workspace_activity');
}
</script>

<template>
    <section class="gf-card-elevated space-y-4 p-5">
        <div class="flex flex-wrap items-center justify-between gap-3">
            <div class="flex flex-wrap items-center gap-2">
                <h3 class="text-sm font-semibold text-[var(--gf-text)]">
                    {{ t('workspace.profile.timeline.title') }}
                </h3>
                <span
                    v-if="selectedDate"
                    class="inline-flex items-center gap-1 rounded-full border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-2.5 py-0.5 text-xs text-[var(--gf-brand)]"
                >
                    {{ formatLocaleDate(selectedDate) }}
                    <button type="button" class="font-bold hover:underline" @click="emit('clearDate')">×</button>
                </span>
            </div>

            <div class="flex flex-wrap items-center gap-1.5 text-xs">
                <button
                    v-for="cat in (['all', 'git', 'godforge'] as const)"
                    :key="cat"
                    type="button"
                    class="rounded-md px-2.5 py-1 font-medium transition"
                    :class="category === cat
                        ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'
                        : 'border border-[var(--gf-border)] text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
                    @click="emit('changeCategory', cat)"
                >
                    {{ t(`workspace.profile.timeline.cat_${cat}`) }}
                </button>
            </div>
        </div>

        <GfErrorBanner v-if="error" :error="error" @retry="emit('retry')" />

        <p v-else-if="loading" class="animate-pulse text-xs text-[var(--gf-text-muted)]">
            {{ t('common.shell.loading') }}
        </p>

        <div v-else-if="groups.length" class="space-y-4">
            <div v-for="group in groups" :key="group.month" class="space-y-2">
                <button
                    type="button"
                    class="flex w-full items-center justify-between rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2 text-left text-xs font-semibold text-[var(--gf-text)] hover:border-[var(--gf-brand)]/50"
                    :aria-expanded="!collapsedMonths[group.month]"
                    @click="toggleMonth(group.month)"
                >
                    <span class="flex items-center gap-2">
                        <i class="bi" :class="collapsedMonths[group.month] ? 'bi-chevron-right' : 'bi-chevron-down'" aria-hidden="true" />
                        <span>{{ formatMonthHeading(group.month) }}</span>
                    </span>
                    <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                        {{ t('workspace.profile.timeline.groupCount', { count: formatLocaleNumber(group.totalCount) }) }}
                    </span>
                </button>

                <ul v-if="!collapsedMonths[group.month]" class="space-y-1.5 pl-3 text-xs">
                    <li
                        v-for="(item, idx) in group.items"
                        :key="`${item.date}-${item.contributionType}-${item.projectId ?? 'priv'}-${idx}`"
                        class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3 py-2"
                    >
                        <div class="flex flex-wrap items-center gap-2 text-[var(--gf-text-secondary)]">
                            <span
                                class="rounded px-1.5 py-0.5 font-mono text-[10px] font-semibold"
                                :class="item.category === 'git'
                                    ? 'bg-emerald-500/15 text-emerald-700 dark:text-emerald-300'
                                    : 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'"
                            >
                                {{ item.count }}×
                            </span>
                            <span>{{ activityLabel(item.contributionType) }}</span>

                            <template v-if="item.isPrivateAnonymous">
                                <span class="inline-flex items-center gap-1 italic text-[var(--gf-text-muted)]">
                                    <i class="bi bi-lock" aria-hidden="true" />
                                    {{ t('workspace.profile.timeline.privateActivityLabel') }}
                                </span>
                            </template>
                            <template v-else>
                                <router-link
                                    v-if="item.repositoryId && item.organizationId && item.projectId && item.repositoryName"
                                    :to="{ name: 'projectRepository', params: { organizationId: item.organizationId, projectId: item.projectId } }"
                                    class="font-medium text-[var(--gf-brand)] hover:underline"
                                >
                                    {{ item.repositoryName }}
                                </router-link>
                                <router-link
                                    v-else-if="item.projectId && item.organizationId && item.projectName"
                                    :to="{ name: 'projectDetail', params: { organizationId: item.organizationId, projectId: item.projectId } }"
                                    class="font-medium text-[var(--gf-brand)] hover:underline"
                                >
                                    {{ item.projectName }}
                                </router-link>
                            </template>
                        </div>
                        <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">{{ formatLocaleDate(item.date) }}</span>
                    </li>
                </ul>
            </div>

            <div v-if="hasMore" class="flex justify-center pt-1">
                <button
                    type="button"
                    class="workspace-button text-xs"
                    :disabled="loadingMore"
                    @click="emit('loadMore')"
                >
                    {{ loadingMore ? t('common.shell.loading') : t('workspace.profile.timeline.loadMore') }}
                </button>
            </div>
        </div>

        <p v-else class="text-xs text-[var(--gf-text-muted)]">
            {{ t('workspace.profile.noContributionsYet') }}
        </p>
    </section>
</template>
