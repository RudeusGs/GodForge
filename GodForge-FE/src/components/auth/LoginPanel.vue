<script setup lang="ts">
import { computed, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import axios from 'axios';
import { getBrowserDeviceLabel, useAuthStore } from '../../stores/auth.store';
import AuthInput from './AuthInput.vue';
import { safeReturnTo } from '../../utils/safeReturnTo';

const router = useRouter();
const route = useRoute();
const authStore = useAuthStore();
const { t } = useI18n();

const email = ref(typeof route.query.email === 'string' ? route.query.email : '');
const password = ref('');
const loading = ref(false);
const errorMsg = ref('');
const fieldErrors = ref<{ email?: string; password?: string }>({});

const statusMsg = computed(() => {
    if (route.query.registered === 'true') return t('public.auth.login.registeredNotice');
    if (route.query.authReason === 'logout-incomplete') return t('public.auth.login.logoutIncompleteNotice');
    if (route.query.authReason === 'password-changed') return t('public.auth.login.passwordChangedNotice');
    if (route.query.authReason === 'session-revoked') return t('public.auth.login.sessionRevokedNotice');
    if (route.query.authReason === 'session-expired') return t('public.auth.login.sessionExpiredNotice');
    return '';
});

const validate = () => {
    const errors: { email?: string; password?: string } = {};
    const normalizedEmail = email.value.trim();
    if (!normalizedEmail) errors.email = t('public.auth.login.errEmailRequired');
    else if (!/^\S+@\S+\.\S+$/.test(normalizedEmail)) errors.email = t('public.auth.login.errEmailInvalid');
    if (!password.value) errors.password = t('public.auth.login.errPasswordRequired');
    fieldErrors.value = errors;
    return Object.keys(errors).length === 0;
};

const handleLogin = async () => {
    errorMsg.value = '';
    if (!validate()) return;
    try {
        loading.value = true;
        await authStore.login({ email: email.value.trim(), password: password.value, deviceName: getBrowserDeviceLabel() });
        await router.push(safeReturnTo(route.query.returnTo) ?? { name: 'dashboard' });
    } catch (error: unknown) {
        if (axios.isAxiosError(error) && error.response?.status === 429) {
            errorMsg.value = t('public.auth.login.errRateLimit');
        } else if (axios.isAxiosError(error) && !error.response) {
            errorMsg.value = t('public.auth.login.errNetwork');
        } else {
            errorMsg.value = t('public.auth.login.errInvalid');
        }
    } finally {
        loading.value = false;
    }
};
</script>

<template>
    <div class="w-full">
        <div class="mb-6">
            <span class="block font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('public.auth.login.kicker') }}</span>
            <h1 class="mt-1.5 text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('public.auth.login.title') }}</h1>
            <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('public.auth.login.subtitle') }}</p>
        </div>

        <div v-if="errorMsg" id="login-error" class="mb-4 flex items-start gap-2.5 rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]" role="alert" aria-live="polite">
            <i class="bi bi-exclamation-circle-fill mt-0.5 shrink-0" aria-hidden="true" />
            <p class="m-0">{{ errorMsg }}</p>
        </div>
        <div v-else-if="statusMsg" class="mb-4 flex items-start gap-2.5 rounded-md border border-[var(--gf-success)]/35 bg-[var(--gf-success-soft)] p-3 text-xs text-[var(--gf-success)]" role="status" aria-live="polite">
            <i class="bi bi-check-circle-fill mt-0.5 shrink-0" aria-hidden="true" />
            <p class="m-0">{{ statusMsg }}</p>
        </div>

        <form class="flex flex-col gap-4" novalidate :aria-describedby="errorMsg ? 'login-error' : undefined" @submit.prevent="handleLogin">
            <AuthInput v-model="email" id="login-email" name="email" :label="t('public.auth.login.emailLabel')" type="email" :placeholder="t('public.auth.login.emailPlaceholder')" autocomplete="email" inputmode="email" required :disabled="loading" :error="fieldErrors.email" />
            <AuthInput v-model="password" id="login-password" name="password" :label="t('public.auth.login.passwordLabel')" type="password" :placeholder="t('public.auth.login.passwordPlaceholder')" autocomplete="current-password" required :disabled="loading" :error="fieldErrors.password" />
            <div class="flex justify-end">
                <router-link to="/forgot-password" class="text-xs font-semibold text-[var(--gf-brand)] hover:underline">{{ t('public.auth.login.forgotLink') }}</router-link>
            </div>
            <button type="submit" class="gf-btn-primary min-h-10 w-full text-sm" :disabled="loading">
                <span>{{ loading ? t('public.auth.login.submitting') : t('public.auth.login.submit') }}</span>
                <span v-if="!loading" aria-hidden="true">→</span>
            </button>
        </form>

        <p class="mt-5 flex items-center justify-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
            <span class="h-1.5 w-1.5 rounded-full bg-[var(--gf-brand)]" aria-hidden="true" />
            {{ t('public.auth.login.privacyNote') }}
        </p>
    </div>
</template>
