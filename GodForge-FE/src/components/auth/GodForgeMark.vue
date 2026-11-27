<script setup lang="ts">
withDefaults(defineProps<{ compact?: boolean; studio?: boolean }>(), { compact: false, studio: false });
</script>

<template>
    <span class="gf-mark" :class="{ 'gf-mark--compact': compact }">
        <span class="gf-mark__symbol" aria-hidden="true">
            <svg viewBox="0 0 32 32" fill="none">
                <rect x="2.5" y="2.5" width="27" height="27" rx="7" fill="var(--gf-brand-soft)" stroke="var(--gf-brand)" stroke-opacity="0.32" stroke-width="1.25" />
                <path d="M9.5 11.2L16 7.5L22.5 11.2V20.8L16 24.5L9.5 20.8V11.2Z" stroke="var(--gf-brand)" stroke-width="1.6" stroke-linejoin="round" />
                <path d="M16 7.5V16M16 16L22.5 11.2M16 16L9.5 20.8" stroke="var(--gf-brand)" stroke-width="1.45" stroke-linecap="round" />
                <circle cx="16" cy="7.5" r="2.1" fill="var(--gf-brand)" />
                <circle cx="22.5" cy="11.2" r="2.1" fill="var(--gf-accent)" />
                <circle cx="9.5" cy="20.8" r="2.1" fill="var(--gf-brand)" />
                <circle cx="16" cy="16" r="2.4" fill="var(--gf-brand)" />
            </svg>
        </span>
        <span v-if="!compact" class="gf-mark__text">
            <strong>GodForge</strong>
            <span v-if="studio" class="gf-mark__studio">STUDIO</span>
        </span>
    </span>
</template>

<style scoped>
.gf-mark {
    display: inline-flex;
    align-items: center;
    gap: 0.55rem;
    color: var(--gf-brand);
}
.gf-mark__symbol {
    display: block;
    width: 1.95rem;
    height: 1.95rem;
    flex-shrink: 0;
}
.gf-mark__symbol svg {
    width: 100%;
    height: 100%;
}
.gf-mark--compact .gf-mark__symbol {
    width: 1.75rem;
    height: 1.75rem;
}
.gf-mark__text {
    display: inline-flex;
    align-items: baseline;
    gap: 0.35rem;
}
.gf-mark strong {
    font-family: 'Space Grotesk', 'Be Vietnam Pro', system-ui, sans-serif;
    color: var(--gf-text);
    font-size: 0.98rem;
    font-weight: 700;
    letter-spacing: -0.025em;
}
.gf-mark__studio {
    font-family: 'JetBrains Mono', monospace;
    font-size: 0.62rem;
    font-weight: 600;
    letter-spacing: 0.08em;
    color: var(--gf-brand);
    background: var(--gf-brand-soft);
    border: 1px solid color-mix(in srgb, var(--gf-brand) 25%, transparent);
    border-radius: 4px;
    padding: 0.08rem 0.34rem;
}
@media (max-width: 480px) {
    .gf-mark__studio {
        display: none;
    }
}
</style>
