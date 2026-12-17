<script setup lang="ts">
import { getActivePinia } from 'pinia';
import { useAuthStore } from '../stores/auth.store';
import GodForgeMark from './auth/GodForgeMark.vue';

const authStore = getActivePinia() ? useAuthStore() : null;
</script>

<template>
    <main
        class="fixed inset-0 z-50 grid place-items-center bg-[var(--gf-canvas)] text-[var(--gf-text)]"
        role="status"
        aria-live="polite"
        aria-label="Loading GodForge"
    >
        <div class="flex w-72 flex-col items-center rounded-xl border border-[var(--gf-border)] bg-[var(--gf-surface)] p-7 text-center shadow-[var(--gf-shadow-sm)]">
            <GodForgeMark studio />
            <template v-if="authStore?.initializationError">
                <p class="mt-4 text-sm font-medium text-[var(--gf-danger)]">{{ $t('feedback.unableToVerifySession') }}</p>
                <button type="button" class="gf-btn-primary mt-4 text-xs" @click="authStore.initialize()">
                    {{ $t('feedback.retryConnection') }}
                </button>
            </template>
            <template v-else>
                <p class="mt-3 text-xs text-[var(--gf-text-muted)]">{{ $t('ui.preparingYourWorkspace') }}</p>
                <div class="mt-4 h-0.5 w-full overflow-hidden rounded bg-[var(--gf-border)]" aria-hidden="true">
                    <span class="block h-full w-2/5 animate-pulse bg-[var(--gf-brand)]" />
                </div>
            </template>
        </div>
    </main>
</template>
