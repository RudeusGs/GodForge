<script setup lang="ts">
import { useI18n } from 'vue-i18n';


export interface InspectorTab {
    id: string;
    label: string;
    icon?: string;
    badge?: number | string | null;
}

withDefaults(defineProps<{
    open: boolean;
    title: string;
    subtitle?: string;
    icon?: string;
    tabs?: InspectorTab[];
    activeTab?: string;
    minWidth?: number;
    maxWidth?: number;
    defaultWidth?: number;
    fullscreen?: boolean;
}>(), {
    subtitle: '',
    icon: 'bi-sliders',
    tabs: () => [],
    activeTab: '',
    minWidth: 300,
    maxWidth: 720,
    defaultWidth: 420,
    fullscreen: false,
});

const emit = defineEmits<{
    (e: 'update:activeTab', tabId: string): void;
    (e: 'close'): void;
    (e: 'toggle-fullscreen'): void;
}>();

const { t } = useI18n();
</script>

<template>
    <aside
        v-if="open"
        :aria-label="t('intelligence.graph.toolInspector')"
        class="flex h-full min-h-0 flex-col bg-[var(--gf-surface)]">
        <!-- Inspector Header -->
        <header class="flex items-center justify-between gap-2 border-b border-[var(--gf-border)] px-3.5 py-2.5">
            <div class="flex min-w-0 items-center gap-2">
                <span class="flex h-7 w-7 shrink-0 items-center justify-center rounded-md bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]">
                    <i class="bi text-sm" :class="icon" aria-hidden="true" />
                </span>
                <div class="min-w-0">
                    <h2 class="truncate text-sm font-semibold text-[var(--gf-text)]">{{ title }}</h2>
                    <p v-if="subtitle" class="truncate font-mono text-[11px] text-[var(--gf-text-muted)]">{{ subtitle }}</p>
                </div>
            </div>
            <div class="flex items-center gap-1">
                <slot name="header-actions" />
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="fullscreen ? t('common.actions.collapse') : t('common.actions.expand')"
                    :title="fullscreen ? t('common.actions.collapse') : t('common.actions.expand')"
                    @click="emit('toggle-fullscreen')"
                >
                    <i class="bi text-xs" :class="fullscreen ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen'" aria-hidden="true" />
                </button>
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="t('common.actions.close')"
                    :title="t('common.actions.close')"
                    @click="emit('close')"
                >
                    <i class="bi bi-x-lg text-xs" aria-hidden="true" />
                </button>
            </div>
        </header>

        <!-- Contextual Tabs -->
        <nav
            v-if="tabs.length > 0"
            class="flex items-center gap-1 overflow-x-auto border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-1.5"
            role="tablist"
            :aria-label="title"
        >
            <button
                v-for="tab in tabs"
                :key="tab.id"
                type="button"
                role="tab"
                :aria-selected="activeTab === tab.id"
                class="inline-flex shrink-0 items-center gap-1.5 rounded-md px-2.5 py-1 text-xs font-medium transition"
                :class="activeTab === tab.id
                    ? 'bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)] border border-[var(--gf-border)]'
                    : 'text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]'"
                @click="emit('update:activeTab', tab.id)"
            >
                <i v-if="tab.icon" class="bi text-[11px]" :class="tab.icon" aria-hidden="true" />
                <span>{{ tab.label }}</span>
                <span v-if="tab.badge != null" class="rounded bg-[var(--gf-surface-secondary)] px-1 font-mono text-[10px]">{{ tab.badge }}</span>
            </button>
        </nav>

        <!-- Independent Scrolling Content Body -->
        <div class="flex min-h-0 flex-1 flex-col overflow-y-auto p-3.5">
            <slot />
        </div>
    </aside>
</template>


