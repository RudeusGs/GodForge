<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';

export interface MultiSelectOption {
    value: string;
    label: string;
    count?: number;
}

const props = withDefaults(defineProps<{
    label: string;
    options: MultiSelectOption[];
    modelValue: string[];
    placeholder?: string;
    searchable?: boolean;
    maxVisibleHeight?: string;
}>(), {
    placeholder: '',
    searchable: true,
    maxVisibleHeight: '164px',
});

const emit = defineEmits<{
    (e: 'update:modelValue', value: string[]): void;
}>();

const { t } = useI18n();
const search = ref('');

const filteredOptions = computed(() => {
    const q = search.value.trim().toLowerCase();
    if (!q) return props.options;
    return props.options.filter(
        o => o.label.toLowerCase().includes(q) || o.value.toLowerCase().includes(q),
    );
});

const selectedSet = computed(() => new Set(props.modelValue));

function toggle(value: string) {
    const next = selectedSet.value.has(value)
        ? props.modelValue.filter(v => v !== value)
        : [...props.modelValue, value];
    emit('update:modelValue', next);
}

function clearSelection() {
    if (props.modelValue.length > 0) emit('update:modelValue', []);
}
</script>

<template>
    <div class="space-y-1.5">
        <div class="flex items-center justify-between gap-2">
            <span class="text-[11px] font-medium text-[var(--gf-text-secondary)]">
                {{ label }}
                <span v-if="modelValue.length > 0" class="ml-1 font-mono text-[10px] text-[var(--gf-brand)]">({{ modelValue.length }})</span>
            </span>
            <button
                v-if="modelValue.length > 0"
                type="button"
                class="text-[10px] font-medium text-[var(--gf-text-muted)] hover:text-[var(--gf-brand)] hover:underline"
                @click="clearSelection"
            >
                {{ t('intelligence.graph.filterClearField') }}
            </button>
        </div>

        <div class="overflow-hidden rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)]">
            <div v-if="searchable && options.length > 6" class="border-b border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1">
                <input
                    v-model="search"
                    type="search"
                    class="w-full bg-transparent text-[11px] text-[var(--gf-text)] placeholder-[var(--gf-text-muted)] focus:outline-none"
                    :placeholder="placeholder || t('intelligence.graph.filterSearchOptions')"
                    :aria-label="label"
                />
            </div>

            <div
                class="flex flex-wrap gap-1 overflow-y-auto overscroll-contain p-1.5"
                :style="{ maxHeight: maxVisibleHeight }"
            >
                <button
                    v-for="opt in filteredOptions"
                    :key="opt.value"
                    type="button"
                    class="inline-flex items-center gap-1 rounded border px-1.5 py-0.5 text-[11px] transition"
                    :class="selectedSet.has(opt.value)
                        ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] font-medium text-[var(--gf-brand)]'
                        : 'border-[var(--gf-border)] bg-[var(--gf-surface)] text-[var(--gf-text-secondary)] hover:border-[var(--gf-border-strong)] hover:text-[var(--gf-text)]'"
                    :aria-pressed="selectedSet.has(opt.value)"
                    :data-option-value="opt.value"
                    @click="toggle(opt.value)"
                >
                    <span class="max-w-[180px] truncate">{{ opt.label }}</span>
                    <span v-if="opt.count != null" class="font-mono text-[9px] opacity-75">{{ opt.count }}</span>
                </button>
                <span v-if="filteredOptions.length === 0" class="px-1.5 py-1 text-[11px] text-[var(--gf-text-muted)]">
                    {{ t('intelligence.graph.filterNoMatches') }}
                </span>
            </div>
        </div>
    </div>
</template>
