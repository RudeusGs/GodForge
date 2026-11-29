<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    profileApi,
    resolveAvatarSrc,
    type ProfilePagedResult,
    type ProfileUserSummary,
} from '@/api/profile.api';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';

const props = defineProps<{
    username?: string | null;
    canFollow: boolean;
    currentUserId?: string | null;
}>();

const { t } = useI18n();

const page = ref(1);
const search = ref('');
const result = ref<ProfilePagedResult<ProfileUserSummary> | null>(null);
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
            ? (await profileApi.getFollowingByUsername(props.username, params)).data
            : (await profileApi.getMyFollowing(params)).data;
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

async function toggleFollow(user: ProfileUserSummary) {
    if (!user.username) return;
    busy.value[user.userId] = true;
    error.value = null;
    try {
        const res = user.isFollowedByViewer
            ? (await profileApi.unfollowUser(user.username)).data
            : (await profileApi.followUser(user.username)).data;
        if (result.value) {
            result.value = {
                ...result.value,
                items: result.value.items.map(u => (u.userId === user.userId ? { ...u, isFollowedByViewer: res.following } : u)),
            };
        }
    } catch (cause) {
        error.value = resolveUserFacingError(cause);
    } finally {
        busy.value[user.userId] = false;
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
                :placeholder="t('workspace.profile.social.searchUsersPlaceholder')"
            />
            <button type="submit" class="workspace-button text-xs">{{ t('common.actions.search') }}</button>
        </form>

        <GfErrorBanner v-if="error" :error="error" @retry="load(page)" />

        <p v-else-if="loading" class="gf-card-elevated p-5 text-xs text-[var(--gf-text-muted)]">
            {{ t('common.shell.loading') }}
        </p>

        <template v-else-if="result && result.items.length">
            <div class="divide-y divide-[var(--gf-border)] rounded-xl border border-[var(--gf-border)] bg-[var(--gf-surface)]">
                <article v-for="user in result.items" :key="user.userId" class="flex flex-wrap items-center justify-between gap-3 p-4">
                    <div class="flex min-w-0 items-center gap-3">
                        <img
                            v-if="resolveAvatarSrc(user.avatarUrl)"
                            :src="resolveAvatarSrc(user.avatarUrl)!"
                            :alt="user.displayName"
                            class="h-10 w-10 rounded-full border border-[var(--gf-border)] object-cover"
                        />
                        <div v-else class="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-[var(--gf-brand-soft)] text-sm font-bold text-[var(--gf-brand)]">
                            {{ user.displayName.slice(0, 1).toUpperCase() }}
                        </div>
                        <div class="min-w-0">
                            <router-link
                                v-if="user.username"
                                :to="{ name: 'userProfile', params: { username: user.username } }"
                                class="block truncate text-sm font-semibold text-[var(--gf-brand)] hover:underline"
                            >
                                {{ user.displayName }}
                            </router-link>
                            <span v-else class="block truncate text-sm font-semibold text-[var(--gf-text)]">{{ user.displayName }}</span>
                            <p v-if="user.username" class="font-mono text-xs text-[var(--gf-text-muted)]">@{{ user.username }}</p>
                            <p v-if="user.bio" class="mt-0.5 line-clamp-1 text-xs text-[var(--gf-text-secondary)]">{{ user.bio }}</p>
                        </div>
                    </div>

                    <button
                        v-if="canFollow && user.username && user.userId !== currentUserId"
                        type="button"
                        class="text-xs"
                        :class="user.isFollowedByViewer ? 'workspace-button' : 'gf-btn-primary'"
                        :disabled="busy[user.userId]"
                        @click="toggleFollow(user)"
                    >
                        {{ user.isFollowedByViewer ? t('workspace.profile.unfollowBtn') : t('workspace.profile.followBtn') }}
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
            {{ t('workspace.profile.social.noFollowing') }}
        </p>
    </section>
</template>
