<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onUnmounted, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { useAuthStore, RegistrationCompletedLoginFailedError } from '../../stores/auth.store';
import { authApi } from '../../api/auth/auth.api';
import AuthInput from './AuthInput.vue';
import { safeReturnTo } from '../../utils/safeReturnTo';

type RegisterFieldErrors = Partial<Record<'displayName' | 'email' | 'otp' | 'password' | 'confirmPassword', string>>;

const router = useRouter();
const route = useRoute();
const authStore = useAuthStore();
const { t } = useI18n();

const displayName = ref('');
const email = ref('');
const password = ref('');
const confirmPassword = ref('');
const otp = ref('');
const loading = ref(false);
const errorMsg = ref('');
const statusMsg = ref('');
const fieldErrors = ref<RegisterFieldErrors>({});
const otpDestination = ref('');
const sendingOtp = ref(false);
const otpCooldown = ref(0);
let cooldownTimer: number | undefined;

const normalizedEmail = computed(() => email.value.trim().toLowerCase());
const otpReady = computed(() => Boolean(otpDestination.value && otpDestination.value === normalizedEmail.value));
const passwordRules = computed(() => ({
    length: password.value.length >= 8,
    upper: /[A-Z]/.test(password.value),
    lower: /[a-z]/.test(password.value),
    number: /[0-9]/.test(password.value),
}));
const strongPassword = computed(() => Object.values(passwordRules.value).every(Boolean));

const startCooldown = (seconds: number) => {
    if (cooldownTimer) window.clearInterval(cooldownTimer);
    otpCooldown.value = seconds;
    cooldownTimer = window.setInterval(() => {
        otpCooldown.value = Math.max(0, otpCooldown.value - 1);
        if (otpCooldown.value === 0 && cooldownTimer) window.clearInterval(cooldownTimer);
    }, 1000);
};

onUnmounted(() => { if (cooldownTimer) window.clearInterval(cooldownTimer); });

const isValidEmail = () => /^\S+@\S+\.\S+$/.test(normalizedEmail.value);

const handleSendOtp = async () => {
    errorMsg.value = '';
    statusMsg.value = '';
    if (!normalizedEmail.value) {
        fieldErrors.value = { ...fieldErrors.value, email: t('public.auth.login.errEmailRequired') };
        return;
    }
    if (!isValidEmail()) {
        fieldErrors.value = { ...fieldErrors.value, email: t('public.auth.login.errEmailInvalid') };
        return;
    }
    fieldErrors.value = { ...fieldErrors.value, email: undefined };
    try {
        sendingOtp.value = true;
        const response = await authApi.sendOtp(normalizedEmail.value);
        otpDestination.value = normalizedEmail.value;
        otp.value = '';
        statusMsg.value = messageCatalog.global.t('feedback.a6DigitVerificationCodeWasSent');
        startCooldown(response.data.resendAfterSeconds);
    } catch (error: unknown) {
        if (error instanceof RegistrationCompletedLoginFailedError) {
            await router.push({ name: 'login', query: { email: error.email, registered: 'true' } });
            return;
        }
        const err = error as { response?: { data?: { error?: { message?: string } } } };
        errorMsg.value = err.response?.data?.error?.message || t('common.errors.generic');
    } finally {
        sendingOtp.value = false;
    }
};

const validate = () => {
    const errors: RegisterFieldErrors = {};
    if (!displayName.value.trim()) errors.displayName = messageCatalog.global.t('feedback.enterTheNameYourTeamWillSee');
    else if (displayName.value.trim().length > 120) errors.displayName = messageCatalog.global.t('feedback.nameMustBe120CharactersOrFewer');
    if (!normalizedEmail.value) errors.email = t('public.auth.login.errEmailRequired');
    else if (!isValidEmail()) errors.email = t('public.auth.login.errEmailInvalid');
    if (!otpReady.value) errors.otp = messageCatalog.global.t('feedback.requestACodeForThisEmailAddress');
    else if (!/^\d{6}$/.test(otp.value)) errors.otp = messageCatalog.global.t('feedback.enterThe6DigitVerificationCode');
    if (!strongPassword.value) errors.password = messageCatalog.global.t('feedback.yourPasswordMustMeetAllRequirementsBelow');
    if (!confirmPassword.value) errors.confirmPassword = messageCatalog.global.t('feedback.confirmYourPassword');
    else if (confirmPassword.value !== password.value) errors.confirmPassword = messageCatalog.global.t('feedback.passwordsDoNotMatch');
    fieldErrors.value = errors;
    return Object.keys(errors).length === 0;
};

const handleRegister = async () => {
    errorMsg.value = '';
    statusMsg.value = '';
    if (!validate()) return;
    try {
        loading.value = true;
        await authStore.register({ email: normalizedEmail.value, displayName: displayName.value.trim(), password: password.value, otp: otp.value });
        await router.push(safeReturnTo(route.query.returnTo) ?? { name: 'dashboard' });
    } catch (error: unknown) {
        const err = error as { response?: { data?: { error?: { message?: string } } } };
        errorMsg.value = err.response?.data?.error?.message || t('common.errors.generic');
    } finally {
        loading.value = false;
    }
};
</script>

<template>
    <div class="w-full">
        <div class="mb-5">
            <span class="block font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('public.auth.register.kicker') }}</span>
            <h1 class="mt-1.5 text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('public.auth.register.title') }}</h1>
            <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('public.auth.register.subtitle') }}</p>
        </div>

        <div v-if="errorMsg" id="register-error" class="mb-4 flex items-start gap-2.5 rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]" role="alert" aria-live="polite">
            <i class="bi bi-exclamation-circle-fill mt-0.5 shrink-0" aria-hidden="true" />
            <p class="m-0">{{ errorMsg }}</p>
        </div>
        <div v-else-if="statusMsg" class="mb-4 flex items-start gap-2.5 rounded-md border border-[var(--gf-success)]/35 bg-[var(--gf-success-soft)] p-3 text-xs text-[var(--gf-success)]" role="status" aria-live="polite">
            <i class="bi bi-check-circle-fill mt-0.5 shrink-0" aria-hidden="true" />
            <p class="m-0">{{ statusMsg }}</p>
        </div>

        <form class="flex flex-col gap-3.5" novalidate @submit.prevent="handleRegister">
            <div class="grid gap-3.5 sm:grid-cols-2">
                <AuthInput v-model="displayName" id="register-name" name="displayName" :label="t('public.auth.register.displayNameLabel')" :placeholder="t('public.auth.register.displayNamePlaceholder')" autocomplete="name" required :disabled="loading" :maxlength="120" :error="fieldErrors.displayName" />
                <AuthInput v-model="email" id="register-email" name="email" :label="t('public.auth.register.emailLabel')" type="email" :placeholder="t('public.auth.register.emailPlaceholder')" autocomplete="email" inputmode="email" required :disabled="loading" :maxlength="255" :error="fieldErrors.email">
                    <template #action>
                        <button type="button" class="absolute right-1.5 rounded bg-[var(--gf-brand-soft)] px-2.5 py-1.5 text-[11px] font-semibold text-[var(--gf-brand)] transition hover:bg-[var(--gf-brand)] hover:text-[var(--gf-brand-contrast)] disabled:cursor-not-allowed disabled:opacity-50" :disabled="sendingOtp || otpCooldown > 0 || !email || loading" @click="handleSendOtp">
                            {{ sendingOtp ? t('public.auth.register.sendingOtp') : otpCooldown > 0 ? `${otpCooldown}s` : otpReady ? t('public.auth.register.resendOtp') : t('public.auth.register.sendOtp') }}
                        </button>
                    </template>
                </AuthInput>
                <div class="sm:col-span-2">
                    <AuthInput v-model="otp" id="register-otp" name="otp" :label="t('public.auth.register.otpLabel')" :placeholder="t('public.auth.register.otpPlaceholder')" autocomplete="one-time-code" inputmode="numeric" required :disabled="loading || !otpReady" :maxlength="6" :error="fieldErrors.otp" :hint="otpReady ? `Sent to ${otpDestination}` : undefined" />
                </div>
                <AuthInput v-model="password" id="register-password" name="password" :label="t('public.auth.register.passwordLabel')" type="password" :placeholder="t('public.auth.register.passwordPlaceholder')" autocomplete="new-password" required :disabled="loading" :maxlength="256" :error="fieldErrors.password" />
                <AuthInput v-model="confirmPassword" id="register-confirm-password" name="confirmPassword" :label="t('public.auth.register.confirmPasswordLabel')" type="password" :placeholder="t('public.auth.register.confirmPasswordPlaceholder')" autocomplete="new-password" required :disabled="loading" :maxlength="256" :error="fieldErrors.confirmPassword" />
            </div>

            <div class="flex flex-wrap gap-x-4 gap-y-1 text-[11px] text-[var(--gf-text-muted)]" :aria-label="$t('ui.passwordRequirements')">
                <span :class="{ 'font-semibold text-[var(--gf-brand)]': passwordRules.length }">{{ passwordRules.length ? '✓' : '·' }} {{ t('public.auth.register.ruleLength') }}</span>
                <span :class="{ 'font-semibold text-[var(--gf-brand)]': passwordRules.upper && passwordRules.lower }">{{ passwordRules.upper && passwordRules.lower ? '✓' : '·' }} {{ t('public.auth.register.ruleCase') }}</span>
                <span :class="{ 'font-semibold text-[var(--gf-brand)]': passwordRules.number }">{{ passwordRules.number ? '✓' : '·' }} {{ t('public.auth.register.ruleNumber') }}</span>
            </div>

            <button type="submit" class="gf-btn-primary mt-1 min-h-10 w-full text-sm" :disabled="loading">
                <span>{{ loading ? t('public.auth.register.submitting') : t('public.auth.register.submit') }}</span>
                <span v-if="!loading" aria-hidden="true">→</span>
            </button>
        </form>
    </div>
</template>
