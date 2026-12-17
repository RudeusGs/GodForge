<script setup lang="ts">
import { computed } from 'vue';

const props = withDefaults(defineProps<{
    tone?: 'brand' | 'accent' | 'success' | 'warning' | 'danger' | 'neutral';
    dot?: boolean;
}>(), {
    tone: 'neutral',
    dot: false,
});

const cls = computed(() => `gf-badge gf-badge--${props.tone} whitespace-nowrap`);
</script>

<template>
    <span :class="cls">
        <span v-if="dot" class="h-1.5 w-1.5 rounded-full bg-current" aria-hidden="true" />
        <slot />
    </span>
</template>
