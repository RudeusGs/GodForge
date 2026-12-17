<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useAuthStore } from '../../stores/auth.store';
import AuthInput from './AuthInput.vue';

const authStore = useAuthStore();
const { t } = useI18n();
const email = ref('');
const loading = ref(false);
const errorMsg = ref('');
const emailError = ref('');
const requestComplete = ref(false);

const validate = () => {
    const value = email.value.trim();
    if (!value) emailError.value = t('public.auth.login.errEmailRequired');
    else if (!/^\S+@\S+\.\S+$/.test(value)) emailError.value = t('public.auth.login.errEmailInvalid');
    else emailError.value = '';
    return !emailError.value;
};

const handleForgotPassword = async () => {
    errorMsg.value = '';
    if (!validate()) return;
    try {
        loading.value = true;
        await authStore.forgotPassword(email.value.trim());
        requestComplete.value = true;
    } catch (error: unknown) {
        const err = error as { response?: { data?: { error?: { message?: string } } } };
        errorMsg.value = err.response?.data?.error?.message || t('common.errors.generic');
    } finally {
        loading.value = false;
    }
};

const tryAnotherEmail = () => {
    requestComplete.value = false;
    errorMsg.value = '';
    emailError.value = '';
};
</script>

<template>
    <div class="w-full">
        <div v-if="requestComplete" class="text-center" role="status" aria-live="polite">
            <div class="mx-auto mb-4 flex h-12 w-12 items-center justify-center rounded-full bg-[var(--gf-brand-soft)] text-xl text-[var(--gf-brand)]" aria-hidden="true">✓</div>
            <span class="block font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('public.auth.forgot.kicker') }}</span>
            <h1 class="mt-1.5 text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('public.auth.forgot.sentTitle') }}</h1>
            <p class="mt-2 text-xs leading-relaxed text-[var(--gf-text-secondary)]">
                {{ t('public.auth.forgot.sentBody') }} (<strong class="font-mono text-[var(--gf-text)]">{{ email.trim() }}</strong>)
            </p>
            <router-link to="/login" class="gf-btn-primary mt-5 min-h-10 w-full text-sm">{{ t('public.auth.forgot.backToSignIn') }} →</router-link>
            <button type="button" class="mt-3 text-xs font-medium text-[var(--gf-text-muted)] hover:text-[var(--gf-brand)]" @click="tryAnotherEmail">{{ $t('ui.useADifferentEmail') }}</button>
        </div>

        <template v-else>
            <div class="mb-6">
                <span class="block font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ t('public.auth.forgot.kicker') }}</span>
                <h1 class="mt-1.5 text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('public.auth.forgot.title') }}</h1>
                <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ t('public.auth.forgot.subtitle') }}</p>
            </div>

            <div v-if="errorMsg" id="forgot-error" class="mb-4 flex items-start gap-2.5 rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]" role="alert" aria-live="polite">
                <i class="bi bi-exclamation-circle-fill mt-0.5 shrink-0" aria-hidden="true" />
                <p class="m-0">{{ errorMsg }}</p>
            </div>

            <form class="flex flex-col gap-4" novalidate :aria-describedby="errorMsg ? 'forgot-error' : undefined" @submit.prevent="handleForgotPassword">
                <AuthInput v-model="email" id="forgot-email" name="email" :label="t('public.auth.forgot.emailLabel')" type="email" :placeholder="t('public.auth.forgot.emailPlaceholder')" autocomplete="email" inputmode="email" required :disabled="loading" :maxlength="255" :error="emailError" />
                <button type="submit" class="gf-btn-primary min-h-10 w-full text-sm" :disabled="loading">
                    <span>{{ loading ? t('public.auth.forgot.submitting') : t('public.auth.forgot.submit') }}</span>
                    <span v-if="!loading" aria-hidden="true">→</span>
                </button>
            </form>
            <router-link to="/login" class="mt-5 flex items-center justify-center gap-1.5 text-xs font-medium text-[var(--gf-text-secondary)] hover:text-[var(--gf-brand)]">
                ← {{ t('public.auth.forgot.backToSignIn') }}
            </router-link>
        </template>
    </div>
</template>
