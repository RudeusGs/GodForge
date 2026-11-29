<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    profileApi,
    resolveAvatarSrc,
    type ProfileSocialLink,
    type UserProfile,
    type UsernameAvailability,
} from '@/api/profile.api';
import { formatLocaleDate } from '@/i18n';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import { isSafeHttpUrl } from '@/features/profile/safeMarkdown';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';

const COMMON_TIMEZONES = [
    'UTC',
    'Asia/Ho_Chi_Minh',
    'Asia/Bangkok',
    'Asia/Singapore',
    'Asia/Tokyo',
    'Asia/Seoul',
    'Europe/London',
    'Europe/Berlin',
    'America/New_York',
    'America/Chicago',
    'America/Los_Angeles',
    'Australia/Sydney',
];

const props = defineProps<{
    profile: UserProfile;
    canFollow: boolean;
    followBusy?: boolean;
}>();

const emit = defineEmits<{
    updated: [profile: UserProfile];
    usernameChanged: [username: string];
    toggleFollow: [];
    openTab: [tab: 'followers' | 'following' | 'stars'];
}>();

const { t } = useI18n();

const editingProfile = ref(false);
const editingUsername = ref(false);
const busy = ref(false);
const avatarBusy = ref(false);
const formError = ref<UserFacingError | null>(null);
const localNotice = ref('');

// Form refs
const formDisplayName = ref('');
const formBio = ref('');
const formCompany = ref('');
const formLocation = ref('');
const formWebsite = ref('');
const formStatusEmoji = ref('');
const formStatusMessage = ref('');
const formTimezone = ref('UTC');
const formLocale = ref('en-US');
const formVisibility = ref<'public' | 'authenticated' | 'private'>('authenticated');
const formShowPrivate = ref(false);
const formSocialLinks = ref<ProfileSocialLink[]>([]);

// Username editor refs
const usernameInput = ref('');
const usernameCheck = ref<UsernameAvailability | null>(null);
const checkingUsername = ref(false);

// Avatar preview
const avatarFileInput = ref<HTMLInputElement | null>(null);
const avatarPreviewUrl = ref<string | null>(null);

const avatarSrc = computed(() => avatarPreviewUrl.value || resolveAvatarSrc(props.profile.avatarUrl));

const safeWebsiteHref = computed(() =>
    isSafeHttpUrl(props.profile.websiteUrl, false) ? props.profile.websiteUrl!.trim() : null
);

const timezoneOptions = computed(() => {
    const current = props.profile.timezone?.trim();
    if (current && !COMMON_TIMEZONES.includes(current)) {
        return [current, ...COMMON_TIMEZONES];
    }
    return COMMON_TIMEZONES;
});

function syncForm(p: UserProfile) {
    formDisplayName.value = p.displayName ?? '';
    formBio.value = p.bio ?? '';
    formCompany.value = p.companyName ?? '';
    formLocation.value = p.location ?? '';
    formWebsite.value = p.websiteUrl ?? '';
    formStatusEmoji.value = p.statusEmoji ?? '';
    formStatusMessage.value = p.statusMessage ?? '';
    formTimezone.value = p.timezone || 'UTC';
    formLocale.value = p.locale || 'en-US';
    formVisibility.value = (p.profileVisibility as 'public' | 'authenticated' | 'private') || 'authenticated';
    formShowPrivate.value = p.showPrivateContributions;
    formSocialLinks.value = (p.socialLinks ?? []).map(l => ({ ...l }));
    usernameInput.value = p.username ?? '';
}

watch(() => props.profile, (p) => syncForm(p), { immediate: true });

function addSocialLink() {
    if (formSocialLinks.value.length < 6) {
        formSocialLinks.value.push({ label: '', url: '' });
    }
}

function removeSocialLink(index: number) {
    formSocialLinks.value.splice(index, 1);
}

async function saveProfile() {
    busy.value = true;
    formError.value = null;
    localNotice.value = '';
    try {
        const cleanedLinks = formSocialLinks.value
            .map(l => ({ label: l.label.trim(), url: l.url.trim() }))
            .filter(l => l.label && l.url);

        const updated = (await profileApi.updateProfile({
            displayName: formDisplayName.value.trim() || null,
            bio: formBio.value.trim() || null,
            companyName: formCompany.value.trim() || null,
            location: formLocation.value.trim() || null,
            websiteUrl: formWebsite.value.trim() || null,
            socialLinks: cleanedLinks,
            statusEmoji: formStatusEmoji.value.trim() || null,
            statusMessage: formStatusMessage.value.trim() || null,
            timezone: formTimezone.value,
            locale: formLocale.value,
            profileVisibility: formVisibility.value,
            showPrivateContributions: formShowPrivate.value,
        })).data;
        editingProfile.value = false;
        localNotice.value = t('workspace.profile.profileSaved');
        emit('updated', updated);
    } catch (cause) {
        formError.value = resolveUserFacingError(cause);
    } finally {
        busy.value = false;
    }
}

async function checkUsernameAvailability() {
    const candidate = usernameInput.value.trim();
    if (!candidate) {
        usernameCheck.value = null;
        return;
    }
    checkingUsername.value = true;
    try {
        usernameCheck.value = (await profileApi.checkUsername(candidate)).data;
    } catch {
        usernameCheck.value = null;
    } finally {
        checkingUsername.value = false;
    }
}

async function saveUsername() {
    const candidate = usernameInput.value.trim();
    if (!candidate) return;
    busy.value = true;
    formError.value = null;
    localNotice.value = '';
    try {
        const res = (await profileApi.updateUsername(candidate)).data;
        editingUsername.value = false;
        usernameCheck.value = null;
        localNotice.value = t('workspace.profile.usernameSaved');
        emit('usernameChanged', res.username);
    } catch (cause) {
        formError.value = resolveUserFacingError(cause);
    } finally {
        busy.value = false;
    }
}

async function onAvatarSelected(event: Event) {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;

    if (file.size > 2 * 1024 * 1024) {
        formError.value = resolveUserFacingError({ response: { status: 400, data: { error: { code: 'PROFILE_AVATAR_INVALID' } } } });
        return;
    }

    const preview = URL.createObjectURL(file);
    avatarPreviewUrl.value = preview;
    avatarBusy.value = true;
    formError.value = null;
    try {
        const updated = (await profileApi.uploadAvatar(file)).data;
        localNotice.value = t('workspace.profile.avatar.uploaded');
        emit('updated', updated);
    } catch (cause) {
        formError.value = resolveUserFacingError(cause);
    } finally {
        avatarBusy.value = false;
        URL.revokeObjectURL(preview);
        avatarPreviewUrl.value = null;
    }
}

async function removeAvatar() {
    avatarBusy.value = true;
    formError.value = null;
    try {
        const updated = (await profileApi.removeAvatar()).data;
        localNotice.value = t('workspace.profile.avatar.removed');
        emit('updated', updated);
    } catch (cause) {
        formError.value = resolveUserFacingError(cause);
    } finally {
        avatarBusy.value = false;
    }
}
</script>

<template>
    <aside class="space-y-4">
        <div class="gf-card-elevated space-y-4 p-5">
            <!-- Avatar & Identity -->
            <div class="flex items-center gap-3.5 lg:flex-col lg:items-start">
                <div class="relative">
                    <img
                        v-if="avatarSrc"
                        :src="avatarSrc"
                        :alt="profile.displayName"
                        class="h-24 w-24 rounded-full border border-[var(--gf-border-strong)] object-cover"
                    />
                    <div
                        v-else
                        class="flex h-24 w-24 shrink-0 items-center justify-center rounded-full border border-[var(--gf-border-strong)] bg-[var(--gf-brand-soft)] text-3xl font-bold text-[var(--gf-brand)]"
                    >
                        {{ (profile.displayName || 'U').slice(0, 1).toUpperCase() }}
                    </div>

                    <input
                        ref="avatarFileInput"
                        type="file"
                        accept="image/png,image/jpeg,image/webp,image/gif"
                        class="hidden"
                        @change="onAvatarSelected"
                    />
                </div>

                <div class="min-w-0 flex-1">
                    <h1 class="truncate text-xl font-bold text-[var(--gf-text)]">{{ profile.displayName }}</h1>
                    <div class="mt-0.5 flex flex-wrap items-center gap-1.5">
                        <span v-if="profile.username" class="font-mono text-sm text-[var(--gf-text-muted)]">@{{ profile.username }}</span>
                        <button
                            v-if="profile.isOwner"
                            type="button"
                            class="text-[11px] font-medium text-[var(--gf-brand)] hover:underline"
                            @click="editingUsername = !editingUsername"
                        >
                            {{ editingUsername ? t('common.actions.cancel') : t('workspace.profile.editUsernameBtn') }}
                        </button>
                    </div>
                </div>
            </div>

            <!-- Avatar Controls (Owner) -->
            <div v-if="profile.isOwner" class="flex flex-wrap gap-2">
                <button
                    type="button"
                    class="workspace-button min-h-7 px-2.5 text-[11px]"
                    :disabled="avatarBusy"
                    @click="avatarFileInput?.click()"
                >
                    <i class="bi bi-camera mr-1" aria-hidden="true" />
                    {{ avatarBusy ? t('common.shell.loading') : t('workspace.profile.avatar.uploadBtn') }}
                </button>
                <button
                    v-if="profile.avatarUrl"
                    type="button"
                    class="workspace-button min-h-7 px-2.5 text-[11px] text-red-600 dark:text-red-400"
                    :disabled="avatarBusy"
                    @click="removeAvatar"
                >
                    {{ t('workspace.profile.avatar.removeBtn') }}
                </button>
            </div>

            <GfErrorBanner v-if="formError" :error="formError" dismissible @dismiss="formError = null" />
            <p v-if="localNotice" role="status" class="rounded-md border border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] px-2.5 py-1.5 text-xs text-[var(--gf-text)]">
                {{ localNotice }}
            </p>

            <!-- Inline Username Editor (Owner) -->
            <form v-if="profile.isOwner && editingUsername" class="space-y-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs" @submit.prevent="saveUsername">
                <label class="block font-medium text-[var(--gf-text)]">
                    {{ t('workspace.profile.usernameLabel') }}
                    <div class="mt-1 flex gap-1.5">
                        <input
                            v-model="usernameInput"
                            class="workspace-input flex-1 font-mono text-xs"
                            maxlength="39"
                            required
                            @blur="checkUsernameAvailability"
                        />
                        <button type="button" class="workspace-button px-2 text-[11px]" :disabled="checkingUsername" @click="checkUsernameAvailability">
                            {{ t('workspace.profile.checkAvailabilityBtn') }}
                        </button>
                    </div>
                </label>
                <p v-if="usernameCheck" class="text-[11px]" :class="usernameCheck.available ? 'text-emerald-600 dark:text-emerald-400' : 'text-red-500'">
                    {{ usernameCheck.available ? t('workspace.profile.usernameAvailable') : t('workspace.profile.usernameUnavailable') }}
                </p>
                <div class="flex gap-2">
                    <button type="submit" class="gf-btn-primary text-xs" :disabled="busy">{{ t('common.actions.save') }}</button>
                    <button type="button" class="workspace-button text-xs" @click="editingUsername = false">{{ t('common.actions.cancel') }}</button>
                </div>
            </form>

            <!-- Status Pill -->
            <div
                v-if="profile.statusEmoji || profile.statusMessage"
                class="inline-flex items-center gap-1.5 rounded-full border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-1 text-xs text-[var(--gf-text-secondary)]"
            >
                <span v-if="profile.statusEmoji">{{ profile.statusEmoji }}</span>
                <span v-if="profile.statusMessage">{{ profile.statusMessage }}</span>
            </div>

            <!-- Bio -->
            <p v-if="profile.bio" class="whitespace-pre-line text-sm leading-relaxed text-[var(--gf-text-secondary)]">
                {{ profile.bio }}
            </p>

            <!-- Primary Action: Edit Profile or Follow -->
            <div class="flex flex-wrap gap-2">
                <button
                    v-if="profile.isOwner"
                    type="button"
                    class="workspace-button w-full justify-center text-xs"
                    @click="editingProfile = !editingProfile"
                >
                    {{ editingProfile ? t('common.actions.cancel') : t('workspace.profile.editProfileBtn') }}
                </button>
                <button
                    v-else-if="canFollow && profile.username"
                    type="button"
                    class="w-full justify-center text-xs"
                    :class="profile.isFollowedByViewer ? 'workspace-button' : 'gf-btn-primary'"
                    :disabled="followBusy"
                    @click="emit('toggleFollow')"
                >
                    {{ profile.isFollowedByViewer ? t('workspace.profile.unfollowBtn') : t('workspace.profile.followBtn') }}
                </button>
            </div>

            <!-- Clickable Social Stats -->
            <div class="flex flex-wrap items-center gap-2.5 border-t border-[var(--gf-border)] pt-3 text-xs text-[var(--gf-text-secondary)]">
                <button type="button" class="hover:text-[var(--gf-brand)]" @click="emit('openTab', 'followers')">
                    <strong class="text-[var(--gf-text)]">{{ profile.followersCount }}</strong> {{ t('workspace.profile.followers') }}
                </button>
                <span>·</span>
                <button type="button" class="hover:text-[var(--gf-brand)]" @click="emit('openTab', 'following')">
                    <strong class="text-[var(--gf-text)]">{{ profile.followingCount }}</strong> {{ t('workspace.profile.following') }}
                </button>
                <span>·</span>
                <button type="button" class="hover:text-[var(--gf-brand)]" @click="emit('openTab', 'stars')">
                    <strong class="text-[var(--gf-text)]">{{ profile.starredProjectsCount }}</strong> {{ t('workspace.profile.stars') }}
                </button>
            </div>

            <!-- Details List -->
            <ul class="space-y-2 border-t border-[var(--gf-border)] pt-3 text-xs text-[var(--gf-text-secondary)]">
                <li v-if="profile.companyName" class="flex items-center gap-2">
                    <i class="bi bi-building text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <span>{{ profile.companyName }}</span>
                </li>
                <li v-if="profile.location" class="flex items-center gap-2">
                    <i class="bi bi-geo-alt text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <span>{{ profile.location }}</span>
                </li>
                <li v-if="safeWebsiteHref" class="flex items-center gap-2">
                    <i class="bi bi-link-45deg text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <a :href="safeWebsiteHref" target="_blank" rel="noopener noreferrer" class="truncate text-[var(--gf-brand)] hover:underline">
                        {{ profile.websiteUrl }}
                    </a>
                </li>
                <li v-for="(link, idx) in profile.socialLinks" :key="idx" class="flex items-center gap-2">
                    <i class="bi bi-globe text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <a
                        v-if="isSafeHttpUrl(link.url, false)"
                        :href="link.url"
                        target="_blank"
                        rel="noopener noreferrer"
                        class="truncate text-[var(--gf-brand)] hover:underline"
                    >
                        {{ link.label }}
                    </a>
                </li>
                <li v-if="profile.email" class="flex items-center gap-2">
                    <i class="bi bi-envelope text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <span class="truncate">{{ profile.email }}</span>
                </li>
                <li class="flex items-center gap-2 text-[var(--gf-text-muted)]">
                    <i class="bi bi-calendar3" aria-hidden="true" />
                    <span>{{ t('workspace.profile.joinedOn', { date: formatLocaleDate(profile.createdAt) }) }}</span>
                </li>
            </ul>

            <!-- Organizations -->
            <div v-if="profile.organizations.length" class="border-t border-[var(--gf-border)] pt-3">
                <h2 class="mb-2 text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('common.nav.organizations') }}
                </h2>
                <div class="flex flex-wrap gap-1.5">
                    <router-link
                        v-for="org in profile.organizations"
                        :key="org.id"
                        :to="{ name: 'organizationOverview', params: { organizationId: org.id } }"
                        class="rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-1 text-xs font-medium text-[var(--gf-text)] hover:border-[var(--gf-brand)]"
                    >
                        {{ org.name }}
                    </router-link>
                </div>
            </div>
        </div>

        <!-- Inline Edit Profile Form (Preserves Timezone, Locale, Social Links & Privacy) -->
        <form
            v-if="profile.isOwner && editingProfile"
            class="gf-card-elevated space-y-3 p-4 text-xs"
            @submit.prevent="saveProfile"
        >
            <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.profile.editProfileBtn') }}</h2>
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.displayNameLabel') }}
                <input v-model="formDisplayName" class="workspace-input mt-1 w-full" maxlength="120" required />
            </label>
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.bioLabel') }}
                <textarea v-model="formBio" class="workspace-input mt-1 w-full" rows="3" maxlength="500" />
            </label>
            <div class="grid grid-cols-[72px_1fr] gap-2">
                <label class="block text-[var(--gf-text-secondary)]">
                    {{ t('workspace.profile.emojiLabel') }}
                    <input v-model="formStatusEmoji" class="workspace-input mt-1 w-full" maxlength="10" placeholder="🎮" />
                </label>
                <label class="block text-[var(--gf-text-secondary)]">
                    {{ t('workspace.profile.statusLabel') }}
                    <input v-model="formStatusMessage" class="workspace-input mt-1 w-full" maxlength="255" />
                </label>
            </div>
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.companyLabel') }}
                <input v-model="formCompany" class="workspace-input mt-1 w-full" maxlength="255" />
            </label>
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.locationLabel') }}
                <input v-model="formLocation" class="workspace-input mt-1 w-full" maxlength="255" />
            </label>
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.websiteLabel') }}
                <input v-model="formWebsite" type="url" class="workspace-input mt-1 w-full" placeholder="https://..." maxlength="2048" />
            </label>

            <!-- Social Links Editor -->
            <div class="space-y-1.5">
                <div class="flex items-center justify-between text-[var(--gf-text-secondary)]">
                    <span>{{ t('workspace.profile.socialLinksLabel') }}</span>
                    <button
                        v-if="formSocialLinks.length < 6"
                        type="button"
                        class="text-[11px] font-medium text-[var(--gf-brand)] hover:underline"
                        @click="addSocialLink"
                    >
                        + {{ t('workspace.profile.addSocialLinkBtn') }}
                    </button>
                </div>
                <div v-for="(link, idx) in formSocialLinks" :key="idx" class="grid grid-cols-[1fr_1.4fr_auto] gap-1">
                    <input v-model="link.label" class="workspace-input text-xs" :placeholder="t('workspace.profile.socialLabelPlaceholder')" maxlength="60" />
                    <input v-model="link.url" type="url" class="workspace-input text-xs" placeholder="https://..." maxlength="500" />
                    <button type="button" class="rounded border border-[var(--gf-border)] px-2 text-red-500" @click="removeSocialLink(idx)">×</button>
                </div>
            </div>

            <!-- Timezone & Locale -->
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.timezoneLabel') }}
                <select v-model="formTimezone" class="workspace-input mt-1 w-full">
                    <option v-for="tz in timezoneOptions" :key="tz" :value="tz">{{ tz }}</option>
                </select>
            </label>
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.localeLabel') }}
                <select v-model="formLocale" class="workspace-input mt-1 w-full">
                    <option value="vi-VN">Tiếng Việt (vi-VN)</option>
                    <option value="en-US">English (en-US)</option>
                </select>
            </label>

            <!-- Privacy -->
            <label class="block text-[var(--gf-text-secondary)]">
                {{ t('workspace.profile.visibilityLabel') }}
                <select v-model="formVisibility" class="workspace-input mt-1 w-full">
                    <option value="public">{{ t('workspace.profile.visPublic') }}</option>
                    <option value="authenticated">{{ t('workspace.profile.visAuthenticated') }}</option>
                    <option value="private">{{ t('workspace.profile.visPrivate') }}</option>
                </select>
            </label>
            <label class="flex items-center gap-2 text-[var(--gf-text-secondary)]">
                <input v-model="formShowPrivate" type="checkbox" />
                <span>{{ t('workspace.profile.showPrivateContributionsLabel') }}</span>
            </label>

            <div class="flex gap-2 pt-1">
                <button type="submit" class="gf-btn-primary text-xs" :disabled="busy">{{ t('common.actions.save') }}</button>
                <button type="button" class="workspace-button text-xs" @click="editingProfile = false">{{ t('common.actions.cancel') }}</button>
            </div>
        </form>
    </aside>
</template>
