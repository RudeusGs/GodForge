<script setup lang="ts">
import { useI18n } from 'vue-i18n';

const { t } = useI18n();
</script>

<template>
    <main class="flex min-h-screen items-center justify-center bg-[var(--gf-canvas)] p-6">
        <section class="workspace-panel w-full max-w-md text-center">
            <div class="mx-auto flex h-12 w-12 items-center justify-center rounded-xl bg-[var(--gf-brand-soft)] text-xl text-[var(--gf-brand)]" aria-hidden="true">
                <i class="bi bi-compass" />
            </div>
            <p class="mt-4 font-mono text-xs font-semibold uppercase tracking-widest text-[var(--gf-brand)]">404</p>
            <h1 class="mt-1 text-xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('common.errors.notFound') }}</h1>
            <p class="mt-2 text-sm text-[var(--gf-text-secondary)]">{{ t('feedback.notFoundSubtitle') }}</p>
            <div class="mt-6 flex justify-center">
                <router-link class="gf-btn-primary" to="/dashboard">
                    <i class="bi bi-house" aria-hidden="true" />
                    <span>{{ t('common.nav.home') }}</span>
                </router-link>
            </div>
        </section>
    </main>
</template>
