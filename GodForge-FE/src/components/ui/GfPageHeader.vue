<script setup lang="ts">
defineProps<{
    title: string;
    subtitle?: string;
    eyebrow?: string;
}>();
</script>

<template>
    <div class="flex flex-wrap items-start justify-between gap-4">
        <div class="min-w-0">
            <p v-if="eyebrow" class="text-xs font-semibold uppercase tracking-widest text-[var(--gf-brand)]">{{ eyebrow }}</p>
            <h1 class="mt-1 text-2xl font-semibold tracking-tight text-[var(--gf-text)] sm:text-3xl">{{ title }}</h1>
            <p v-if="subtitle" class="mt-1.5 max-w-2xl text-sm text-[var(--gf-text-secondary)]">{{ subtitle }}</p>
        </div>
        <div v-if="$slots.actions" class="flex shrink-0 flex-wrap items-center gap-2.5">
            <slot name="actions" />
        </div>
    </div>
</template>
