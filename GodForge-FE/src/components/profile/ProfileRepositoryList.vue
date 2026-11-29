<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    profileApi,
    type ProfilePagedResult,
    type ProfileRepositoryCard,
} from '@/api/profile.api';
import { formatLocaleDate, formatLocaleNumber } from '@/i18n';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';

const props = defineProps<{
    username?: string | null;
    canStar: boolean;
}>();

const { t } = useI18n();

const page = ref(1);
const search = ref('');
const sort = ref<'updated' | 'name' | 'stars'>('updated');
const result = ref<ProfilePagedResult<ProfileRepositoryCard> | null>(null);
const loading = ref(true);
const starBusy = ref<Record<string, boolean>>({});
const error = ref<UserFacingError | null>(null);

let reqSeq = 0;

async function load(targetPage = page.value) {
    const seq = ++reqSeq;
    page.value = targetPage;
    loading.value = true;
    error.value = null;
    try {
        const params = {
            page: targetPage,
            pageSize: 12,
            q: search.value.trim() || undefined,
            sort: sort.value,
        };
        const data = props.username
            ? (await profileApi.getRepositoriesByUsername(props.username, params)).data
            : (await profileApi.getMyRepositories(params)).data;
        if (seq !== reqSeq) return;
        result.value = data;
    } catch (cause) {
        if (seq !== reqSeq) return;
        error.value = resolveUserFacingError(cause);
    } finally {
        if (seq === reqSeq) loading.value = false;
    }
}

watch(() => props.username, () => void load(1), { immediate: true });
watch(sort, () => void load(1));

async function toggleStar(repo: ProfileRepositoryCard) {
    if (!props.canStar) return;
    starBusy.value[repo.id] = true;
    error.value = null;
    try {
        const res = repo.isStarredByViewer
            ? (await profileApi.unstarRepository(repo.id)).data
            : (await profileApi.starRepository(repo.id)).data;
        if (result.value) {
            result.value = {
                ...result.value,
                items: result.value.items.map(r => (r.id === repo.id ? { ...r, isStarredByViewer: res.starred, starsCount: res.starsCount } : r)),
            };
        }
    } catch (cause) {
        error.value = resolveUserFacingError(cause);
    } finally {
        starBusy.value[repo.id] = false;
    }
}
</script>

<template>
    <section class="space-y-4">
        <form class="flex flex-wrap items-center gap-2" @submit.prevent="load(1)">
            <input
                v-model="search"
                type="search"
                class="workspace-input min-w-[200px] flex-1 text-xs"
                :placeholder="t('workspace.profile.repositoriesTab.searchPlaceholder')"
            />
            <select v-model="sort" class="workspace-input w-auto text-xs">
                <option value="updated">{{ t('workspace.profile.projectsTab.sortUpdated') }}</option>
                <option value="name">{{ t('workspace.profile.projectsTab.sortName') }}</option>
                <option value="stars">{{ t('workspace.profile.projectsTab.sortStars') }}</option>
            </select>
            <button type="submit" class="workspace-button text-xs">{{ t('common.actions.search') }}</button>
        </form>

        <GfErrorBanner v-if="error" :error="error" @retry="load(page)" />

        <p v-else-if="loading" class="gf-card-elevated p-5 text-xs text-[var(--gf-text-muted)]">
            {{ t('common.shell.loading') }}
        </p>

        <template v-else-if="result && result.items.length">
            <div class="divide-y divide-[var(--gf-border)] rounded-xl border border-[var(--gf-border)] bg-[var(--gf-surface)]">
                <article
                    v-for="repo in result.items"
                    :key="repo.id"
                    class="flex flex-wrap items-center justify-between gap-3 p-4"
                >
                    <div class="min-w-0 flex-1 space-y-1">
                        <div class="flex flex-wrap items-center gap-2">
                            <router-link
                                :to="{ name: 'projectRepository', params: { organizationId: repo.organizationId, projectId: repo.projectId } }"
                                class="text-sm font-semibold text-[var(--gf-brand)] hover:underline"
                            >
                                {{ repo.organizationName }} / {{ repo.name }}
                            </router-link>
                            <GfBadge :tone="repo.historyIsComplete ? 'brand' : 'neutral'">
                                {{ repo.historyIsComplete ? t('workspace.profile.repositoriesTab.historyComplete') : t('workspace.profile.repositoriesTab.historySyncing') }}
                            </GfBadge>
                        </div>
                        <div class="flex flex-wrap items-center gap-x-3 gap-y-1 font-mono text-[11px] text-[var(--gf-text-muted)]">
                            <span>{{ repo.defaultBranch }}</span>
                            <span>· {{ t('workspace.profile.repositoriesTab.commitsSummary', { user: formatLocaleNumber(repo.userCommitCount), total: formatLocaleNumber(repo.commitCount) }) }}</span>
                            <span v-if="repo.lastSyncedAt">· {{ formatLocaleDate(repo.lastSyncedAt) }}</span>
                        </div>
                    </div>

                    <button
                        v-if="canStar"
                        type="button"
                        class="workspace-button min-h-8 gap-1.5 px-3 text-xs"
                        :disabled="starBusy[repo.id]"
                        @click="toggleStar(repo)"
                    >
                        <i class="bi" :class="repo.isStarredByViewer ? 'bi-star-fill text-amber-500' : 'bi-star'" aria-hidden="true" />
                        <span>{{ repo.starsCount }}</span>
                    </button>
                </article>
            </div>

            <div class="flex items-center justify-between text-xs text-[var(--gf-text-muted)]">
                <span>{{ t('workspace.profile.paginationSummary', { shown: result.items.length, total: result.totalCount, page: result.page }) }}</span>
                <div class="flex gap-2">
                    <button type="button" class="workspace-button text-xs" :disabled="result.page <= 1" @click="load(result.page - 1)">
                        {{ t('common.actions.previous') }}
                    </button>
                    <button type="button" class="workspace-button text-xs" :disabled="!result.hasMore" @click="load(result.page + 1)">
                        {{ t('common.actions.next') }}
                    </button>
                </div>
            </div>
        </template>

        <p v-else class="gf-card-elevated p-5 text-xs text-[var(--gf-text-muted)]">
            {{ t('workspace.profile.repositoriesTab.empty') }}
        </p>
    </section>
</template>
