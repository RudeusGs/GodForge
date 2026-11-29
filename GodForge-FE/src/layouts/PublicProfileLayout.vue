<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { useAuthStore } from '@/stores/auth.store';
import WorkspaceLayout from '@/layouts/WorkspaceLayout.vue';
import StudioLanguageSwitcher from '@/components/studio/StudioLanguageSwitcher.vue';

const authStore = useAuthStore();
const { t } = useI18n();

const isAuthenticated = computed(() => authStore.isAuthenticated);
</script>

<template>
    <!-- Authenticated visitors stay inside the full persistent WorkspaceLayout -->
    <WorkspaceLayout v-if="isAuthenticated" />

    <!-- Anonymous visitors viewing a public profile get a clean, isolated public shell with zero private workspace chrome -->
    <div v-else class="flex min-h-screen flex-col bg-[var(--gf-canvas)] text-[var(--gf-text)]">
        <header class="sticky top-0 z-20 flex h-14 items-center justify-between border-b border-[var(--gf-border)] bg-[var(--gf-surface)]/95 px-4 backdrop-blur sm:px-6">
            <router-link :to="{ name: 'landing' }" class="flex items-center gap-2 text-sm font-bold tracking-tight text-[var(--gf-text)]">
                <span class="flex h-7 w-7 items-center justify-center rounded-lg bg-[var(--gf-brand)] text-xs font-extrabold text-white">GF</span>
                <span>GodForge</span>
            </router-link>

            <div class="flex items-center gap-2.5">
                <StudioLanguageSwitcher />
                <router-link :to="{ name: 'login' }" class="workspace-button min-h-8 px-3 text-xs">
                    {{ t('common.actions.signIn') }}
                </router-link>
            </div>
        </header>

        <main class="flex-1 overflow-y-auto">
            <router-view />
        </main>
    </div>
</template>
