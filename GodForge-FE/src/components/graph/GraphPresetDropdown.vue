<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    QUICK_FILTER_PRESETS,
    type GraphPresetGroup,
    type GraphQuickPresetDefinition,
    type GraphQuickPresetId,
} from '@/features/graph/unifiedGraphFilter';

const props = defineProps<{
    activePresetId: GraphQuickPresetId | null;
}>();

const emit = defineEmits<{
    (e: 'select', presetId: GraphQuickPresetId): void;
    (e: 'clear'): void;
}>();

const { t } = useI18n();
const open = ref(false);
const query = ref('');
const rootRef = ref<HTMLElement | null>(null);
const inputRef = ref<HTMLInputElement | null>(null);

const activePreset = computed(() =>
    props.activePresetId ? QUICK_FILTER_PRESETS.find(p => p.id === props.activePresetId) ?? null : null,
);

const GROUP_ORDER: GraphPresetGroup[] = ['structure', 'code', 'quality'];

const groupedPresets = computed(() => {
    const q = query.value.trim().toLowerCase();
    const groups: { group: GraphPresetGroup; items: GraphQuickPresetDefinition[] }[] = [];

    for (const group of GROUP_ORDER) {
        const items = QUICK_FILTER_PRESETS.filter(p => {
            if (p.group !== group) return false;
            if (!q) return true;
            const label = t(`intelligence.advancedFilter.presets.${p.i18nKey}`).toLowerCase();
            return label.includes(q) || p.id.replace(/_/g, ' ').includes(q);
        });
        if (items.length > 0) groups.push({ group, items });
    }
    return groups;
});

async function toggle() {
    open.value = !open.value;
    if (open.value) {
        query.value = '';
        await nextTick();
        inputRef.value?.focus();
    }
}

function pick(presetId: GraphQuickPresetId) {
    emit('select', presetId);
    open.value = false;
}

function clearPreset() {
    emit('clear');
    open.value = false;
}

function onDocClick(e: MouseEvent) {
    if (!open.value) return;
    if (e.target instanceof Node && !rootRef.value?.contains(e.target)) {
        open.value = false;
    }
}

function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Escape' && open.value) {
        open.value = false;
    }
}

onMounted(() => {
    document.addEventListener('click', onDocClick);
    window.addEventListener('keydown', onKeyDown);
});

onUnmounted(() => {
    document.removeEventListener('click', onDocClick);
    window.removeEventListener('keydown', onKeyDown);
});
</script>

<template>
    <div ref="rootRef" class="relative shrink-0" data-testid="graph-preset-dropdown">
        <button
            type="button"
            class="inline-flex h-8 max-w-[196px] items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition"
            :class="activePreset
                ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'
                : 'border-[var(--gf-border-strong)] bg-[var(--gf-surface)] text-[var(--gf-text)] hover:bg-[var(--gf-surface-secondary)]'"
            :aria-expanded="open"
            aria-haspopup="listbox"
            :title="t('intelligence.advancedFilter.presetsLabel')"
            data-testid="preset-dropdown-trigger"
            @click.stop="toggle"
        >
            <i class="bi text-xs" :class="activePreset ? activePreset.icon : 'bi-sliders2-vertical'" aria-hidden="true" />
            <span class="truncate">
                {{ activePreset ? t(`intelligence.advancedFilter.presets.${activePreset.i18nKey}`) : t('intelligence.graph.presetsButton') }}
            </span>
            <i class="bi bi-chevron-down text-[10px] opacity-70" aria-hidden="true" />
        </button>

        <div
            v-if="open"
            class="absolute left-0 top-[calc(100%+6px)] z-50 w-72 overflow-hidden rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]"
            role="dialog"
            :aria-label="t('intelligence.advancedFilter.presetsLabel')"
            data-testid="preset-dropdown-menu"
        >
            <div class="border-b border-[var(--gf-border)] p-2">
                <div class="relative">
                    <i class="bi bi-search pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-[11px] text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <input
                        ref="inputRef"
                        v-model="query"
                        type="search"
                        class="workspace-input mt-0 min-h-7 w-full py-1 pl-7 pr-2 text-xs"
                        :placeholder="t('intelligence.graph.searchPresetsPlaceholder')"
                        :aria-label="t('intelligence.graph.searchPresetsPlaceholder')"
                        data-testid="preset-search-input"
                    />
                </div>
            </div>

            <div class="max-h-72 overflow-y-auto overscroll-contain p-1.5">
                <template v-if="groupedPresets.length">
                    <div v-for="section in groupedPresets" :key="section.group" class="mb-1.5 last:mb-0">
                        <p class="px-2 py-1 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                            {{ t(`intelligence.graph.presetGroups.${section.group}`) }}
                        </p>
                        <button
                            v-for="preset in section.items"
                            :key="preset.id"
                            type="button"
                            class="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-xs transition"
                            :class="activePresetId === preset.id
                                ? 'bg-[var(--gf-brand-soft)] font-semibold text-[var(--gf-brand)]'
                                : 'text-[var(--gf-text)] hover:bg-[var(--gf-surface-secondary)]'"
                            :data-preset-id="preset.id"
                            @click="pick(preset.id)"
                        >
                            <i class="bi shrink-0 text-xs" :class="preset.icon" aria-hidden="true" />
                            <span class="min-w-0 flex-1 truncate">{{ t(`intelligence.advancedFilter.presets.${preset.i18nKey}`) }}</span>
                            <i v-if="activePresetId === preset.id" class="bi bi-check-lg shrink-0 text-xs" aria-hidden="true" />
                        </button>
                    </div>
                </template>
                <p v-else class="px-3 py-4 text-center text-xs text-[var(--gf-text-muted)]">
                    {{ t('intelligence.graph.noMatchingPresets') }}
                </p>
            </div>

            <div v-if="activePreset" class="border-t border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1.5">
                <button
                    type="button"
                    class="flex w-full items-center justify-center gap-1 rounded px-2 py-1 text-xs font-medium text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]"
                    @click="clearPreset"
                >
                    <i class="bi bi-x-lg text-[10px]" aria-hidden="true" />
                    <span>{{ t('intelligence.graph.clearPreset') }}</span>
                </button>
            </div>
        </div>
    </div>
</template>
