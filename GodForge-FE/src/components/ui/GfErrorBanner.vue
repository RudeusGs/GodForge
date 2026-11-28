<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { UserFacingError } from '@/i18n/errors';

const props = withDefaults(defineProps<{
    error: UserFacingError | null;
    tone?: 'danger' | 'warning' | 'info';
    showActions?: boolean;
    retryLabel?: string;
    dismissible?: boolean;
    busy?: boolean;
}>(), {
    tone: 'danger',
    showActions: true,
    retryLabel: '',
    dismissible: false,
    busy: false,
});

const emit = defineEmits<{
    retry: [];
    dismiss: [];
}>();

const { t } = useI18n();
const copiedRef = ref(false);

const toneClasses = computed(() => {
    if (props.tone === 'warning') {
        return 'border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] text-[var(--gf-text)]';
    }
    if (props.tone === 'info') {
        return 'border-[var(--gf-brand)]/35 bg-[var(--gf-brand-soft)] text-[var(--gf-text)]';
    }
    return 'border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] text-[var(--gf-text)]';
});

const iconClass = computed(() => {
    if (props.tone === 'warning') return 'bi-exclamation-triangle-fill text-[var(--gf-warning)]';
    if (props.tone === 'info') return 'bi-info-circle-fill text-[var(--gf-brand)]';
    return 'bi-x-octagon-fill text-[var(--gf-danger)]';
});

async function copyReference() {
    if (!props.error?.referenceId) return;
    try {
        await navigator.clipboard.writeText(props.error.referenceId);
        copiedRef.value = true;
        window.setTimeout(() => { copiedRef.value = false; }, 2000);
    } catch { /* clipboard unavailable */ }
}
</script>

<template>
    <div v-if="error" role="alert" class="rounded-lg border px-4 py-3 text-sm" :class="toneClasses">
        <div class="flex items-start justify-between gap-3">
            <div class="flex min-w-0 items-start gap-2.5">
                <i class="bi mt-0.5 shrink-0 text-base" :class="iconClass" aria-hidden="true" />
                <div class="min-w-0 space-y-1">
                    <p class="font-semibold text-[var(--gf-text)]">{{ error.title }}</p>
                    <p class="text-xs leading-relaxed text-[var(--gf-text-secondary)]">{{ error.description }}</p>
                    <ul v-if="showActions && error.recommendedActions.length" class="list-disc space-y-0.5 pl-4 pt-1 text-xs text-[var(--gf-text-secondary)]">
                        <li v-for="(step, idx) in error.recommendedActions" :key="idx">{{ step }}</li>
                    </ul>
                    <div class="flex flex-wrap items-center gap-2 pt-2">
                        <slot name="actions">
                            <button
                                v-if="error.retryable"
                                type="button"
                                class="workspace-button min-h-7 px-3 text-xs"
                                :disabled="busy"
                                @click="emit('retry')"
                            >
                                {{ retryLabel || t('common.actions.retry') }}
                            </button>
                        </slot>
                        <button
                            v-if="error.referenceId"
                            type="button"
                            class="text-[11px] text-[var(--gf-text-muted)] underline-offset-2 hover:underline"
                            @click="copyReference"
                        >
                            {{ copiedRef ? t('common.actions.copied') : `${t('common.errors.referenceId')}: ${error.referenceId.slice(0, 12)}` }}
                        </button>
                    </div>
                </div>
            </div>
            <button
                v-if="dismissible"
                type="button"
                class="shrink-0 rounded p-1 text-xs text-[var(--gf-text-muted)] hover:text-[var(--gf-text)]"
                :aria-label="t('common.actions.close')"
                @click="emit('dismiss')"
            >
                <i class="bi bi-x-lg" aria-hidden="true" />
            </button>
        </div>
    </div>
</template>
