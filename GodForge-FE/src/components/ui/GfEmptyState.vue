<script setup lang="ts">
withDefaults(defineProps<{
    title: string;
    description: string;
    icon?: string;
}>(), {
    icon: 'bi-layers',
});
</script>

<template>
    <div class="gf-card flex flex-col items-center justify-center px-6 py-12 text-center">
        <div class="flex h-12 w-12 items-center justify-center rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-elevated)] text-xl text-[var(--gf-brand)]" aria-hidden="true">
            <i class="bi" :class="icon" />
        </div>
        <h3 class="mt-4 text-base font-semibold text-[var(--gf-text)]">{{ title }}</h3>
        <p class="mt-1.5 max-w-md text-sm text-[var(--gf-text-secondary)]">{{ description }}</p>
        <div v-if="$slots.action" class="mt-5">
            <slot name="action" />
        </div>
    </div>
</template>
