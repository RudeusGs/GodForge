<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    profileApi,
    type ProfilePagedResult,
    type ProfileStarItem,
} from '@/api/profile.api';
import { formatLocaleDate } from '@/i18n';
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
const result = ref<ProfilePagedResult<ProfileStarItem> | null>(null);
const loading = ref(true);
const busy = ref<Record<string, boolean>>({});
const error = ref<UserFacingError | null>(null);

let reqSeq = 0;

async function load(targetPage = page.value) {
    const seq = ++reqSeq;
    page.value = targetPage;
    loading.value = true;
    error.value = null;
    try {
        const params = { page: targetPage, pageSize: 20, q: search.value.trim() || undefined };
        const data = props.username
            ? (await profileApi.getStarsByUsername(props.username, params)).data
            : (await profileApi.getMyStars(params)).data;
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

async function toggleStar(item: ProfileStarItem) {
    if (!props.canStar) return;
    const key = item.kind === 'project' ? `p:${item.project?.id}` : `r:${item.repository?.id}`;
    busy.value[key] = true;
    error.value = null;
    try {
        if (item.kind === 'project' && item.project) {
            const res = item.project.isStarredByViewer
                ? (await profileApi.unstarProject(item.project.id)).data
                : (await profileApi.starProject(item.project.id)).data;
            item.project.isStarredByViewer = res.starred;
            item.project.starsCount = res.starsCount;
        } else if (item.kind === 'repository' && item.repository) {
            const res = item.repository.isStarredByViewer
                ? (await profileApi.unstarRepository(item.repository.id)).data
                : (await profileApi.starRepository(item.repository.id)).data;
            item.repository.isStarredByViewer = res.starred;
            item.repository.starsCount = res.starsCount;
        }
    } catch (cause) {
        error.value = resolveUserFacingError(cause);
    } finally {
        busy.value[key] = false;
    }
}
</script>

<template>
    <section class="space-y-4">
        <form class="flex gap-2" @submit.prevent="load(1)">
            <input
                v-model="search"
                type="search"
                class="workspace-input max-w-md flex-1 text-xs"
                :placeholder="t('workspace.profile.social.searchStarsPlaceholder')"
            />
            <button type="submit" class="workspace-button text-xs">{{ t('common.actions.search') }}</button>
        </form>

        <GfErrorBanner v-if="error" :error="error" @retry="load(page)" />

        <p v-else-if="loading" class="gf-card-elevated p-5 text-xs text-[var(--gf-text-muted)]">
            {{ t('common.shell.loading') }}
        </p>

        <template v-else-if="result && result.items.length">
            <div class="divide-y divide-[var(--gf-border)] rounded-xl border border-[var(--gf-border)] bg-[var(--gf-surface)]">
                <article
                    v-for="(item, idx) in result.items"
                    :key="`${item.kind}-${item.project?.id ?? item.repository?.id ?? idx}`"
                    class="flex flex-wrap items-center justify-between gap-3 p-4"
                >
                    <div v-if="item.project" class="min-w-0 flex-1 space-y-1">
                        <div class="flex flex-wrap items-center gap-2">
                            <router-link
                                :to="{ name: 'projectDetail', params: { organizationId: item.project.organizationId, projectId: item.project.id } }"
                                class="text-sm font-semibold text-[var(--gf-brand)] hover:underline"
                            >
                                {{ item.project.name }}
                            </router-link>
                            <GfBadge tone="neutral">{{ t('common.nav.projects') }}</GfBadge>
                        </div>
                        <p v-if="item.project.description" class="text-xs text-[var(--gf-text-secondary)]">{{ item.project.description }}</p>
                        <p class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                            {{ item.project.organizationName }} · Godot {{ item.project.godotVersion }} · {{ formatLocaleDate(item.starredAt) }}
                        </p>
                    </div>

                    <div v-else-if="item.repository" class="min-w-0 flex-1 space-y-1">
                        <div class="flex flex-wrap items-center gap-2">
                            <router-link
                                :to="{ name: 'projectRepository', params: { organizationId: item.repository.organizationId, projectId: item.repository.projectId } }"
                                class="text-sm font-semibold text-[var(--gf-brand)] hover:underline"
                            >
                                {{ item.repository.organizationName }} / {{ item.repository.name }}
                            </router-link>
                            <GfBadge tone="brand">{{ t('workspace.profile.tabs.repositories') }}</GfBadge>
                        </div>
                        <p class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                            {{ item.repository.projectName }} · {{ item.repository.defaultBranch }} · {{ formatLocaleDate(item.starredAt) }}
                        </p>
                    </div>

                    <button
                        v-if="canStar"
                        type="button"
                        class="workspace-button min-h-8 gap-1.5 px-3 text-xs"
                        :disabled="busy[item.kind === 'project' ? `p:${item.project?.id}` : `r:${item.repository?.id}`]"
                        @click="toggleStar(item)"
                    >
                        <i
                            class="bi"
                            :class="(item.project?.isStarredByViewer ?? item.repository?.isStarredByViewer) ? 'bi-star-fill text-amber-500' : 'bi-star'"
                            aria-hidden="true"
                        />
                        <span>{{ item.project?.starsCount ?? item.repository?.starsCount ?? 0 }}</span>
                    </button>
                </article>
            </div>

            <div class="flex items-center justify-between text-xs text-[var(--gf-text-muted)]">
                <span>{{ t('workspace.profile.paginationSummary', { shown: result.items.length, total: result.totalCount, page: result.page }) }}</span>
                <div class="flex gap-2">
                    <button type="button" class="workspace-button text-xs" :disabled="result.page <= 1" @click="load(result.page - 1)">{{ t('common.actions.previous') }}</button>
                    <button type="button" class="workspace-button text-xs" :disabled="!result.hasMore" @click="load(result.page + 1)">{{ t('common.actions.next') }}</button>
                </div>
            </div>
        </template>

        <p v-else class="gf-card-elevated p-5 text-xs text-[var(--gf-text-muted)]">
            {{ t('workspace.profile.social.noStars') }}
        </p>
    </section>
</template>
