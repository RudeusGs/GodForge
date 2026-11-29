<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { useAuthStore } from '@/stores/auth.store';
import {
    profileApi,
    type ContributionCalendar,
    type ContributionMonthGroup,
    type ProfilePinItem,
    type ProfileProjectCard,
    type UserProfile,
} from '@/api/profile.api';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import { formatVisibilityLabel } from '@/i18n/labels';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';
import ProfileSidebar from '@/components/profile/ProfileSidebar.vue';
import ProfileNavigation, { type ProfileTab } from '@/components/profile/ProfileNavigation.vue';
import ProfileReadme from '@/components/profile/ProfileReadme.vue';
import ProfileReadmeEditor from '@/components/profile/ProfileReadmeEditor.vue';
import ProfilePinEditor from '@/components/profile/ProfilePinEditor.vue';
import ProfileProjectList from '@/components/profile/ProfileProjectList.vue';
import ProfileRepositoryList from '@/components/profile/ProfileRepositoryList.vue';
import ContributionHeatmap from '@/components/profile/ContributionHeatmap.vue';
import ContributionActivityOverview from '@/components/profile/ContributionActivityOverview.vue';
import ContributionStatistics from '@/components/profile/ContributionStatistics.vue';
import ContributionTimeline from '@/components/profile/ContributionTimeline.vue';
import ProfileFollowers from '@/components/profile/ProfileFollowers.vue';
import ProfileFollowing from '@/components/profile/ProfileFollowing.vue';
import ProfileStars from '@/components/profile/ProfileStars.vue';

const VALID_TABS: ProfileTab[] = ['overview', 'projects', 'repositories', 'activity', 'stars', 'followers', 'following'];

const route = useRoute();
const router = useRouter();
const authStore = useAuthStore();
const { t } = useI18n();

const targetUsername = computed(() =>
    typeof route.params.username === 'string' && route.params.username.trim()
        ? route.params.username.trim()
        : null
);

const activeTab = computed<ProfileTab>(() => {
    const raw = typeof route.query.tab === 'string' ? route.query.tab.toLowerCase() : 'overview';
    return (VALID_TABS.includes(raw as ProfileTab) ? raw : 'overview') as ProfileTab;
});

const profile = ref<UserProfile | null>(null);
const loading = ref(true);
const pageError = ref<UserFacingError | null>(null);
const actionError = ref<UserFacingError | null>(null);
const notice = ref('');
const followBusy = ref(false);
const starBusy = ref<Record<string, boolean>>({});

// Owner editors
const editingReadme = ref(false);
const editingPins = ref(false);

// Synchronized contribution filter state
const contribRange = ref<'last_12_months' | 'year'>('last_12_months');
const contribYear = ref<number | null>(null);
const selectedDate = ref<string | null>(null);
const timelineCategory = ref<'all' | 'git' | 'godforge'>('all');

// Contributions & Timeline independent states
const calendar = ref<ContributionCalendar | null>(null);
const calendarLoading = ref(false);
const calendarError = ref<UserFacingError | null>(null);

const timelineGroups = ref<ContributionMonthGroup[]>([]);
const timelineCursor = ref<string | null>(null);
const timelineHasMore = ref(false);
const timelineLoading = ref(false);
const timelineLoadingMore = ref(false);
const timelineError = ref<UserFacingError | null>(null);

// Monotonic request sequence counters to prevent race conditions on fast user/year switches
let profileSeq = 0;
let contribSeq = 0;
let timelineSeq = 0;

const displayedPins = computed<ProfilePinItem[]>(() => {
    if (!profile.value) return [];
    if (profile.value.pinnedItems?.length) return profile.value.pinnedItems;
    return profile.value.projects.slice(0, 6).map((project, idx) => ({
        kind: 'project' as const,
        order: idx,
        project,
        repository: null,
    }));
});

function selectTab(tab: ProfileTab) {
    if (tab === activeTab.value) return;
    const nextQuery = { ...route.query };
    if (tab === 'overview') delete nextQuery.tab;
    else nextQuery.tab = tab;
    void router.push({ query: nextQuery });
}

async function loadProfile() {
    const seq = ++profileSeq;
    loading.value = true;
    pageError.value = null;
    actionError.value = null;
    notice.value = '';
    editingReadme.value = false;
    editingPins.value = false;
    selectedDate.value = null;
    contribRange.value = 'last_12_months';
    contribYear.value = null;

    try {
        const res = targetUsername.value
            ? (await profileApi.getProfileByUsername(targetUsername.value)).data
            : (await profileApi.getMyProfile()).data;
        if (seq !== profileSeq) return;

        profile.value = res;

        // Canonical URL resolution: /profile -> /u/:username, and legacy previous username -> canonical /u/:username
        if (route.name === 'accountProfile' && res.username) {
            void router.replace({ name: 'userProfile', params: { username: res.username }, query: route.query });
        } else if (res.redirectedFromUsername && res.username && res.username.toLowerCase() !== targetUsername.value?.toLowerCase()) {
            notice.value = t('workspace.profile.redirectedNotice', { oldUsername: res.redirectedFromUsername, username: res.username });
            void router.replace({ name: 'userProfile', params: { username: res.username }, query: route.query });
        }

        void loadContributions(seq);
        void loadTimeline(false, seq);
    } catch (cause) {
        if (seq !== profileSeq) return;
        profile.value = null;
        pageError.value = resolveUserFacingError(cause);
    } finally {
        if (seq === profileSeq) loading.value = false;
    }
}

async function loadContributions(ownerProfileSeq = profileSeq) {
    const seq = ++contribSeq;
    calendarLoading.value = true;
    calendarError.value = null;
    try {
        const opts = {
            range: contribRange.value,
            year: contribRange.value === 'year' ? contribYear.value : undefined,
            timezone: profile.value?.timezone || undefined,
        };
        const res = targetUsername.value
            ? (await profileApi.getContributionsByUsername(targetUsername.value, opts)).data
            : (await profileApi.getMyContributions(opts)).data;
        if (seq !== contribSeq || ownerProfileSeq !== profileSeq) return;
        calendar.value = res;
    } catch (cause) {
        if (seq !== contribSeq || ownerProfileSeq !== profileSeq) return;
        calendarError.value = resolveUserFacingError(cause);
    } finally {
        if (seq === contribSeq && ownerProfileSeq === profileSeq) calendarLoading.value = false;
    }
}

async function loadTimeline(append = false, ownerProfileSeq = profileSeq) {
    const seq = ++timelineSeq;
    if (append) timelineLoadingMore.value = true;
    else timelineLoading.value = true;
    timelineError.value = null;

    try {
        const opts = {
            range: contribRange.value,
            year: contribRange.value === 'year' ? contribYear.value : undefined,
            date: selectedDate.value || undefined,
            timezone: profile.value?.timezone || undefined,
            category: timelineCategory.value,
            cursor: append ? (timelineCursor.value || undefined) : undefined,
            pageSize: 20,
        };
        const res = targetUsername.value
            ? (await profileApi.getTimelineByUsername(targetUsername.value, opts)).data
            : (await profileApi.getMyTimeline(opts)).data;
        if (seq !== timelineSeq || ownerProfileSeq !== profileSeq) return;

        if (append) {
            const merged = [...timelineGroups.value];
            for (const incoming of res.groups) {
                const existing = merged.find(g => g.month === incoming.month);
                if (existing) {
                    existing.items = [...existing.items, ...incoming.items];
                    existing.totalCount += incoming.totalCount;
                } else {
                    merged.push({ ...incoming, items: [...incoming.items] });
                }
            }
            timelineGroups.value = merged;
        } else {
            timelineGroups.value = res.groups;
        }
        timelineCursor.value = res.nextCursor ?? null;
        timelineHasMore.value = res.hasMore;
    } catch (cause) {
        if (seq !== timelineSeq || ownerProfileSeq !== profileSeq) return;
        timelineError.value = resolveUserFacingError(cause);
    } finally {
        if (seq === timelineSeq && ownerProfileSeq === profileSeq) {
            timelineLoading.value = false;
            timelineLoadingMore.value = false;
        }
    }
}

function handleRangeSelect(payload: { range: 'last_12_months' | 'year'; year: number | null }) {
    contribRange.value = payload.range;
    contribYear.value = payload.year;
    selectedDate.value = null;
    void loadContributions();
    void loadTimeline(false);
}

function handleDateSelect(date: string | null) {
    selectedDate.value = date;
    void loadTimeline(false);
}

function handleCategoryChange(cat: 'all' | 'git' | 'godforge') {
    timelineCategory.value = cat;
    void loadTimeline(false);
}

watch(targetUsername, () => void loadProfile(), { immediate: true });

function handleProfileUpdated(updated: UserProfile) {
    const prevTz = profile.value?.timezone;
    profile.value = updated;
    if (prevTz !== updated.timezone) {
        void loadContributions();
        void loadTimeline(false);
    }
}

function handleUsernameChanged(newUsername: string) {
    if (profile.value) profile.value = { ...profile.value, username: newUsername };
    void router.replace({ name: 'userProfile', params: { username: newUsername }, query: route.query });
}

function handleReadmeSaved(updated: UserProfile) {
    profile.value = updated;
    editingReadme.value = false;
    notice.value = t('workspace.profile.readmeSaved');
}

function handlePinsSaved(updated: UserProfile) {
    profile.value = updated;
    editingPins.value = false;
    notice.value = t('workspace.profile.pinsSaved');
}

async function toggleFollow() {
    if (!profile.value?.username || !authStore.isAuthenticated) return;
    followBusy.value = true;
    actionError.value = null;
    try {
        const res = profile.value.isFollowedByViewer
            ? (await profileApi.unfollowUser(profile.value.username)).data
            : (await profileApi.followUser(profile.value.username)).data;
        profile.value = {
            ...profile.value,
            isFollowedByViewer: res.following,
            followersCount: res.followersCount,
        };
    } catch (cause) {
        actionError.value = resolveUserFacingError(cause);
    } finally {
        followBusy.value = false;
    }
}

async function togglePinStar(pin: ProfilePinItem) {
    if (!authStore.isAuthenticated) return;
    const key = pin.kind === 'project' ? `p:${pin.project?.id}` : `r:${pin.repository?.id}`;
    starBusy.value[key] = true;
    actionError.value = null;
    try {
        if (pin.kind === 'project' && pin.project) {
            const res = pin.project.isStarredByViewer
                ? (await profileApi.unstarProject(pin.project.id)).data
                : (await profileApi.starProject(pin.project.id)).data;
            pin.project.isStarredByViewer = res.starred;
            pin.project.starsCount = res.starsCount;
        } else if (pin.kind === 'repository' && pin.repository) {
            const res = pin.repository.isStarredByViewer
                ? (await profileApi.unstarRepository(pin.repository.id)).data
                : (await profileApi.starRepository(pin.repository.id)).data;
            pin.repository.isStarredByViewer = res.starred;
            pin.repository.starsCount = res.starsCount;
        }
    } catch (cause) {
        actionError.value = resolveUserFacingError(cause);
    } finally {
        starBusy.value[key] = false;
    }
}

function openProject(card: ProfileProjectCard) {
    void router.push({
        name: 'projectDetail',
        params: { organizationId: card.organizationId, projectId: card.id },
    });
}
</script>

<template>
    <div class="mx-auto max-w-6xl space-y-5 p-4 sm:p-6">
        <div v-if="loading" class="gf-card-elevated flex items-center gap-3 p-6 text-sm text-[var(--gf-text-secondary)]">
            <span class="h-4 w-4 animate-spin rounded-full border-2 border-[var(--gf-brand)] border-t-transparent" aria-hidden="true" />
            <span>{{ t('common.shell.loading') }}</span>
        </div>

        <GfErrorBanner v-else-if="pageError" :error="pageError" @retry="loadProfile" />

        <template v-else-if="profile">
            <GfErrorBanner
                v-if="actionError"
                :error="actionError"
                dismissible
                @retry="loadProfile"
                @dismiss="actionError = null"
            />
            <p v-if="notice" role="status" class="rounded-lg border border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-xs text-[var(--gf-text)]">
                {{ notice }}
            </p>

            <div class="grid gap-6 lg:grid-cols-[290px_minmax(0,1fr)]">
                <!-- Left Profile Sidebar -->
                <ProfileSidebar
                    :profile="profile"
                    :can-follow="authStore.isAuthenticated"
                    :follow-busy="followBusy"
                    @updated="handleProfileUpdated"
                    @username-changed="handleUsernameChanged"
                    @toggle-follow="toggleFollow"
                    @open-tab="tab => selectTab(tab)"
                />

                <!-- Right Main Content -->
                <main class="min-w-0 space-y-5">
                    <ProfileNavigation
                        :active-tab="activeTab"
                        :projects-count="profile.projectsCount"
                        :repositories-count="profile.repositoriesCount"
                        :stars-count="profile.starredProjectsCount"
                        :followers-count="profile.followersCount"
                        :following-count="profile.followingCount"
                        @select="selectTab"
                    />

                    <!-- OVERVIEW TAB -->
                    <template v-if="activeTab === 'overview'">
                        <ProfileReadmeEditor
                            v-if="editingReadme && profile.isOwner"
                            :username="profile.username"
                            :initial-markdown="profile.readmeMarkdown"
                            :version="profile.readmeVersion"
                            @saved="handleReadmeSaved"
                            @cancel="editingReadme = false"
                            @reload-requested="loadProfile"
                        />
                        <ProfileReadme
                            v-else
                            :username="profile.username"
                            :markdown="profile.readmeMarkdown"
                            :is-owner="profile.isOwner"
                            @edit="editingReadme = true"
                        />

                        <!-- Pinned Projects & Repositories -->
                        <section class="space-y-3">
                            <div class="flex flex-wrap items-center justify-between gap-2">
                                <h2 class="text-sm font-semibold text-[var(--gf-text)]">
                                    {{ profile.pinnedItems.length ? t('workspace.profile.pinnedTitle') : t('workspace.profile.popularProjectsTitle') }}
                                </h2>
                                <button
                                    v-if="profile.isOwner && (profile.projectsCount > 0 || profile.repositoriesCount > 0)"
                                    type="button"
                                    class="workspace-button min-h-7 px-2.5 text-xs"
                                    @click="editingPins = !editingPins"
                                >
                                    {{ editingPins ? t('common.actions.close') : t('workspace.profile.customizePinsBtn') }}
                                </button>
                            </div>

                            <ProfilePinEditor
                                v-if="editingPins && profile.isOwner"
                                :initial-pins="profile.pinnedItems"
                                @saved="handlePinsSaved"
                                @cancel="editingPins = false"
                            />

                            <div v-if="displayedPins.length" class="grid gap-3 sm:grid-cols-2">
                                <article
                                    v-for="(pin, idx) in displayedPins"
                                    :key="`${pin.kind}-${pin.project?.id ?? pin.repository?.id ?? idx}`"
                                    class="gf-card-elevated flex flex-col justify-between gap-3 p-4 transition hover:border-[var(--gf-brand)]/60"
                                >
                                    <template v-if="pin.project">
                                        <div class="space-y-1.5">
                                            <div class="flex items-start justify-between gap-2">
                                                <button
                                                    type="button"
                                                    class="truncate text-left text-sm font-semibold text-[var(--gf-brand)] hover:underline"
                                                    @click="openProject(pin.project)"
                                                >
                                                    {{ pin.project.name }}
                                                </button>
                                                <GfBadge tone="neutral">{{ formatVisibilityLabel(pin.project.visibility) }}</GfBadge>
                                            </div>
                                            <p v-if="pin.project.description" class="line-clamp-2 text-xs text-[var(--gf-text-secondary)]">
                                                {{ pin.project.description }}
                                            </p>
                                        </div>
                                        <div class="flex items-center justify-between gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                            <span class="font-mono">Godot {{ pin.project.godotVersion }} · {{ pin.project.organizationName }}</span>
                                            <button
                                                v-if="authStore.isAuthenticated"
                                                type="button"
                                                class="inline-flex items-center gap-1 rounded px-2 py-0.5 transition hover:bg-[var(--gf-surface-secondary)]"
                                                :class="pin.project.isStarredByViewer ? 'text-amber-500' : 'text-[var(--gf-text-muted)]'"
                                                :disabled="starBusy[`p:${pin.project.id}`]"
                                                @click="togglePinStar(pin)"
                                            >
                                                <i class="bi" :class="pin.project.isStarredByViewer ? 'bi-star-fill' : 'bi-star'" aria-hidden="true" />
                                                <span>{{ pin.project.starsCount }}</span>
                                            </button>
                                        </div>
                                    </template>

                                    <template v-else-if="pin.repository">
                                        <div class="space-y-1.5">
                                            <div class="flex items-start justify-between gap-2">
                                                <router-link
                                                    :to="{ name: 'projectRepository', params: { organizationId: pin.repository.organizationId, projectId: pin.repository.projectId } }"
                                                    class="truncate text-sm font-semibold text-[var(--gf-brand)] hover:underline"
                                                >
                                                    {{ pin.repository.organizationName }} / {{ pin.repository.name }}
                                                </router-link>
                                                <GfBadge tone="brand">{{ t('workspace.profile.tabs.repositories') }}</GfBadge>
                                            </div>
                                            <p class="text-xs text-[var(--gf-text-secondary)]">{{ pin.repository.projectName }}</p>
                                        </div>
                                        <div class="flex items-center justify-between gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                            <span class="font-mono">{{ pin.repository.defaultBranch }} · {{ pin.repository.commitCount }} commits</span>
                                            <button
                                                v-if="authStore.isAuthenticated"
                                                type="button"
                                                class="inline-flex items-center gap-1 rounded px-2 py-0.5 transition hover:bg-[var(--gf-surface-secondary)]"
                                                :class="pin.repository.isStarredByViewer ? 'text-amber-500' : 'text-[var(--gf-text-muted)]'"
                                                :disabled="starBusy[`r:${pin.repository.id}`]"
                                                @click="togglePinStar(pin)"
                                            >
                                                <i class="bi" :class="pin.repository.isStarredByViewer ? 'bi-star-fill' : 'bi-star'" aria-hidden="true" />
                                                <span>{{ pin.repository.starsCount }}</span>
                                            </button>
                                        </div>
                                    </template>
                                </article>
                            </div>
                            <p v-else class="gf-card-elevated p-5 text-xs text-[var(--gf-text-muted)]">
                                {{ t('workspace.profile.noProjectsYet') }}
                            </p>
                        </section>

                        <!-- Contribution Heatmap + Activity Overview + Statistics & Developer Insights + Timeline -->
                        <ContributionHeatmap
                            :calendar="calendar"
                            :loading="calendarLoading"
                            :error="calendarError"
                            :selected-date="selectedDate"
                            @select-range="handleRangeSelect"
                            @select-date="handleDateSelect"
                            @retry="loadContributions()"
                        />

                        <ContributionActivityOverview
                            v-if="calendar && !calendarError"
                            :overview="calendar.activityOverview"
                        />

                        <ContributionStatistics
                            v-if="calendar && !calendarError"
                            :statistics="calendar.statistics"
                            :insights="calendar.developerInsights"
                        />

                        <ContributionTimeline
                            :groups="timelineGroups"
                            :loading="timelineLoading"
                            :loading-more="timelineLoadingMore"
                            :has-more="timelineHasMore"
                            :error="timelineError"
                            :selected-date="selectedDate"
                            :category="timelineCategory"
                            @change-category="handleCategoryChange"
                            @clear-date="handleDateSelect(null)"
                            @load-more="loadTimeline(true)"
                            @retry="loadTimeline(false)"
                        />
                    </template>

                    <!-- PROJECTS TAB -->
                    <ProfileProjectList
                        v-else-if="activeTab === 'projects'"
                        :username="profile.username"
                        :can-star="authStore.isAuthenticated"
                        @open-project="openProject"
                    />

                    <!-- REPOSITORIES TAB -->
                    <ProfileRepositoryList
                        v-else-if="activeTab === 'repositories'"
                        :username="profile.username"
                        :can-star="authStore.isAuthenticated"
                    />

                    <!-- ACTIVITY TAB -->
                    <div v-else-if="activeTab === 'activity'" class="space-y-5">
                        <ContributionHeatmap
                            :calendar="calendar"
                            :loading="calendarLoading"
                            :error="calendarError"
                            :selected-date="selectedDate"
                            @select-range="handleRangeSelect"
                            @select-date="handleDateSelect"
                            @retry="loadContributions()"
                        />
                        <ContributionStatistics
                            v-if="calendar && !calendarError"
                            :statistics="calendar.statistics"
                            :insights="calendar.developerInsights"
                        />
                        <ContributionTimeline
                            :groups="timelineGroups"
                            :loading="timelineLoading"
                            :loading-more="timelineLoadingMore"
                            :has-more="timelineHasMore"
                            :error="timelineError"
                            :selected-date="selectedDate"
                            :category="timelineCategory"
                            @change-category="handleCategoryChange"
                            @clear-date="handleDateSelect(null)"
                            @load-more="loadTimeline(true)"
                            @retry="loadTimeline(false)"
                        />
                    </div>

                    <!-- STARS TAB -->
                    <ProfileStars
                        v-else-if="activeTab === 'stars'"
                        :username="profile.username"
                        :can-star="authStore.isAuthenticated"
                    />

                    <!-- FOLLOWERS TAB -->
                    <ProfileFollowers
                        v-else-if="activeTab === 'followers'"
                        :username="profile.username"
                        :can-follow="authStore.isAuthenticated"
                        :current-user-id="authStore.user?.id ?? null"
                    />

                    <!-- FOLLOWING TAB -->
                    <ProfileFollowing
                        v-else-if="activeTab === 'following'"
                        :username="profile.username"
                        :can-follow="authStore.isAuthenticated"
                        :current-user-id="authStore.user?.id ?? null"
                    />
                </main>
            </div>
        </template>
    </div>
</template>
