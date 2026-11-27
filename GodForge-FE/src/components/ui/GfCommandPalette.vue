<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type GlobalSearchResult } from '@/api/intelligence.api';
import { getAppLocale, setAppLocale } from '@/i18n';
import { formatEntityTypeLabel } from '@/i18n/labels';
import { applyTheme } from '@/features/theme';

import type { Destination } from '@/features/workspace/navigation';
const props = defineProps<{ links: Destination[] }>();
const router = useRouter();
const route = useRoute();
const { t } = useI18n();

const open = ref(false);
const query = ref('');
const results = ref<GlobalSearchResult[]>([]);
const loading = ref(false);
const activeIndex = ref(0);
const inputRef = ref<HTMLInputElement>();
let debounceTimer: ReturnType<typeof setTimeout> | null = null;
let requestGen = 0;

interface PaletteCommand {
    id: string;
    label: string;
    icon: string;
    run: () => void;
}

const studioCommands = computed<PaletteCommand[]>(() => {
    const q = query.value.trim().toLowerCase();
    const list: PaletteCommand[] = [
        {
            id: 'cmd-lang',
            label: getAppLocale() === 'vi-VN' ? 'Switch language → English' : 'Chuyển ngôn ngữ → Tiếng Việt',
            icon: 'bi-translate',
            run: () => { setAppLocale(getAppLocale() === 'vi-VN' ? 'en-US' : 'vi-VN'); },
        },
        {
            id: 'cmd-theme',
            label: document.documentElement.dataset.theme === 'dark' ? t('common.theme.switchToLight') : t('common.theme.switchToDark'),
            icon: 'bi-circle-half',
            run: () => { applyTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark'); },
        },
        {
            id: 'cmd-prefs',
            label: t('common.nav.accountPreferences'),
            icon: 'bi-sliders',
            run: () => { void router.push({ name: 'accountPreferences' }); },
        },
    ];

    list.unshift(...props.links.map(item => ({
        id: item.name,
        label: t(item.label),
        icon: item.icon,
        run: () => {
            const params: Record<string, string> = {};
            if (typeof route.params.organizationId === 'string') params.organizationId = route.params.organizationId;
            if (typeof route.params.projectId === 'string') params.projectId = route.params.projectId;
            void router.push({ name: item.name, params });
        },
    })));
    if (!q) return list;
    return list.filter(c => c.label.toLowerCase().includes(q));
});

function openPalette() {
    open.value = true;
    activeIndex.value = 0;
    void nextTick(() => inputRef.value?.focus());
}

function closePalette() {
    open.value = false;
    query.value = '';
    results.value = [];
}

function onKeydown(e: KeyboardEvent) {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        if (open.value) closePalette();
        else openPalette();
    } else if (e.key === 'Escape' && open.value) {
        closePalette();
    }
}

watch(() => route.path, closePalette);
watch(query, (val) => {
    const gen = ++requestGen;
    if (debounceTimer) clearTimeout(debounceTimer);
    const trimmed = val.trim();
    activeIndex.value = 0;
    if (trimmed.length < 2) {
        results.value = [];
        loading.value = false;
        return;
    }
    debounceTimer = setTimeout(async () => {
        loading.value = true;
        try {
            const projectId = typeof route.params.projectId === 'string' ? route.params.projectId : undefined;
            const res = await intelligenceApi.searchGlobal(trimmed, projectId);
            if (gen === requestGen) results.value = res.data ?? [];
        } catch {
            if (gen === requestGen) results.value = [];
        } finally {
            if (gen === requestGen) loading.value = false;
        }
    }, 180);
});

function navigateResult(item: GlobalSearchResult) {
    closePalette();
    if (item.routeHint && item.routeHint.startsWith('/')) {
        void router.push(item.routeHint);
        return;
    }
    const orgId = item.organizationId || (typeof route.params.organizationId === 'string' ? route.params.organizationId : '');
    if (orgId) {
        if (item.entityType === 'finding') {
            void router.push(`/organizations/${orgId}/projects/${item.projectId}/findings`);
        } else if (item.entityType === 'scene' || item.entityType === 'script') {
            void router.push(`/organizations/${orgId}/projects/${item.projectId}/scenes`);
        } else if (item.entityType === 'asset') {
            void router.push(`/organizations/${orgId}/projects/${item.projectId}/assets`);
        } else {
            void router.push(`/organizations/${orgId}/projects/${item.projectId}`);
        }
    } else {
        void router.push('/dashboard');
    }
}

function runCommand(cmd: PaletteCommand) {
    closePalette();
    cmd.run();
}

onMounted(() => window.addEventListener('keydown', onKeydown));
onUnmounted(() => {
    window.removeEventListener('keydown', onKeydown);
    if (debounceTimer) clearTimeout(debounceTimer);
});

const iconFor = (type: string) =>
    type === 'scene' ? 'bi-boxes'
    : type === 'script' ? 'bi-file-earmark-code'
    : type === 'asset' ? 'bi-image'
    : type === 'finding' ? 'bi-exclamation-triangle'
    : 'bi-folder2';
</script>

<template>
    <button
        type="button"
        class="inline-flex h-8 items-center gap-2 rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-canvas)] px-2.5 text-xs text-[var(--gf-text-muted)] transition hover:border-[var(--gf-brand)] hover:text-[var(--gf-text)] sm:inline-flex"
        :aria-label="t('common.searchPalette.openLabel')"
        @click="openPalette"
    >
        <i class="bi bi-search text-[11px]" aria-hidden="true" />
        <span class="hidden max-w-44 truncate xl:block">{{ t('common.searchPalette.triggerPlaceholder') }}</span>
        <kbd class="hidden xl:block rounded border border-[var(--gf-border)] bg-[var(--gf-surface)] px-1.5 py-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]">Ctrl K</kbd>
    </button>

    <Teleport to="body">
        <div v-if="open" class="fixed inset-0 z-50 flex items-start justify-center bg-black/45 p-4 pt-16 backdrop-blur-[2px]" @click.self="closePalette">
            <div role="dialog" aria-modal="true" :aria-label="t('common.searchPalette.openLabel')" class="w-full max-w-xl overflow-hidden rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]">
                <div class="flex items-center gap-2.5 border-b border-[var(--gf-border)] px-3.5 py-2.5">
                    <i class="bi bi-search text-[var(--gf-brand)]" aria-hidden="true" />
                    <input
                        ref="inputRef"
                        v-model="query"
                        type="search"
                        :placeholder="t('common.searchPalette.inputPlaceholder')"
                        class="w-full bg-transparent text-sm text-[var(--gf-text)] placeholder-[var(--gf-text-muted)] focus:outline-none"
                    />
                    <button type="button" class="rounded border border-[var(--gf-border)] px-1.5 py-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]" @click="closePalette">ESC</button>
                </div>

                <div class="max-h-96 overflow-y-auto p-2">
                    <div v-if="studioCommands.length" class="mb-2">
                        <p class="px-2.5 py-1 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('common.searchPalette.groupCommands') }}</p>
                        <ul>
                            <li v-for="cmd in studioCommands" :key="cmd.id">
                                <button
                                    type="button"
                                    class="flex w-full items-center gap-2.5 rounded-md px-2.5 py-1.5 text-left text-xs text-[var(--gf-text)] transition hover:bg-[var(--gf-surface-secondary)]"
                                    @click="runCommand(cmd)"
                                >
                                    <i class="bi text-sm text-[var(--gf-brand)]" :class="cmd.icon" aria-hidden="true" />
                                    <span class="font-medium">{{ cmd.label }}</span>
                                </button>
                            </li>
                        </ul>
                    </div>

                    <p v-if="loading" class="p-4 text-center text-xs text-[var(--gf-text-muted)]">{{ t('common.searchPalette.searching') }}</p>
                    <p v-else-if="query.trim().length >= 2 && results.length === 0" class="p-4 text-center text-xs text-[var(--gf-text-muted)]">{{ t('common.searchPalette.empty') }}</p>
                    <div v-else-if="results.length > 0">
                        <p class="px-2.5 py-1 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('common.searchPalette.groupResults') }}</p>
                        <ul class="divide-y divide-[var(--gf-border)]">
                            <li v-for="(item, idx) in results" :key="`${item.entityType}-${item.projectId}-${idx}`">
                                <button
                                    type="button"
                                    class="flex w-full items-start gap-2.5 rounded-md px-2.5 py-2 text-left transition hover:bg-[var(--gf-surface-secondary)]"
                                    @click="navigateResult(item)"
                                >
                                    <i class="bi mt-0.5 text-sm text-[var(--gf-brand)]" :class="iconFor(item.entityType)" aria-hidden="true" />
                                    <div class="min-w-0 flex-1">
                                        <p class="truncate text-xs font-medium text-[var(--gf-text)]">{{ item.title }}</p>
                                        <p v-if="item.subtitle" class="truncate font-mono text-[11px] text-[var(--gf-text-muted)]">{{ item.subtitle }}</p>
                                    </div>
                                    <span class="gf-badge gf-badge--neutral shrink-0">{{ formatEntityTypeLabel(item.entityType) }}</span>
                                </button>
                            </li>
                        </ul>
                    </div>
                    <p v-else class="px-3 py-2 text-[11px] text-[var(--gf-text-muted)]">{{ t('common.searchPalette.hint') }}</p>
                </div>
            </div>
        </div>
    </Teleport>
</template>
