<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import type { ContributionActivityOverview } from '@/api/profile.api';
import { formatLocaleNumber } from '@/i18n';

defineProps<{
    overview: ContributionActivityOverview;
}>();

const { t } = useI18n();
</script>

<template>
    <section class="gf-card-elevated p-5">
        <!-- Left: Contributed Repositories -->
        <div class="space-y-3">
            <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('workspace.profile.activityOverviewTitle') }}
            </h3>

            <p v-if="overview.repositories.length" class="text-xs text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.contributedToCount', { count: overview.totalAuthorizedRepositories }) }}
            </p>

            <ul v-if="overview.repositories.length" class="space-y-2 text-xs">
                <li
                    v-for="repo in overview.repositories"
                    :key="repo.repositoryId"
                    class="flex items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2"
                >
                    <div class="min-w-0">
                        <router-link
                            :to="{ name: 'projectRepository', params: { organizationId: repo.organizationId, projectId: repo.projectId } }"
                            class="block truncate font-semibold text-[var(--gf-brand)] hover:underline"
                        >
                            {{ repo.organizationName }} / {{ repo.repositoryName }}
                        </router-link>
                        <router-link
                            :to="{ name: 'projectDetail', params: { organizationId: repo.organizationId, projectId: repo.projectId } }"
                            class="text-[11px] text-[var(--gf-text-muted)] hover:underline"
                        >
                            {{ repo.projectName }}
                        </router-link>
                    </div>
                    <span class="shrink-0 rounded-md bg-[var(--gf-surface-secondary)] px-2 py-0.5 font-mono text-[11px] text-[var(--gf-text)]">
                        {{ t('workspace.profile.commitCountBadge', { count: formatLocaleNumber(repo.commitCount) }) }}
                    </span>
                </li>
            </ul>

            <p v-else class="text-xs text-[var(--gf-text-muted)]">
                {{ t('workspace.profile.noContributedReposYet') }}
            </p>

            <p
                v-if="overview.privateContributionsCount > 0"
                class="rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-3 py-2 text-[11px] text-[var(--gf-text-secondary)]"
            >
                <i class="bi bi-lock mr-1.5" aria-hidden="true" />
                {{ t('workspace.profile.privateContributionsSummary', { count: formatLocaleNumber(overview.privateContributionsCount) }) }}
            </p>
        </div>

    </section>
</template>
