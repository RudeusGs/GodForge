<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { detectLanguageLabel, tokenizeCodeLine } from '@/utils/codeTokenizer';
import { formatLocaleBytes } from '@/i18n';
import type { ReviewThread } from '@/api/delivery.api';
import GfBadge from '@/components/ui/GfBadge.vue';
import DiscussionThreadPanel from '@/components/delivery/DiscussionThreadPanel.vue';

export interface CodeViewerTab {
    id: string;
    path: string;
    label: string;
}

const props = withDefaults(defineProps<{
    filePath: string;
    commitSha?: string | null;
    branch?: string | null;
    content: string | null;
    sizeBytes?: number | null;
    loading?: boolean;
    error?: string | null;
    tabs?: CodeViewerTab[];
    activeTabId?: string | null;
    expandable?: boolean;
    expanded?: boolean;
    highlightLine?: number | null;
    reviewProjectId?: string | null;
    organizationId?: string | null;
    reviewEnabled?: boolean;
    canReviewComment?: boolean;
    canReviewModerate?: boolean;
    currentUserId?: string | null;
    reviewThreads?: ReviewThread[];
}>(), {
    commitSha: null,
    branch: null,
    sizeBytes: null,
    loading: false,
    error: null,
    tabs: () => [],
    activeTabId: null,
    expandable: false,
    expanded: false,
    highlightLine: null,
    reviewProjectId: null,
    organizationId: null,
    reviewEnabled: false,
    canReviewComment: false,
    canReviewModerate: false,
    currentUserId: null,
    reviewThreads: () => [],
});

const emit = defineEmits<{
    (e: 'select-tab', id: string): void;
    (e: 'close-tab', id: string): void;
    (e: 'close-other-tabs', id: string): void;
    (e: 'toggle-expand'): void;
    (e: 'review-threads-updated', threads: ReviewThread[]): void;
}>();

const selectedStartLine = ref<number | null>(null);
const selectedEndLine = ref<number | null>(null);
const reviewPanelOpen = ref(false);

const threadCountByLine = computed(() => {
    const map = new Map<number, number>();
    for (const th of props.reviewThreads) {
        if (!th.startLine) continue;
        map.set(th.startLine, (map.get(th.startLine) ?? 0) + 1);
    }
    return map;
});

function handleLineClick(lineNumber: number, event: MouseEvent) {
    if (!props.reviewEnabled || !props.reviewProjectId || !props.commitSha) return;
    if (event.shiftKey && selectedStartLine.value !== null) {
        selectedEndLine.value = Math.max(selectedStartLine.value, lineNumber);
        selectedStartLine.value = Math.min(selectedStartLine.value, lineNumber);
    } else {
        selectedStartLine.value = lineNumber;
        selectedEndLine.value = lineNumber;
    }
    reviewPanelOpen.value = true;
}

function isLineSelected(lineNumber: number): boolean {
    if (selectedStartLine.value === null) return false;
    const end = selectedEndLine.value ?? selectedStartLine.value;
    return lineNumber >= selectedStartLine.value && lineNumber <= end;
}

const { t } = useI18n();
const searchOpen = ref(false);
const searchQuery = ref('');
const activeMatchIdx = ref(0);
const jumpInput = ref('');
const focusedLine = ref<number | null>(null);
const wordWrap = ref(false);
const fontSize = ref(12);
const copiedField = ref<'code' | 'path' | null>(null);
const scrollContainer = ref<HTMLElement | null>(null);

const languageLabel = computed(() => detectLanguageLabel(props.filePath));
const rawLines = computed(() => (props.content ?? '').replace(/\r\n/g, '\n').split('\n'));

const tokenizedLines = computed(() =>
    rawLines.value.map((line, index) => ({
        number: index + 1,
        raw: line,
        tokens: tokenizeCodeLine(line, props.filePath),
    }))
);

const matchingLineNumbers = computed(() => {
    const q = searchQuery.value.trim().toLowerCase();
    if (!q) return [] as number[];
    const matches: number[] = [];
    for (let i = 0; i < rawLines.value.length; i++) {
        if (rawLines.value[i]!.toLowerCase().includes(q)) {
            matches.push(i + 1);
        }
    }
    return matches;
});

const matchingSet = computed(() => new Set(matchingLineNumbers.value));
const activeMatchLine = computed(() => matchingLineNumbers.value[activeMatchIdx.value] ?? null);

watch(matchingLineNumbers, (list) => {
    activeMatchIdx.value = 0;
    if (list.length > 0) scrollToLine(list[0]!);
});

watch(() => props.highlightLine, (line) => {
    if (line && line > 0) {
        focusedLine.value = line;
        scrollToLine(line);
    }
}, { immediate: true });

watch(() => props.filePath, () => {
    activeMatchIdx.value = 0;
    focusedLine.value = props.highlightLine ?? null;
    selectedStartLine.value = null;
    selectedEndLine.value = null;
    reviewPanelOpen.value = false;
});

function scrollToLine(lineNumber: number) {
    const el = scrollContainer.value?.querySelector(`[data-line="${lineNumber}"]`);
    if (el && typeof el.scrollIntoView === 'function') {
        el.scrollIntoView({ block: 'center', behavior: 'smooth' });
    }
}

function nextMatch() {
    if (!matchingLineNumbers.value.length) return;
    activeMatchIdx.value = (activeMatchIdx.value + 1) % matchingLineNumbers.value.length;
    scrollToLine(matchingLineNumbers.value[activeMatchIdx.value]!);
}

function prevMatch() {
    if (!matchingLineNumbers.value.length) return;
    activeMatchIdx.value = (activeMatchIdx.value - 1 + matchingLineNumbers.value.length) % matchingLineNumbers.value.length;
    scrollToLine(matchingLineNumbers.value[activeMatchIdx.value]!);
}

function jumpToLine() {
    const num = Number.parseInt(jumpInput.value, 10);
    if (!Number.isFinite(num) || num < 1 || num > rawLines.value.length) return;
    focusedLine.value = num;
    scrollToLine(num);
}

async function copyText(kind: 'code' | 'path') {
    const text = kind === 'code' ? (props.content ?? '') : props.filePath;
    if (!text) return;
    try {
        await navigator.clipboard?.writeText(text);
        copiedField.value = kind;
        setTimeout(() => {
            if (copiedField.value === kind) copiedField.value = null;
        }, 1600);
    } catch { /* ignore clipboard denial */ }
}

function tokenClass(kind: string): string {
    switch (kind) {
        case 'keyword': return 'text-[var(--gf-syn-keyword)] font-medium';
        case 'type': return 'text-[var(--gf-syn-type)]';
        case 'string': return 'text-[var(--gf-syn-string)]';
        case 'comment': return 'text-[var(--gf-syn-comment)] italic';
        case 'number': return 'text-[var(--gf-syn-number)]';
        case 'section': return 'text-[var(--gf-syn-section)] font-semibold';
        default: return 'text-[var(--gf-text)]';
    }
}
</script>

<template>
    <div :class="{ 'source-fullscreen': expanded }" class="flex h-full min-h-0 flex-col overflow-hidden rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]">
        <!-- Optional Read-Only Open File Tabs -->
        <div
            v-if="tabs.length > 0"
            class="flex items-center gap-1 overflow-x-auto border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1"
            role="tablist"
            :aria-label="$t('ui.openSourceFiles')"
        >
            <div
                v-for="tab in tabs"
                :key="tab.id"
                class="group inline-flex max-w-44 shrink-0 items-center gap-1.5 rounded-md border px-2 py-1 text-xs transition"
                :class="activeTabId === tab.id
                    ? 'border-[var(--gf-brand)]/40 bg-[var(--gf-surface)] text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]'
                    : 'border-transparent text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)]'"
            >
                <button
                    type="button"
                    role="tab"
                    :aria-selected="activeTabId === tab.id"
                    class="truncate font-mono text-[11px]"
                    :title="tab.path"
                    @click="emit('select-tab', tab.id)"
                >
                    {{ tab.label }}
                </button>
                <button
                    type="button"
                    class="inline-flex h-4 w-4 items-center justify-center rounded hover:bg-[var(--gf-surface-secondary)]"
                    :aria-label="`${t('intelligence.codeViewer.closeTab')} ${tab.label}`"
                    @click.stop="emit('close-tab', tab.id)"
                >
                    <i class="bi bi-x text-xs" aria-hidden="true" />
                </button>
            </div>
            <button
                v-if="tabs.length > 1 && activeTabId"
                type="button"
                class="ml-auto shrink-0 rounded px-1.5 py-0.5 text-[10px] text-[var(--gf-text-muted)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]"
                @click="emit('close-other-tabs', activeTabId)"
            >
                {{ t('intelligence.codeViewer.closeOtherTabs') }}
            </button>
        </div>

        <!-- Provenance & Controls Header -->
        <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2">
            <div class="min-w-0 flex-1">
                <div class="flex flex-wrap items-center gap-1.5">
                    <span class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]" :title="filePath">{{ filePath }}</span>
                    <GfBadge tone="neutral">{{ languageLabel }}</GfBadge>
                    <GfBadge tone="brand">{{ t('intelligence.codeViewer.readOnly') }}</GfBadge>
                </div>
                <div class="mt-0.5 flex flex-wrap items-center gap-2 font-mono text-[10px] text-[var(--gf-text-muted)]">
                    <span v-if="branch">{{ branch }}</span>
                    <span v-if="commitSha">@ {{ commitSha.slice(0, 8) }}</span>
                    <span v-if="sizeBytes != null">· {{ formatLocaleBytes(sizeBytes) }}</span>
                    <span v-if="content != null">· {{ t('intelligence.codeViewer.linesCount', { count: rawLines.length }) }}</span>
                </div>
            </div>

            <div class="flex items-center gap-1">
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-pressed="searchOpen"
                    :aria-label="t('intelligence.codeViewer.searchPlaceholder')"
                    :title="t('intelligence.codeViewer.searchPlaceholder')"
                    @click="searchOpen = !searchOpen"
                >
                    <i class="bi bi-search text-xs" aria-hidden="true" />
                </button>
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-pressed="wordWrap"
                    :aria-label="t('intelligence.codeViewer.wordWrap')"
                    :title="t('intelligence.codeViewer.wordWrap')"
                    @click="wordWrap = !wordWrap"
                >
                    <i class="bi bi-text-wrap text-xs" aria-hidden="true" />
                </button>
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="t('intelligence.codeViewer.fontDecrease')"
                    :title="t('intelligence.codeViewer.fontDecrease')"
                    @click="fontSize = Math.max(10, fontSize - 1)"
                >
                    <span class="font-mono text-[10px] font-bold">A-</span>
                </button>
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="t('intelligence.codeViewer.fontIncrease')"
                    :title="t('intelligence.codeViewer.fontIncrease')"
                    @click="fontSize = Math.min(17, fontSize + 1)"
                >
                    <span class="font-mono text-[11px] font-bold">A+</span>
                </button>
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="t('intelligence.codeViewer.copyPath')"
                    :title="copiedField === 'path' ? t('common.actions.copied') : t('intelligence.codeViewer.copyPath')"
                    @click="copyText('path')"
                >
                    <i class="bi text-xs" :class="copiedField === 'path' ? 'bi-check2 text-[var(--gf-success)]' : 'bi-link-45deg'" aria-hidden="true" />
                </button>
                <button
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="t('intelligence.codeViewer.copyCode')"
                    :title="copiedField === 'code' ? t('common.actions.copied') : t('intelligence.codeViewer.copyCode')"
                    :disabled="content == null"
                    @click="copyText('code')"
                >
                    <i class="bi text-xs" :class="copiedField === 'code' ? 'bi-check2 text-[var(--gf-success)]' : 'bi-clipboard'" aria-hidden="true" />
                </button>
                <button
                    v-if="expandable"
                    type="button"
                    class="gf-icon-btn"
                    :aria-label="expanded ? t('intelligence.codeViewer.exitFullscreen') : t('intelligence.codeViewer.expandFullscreen')"
                    :title="expanded ? t('intelligence.codeViewer.exitFullscreen') : t('intelligence.codeViewer.expandFullscreen')"
                    @click="emit('toggle-expand')"
                >
                    <i class="bi text-xs" :class="expanded ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen'" aria-hidden="true" />
                </button>
            </div>
        </div>

        <!-- Search & Jump-to-Line Bar -->
        <div v-if="searchOpen" class="flex flex-wrap items-center gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-3 py-1.5 text-xs">
            <div class="relative flex-1 min-w-36">
                <input
                    v-model="searchQuery"
                    type="search"
                    class="workspace-input mt-0 min-h-7 py-1 text-xs"
                    :placeholder="t('intelligence.codeViewer.searchPlaceholder')"
                    :aria-label="t('intelligence.codeViewer.searchPlaceholder')"
                    @keydown.enter.prevent="nextMatch"
                />
            </div>
            <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                {{ matchingLineNumbers.length ? t('intelligence.codeViewer.matchesCount', { current: activeMatchIdx + 1, total: matchingLineNumbers.length }) : t('intelligence.codeViewer.noMatches') }}
            </span>
            <button type="button" class="gf-icon-btn h-7 w-7" :disabled="!matchingLineNumbers.length" :aria-label="t('intelligence.codeViewer.prevMatch')" @click="prevMatch">
                <i class="bi bi-chevron-up text-xs" aria-hidden="true" />
            </button>
            <button type="button" class="gf-icon-btn h-7 w-7" :disabled="!matchingLineNumbers.length" :aria-label="t('intelligence.codeViewer.nextMatch')" @click="nextMatch">
                <i class="bi bi-chevron-down text-xs" aria-hidden="true" />
            </button>
            <form class="flex items-center gap-1" @submit.prevent="jumpToLine">
                <input
                    v-model="jumpInput"
                    type="number"
                    min="1"
                    :max="rawLines.length"
                    class="workspace-input mt-0 min-h-7 w-20 py-1 font-mono text-xs"
                    :placeholder="t('intelligence.codeViewer.jumpLinePlaceholder')"
                    :aria-label="t('intelligence.codeViewer.jumpLineLabel')"
                />
            </form>
        </div>

        <!-- Body: Loading Skeleton / Error / Safe Escaped Tokenized Source -->
        <div ref="scrollContainer" class="min-h-0 flex-1 overflow-auto overscroll-contain bg-[var(--gf-surface)] p-0">
            <div v-if="loading" class="space-y-2 p-4" role="status" :aria-label="t('intelligence.codeViewer.loading')">
                <div class="h-3.5 w-3/4 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
                <div class="h-3.5 w-1/2 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
                <div class="h-3.5 w-5/6 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
                <div class="h-3.5 w-2/3 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            </div>

            <div v-else-if="error" role="alert" class="m-3 rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]">
                {{ error }}
            </div>

            <pre
                v-else-if="content !== null"
                class="m-0 py-2 font-mono leading-relaxed"
                :class="wordWrap ? 'whitespace-pre-wrap break-all' : 'whitespace-pre'"
                :style="{ fontSize: `${fontSize}px` }"
            ><code><span
                v-for="line in tokenizedLines"
                :key="line.number"
                :data-line="line.number"
                class="flex px-3 hover:bg-[var(--gf-surface-secondary)]/60"
                :class="{
                    'bg-[var(--gf-syn-match-active)]': activeMatchLine === line.number,
                    'bg-[var(--gf-syn-match-bg)]': activeMatchLine !== line.number && matchingSet.has(line.number),
                    'bg-[var(--gf-brand-soft)]': (focusedLine === line.number || isLineSelected(line.number)) && activeMatchLine !== line.number,
                }"
            ><button
                v-if="reviewEnabled && reviewProjectId && commitSha"
                type="button"
                class="mr-3 inline-flex w-12 shrink-0 select-none items-center justify-end gap-1 text-right text-[var(--gf-text-muted)] hover:text-[var(--gf-brand)]"
                :title="t('delivery.discussions.clickLineToReview')"
                @click="handleLineClick(line.number, $event)"
            ><span v-if="threadCountByLine.get(line.number)" class="rounded bg-[var(--gf-brand)] px-1 text-[9px] font-bold text-white">{{ threadCountByLine.get(line.number) }}</span><span>{{ line.number }}</span></button><span v-else class="mr-4 inline-block w-9 shrink-0 select-none text-right text-[var(--gf-text-muted)]">{{ line.number }}</span><span class="min-w-0 flex-1"><template v-for="(tok, tIdx) in line.tokens" :key="tIdx"><span :class="tokenClass(tok.kind)">{{ tok.text }}</span></template>{{ line.raw === '' ? ' ' : '' }}</span></span></code></pre>
        </div>

        <!-- Optional Collapsible Inline Source Review Panel -->
        <div
            v-if="reviewEnabled && reviewProjectId && commitSha && reviewPanelOpen && selectedStartLine"
            class="max-h-72 overflow-y-auto border-t border-[var(--gf-brand)]/40 bg-[var(--gf-surface)] p-3"
        >
            <div class="mb-2 flex items-center justify-between gap-2 text-xs">
                <span class="font-mono font-semibold text-[var(--gf-brand)]">
                    {{ filePath }}:{{ selectedStartLine }}<template v-if="selectedEndLine && selectedEndLine !== selectedStartLine">-{{ selectedEndLine }}</template>
                </span>
                <button type="button" class="text-xs text-[var(--gf-text-muted)] hover:underline" @click="reviewPanelOpen = false">
                    {{ t('common.actions.close') }}
                </button>
            </div>
            <DiscussionThreadPanel
                :project-id="reviewProjectId"
                :organization-id="organizationId"
                context-type="source_range"
                :target-id="`${filePath}:${selectedStartLine}`"
                :branch-name="branch"
                :commit-sha="commitSha"
                :file-path="filePath"
                :start-line="selectedStartLine"
                :end-line="selectedEndLine"
                diff-side="file"
                :can-create="canReviewComment"
                :can-moderate="canReviewModerate"
                :current-user-id="currentUserId"
                compact
                @updated="emit('review-threads-updated', $event)"
            />
        </div>
    </div>
</template>

<style scoped>
.source-fullscreen{position:fixed;inset:6px;z-index:48;height:auto;box-shadow:var(--gf-shadow-float)}
</style>
