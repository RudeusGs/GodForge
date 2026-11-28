<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { setAppLocale, type AppLocale } from '@/i18n';

withDefaults(defineProps<{ compact?: boolean }>(), { compact: false });

const { locale, t } = useI18n();
const currentLocale = computed(() => locale.value as AppLocale);

function choose(next: AppLocale) {
    if (currentLocale.value === next) return;
    setAppLocale(next);
}
</script>

<template>
    <div
        class="inline-flex items-center rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface-secondary)] p-0.5 text-xs"
        role="group"
        :aria-label="t('common.language.switchLabel')"
    >
        <button
            type="button"
            class="rounded px-2 py-1 font-medium transition"
            :class="currentLocale === 'en-US'
                ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]'
                : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
            :aria-pressed="currentLocale === 'en-US'"
            @click="choose('en-US')"
        >
            {{ compact ? 'EN' : t('common.language.en') }}
        </button>
        <button
            type="button"
            class="rounded px-2 py-1 font-medium transition"
            :class="currentLocale === 'vi-VN'
                ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]'
                : 'text-[var(--gf-text-secondary)] hover:text-[var(--gf-text)]'"
            :aria-pressed="currentLocale === 'vi-VN'"
            @click="choose('vi-VN')"
        >
            {{ compact ? 'VI' : t('common.language.vi') }}
        </button>
    </div>
</template>
