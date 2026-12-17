<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';

export type ProfileTab = 'overview' | 'projects' | 'repositories' | 'activity' | 'stars';

const props = defineProps<{
    activeTab: ProfileTab;
    projectsCount: number;
    repositoriesCount: number;
    starsCount: number;
    showSaved?: boolean;
}>();

const emit = defineEmits<{
    select: [tab: ProfileTab];
}>();

const { t } = useI18n();

const tabs = computed(() => {
    const base: Array<{ id: ProfileTab; icon: string; labelKey: string; count?: number }> = [
        { id: 'overview', icon: 'bi-book', labelKey: 'common.nav.overview' },
        { id: 'projects', icon: 'bi-grid', labelKey: 'common.nav.projects', count: props.projectsCount },
        { id: 'repositories', icon: 'bi-git', labelKey: 'workspace.profile.tabs.repositories', count: props.repositoriesCount },
        { id: 'activity', icon: 'bi-activity', labelKey: 'workspace.profile.tabs.activity' },
    ];
    if (props.showSaved || props.starsCount > 0) {
        base.push({ id: 'stars', icon: 'bi-bookmark', labelKey: 'workspace.profile.tabs.stars', count: props.starsCount });
    }
    return base;
});
</script>

<template>
    <nav
        class="flex items-center gap-1.5 overflow-x-auto border-b border-[var(--gf-border)] pb-2.5 text-sm"
        :aria-label="t('workspace.profile.tabs.navAria')"
    >
        <button
            v-for="tab in tabs"
            :key="tab.id"
            type="button"
            class="inline-flex shrink-0 items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-semibold transition"
            :class="activeTab === tab.id
                ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]'
                : 'text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]'"
            :aria-current="activeTab === tab.id ? 'page' : undefined"
            @click="emit('select', tab.id)"
        >
            <i class="bi" :class="tab.icon" aria-hidden="true" />
            <span>{{ t(tab.labelKey) }}</span>
            <span
                v-if="tab.count !== undefined"
                class="rounded-full bg-[var(--gf-surface-secondary)] px-1.5 py-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]"
            >
                {{ tab.count }}
            </span>
        </button>
    </nav>
</template>
