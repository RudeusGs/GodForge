<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { authApi } from '@/api/auth/auth.api';
import AuthInput from '@/components/auth/AuthInput.vue';
import AuthShell from '@/components/auth/AuthShell.vue';
import { useAuthStore } from '@/stores/auth.store';

const route = useRoute();
const router = useRouter();
const authStore = useAuthStore();
const { t } = useI18n();

const email = ref(String(route.query.email ?? ''));
const token = ref(String(route.query.token ?? ''));

if (email.value && token.value) {
    // Remove the sensitive token from URL history immediately
    router.replace({ query: {} }).catch(() => {});
}

const newPassword = ref('');
const confirmPassword = ref('');
const errorMessage = ref('');
const passwordError = ref('');
const confirmationError = ref('');
const isSubmitting = ref(false);
const isComplete = ref(false);

const isLinkValid = computed(() => email.value.length > 0 && token.value.length > 0);
const passwordRules = computed(() => ({
    length: newPassword.value.length >= 8,
    upper: /[A-Z]/.test(newPassword.value),
    lower: /[a-z]/.test(newPassword.value),
    number: /[0-9]/.test(newPassword.value),
}));

const validate = () => {
    passwordError.value = '';
    confirmationError.value = '';
    if (!Object.values(passwordRules.value).every(Boolean)) passwordError.value = messageCatalog.global.t('feedback.yourPasswordMustMeetEveryRequirement');
    if (!confirmPassword.value) confirmationError.value = messageCatalog.global.t('feedback.confirmYourNewPassword');
    else if (newPassword.value !== confirmPassword.value) confirmationError.value = messageCatalog.global.t('feedback.passwordsDoNotMatch');
    return !passwordError.value && !confirmationError.value;
};

const submit = async () => {
    errorMessage.value = '';
    if (!isLinkValid.value) {
        errorMessage.value = t('public.auth.reset.invalidLink');
        return;
    }
    if (!validate()) return;
    isSubmitting.value = true;
    try {
        await authApi.resetPassword({ email: email.value, token: token.value, newPassword: newPassword.value });
        authStore.invalidateAuthentication('password-changed');
        isComplete.value = true;
        newPassword.value = '';
        confirmPassword.value = '';
    } catch {
        errorMessage.value = t('public.auth.reset.failedReset');
    } finally {
        isSubmitting.value = false;
    }
};
</script>

<template>
    <AuthShell>
        <div class="w-full">
            <div v-if="isComplete" class="text-center" role="status" aria-live="polite">
                <div class="mx-auto mb-4 flex h-12 w-12 items-center justify-center rounded-full bg-[var(--gf-brand-soft)] text-xl text-[var(--gf-brand)]" aria-hidden="true">✓</div>
                <span class="block font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('public.auth.reset.completeKicker') }}</span>
                <h1 class="mt-1.5 text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('public.auth.reset.completeTitle') }}</h1>
                <p class="mt-2 text-xs leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.auth.reset.completeBody') }}</p>
                <button type="button" class="gf-btn-primary mt-5 min-h-10 w-full text-sm" @click="router.push({ name: 'login' })">
                    {{ t('public.auth.reset.continueSignIn') }} →
                </button>
            </div>

            <template v-else>
                <div class="mb-6">
                    <span class="block font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('public.auth.reset.kicker') }}</span>
                    <h1 class="mt-1.5 text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('public.auth.reset.title') }}</h1>
                    <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('public.auth.reset.subtitle') }}</p>
                </div>

                <div v-if="!isLinkValid || errorMessage" id="reset-error" class="mb-4 flex items-start gap-2.5 rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]" role="alert" aria-live="polite">
                    <i class="bi bi-exclamation-circle-fill mt-0.5 shrink-0" aria-hidden="true" />
                    <p class="m-0">{{ errorMessage || t('public.auth.reset.invalidLink') }}</p>
                </div>

                <form class="flex flex-col gap-4" novalidate @submit.prevent="submit">
                    <AuthInput v-model="newPassword" id="reset-password" name="newPassword" :label="t('public.auth.reset.newPasswordLabel')" type="password" :placeholder="t('public.auth.reset.newPasswordPlaceholder')" autocomplete="new-password" required :disabled="isSubmitting || !isLinkValid" :maxlength="256" :error="passwordError" />
                    <div class="flex flex-wrap gap-x-4 gap-y-1.5 text-[11px]" :aria-label="$t('ui.passwordRequirements')">
                        <span class="inline-flex items-center gap-1.5 transition-colors" :class="passwordRules.length ? 'font-semibold text-[var(--gf-success)]' : 'text-[var(--gf-text-muted)]'">
                            <i class="bi text-xs" :class="passwordRules.length ? 'bi-check-circle-fill' : 'bi-circle'" aria-hidden="true" />
                            <span>{{ t('public.auth.register.ruleLength') }}</span>
                        </span>
                        <span class="inline-flex items-center gap-1.5 transition-colors" :class="passwordRules.upper && passwordRules.lower ? 'font-semibold text-[var(--gf-success)]' : 'text-[var(--gf-text-muted)]'">
                            <i class="bi text-xs" :class="passwordRules.upper && passwordRules.lower ? 'bi-check-circle-fill' : 'bi-circle'" aria-hidden="true" />
                            <span>{{ t('public.auth.register.ruleCase') }}</span>
                        </span>
                        <span class="inline-flex items-center gap-1.5 transition-colors" :class="passwordRules.number ? 'font-semibold text-[var(--gf-success)]' : 'text-[var(--gf-text-muted)]'">
                            <i class="bi text-xs" :class="passwordRules.number ? 'bi-check-circle-fill' : 'bi-circle'" aria-hidden="true" />
                            <span>{{ t('public.auth.register.ruleNumber') }}</span>
                        </span>
                    </div>
                    <AuthInput v-model="confirmPassword" id="reset-confirm-password" name="confirmPassword" :label="t('public.auth.reset.confirmLabel')" type="password" :placeholder="t('public.auth.reset.confirmPlaceholder')" autocomplete="new-password" required :disabled="isSubmitting || !isLinkValid" :maxlength="256" :error="confirmationError" />
                    <button type="submit" class="gf-btn-primary min-h-10 w-full text-sm" :disabled="isSubmitting || !isLinkValid">
                        <span>{{ isSubmitting ? t('public.auth.reset.submitting') : t('public.auth.reset.submit') }}</span>
                        <span v-if="!isSubmitting" aria-hidden="true">→</span>
                    </button>
                </form>
                <router-link to="/login" class="mt-5 flex items-center justify-center gap-1.5 text-xs font-medium text-[var(--gf-text-secondary)] hover:text-[var(--gf-brand)]">
                    ← {{ t('public.auth.forgot.backToSignIn') }}
                </router-link>
            </template>
        </div>
    </AuthShell>
</template>
