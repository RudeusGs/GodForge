<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import MyProjectList from '@/components/workspace/MyProjectList.vue';

const { t } = useI18n();
</script>

<template>
    <div>
        <header class="mb-6">
            <p class="font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">
                {{ t('common.nav.workspace') }}
            </p>
            <h1 class="mt-1 text-2xl font-bold tracking-tight sm:text-3xl">{{ t('common.nav.myProjects') }}</h1>
            <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('feedback.myProjectsSubtitle') }}</p>
        </header>
        <MyProjectList />
    </div>
</template>
