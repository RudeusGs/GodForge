<script setup lang="ts">
withDefaults(defineProps<{
    label: string;
    value: string | number;
    hint?: string;
    tone?: 'default' | 'brand' | 'success' | 'warning' | 'danger';
}>(), {
    hint: '',
    tone: 'default',
});

const valueToneClass: Record<string, string> = {
    default: 'text-[var(--gf-text)]',
    brand: 'text-[var(--gf-brand)]',
    success: 'text-[var(--gf-success)]',
    warning: 'text-[var(--gf-warning)]',
    danger: 'text-[var(--gf-danger)]',
};
</script>

<template>
    <div class="gf-card p-4">
        <p class="text-xs font-medium uppercase tracking-wider text-[var(--gf-text-muted)]">{{ label }}</p>
        <p class="mt-2 font-mono text-2xl font-semibold tracking-tight" :class="valueToneClass[tone]">{{ value }}</p>
        <p v-if="hint" class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ hint }}</p>
    </div>
</template>
