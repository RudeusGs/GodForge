<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { applyTheme } from '@/features/theme';

const { t } = useI18n();
const theme = ref<'dark' | 'light'>('light');
let observer: MutationObserver | null = null;

function syncFromDom() {
    const current = document.documentElement.dataset.theme;
    theme.value = current === 'dark' ? 'dark' : 'light';
}

function toggle() {
    const next = theme.value === 'dark' ? 'light' : 'dark';
    applyTheme(next);
    theme.value = next;
}

onMounted(() => {
    syncFromDom();
    observer = new MutationObserver(syncFromDom);
    observer.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
});

onUnmounted(() => {
    observer?.disconnect();
    observer = null;
});
</script>

<template>
    <button
        type="button"
        class="inline-flex h-8 w-8 items-center justify-center rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] transition hover:border-[var(--gf-brand)] hover:text-[var(--gf-text)]"
        :aria-label="theme === 'dark' ? t('common.theme.switchToLight') : t('common.theme.switchToDark')"
        :title="theme === 'dark' ? t('common.theme.light') : t('common.theme.dark')"
        @click="toggle"
    >
        <i class="bi text-sm" :class="theme === 'dark' ? 'bi-sun' : 'bi-moon-stars'" aria-hidden="true" />
    </button>
</template>
