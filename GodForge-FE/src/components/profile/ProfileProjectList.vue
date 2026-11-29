<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    profileApi,
    type ProfilePagedResult,
    type ProfileProjectCard,
} from '@/api/profile.api';
import { formatLocaleDate } from '@/i18n';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import { formatVisibilityLabel } from '@/i18n/labels';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';

const props = defineProps<{
    username?: string | null;
    canStar: boolean;
}>();

const emit = defineEmits<{
    openProject: [card: ProfileProjectCard];
    starToggled: [payload: { projectId: string; starred: boolean; starsCount: number }];
}>();

const { t } = useI18n();

const page = ref(1);
const search = ref('');
const sort = ref<'updated' | 'name' | 'stars'>('updated');
const ownership = ref<'all' | 'owned' | 'contributed'>('all');
const status = ref<'all' | 'active' | 'archived'>('all');

const result = ref<ProfilePagedResult<ProfileProjectCard> | null>(null);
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
            ownership: ownership.value,
            status: status.value,
        };
        const data = props.username
            ? (await profileApi.getProjectsByUsername(props.username, params)).data
            : (await profileApi.getMyProjects(params)).data;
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
watch([sort, ownership, status], () => void load(1));

async function toggleStar(card: ProfileProjectCard) {
    if (!props.canStar) return;
    starBusy.value[card.id] = true;
    error.value = null;
    try {
        const res = card.isStarredByViewer
            ? (await profileApi.unstarProject(card.id)).data
            : (await profileApi.starProject(card.id)).data;
        if (result.value) {
            result.value = {
                ...result.value,
                items: result.value.items.map(p => (p.id === card.id ? { ...p, isStarredByViewer: res.starred, starsCount: res.starsCount } : p)),
            };
        }
        emit('starToggled', { projectId: card.id, starred: res.starred, starsCount: res.starsCount });
    } catch (cause) {
        error.value = resolveUserFacingError(cause);
    } finally {
        starBusy.value[card.id] = false;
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
                :placeholder="t('workspace.dashboard.searchProjects')"
            />
            <select v-model="ownership" class="workspace-input w-auto text-xs" :aria-label="t('workspace.profile.projectsTab.ownershipAria')">
                <option value="all">{{ t('workspace.profile.projectsTab.ownerAll') }}</option>
                <option value="owned">{{ t('workspace.profile.projectsTab.ownerOwned') }}</option>
                <option value="contributed">{{ t('workspace.profile.projectsTab.ownerContributed') }}</option>
            </select>
            <select v-model="status" class="workspace-input w-auto text-xs" :aria-label="t('workspace.profile.projectsTab.statusAria')">
                <option value="all">{{ t('workspace.profile.projectsTab.statusAll') }}</option>
                <option value="active">{{ t('workspace.profile.projectsTab.statusActive') }}</option>
                <option value="archived">{{ t('workspace.profile.projectsTab.statusArchived') }}</option>
            </select>
            <select v-model="sort" class="workspace-input w-auto text-xs" :aria-label="t('workspace.profile.projectsTab.sortAria')">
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
                    v-for="card in result.items"
                    :key="card.id"
                    class="flex flex-wrap items-center justify-between gap-3 p-4"
                >
                    <div class="min-w-0 flex-1 space-y-1">
                        <div class="flex flex-wrap items-center gap-2">
                            <button type="button" class="text-sm font-semibold text-[var(--gf-brand)] hover:underline" @click="emit('openProject', card)">
                                {{ card.name }}
                            </button>
                            <GfBadge tone="neutral">{{ formatVisibilityLabel(card.visibility) }}</GfBadge>
                            <GfBadge v-if="card.hasContributed" tone="brand">{{ t('workspace.profile.projectsTab.contributedBadge') }}</GfBadge>
                        </div>
                        <p v-if="card.description" class="text-xs text-[var(--gf-text-secondary)]">{{ card.description }}</p>
                        <p class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                            Godot {{ card.godotVersion }} · {{ card.organizationName }} · {{ formatLocaleDate(card.updatedAt) }}
                        </p>
                    </div>
                    <button
                        v-if="canStar"
                        type="button"
                        class="workspace-button min-h-8 gap-1.5 px-3 text-xs"
                        :disabled="starBusy[card.id]"
                        @click="toggleStar(card)"
                    >
                        <i class="bi" :class="card.isStarredByViewer ? 'bi-star-fill text-amber-500' : 'bi-star'" aria-hidden="true" />
                        <span>{{ card.starsCount }}</span>
                    </button>
                    <span v-else class="inline-flex items-center gap-1 font-mono text-xs text-[var(--gf-text-muted)]">
                        <i class="bi bi-star" aria-hidden="true" />
                        {{ card.starsCount }}
                    </span>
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
            {{ t('workspace.profile.noProjectsYet') }}
        </p>
    </section>
</template>
