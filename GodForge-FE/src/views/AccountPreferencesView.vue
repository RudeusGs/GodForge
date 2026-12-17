<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onMounted, onScopeDispose, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { settingsApi, type UserPreferences, type UserPreferencesInput } from '@/api/settings.api';
import { deliveryApi, type NotificationPreferenceItem } from '@/api/delivery.api';
import { extractErrorCode, workspaceError } from '@/features/workspace/workspaceState';
import { applyTheme } from '@/features/theme';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import StudioLanguageSwitcher from '@/components/studio/StudioLanguageSwitcher.vue';

const { t, te } = useI18n();
const persisted = ref<UserPreferences>();
const form = ref<UserPreferencesInput>();
const loading = ref(true);
const saving = ref(false);
const error = ref('');
const feedback = ref('');
const conflict = ref(false);
const categoryPrefs = ref<NotificationPreferenceItem[]>([]);
const savingCategories = ref(false);
const categoryFeedback = ref('');
let disposed = false;
let generation = 0;
onScopeDispose(() => { disposed = true; generation++; });

function input(value: UserPreferences): UserPreferencesInput {
    return { theme: value.theme, notificationInApp: value.notificationInApp, notificationEmail: value.notificationEmail, notificationDigest: value.notificationDigest, version: value.version };
}

const dirty = computed(() => !!form.value && !!persisted.value && JSON.stringify(form.value) !== JSON.stringify(input(persisted.value)));

async function load() {
    if (saving.value) return;
    const current = ++generation;
    loading.value = true; error.value = ''; feedback.value = '';
    try {
        const result = (await settingsApi.getPreferences()).data;
        if (disposed || current !== generation) return;
        persisted.value = result; form.value = input(result); conflict.value = false; applyTheme(result.theme);
    } catch (cause) { if (!disposed && current === generation) error.value = workspaceError(cause); }
    finally { if (!disposed && current === generation) loading.value = false; }
}

function revert() {
    if (!persisted.value || saving.value) return;
    form.value = input(persisted.value); feedback.value = ''; error.value = '';
}

async function save() {
    if (!form.value || !dirty.value || saving.value || conflict.value) return;
    if (!['light', 'dark'].includes(form.value.theme) || !['off', 'daily', 'weekly'].includes(form.value.notificationDigest)) {
        error.value = messageCatalog.global.t('feedback.chooseASupportedThemeAndDigest'); return;
    }
    const current = ++generation;
    saving.value = true; error.value = ''; feedback.value = '';
    try {
        const result = (await settingsApi.updatePreferences({ ...form.value })).data;
        if (disposed || current !== generation) return;
        persisted.value = result; form.value = input(result); applyTheme(result.theme); feedback.value = messageCatalog.global.t('feedback.preferencesSaved');
    } catch (cause) {
        if (disposed || current !== generation) return;
        conflict.value = extractErrorCode(cause) === 'CONCURRENCY_CONFLICT';
        error.value = conflict.value ? messageCatalog.global.t('feedback.preferencesChangedInAnotherSessionYourEdits') : workspaceError(cause);
    } finally { if (!disposed && current === generation) saving.value = false; }
}

async function loadCategoryPrefs() {
    try {
        const res = await deliveryApi.getNotificationPreferences();
        if (!disposed) categoryPrefs.value = res.data ?? [];
    } catch {
        // Optional progressive enhancement; core preferences still work cleanly.
    }
}

async function saveCategoryPrefs() {
    if (savingCategories.value || categoryPrefs.value.length === 0) return;
    savingCategories.value = true;
    categoryFeedback.value = '';
    try {
        const res = await deliveryApi.updateNotificationPreferences(categoryPrefs.value);
        if (!disposed) {
            categoryPrefs.value = res.data ?? categoryPrefs.value;
            categoryFeedback.value = t('delivery.ownerDashboard.notifPrefsSaved');
        }
    } catch (cause) {
        if (!disposed) error.value = workspaceError(cause);
    } finally {
        if (!disposed) savingCategories.value = false;
    }
}

onMounted(() => {
    void load();
    void loadCategoryPrefs();
});
</script>

<template>
        <section>
            <p class="font-mono text-xs font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('common.nav.accountPreferences') }}</p>
            <h1 class="mt-1 text-2xl font-bold tracking-tight sm:text-3xl">{{ $t('ui.accountPreferences') }}</h1>
            <p class="my-3 text-sm text-[var(--gf-text-secondary)]">{{ $t('ui.themeAppliesAcrossTheWorkspaceAndAccount') }}</p>

            <p v-if="error" role="alert" class="my-4 rounded-xl border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] p-3.5 text-sm text-[var(--gf-danger)]">{{ error }}</p>
            <p v-if="feedback" role="status" class="my-4 rounded-xl border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] p-3.5 text-sm text-[var(--gf-text)]">{{ feedback }}</p>

            <ResourceState :loading="loading" :error="!persisted ? error : ''" @retry="load">
                <form v-if="form && persisted" class="workspace-panel space-y-5" @submit.prevent="save">
                    <fieldset :disabled="saving" class="space-y-5">
                        <div>
                            <label for="preference-theme" class="block text-sm font-medium">{{ $t('ui.theme') }}</label>
                            <select id="preference-theme" v-model="form.theme" class="workspace-input">
                                <option value="light">{{ t('common.theme.light') }}</option>
                                <option value="dark">{{ t('common.theme.dark') }}</option>
                            </select>
                        </div>
                        <div class="space-y-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-4">
                            <label class="flex items-center gap-3 text-sm"><input v-model="form.notificationInApp" type="checkbox" /> {{ $t('ui.inAppNotificationsPreference') }}</label>
                            <label class="flex items-center gap-3 text-sm"><input v-model="form.notificationEmail" type="checkbox" /> {{ $t('ui.emailNotificationsPreference') }}</label>
                        </div>
                        <div>
                            <label for="preference-digest" class="block text-sm font-medium">{{ $t('ui.notificationDigest') }}</label>
                            <select id="preference-digest" v-model="form.notificationDigest" class="workspace-input">
                                <option value="off">{{ $t('ui.off') }}</option>
                                <option value="daily">{{ $t('ui.daily') }}</option>
                                <option value="weekly">{{ $t('ui.weekly') }}</option>
                            </select>
                        </div>
                        <div class="flex items-center justify-between border-t border-[var(--gf-border)] pt-4 text-xs text-[var(--gf-text-secondary)]">
                            <span class="font-mono">{{ $t('ui.version') }} {{ persisted.version }} · {{ dirty ? $t('feedback.unsavedChanges') : $t('feedback.allChangesSaved') }}</span>
                            <GfBadge :tone="dirty ? 'warning' : 'success'">{{ dirty ? t('common.status.modified') : t('common.status.synced') }}</GfBadge>
                        </div>
                        <div class="flex flex-wrap gap-2.5">
                            <button class="gf-btn-primary" :disabled="!dirty || conflict">{{ saving ? t('common.actions.saving') : $t('feedback.savePreferences') }}</button>
                            <button type="button" class="workspace-button" :disabled="!dirty" @click="revert">{{ $t('ui.revertUnsavedEdits') }}</button>
                            <button type="button" class="workspace-button" @click="load">{{ $t('ui.loadCurrentPreferences') }}</button>
                        </div>
                    </fieldset>
                </form>
            </ResourceState>

            <!-- Per-Event Delivery & Collaboration Notification Categories -->
            <section v-if="categoryPrefs.length > 0" class="workspace-panel mt-5 space-y-3">
                <div class="flex flex-wrap items-center justify-between gap-2">
                    <div>
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('delivery.ownerDashboard.notifPrefsTitle') }}</h2>
                        <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.ownerDashboard.notifPrefsDesc') }}</p>
                    </div>
                    <button type="button" class="gf-btn-primary text-xs" :disabled="savingCategories" @click="saveCategoryPrefs">
                        {{ savingCategories ? t('common.actions.saving') : t('common.actions.save') }}
                    </button>
                </div>
                <p v-if="categoryFeedback" role="status" class="rounded-lg bg-[var(--gf-brand-soft)] px-3 py-2 text-xs text-[var(--gf-text)]">{{ categoryFeedback }}</p>
                <div class="divide-y divide-[var(--gf-border)] rounded-lg border border-[var(--gf-border)]">
                    <div v-for="pref in categoryPrefs" :key="pref.eventType" class="flex flex-wrap items-center justify-between gap-3 px-3.5 py-2.5 text-xs">
                        <div>
                            <span class="font-medium text-[var(--gf-text)]">
                                {{ te(`notifications.events.${pref.eventType}.label`) ? t(`notifications.events.${pref.eventType}.label`) : pref.eventType.replace(/_/g, ' ') }}
                            </span>
                            <span class="ml-2 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ pref.eventType }}</span>
                        </div>
                        <div class="flex items-center gap-4">
                            <label class="flex items-center gap-1.5 text-[var(--gf-text-secondary)]">
                                <input v-model="pref.inApp" type="checkbox" />
                                {{ t('delivery.ownerDashboard.notifInApp') }}
                            </label>
                            <label class="flex items-center gap-1.5 text-[var(--gf-text-secondary)]">
                                <input v-model="pref.email" type="checkbox" />
                                {{ t('delivery.ownerDashboard.notifEmail') }}
                            </label>
                        </div>
                    </div>
                </div>
            </section>

            <!-- Client-persisted Language Switcher (outside the strict 4-label backend preferences form) -->
            <section class="workspace-panel mt-5 flex flex-wrap items-center justify-between gap-4">
                <div>
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('common.language.label') }}</h2>
                    <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('common.language.savedLocalNote') }}</p>
                </div>
                <StudioLanguageSwitcher />
            </section>
        </section>

</template>
