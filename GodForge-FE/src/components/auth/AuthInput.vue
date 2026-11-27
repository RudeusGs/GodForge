<script setup lang="ts">
import { computed, ref, useId } from 'vue';
import { useI18n } from 'vue-i18n';

const props = withDefaults(defineProps<{
    modelValue: string;
    label: string;
    id?: string;
    name?: string;
    type?: string;
    placeholder?: string;
    icon?: string;
    error?: string;
    hint?: string;
    autocomplete?: string;
    inputmode?: 'none' | 'text' | 'decimal' | 'numeric' | 'tel' | 'search' | 'email' | 'url';
    maxlength?: number | string;
    required?: boolean;
    disabled?: boolean;
}>(), {
    type: 'text',
    placeholder: '',
    icon: '',
    error: '',
    hint: '',
    autocomplete: 'off',
    name: '',
    id: '',
    inputmode: 'text',
    maxlength: undefined,
    required: false,
    disabled: false,
});

defineEmits<{
    (e: 'update:modelValue', value: string): void;
}>();

const { t } = useI18n();
const generatedId = useId();
const inputId = computed(() => props.id || `auth-${generatedId}`);
const passwordVisible = ref(false);
const actualType = computed(() => props.type === 'password' && passwordVisible.value ? 'text' : props.type);
const describedBy = computed(() => props.error ? `${inputId.value}-error` : props.hint ? `${inputId.value}-hint` : undefined);
</script>

<template>
    <div class="flex flex-col gap-1.5">
        <div class="flex items-center justify-between">
            <label :for="inputId" class="text-xs font-semibold text-[var(--gf-text)]">{{ label }}</label>
            <span v-if="!required" class="text-[11px] text-[var(--gf-text-muted)]">{{ $t('ui.optional') }}</span>
        </div>
        <div
            class="relative flex min-h-10 items-center overflow-hidden rounded-md border bg-[var(--gf-canvas)] transition focus-within:border-[var(--gf-brand)] focus-within:bg-[var(--gf-surface)] focus-within:shadow-[0_0_0_3px_var(--gf-brand-soft)]"
            :class="error ? 'border-[var(--gf-danger)]' : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-text-muted)]'"
        >
            <input
                :id="inputId"
                :name="name || inputId"
                :type="actualType"
                :value="modelValue"
                :placeholder="placeholder"
                :autocomplete="autocomplete"
                :inputmode="inputmode"
                :maxlength="maxlength"
                :required="required"
                :disabled="disabled"
                :aria-invalid="Boolean(error)"
                :aria-describedby="describedBy"
                class="w-full min-w-0 border-0 bg-transparent py-2.5 pl-3 pr-14 text-sm text-[var(--gf-text)] placeholder-[var(--gf-text-muted)] outline-none disabled:cursor-not-allowed disabled:opacity-55"
                @input="$emit('update:modelValue', ($event.target as HTMLInputElement).value)"
            />
            <button
                v-if="type === 'password'"
                type="button"
                class="absolute right-1.5 rounded px-2 py-1 text-xs font-semibold text-[var(--gf-text-secondary)] transition hover:bg-[var(--gf-brand-soft)] hover:text-[var(--gf-brand)]"
                :aria-label="passwordVisible ? t('public.auth.hidePasswordAria') : t('public.auth.showPasswordAria')"
                :aria-pressed="passwordVisible"
                @click="passwordVisible = !passwordVisible"
            >
                {{ passwordVisible ? t('public.auth.hidePassword') : t('public.auth.showPassword') }}
            </button>
            <slot name="action" />
        </div>
        <p v-if="error" :id="`${inputId}-error`" class="text-xs text-[var(--gf-danger)]">{{ error }}</p>
        <p v-else-if="hint" :id="`${inputId}-hint`" class="text-xs text-[var(--gf-text-muted)]">{{ hint }}</p>
    </div>
</template>
