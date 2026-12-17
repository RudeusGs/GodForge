<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { CodeRange } from '@/api/codeIntelligence.api';
import { detectLanguageLabel, tokenizeCodeLine } from '@/utils/codeTokenizer';
import {
    fragmentLine,
    inlineHighlight,
    splitSourceLines,
    type HighlightRole,
    type InlineHighlight,
} from '@/features/code-intelligence/sourceRanges';
import GfBadge from '@/components/ui/GfBadge.vue';

/**
 * The evidence source viewer.
 *
 * <para>
 * This viewer is the evidence surface of the Code Intelligence Studio. It
 * highlights the <em>exact</em> syntactic ranges produced by the deterministic
 * analyzer — never the first textual occurrence of an identifier.
 * </para>
 *
 * <para>
 * The highlighting is applied to the tokenized text of a line, so the source
 * is rendered as escaped text and never as markup.
 * </para>
 */

/** A highlight that is anchored on a physical line. */
export interface LineHighlight {
    /** The 1-based physical line the highlight belongs to. */
    line: number;
    /** The exact range inside that line. */
    range: CodeRange;
    /** The accessible role of the highlight. */
    role: HighlightRole;
}

const props = withDefaults(defineProps<{
    filePath: string;
    commitSha?: string | null;
    content: string | null;
    sizeBytes?: number | null;
    loading?: boolean;
    error?: string | null;
    highlights?: LineHighlight[];
    /** The line the viewer scrolls to when the content changes. */
    focusLine?: number | null;
    /** Optional caption describing what the highlights mean. */
    caption?: string | null;
}>(), {
    commitSha: null,
    sizeBytes: null,
    loading: false,
    error: null,
    highlights: () => [],
    focusLine: null,
    caption: null,
});

const { t } = useI18n();
const visibleRoles = computed(() => [...new Set(props.highlights.map(h => h.role))]);
const scrollContainer = ref<HTMLElement | null>(null);
const focusedLine = ref<number | null>(null);

const rawLines = computed(() => splitSourceLines(props.content ?? ''));

/**
 * The inline highlights, keyed by physical line.
 *
 * Only single-line ranges are rendered inline. A multi-line range is shown
 * through its first and last line so the reader can still see where the
 * expression starts and ends.
 */
const highlightsByLine = computed<Map<number, InlineHighlight[]>>(() => {
    const result = new Map<number, InlineHighlight[]>();
    for (const highlight of props.highlights) {
        const range = highlight.range;
        if (!range || range.startLine <= 0) continue;

        if (range.startLine === range.endLine) {
            const segments = inlineHighlight(range, highlight.role);
            if (!segments.length) continue;
            const bucket = result.get(range.startLine) ?? [];
            bucket.push(...segments);
            result.set(range.startLine, bucket);
            continue;
        }

        const startSegments = inlineHighlight(
            { ...range, endLine: range.startLine, endColumn: Number.MAX_SAFE_INTEGER },
            highlight.role,
        );
        if (startSegments.length) {
            const bucket = result.get(range.startLine) ?? [];
            bucket.push(...startSegments);
            result.set(range.startLine, bucket);
        }
        const endSegments = inlineHighlight(
            { ...range, startLine: range.endLine, startColumn: 1 },
            highlight.role,
        );
        if (endSegments.length) {
            const bucket = result.get(range.endLine) ?? [];
            bucket.push(...endSegments);
            result.set(range.endLine, bucket);
        }
    }
    return result;
});

const highlightedLines = computed(() => new Set(highlightsByLine.value.keys()));

const tokenizedLines = computed(() =>
    rawLines.value.map((line, index) => ({
        number: index + 1,
        raw: line,
        fragments: fragmentLine(
            tokenizeCodeLine(line, props.filePath),
            highlightsByLine.value.get(index + 1) ?? [],
        ),
    })),
);

/** The syntax colour class of a token kind. */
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

const languageLabel = computed(() => detectLanguageLabel(props.filePath));

/** The badge label of a highlight role. */
function roleLabel(role: HighlightRole): string {
    return t(`intelligence.codeIntelligence.highlightRoles.${role}`);
}

/** The CSS classes of a highlight role. */
function roleClass(role: HighlightRole): string {
    return `gf-hl gf-hl-${role}`;
}

function scrollToLine(lineNumber: number) {
    const el = scrollContainer.value?.querySelector(`[data-line="${lineNumber}"]`);
    const container = scrollContainer.value;
    if (el && container) {
        container.scrollTop += el.getBoundingClientRect().top - container.getBoundingClientRect().top - container.clientHeight / 2;
    }
}

watch(
    () => [props.focusLine, props.content] as const,
    ([line]) => {
        if (line && line > 0) {
            focusedLine.value = line;
            scrollToLine(line);
        }
    },
    { immediate: true, flush: 'post' },
);
</script>

<template>
    <div class="flex h-full min-h-0 flex-col overflow-hidden rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]">
        <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2">
            <div class="min-w-0 flex-1">
                <div class="flex flex-wrap items-center gap-1.5">
                    <span class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]" :title="filePath">{{ filePath }}</span>
                    <GfBadge tone="neutral">{{ languageLabel }}</GfBadge>
                    <GfBadge v-if="commitSha" tone="brand">{{ commitSha.slice(0, 8) }}</GfBadge>
                </div>
                <p v-if="caption" class="mt-0.5 text-[10px] text-[var(--gf-text-muted)]">{{ caption }}</p>
            </div>
            <span v-if="content != null" class="font-mono text-[10px] text-[var(--gf-text-muted)]">
                {{ t('intelligence.codeViewer.linesCount', { count: rawLines.length }) }}
            </span>
        </div>

        <!-- Accessible legend: every role is named, never color-only. -->
        <div v-if="highlightedLines.size > 0" class="flex flex-wrap items-center gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-surface-secondary)] px-3 py-1.5">
            <span
                v-for="role in visibleRoles"
                :key="role"
                class="inline-flex items-center gap-1 text-[10px] text-[var(--gf-text-secondary)]"
            >
                <span :class="roleClass(role)" aria-hidden="true">&nbsp;</span>
                <span>{{ roleLabel(role) }}</span>
            </span>
        </div>

        <div ref="scrollContainer" class="min-h-0 flex-1 overflow-auto overscroll-contain bg-[var(--gf-surface)]">
            <div v-if="loading" class="space-y-2 p-4" role="status">
                <div class="h-3.5 w-3/4 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
                <div class="h-3.5 w-1/2 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
                <div class="h-3.5 w-5/6 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            </div>

            <div v-else-if="error" role="alert" class="m-3 rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] p-3 text-xs text-[var(--gf-danger)]">
                {{ error }}
            </div>

            <pre v-else-if="content !== null" class="m-0 py-2 font-mono text-[12px] leading-relaxed whitespace-pre"><code><span
                v-for="line in tokenizedLines"
                :key="line.number"
                :data-line="line.number"
                class="flex px-3"
                :class="focusedLine === line.number ? 'bg-[var(--gf-brand-soft)]' : ''"
            ><span class="mr-4 inline-block w-9 shrink-0 select-none text-right text-[var(--gf-text-muted)]">{{ line.number }}</span><span class="min-w-0 flex-1"><template v-for="(fragment, fIdx) in line.fragments" :key="fIdx"><span :class="fragment.role ? roleClass(fragment.role) : tokenClass(fragment.tokenKind)">{{ fragment.text }}</span></template>{{ line.raw === '' ? ' ' : '' }}</span></span></code></pre>
        </div>
    </div>
</template>

<style scoped>
/* The highlight marks are applied to the raw text through the tokenizer, so
   they are rendered as spans with an accessible class and a background. */
.gf-hl {
    border-radius: 2px;
    padding: 1px 0;
    box-decoration-break: clone;
    -webkit-box-decoration-break: clone;
}

.gf-hl-declaration {
    background: color-mix(in srgb, var(--gf-brand) 26%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-brand);
}

.gf-hl-call {
    background: color-mix(in srgb, var(--gf-accent) 22%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-accent);
}

.gf-hl-read {
    background: color-mix(in srgb, var(--gf-info) 20%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-info);
}

.gf-hl-write {
    background: color-mix(in srgb, var(--gf-warning) 22%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-warning);
}

.gf-hl-read-write {
    background: color-mix(in srgb, var(--gf-warning) 18%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-warning);
}

.gf-hl-signal-emit {
    background: color-mix(in srgb, var(--gf-success) 22%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-success);
}

.gf-hl-signal-subscription {
    background: color-mix(in srgb, var(--gf-success) 14%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-success);
}

.gf-hl-unresolved {
    background: color-mix(in srgb, var(--gf-danger) 20%, transparent);
    box-shadow: inset 0 -2px 0 var(--gf-danger);
    text-decoration: underline wavy var(--gf-danger);
}
</style>
