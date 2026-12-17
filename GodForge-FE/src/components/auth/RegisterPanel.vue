<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { resolveUserFacingError } from '@/i18n/errors';
import { computed, nextTick, onUnmounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { useAuthStore, RegistrationCompletedLoginFailedError } from '../../stores/auth.store';
import { authApi } from '../../api/auth/auth.api';
import AuthInput from './AuthInput.vue';
import { safeReturnTo } from '../../utils/safeReturnTo';

type RegisterFieldName = 'displayName' | 'email' | 'otp' | 'password' | 'confirmPassword';
type RegisterFieldErrors = Partial<Record<RegisterFieldName, string>>;

const OTP_LENGTH = 6;

const router = useRouter();
const route = useRoute();
const authStore = useAuthStore();
const { t } = useI18n();

const displayName = ref('');
const email = ref('');
const password = ref('');
const confirmPassword = ref('');
const otpDigits = ref<string[]>(Array.from({ length: OTP_LENGTH }, () => ''));
const otpInputRefs = ref<(HTMLInputElement | null)[]>([]);
const loading = ref(false);
const errorMsg = ref('');
const statusMsg = ref('');
const fieldErrors = ref<RegisterFieldErrors>({});
const submittedAttempted = ref(false);
const otpDestination = ref('');
const sendingOtp = ref(false);
const otpCooldown = ref(0);
let cooldownTimer: number | undefined;

const normalizedEmail = computed(() => email.value.trim().toLowerCase());
const otp = computed(() => otpDigits.value.join(''));
const otpReady = computed(() => Boolean(otpDestination.value && otpDestination.value === normalizedEmail.value));
const passwordRules = computed(() => ({
    length: password.value.length >= 8,
    upper: /[A-Z]/.test(password.value),
    lower: /[a-z]/.test(password.value),
    number: /[0-9]/.test(password.value),
}));
const caseSatisfied = computed(() => passwordRules.value.upper && passwordRules.value.lower);
const strongPassword = computed(() => Object.values(passwordRules.value).every(Boolean));

const setFieldError = (field: RegisterFieldName, message?: string) => {
    const next = { ...fieldErrors.value };
    if (message) next[field] = message;
    else delete next[field];
    fieldErrors.value = next;
};

watch(displayName, () => {
    if (fieldErrors.value.displayName) setFieldError('displayName', undefined);
});

watch(email, () => {
    if (fieldErrors.value.email) setFieldError('email', undefined);
    if (otpDestination.value && normalizedEmail.value !== otpDestination.value) {
        statusMsg.value = '';
    }
});

watch(password, () => {
    if (fieldErrors.value.password && strongPassword.value) {
        setFieldError('password', undefined);
    } else if (fieldErrors.value.password) {
        setFieldError('password', undefined);
    }
    if (confirmPassword.value) {
        if (confirmPassword.value !== password.value) {
            setFieldError('confirmPassword', messageCatalog.global.t('feedback.passwordsDoNotMatch'));
        } else {
            setFieldError('confirmPassword', undefined);
        }
    }
});

watch(confirmPassword, () => {
    if (!confirmPassword.value) {
        if (fieldErrors.value.confirmPassword) setFieldError('confirmPassword', undefined);
        return;
    }
    if (confirmPassword.value !== password.value) {
        setFieldError('confirmPassword', messageCatalog.global.t('feedback.passwordsDoNotMatch'));
    } else {
        setFieldError('confirmPassword', undefined);
    }
});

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

const handleEmailBlur = () => {
    if (normalizedEmail.value && !isValidEmail()) {
        setFieldError('email', t('public.auth.login.errEmailInvalid'));
    }
};

const setOtpInputRef = (el: unknown, index: number) => {
    otpInputRefs.value[index] = el instanceof HTMLInputElement ? el : null;
};

const focusOtpBox = (index: number) => {
    const clamped = Math.max(0, Math.min(OTP_LENGTH - 1, index));
    otpInputRefs.value[clamped]?.focus();
    otpInputRefs.value[clamped]?.select();
};

const clearOtpDigits = () => {
    otpDigits.value = Array.from({ length: OTP_LENGTH }, () => '');
};

const fillOtpFrom = (startIndex: number, raw: string) => {
    const digits = raw.replace(/\D/g, '');
    if (!digits) {
        otpDigits.value[startIndex] = '';
        return;
    }
    const next = [...otpDigits.value];
    const targetStart = digits.length >= OTP_LENGTH ? 0 : startIndex;
    for (let i = 0; i < digits.length && targetStart + i < OTP_LENGTH; i++) {
        next[targetStart + i] = digits[i] ?? '';
    }
    otpDigits.value = next;
    if (fieldErrors.value.otp) setFieldError('otp', undefined);
    const nextFocus = Math.min(OTP_LENGTH - 1, targetStart + digits.length);
    nextTick(() => focusOtpBox(nextFocus));
};

const handleOtpInput = (index: number, event: Event) => {
    const input = event.target as HTMLInputElement;
    const digits = input.value.replace(/\D/g, '');
    if (digits.length > 1) {
        fillOtpFrom(index, digits);
        return;
    }
    const digit = digits.slice(-1);
    const next = [...otpDigits.value];
    next[index] = digit;
    otpDigits.value = next;
    input.value = digit;
    if (fieldErrors.value.otp) setFieldError('otp', undefined);
    if (digit && index < OTP_LENGTH - 1) {
        focusOtpBox(index + 1);
    }
};

const handleOtpKeydown = (index: number, event: KeyboardEvent) => {
    if (event.key === 'Backspace') {
        if (otpDigits.value[index]) {
            const next = [...otpDigits.value];
            next[index] = '';
            otpDigits.value = next;
            event.preventDefault();
        } else if (index > 0) {
            const next = [...otpDigits.value];
            next[index - 1] = '';
            otpDigits.value = next;
            event.preventDefault();
            focusOtpBox(index - 1);
        }
    } else if (event.key === 'ArrowLeft' && index > 0) {
        event.preventDefault();
        focusOtpBox(index - 1);
    } else if (event.key === 'ArrowRight' && index < OTP_LENGTH - 1) {
        event.preventDefault();
        focusOtpBox(index + 1);
    }
};

const handleOtpPaste = (index: number, event: ClipboardEvent) => {
    const pasted = event.clipboardData?.getData('text') ?? '';
    if (!pasted) return;
    event.preventDefault();
    fillOtpFrom(index, pasted);
};

const mapServerFieldKey = (rawKey: string): RegisterFieldName | null => {
    const normalized = rawKey.trim().toLowerCase();
    if (normalized === 'displayname' || normalized === 'name') return 'displayName';
    if (normalized === 'email') return 'email';
    if (normalized === 'otp' || normalized === 'otpcode' || normalized === 'code') return 'otp';
    if (normalized === 'password') return 'password';
    if (normalized === 'confirmpassword') return 'confirmPassword';
    return null;
};

const applyServerError = (error: unknown, context: 'sendOtp' | 'register') => {
    const resolved = resolveUserFacingError(error);
    const mapped: RegisterFieldErrors = {};

    if (resolved.fieldErrors) {
        for (const [key, message] of Object.entries(resolved.fieldErrors)) {
            const field = mapServerFieldKey(key);
            if (field && message) mapped[field] = message;
        }
    }

    const code = resolved.code?.trim().toUpperCase();
    if (code === 'AUTH_EMAIL_EXISTS') {
        mapped.email = resolved.description;
    } else if (code === 'AUTH_OTP_INVALID' || code === 'AUTH_OTP_EXPIRED') {
        mapped.otp = resolved.description;
    } else if (code === 'AUTH_RATE_LIMITED' && context === 'sendOtp') {
        mapped.email = resolved.description;
    }

    if (Object.keys(mapped).length > 0) {
        fieldErrors.value = { ...fieldErrors.value, ...mapped };
        errorMsg.value = '';
        return;
    }

    errorMsg.value = resolved.description || t('common.errors.generic');
};

const handleSendOtp = async () => {
    errorMsg.value = '';
    statusMsg.value = '';
    if (!normalizedEmail.value) {
        setFieldError('email', t('public.auth.login.errEmailRequired'));
        return;
    }
    if (!isValidEmail()) {
        setFieldError('email', t('public.auth.login.errEmailInvalid'));
        return;
    }
    setFieldError('email', undefined);
    setFieldError('otp', undefined);
    try {
        sendingOtp.value = true;
        const response = await authApi.sendOtp(normalizedEmail.value);
        otpDestination.value = normalizedEmail.value;
        clearOtpDigits();
        statusMsg.value = messageCatalog.global.t('feedback.a6DigitVerificationCodeWasSent');
        startCooldown(response.data.resendAfterSeconds);
        await nextTick();
        focusOtpBox(0);
    } catch (error: unknown) {
        applyServerError(error, 'sendOtp');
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

const focusFirstInvalidField = () => {
    const order: { field: RegisterFieldName; id: string }[] = [
        { field: 'displayName', id: 'register-name' },
        { field: 'email', id: 'register-email' },
        { field: 'otp', id: 'register-otp' },
        { field: 'password', id: 'register-password' },
        { field: 'confirmPassword', id: 'register-confirm-password' },
    ];
    for (const item of order) {
        if (fieldErrors.value[item.field]) {
            document.getElementById(item.id)?.focus();
            return;
        }
    }
};

const handleRegister = async () => {
    errorMsg.value = '';
    statusMsg.value = '';
    submittedAttempted.value = true;
    if (!validate()) {
        focusFirstInvalidField();
        return;
    }
    try {
        loading.value = true;
        await authStore.register({
            email: normalizedEmail.value,
            displayName: displayName.value.trim(),
            password: password.value,
            otp: otp.value,
        });
        await router.push(safeReturnTo(route.query.returnTo) ?? { name: 'dashboard' });
    } catch (error: unknown) {
        if (error instanceof RegistrationCompletedLoginFailedError) {
            await router.push({ name: 'login', query: { email: error.email, registered: 'true' } });
            return;
        }
        applyServerError(error, 'register');
        focusFirstInvalidField();
    } finally {
        loading.value = false;
    }
};

const ruleToneClass = (passed: boolean) => {
    if (passed) return 'font-semibold text-[var(--gf-success)]';
    if (submittedAttempted.value) return 'font-medium text-[var(--gf-danger)]';
    return 'text-[var(--gf-text-muted)]';
};

const ruleIconClass = (passed: boolean) => {
    if (passed) return 'bi-check-circle-fill';
    if (submittedAttempted.value) return 'bi-x-circle-fill';
    return 'bi-circle';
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
            <AuthInput
                v-model="displayName"
                id="register-name"
                name="displayName"
                :label="t('public.auth.register.displayNameLabel')"
                :placeholder="t('public.auth.register.displayNamePlaceholder')"
                autocomplete="name"
                required
                :disabled="loading"
                :maxlength="120"
                :error="fieldErrors.displayName"
            />

            <AuthInput
                v-model="email"
                id="register-email"
                name="email"
                :label="t('public.auth.register.emailLabel')"
                type="email"
                :placeholder="t('public.auth.register.emailPlaceholder')"
                autocomplete="email"
                inputmode="email"
                required
                :disabled="loading"
                :maxlength="255"
                :error="fieldErrors.email"
                @blur="handleEmailBlur"
            >
                <template #action>
                    <button
                        type="button"
                        class="whitespace-nowrap rounded bg-[var(--gf-brand-soft)] px-2.5 py-1.5 text-[11px] font-semibold text-[var(--gf-brand)] transition hover:bg-[var(--gf-brand)] hover:text-[var(--gf-brand-contrast)] disabled:cursor-not-allowed disabled:opacity-50"
                        :disabled="sendingOtp || otpCooldown > 0 || !email.trim() || loading"
                        @click="handleSendOtp"
                    >
                        {{ sendingOtp ? t('public.auth.register.sendingOtp') : otpCooldown > 0 ? `${otpCooldown}s` : otpReady ? t('public.auth.register.resendOtp') : t('public.auth.register.sendOtp') }}
                    </button>
                </template>
            </AuthInput>

            <div class="flex flex-col gap-1.5">
                <label for="register-otp" class="text-xs font-semibold text-[var(--gf-text)]">
                    {{ t('public.auth.register.otpLabel') }}
                </label>
                <div
                    class="flex items-center gap-2"
                    role="group"
                    :aria-label="t('public.auth.register.otpLabel')"
                    :aria-describedby="fieldErrors.otp ? 'register-otp-error' : 'register-otp-hint'"
                >
                    <input
                        v-for="(_, index) in otpDigits"
                        :key="index"
                        :ref="(el) => setOtpInputRef(el, index)"
                        :id="index === 0 ? 'register-otp' : `register-otp-${index}`"
                        :name="index === 0 ? 'otp' : `otp-${index}`"
                        type="text"
                        inputmode="numeric"
                        pattern="[0-9]*"
                        :autocomplete="index === 0 ? 'one-time-code' : 'off'"
                        :value="otpDigits[index]"
                        :disabled="loading || !otpReady"
                        :aria-label="t('public.auth.register.otpDigitAria', { index: index + 1 })"
                        :aria-invalid="Boolean(fieldErrors.otp)"
                        class="h-11 w-10 rounded-md border bg-[var(--gf-canvas)] text-center font-mono text-base font-bold text-[var(--gf-text)] outline-none transition focus:bg-[var(--gf-surface)] disabled:cursor-not-allowed disabled:opacity-50 sm:w-11"
                        :class="fieldErrors.otp
                            ? 'border-[var(--gf-danger)] focus:border-[var(--gf-danger)] focus:shadow-[0_0_0_3px_var(--gf-danger-soft)]'
                            : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-text-muted)] focus:border-[var(--gf-brand)] focus:shadow-[0_0_0_3px_var(--gf-brand-soft)]'"
                        @input="handleOtpInput(index, $event)"
                        @keydown="handleOtpKeydown(index, $event)"
                        @paste="handleOtpPaste(index, $event)"
                    />
                </div>
                <p v-if="fieldErrors.otp" id="register-otp-error" role="alert" class="m-0 flex items-start gap-1.5 text-xs leading-snug text-[var(--gf-danger)]">
                    <i class="bi bi-exclamation-circle-fill mt-0.5 shrink-0 text-[11px]" aria-hidden="true" />
                    <span>{{ fieldErrors.otp }}</span>
                </p>
                <p v-else id="register-otp-hint" class="m-0 text-xs leading-snug text-[var(--gf-text-muted)]">
                    {{ otpReady ? t('public.auth.register.otpSentTo', { email: otpDestination }) : t('public.auth.register.otpRequestHint') }}
                </p>
            </div>

            <div class="grid gap-3.5 sm:grid-cols-2">
                <AuthInput
                    v-model="password"
                    id="register-password"
                    name="password"
                    :label="t('public.auth.register.passwordLabel')"
                    type="password"
                    :placeholder="t('public.auth.register.passwordPlaceholder')"
                    autocomplete="new-password"
                    required
                    :disabled="loading"
                    :maxlength="256"
                    :error="fieldErrors.password"
                />
                <AuthInput
                    v-model="confirmPassword"
                    id="register-confirm-password"
                    name="confirmPassword"
                    :label="t('public.auth.register.confirmPasswordLabel')"
                    type="password"
                    :placeholder="t('public.auth.register.confirmPasswordPlaceholder')"
                    autocomplete="new-password"
                    required
                    :disabled="loading"
                    :maxlength="256"
                    :error="fieldErrors.confirmPassword"
                />
            </div>

            <div class="flex flex-wrap gap-x-4 gap-y-1.5 text-[11px]" :aria-label="$t('ui.passwordRequirements')">
                <span class="inline-flex items-center gap-1.5 transition-colors" :class="ruleToneClass(passwordRules.length)">
                    <i class="bi text-xs" :class="ruleIconClass(passwordRules.length)" aria-hidden="true" />
                    <span>{{ t('public.auth.register.ruleLength') }}</span>
                </span>
                <span class="inline-flex items-center gap-1.5 transition-colors" :class="ruleToneClass(caseSatisfied)">
                    <i class="bi text-xs" :class="ruleIconClass(caseSatisfied)" aria-hidden="true" />
                    <span>{{ t('public.auth.register.ruleCase') }}</span>
                </span>
                <span class="inline-flex items-center gap-1.5 transition-colors" :class="ruleToneClass(passwordRules.number)">
                    <i class="bi text-xs" :class="ruleIconClass(passwordRules.number)" aria-hidden="true" />
                    <span>{{ t('public.auth.register.ruleNumber') }}</span>
                </span>
            </div>

            <button type="submit" class="gf-btn-primary mt-1 min-h-10 w-full text-sm" :disabled="loading">
                <span>{{ loading ? t('public.auth.register.submitting') : t('public.auth.register.submit') }}</span>
                <span v-if="!loading" aria-hidden="true">→</span>
            </button>
        </form>
    </div>
</template>
