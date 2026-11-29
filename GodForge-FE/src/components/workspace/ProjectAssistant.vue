<script setup lang="ts">
import { computed, defineAsyncComponent, nextTick, ref } from 'vue';
import { useI18n } from 'vue-i18n';
const Advisory = defineAsyncComponent(() => import('@/views/ProjectAiAdvisoryView.vue'));
const { t } = useI18n();

type PanelMode = 'open' | 'minimized' | 'closed';

const mode = ref<PanelMode>('closed');
const started = ref(false);
const expanded = ref(false);
const launcher = ref<HTMLButtonElement>();
const closeButton = ref<HTMLButtonElement>();

const panelVisible = computed(() => mode.value !== 'closed');

async function show() {
    started.value = true;
    mode.value = 'open';
    await nextTick();
    closeButton.value?.focus();
}

function minimize() {
    // Minimizing MUST NOT discard the tracked analysis job: the advisory component
    // stays mounted (v-show) so an in-flight worker job keeps its progress state.
    mode.value = 'minimized';
    expanded.value = false;
}

function restore() {
    mode.value = 'open';
}

async function close() {
    mode.value = 'closed';
    await nextTick();
    launcher.value?.focus();
}
</script>

<template>
    <div
        class="project-assistant"
        :class="{ 'project-assistant--expanded': expanded }"
        @keydown.esc.stop="close"
    >
        <section
            v-if="started"
            v-show="panelVisible"
            class="assistant-panel"
            :class="{ 'assistant-panel--expanded': expanded }"
            role="region"
            :aria-label="t('common.notifications.assistantTitle')"
        >
            <header class="assistant-header">
                <span class="assistant-avatar" aria-hidden="true"><i class="bi bi-stars" /></span>
                <div class="min-w-0 flex-1">
                    <h2 class="truncate text-sm font-semibold text-[var(--gf-text)]">{{ t('common.notifications.assistantTitle') }}</h2>
                    <p class="truncate text-[11px] text-[var(--gf-text-muted)]">{{ t('common.notifications.assistantNote') }}</p>
                </div>
                <div class="flex shrink-0 items-center gap-0.5">
                    <button
                        type="button"
                        class="gf-icon-btn h-7 w-7"
                        :aria-label="expanded ? t('common.notifications.assistantRestore') : t('common.notifications.assistantExpand')"
                        :title="expanded ? t('common.notifications.assistantRestore') : t('common.notifications.assistantExpand')"
                        :aria-pressed="expanded"
                        @click="expanded = !expanded"
                    >
                        <i class="bi" :class="expanded ? 'bi-arrows-angle-contract' : 'bi-arrows-angle-expand'" aria-hidden="true" />
                    </button>
                    <button
                        type="button"
                        class="gf-icon-btn h-7 w-7"
                        :aria-label="t('common.notifications.assistantMinimize')"
                        :title="t('common.notifications.assistantMinimize')"
                        @click="minimize"
                    >
                        <i class="bi bi-dash-lg" aria-hidden="true" />
                    </button>
                    <button
                        ref="closeButton"
                        type="button"
                        class="gf-icon-btn h-7 w-7"
                        :aria-label="t('common.actions.close')"
                        :title="t('common.actions.close')"
                        @click="close"
                    >
                        <i class="bi bi-x-lg" aria-hidden="true" />
                    </button>
                </div>
            </header>
            <div class="assistant-content">
                <Advisory embedded />
            </div>
        </section>

        <button
            v-show="mode === 'closed'"
            ref="launcher"
            class="assistant-launcher"
            type="button"
            :aria-label="t('common.notifications.assistantOpen')"
            :title="t('common.notifications.assistantOpen')"
            @click="show"
        >
            <i class="bi bi-chat-dots-fill" aria-hidden="true" />
        </button>

        <!-- Minimized affordance: a small bar that keeps the panel reachable without
             discarding the running advisory job. -->
        <button
            v-if="mode === 'minimized'"
            type="button"
            class="assistant-minimized"
            :aria-label="t('common.notifications.assistantRestore')"
            :title="t('common.notifications.assistantRestore')"
            @click="restore"
        >
            <i class="bi bi-stars" aria-hidden="true" />
            <span class="truncate">{{ t('common.notifications.assistantTitle') }}</span>
        </button>
    </div>
</template>

<style scoped>
.project-assistant {
    position: fixed;
    right: 18px;
    bottom: 18px;
    z-index: 35;
    display: flex;
    flex-direction: column;
    align-items: flex-end;
    gap: 8px;
}

/* The launcher sits BELOW the canvas minimap band so it can never cover it. */
.assistant-launcher {
    display: grid;
    place-items: center;
    height: 48px;
    width: 48px;
    border-radius: 50%;
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-brand);
    color: var(--gf-brand-contrast);
    font-size: 20px;
    box-shadow: var(--gf-shadow-float);
    cursor: pointer;
    transition: transform 0.14s ease, box-shadow 0.14s ease;
}
.assistant-launcher:hover { transform: translateY(-1px); }
.assistant-launcher:focus-visible { outline: 2px solid var(--gf-brand); outline-offset: 3px; }

.assistant-panel {
    display: flex;
    flex-direction: column;
    width: min(430px, calc(100vw - 36px));
    height: min(640px, calc(100dvh - 110px));
    border: 1px solid var(--gf-border-strong);
    border-radius: var(--gf-radius-lg);
    overflow: hidden;
    background: var(--gf-surface);
    box-shadow: var(--gf-shadow-float);
}
.assistant-panel--expanded {
    width: min(760px, calc(100vw - 36px));
    height: min(840px, calc(100dvh - 60px));
}

.assistant-header {
    display: flex;
    align-items: center;
    gap: 10px;
    flex-shrink: 0;
    padding: 10px 12px;
    border-bottom: 1px solid var(--gf-border);
    background: var(--gf-surface);
}
.assistant-avatar {
    display: grid;
    place-items: center;
    width: 30px;
    height: 30px;
    border-radius: 50%;
    background: var(--gf-brand-soft);
    color: var(--gf-brand);
    flex: none;
}
.assistant-content {
    flex: 1;
    min-height: 0;
    min-width: 0;
    overflow-y: auto;
    overscroll-behavior: contain;
    padding: 12px;
    background: var(--gf-canvas);
}

.assistant-minimized {
    display: inline-flex;
    align-items: center;
    gap: 8px;
    max-width: min(280px, calc(100vw - 36px));
    padding: 7px 12px;
    border-radius: 999px;
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-surface);
    color: var(--gf-text-secondary);
    font-size: 12px;
    font-weight: 600;
    box-shadow: var(--gf-shadow-float);
    cursor: pointer;
}
.assistant-minimized:hover { color: var(--gf-text); }
.assistant-minimized:focus-visible { outline: 2px solid var(--gf-brand); outline-offset: 2px; }

.assistant-spinner {
    width: 11px;
    height: 11px;
    border-radius: 50%;
    border: 2px solid color-mix(in srgb, var(--gf-brand) 35%, transparent);
    border-top-color: var(--gf-brand);
    animation: assistant-spin 0.8s linear infinite;
    flex: none;
}
@keyframes assistant-spin { to { transform: rotate(360deg); } }
@media (max-width: 640px) {
    .project-assistant { right: 12px; bottom: 12px; }
    .assistant-panel { width: calc(100vw - 24px); height: min(72dvh, calc(100dvh - 24px)); }
    .assistant-panel--expanded { width: calc(100vw - 24px); height: calc(100dvh - 24px); }
    .assistant-launcher { height: 44px; width: 44px; font-size: 18px; }
}

@media (prefers-reduced-motion: reduce) {
    .assistant-spinner { animation: none; }
    .assistant-launcher { transition: none; }
}
</style>
