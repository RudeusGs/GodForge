<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { DiffFile, DiffHunk, DiffLine, ParsedUnifiedDiff, ReviewThread } from '@/api/delivery.api';
import GfBadge from '@/components/ui/GfBadge.vue';
import DiscussionThreadPanel from './DiscussionThreadPanel.vue';

const props = withDefaults(defineProps<{
    projectId: string;
    organizationId?: string | null;
    diff: ParsedUnifiedDiff | null;
    pullRequestId?: string | null;
    threads?: ReviewThread[];
    canComment?: boolean;
    canModerate?: boolean;
    currentUserId?: string | null;
}>(), {
    organizationId: null,
    pullRequestId: null,
    threads: () => [],
    canComment: false,
    canModerate: false,
    currentUserId: null,
});

const emit = defineEmits<{
    (e: 'threads-updated'): void;
}>();

const { t } = useI18n();
const mode = ref<'unified' | 'split'>('unified');
const collapsedFiles = ref<Record<string, boolean>>({});
const activeAnchor = ref<{ filePath: string; line: number; side: 'old' | 'new'; commitSha: string } | null>(null);

function toggleFile(path: string) {
    collapsedFiles.value = { ...collapsedFiles.value, [path]: !collapsedFiles.value[path] };
}

function statusTone(status: string): 'success' | 'danger' | 'brand' | 'warning' | 'neutral' {
    switch (status) {
        case 'added': return 'success';
        case 'deleted': return 'danger';
        case 'renamed': return 'brand';
        default: return 'neutral';
    }
}

function lineClass(kind: string): string {
    if (kind === 'add') return 'bg-[var(--gf-success-soft)]/50 text-[var(--gf-text)]';
    if (kind === 'delete') return 'bg-[var(--gf-danger-soft)]/50 text-[var(--gf-text)]';
    return 'text-[var(--gf-text-secondary)]';
}

function openInlineComposer(file: DiffFile, line: DiffLine) {
    if (!props.diff) return;
    if (line.kind === 'delete' && line.oldLineNumber) {
        activeAnchor.value = {
            filePath: file.previousFilePath || file.filePath,
            line: line.oldLineNumber,
            side: 'old',
            commitSha: props.diff.baseCommitSha,
        };
    } else if (line.newLineNumber) {
        activeAnchor.value = {
            filePath: file.filePath,
            line: line.newLineNumber,
            side: 'new',
            commitSha: props.diff.headCommitSha,
        };
    }
}

function threadsForLine(filePath: string, lineNumber: number | null | undefined, side: 'old' | 'new') {
    if (!lineNumber) return 0;
    return props.threads.filter(th =>
        th.filePath === filePath &&
        th.startLine === lineNumber &&
        (!th.diffSide || th.diffSide === side),
    ).length;
}

interface SplitRow {
    left: DiffLine | null;
    right: DiffLine | null;
}

function buildSplitRows(hunk: DiffHunk): SplitRow[] {
    const rows: SplitRow[] = [];
    const lines = hunk.lines;
    let i = 0;
    while (i < lines.length) {
        const cur = lines[i]!;
        if (cur.kind === 'context') {
            rows.push({ left: cur, right: cur });
            i++;
            continue;
        }
        const dels: DiffLine[] = [];
        const adds: DiffLine[] = [];
        while (i < lines.length && lines[i]!.kind === 'delete') {
            dels.push(lines[i]!);
            i++;
        }
        while (i < lines.length && lines[i]!.kind === 'add') {
            adds.push(lines[i]!);
            i++;
        }
        const max = Math.max(dels.length, adds.length);
        for (let k = 0; k < max; k++) {
            rows.push({ left: dels[k] ?? null, right: adds[k] ?? null });
        }
    }
    return rows;
}
</script>

<template>
    <div class="space-y-3">
        <div class="flex flex-wrap items-center justify-between gap-2">
            <div class="text-xs text-[var(--gf-text-secondary)]">
                <template v-if="diff">
                    {{ t('delivery.diff.filesChanged', { count: diff.files.length }) }}
                    <span v-if="diff.truncated" class="ml-2 text-[var(--gf-warning)]">({{ t('delivery.diff.truncated') }})</span>
                </template>
            </div>
            <div class="inline-flex rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5 text-xs">
                <button
                    type="button"
                    class="rounded px-2.5 py-1 transition"
                    :class="mode === 'unified' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'"
                    @click="mode = 'unified'"
                >
                    {{ t('delivery.diff.unified') }}
                </button>
                <button
                    type="button"
                    class="rounded px-2.5 py-1 transition"
                    :class="mode === 'split' ? 'bg-[var(--gf-surface)] font-semibold text-[var(--gf-brand)]' : 'text-[var(--gf-text-secondary)]'"
                    @click="mode = 'split'"
                >
                    {{ t('delivery.diff.split') }}
                </button>
            </div>
        </div>

        <p v-if="!diff || diff.files.length === 0" class="rounded-lg border border-dashed border-[var(--gf-border)] p-6 text-center text-xs text-[var(--gf-text-muted)]">
            {{ t('delivery.diff.empty') }}
        </p>

        <div v-else class="space-y-3">
            <section
                v-for="file in diff.files"
                :key="file.filePath"
                class="overflow-hidden rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]"
            >
                <header class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2">
                    <button type="button" class="flex min-w-0 items-center gap-2 text-left" @click="toggleFile(file.filePath)">
                        <i :class="collapsedFiles[file.filePath] ? 'bi bi-chevron-right' : 'bi bi-chevron-down'" class="text-xs text-[var(--gf-text-muted)]" />
                        <span class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">{{ file.filePath }}</span>
                        <span v-if="file.previousFilePath" class="font-mono text-[11px] text-[var(--gf-text-muted)]">← {{ file.previousFilePath }}</span>
                        <GfBadge :tone="statusTone(file.status)">{{ file.status }}</GfBadge>
                    </button>
                    <div class="flex items-center gap-2 font-mono text-xs">
                        <span class="text-[var(--gf-success)]">+{{ file.additions }}</span>
                        <span class="text-[var(--gf-danger)]">-{{ file.deletions }}</span>
                    </div>
                </header>

                <div v-if="!collapsedFiles[file.filePath]">
                    <p v-if="file.isBinary" class="p-3 text-xs text-[var(--gf-text-muted)]">
                        {{ t('delivery.diff.binaryNotice') }}
                    </p>

                    <div v-else-if="mode === 'unified'" class="overflow-x-auto font-mono text-[12px]">
                        <div v-for="(hunk, hIdx) in file.hunks" :key="hIdx">
                            <div class="bg-[var(--gf-surface-secondary)] px-3 py-1 text-[11px] text-[var(--gf-text-muted)]">{{ hunk.header }}</div>
                            <div v-for="(line, lIdx) in hunk.lines" :key="lIdx">
                                <div class="group flex items-stretch leading-relaxed" :class="lineClass(line.kind)">
                                    <button
                                        v-if="canComment"
                                        type="button"
                                        class="w-7 shrink-0 select-none text-center text-[11px] text-[var(--gf-brand)] opacity-40 hover:opacity-100"
                                        :title="t('delivery.diff.addInlineComment')"
                                        @click="openInlineComposer(file, line)"
                                    >
                                        +
                                    </button>
                                    <span class="w-10 shrink-0 select-none border-r border-[var(--gf-border)]/50 px-1.5 text-right text-[11px] text-[var(--gf-text-muted)]">
                                        {{ line.oldLineNumber ?? '' }}
                                    </span>
                                    <span class="w-10 shrink-0 select-none border-r border-[var(--gf-border)]/50 px-1.5 text-right text-[11px] text-[var(--gf-text-muted)]">
                                        {{ line.newLineNumber ?? '' }}
                                    </span>
                                    <span class="w-5 shrink-0 select-none text-center text-[var(--gf-text-muted)]">
                                        {{ line.kind === 'add' ? '+' : line.kind === 'delete' ? '-' : ' ' }}
                                    </span>
                                    <span class="min-w-0 flex-1 whitespace-pre pr-3">{{ line.content }}</span>
                                    <GfBadge
                                        v-if="threadsForLine(line.kind === 'delete' ? (file.previousFilePath || file.filePath) : file.filePath, line.kind === 'delete' ? line.oldLineNumber : line.newLineNumber, line.kind === 'delete' ? 'old' : 'new') > 0"
                                        tone="brand"
                                        class="my-auto mr-2 shrink-0"
                                    >
                                        {{ threadsForLine(line.kind === 'delete' ? (file.previousFilePath || file.filePath) : file.filePath, line.kind === 'delete' ? line.oldLineNumber : line.newLineNumber, line.kind === 'delete' ? 'old' : 'new') }}
                                    </GfBadge>
                                </div>
                                <div
                                    v-if="activeAnchor && activeAnchor.filePath === (line.kind === 'delete' ? (file.previousFilePath || file.filePath) : file.filePath) && activeAnchor.line === (line.kind === 'delete' ? line.oldLineNumber : line.newLineNumber) && activeAnchor.side === (line.kind === 'delete' ? 'old' : 'new')"
                                    class="border-y border-[var(--gf-brand)]/40 bg-[var(--gf-surface)] p-3 font-sans"
                                >
                                    <div class="mb-2 flex items-center justify-between">
                                        <span class="font-mono text-[11px] text-[var(--gf-brand)]">
                                            {{ activeAnchor.filePath }}:{{ activeAnchor.line }} ({{ activeAnchor.side }})
                                        </span>
                                        <button type="button" class="text-xs text-[var(--gf-text-muted)] hover:underline" @click="activeAnchor = null">
                                            {{ t('common.actions.close') }}
                                        </button>
                                    </div>
                                    <DiscussionThreadPanel
                                        :project-id="projectId"
                                        :organization-id="organizationId"
                                        context-type="source_range"
                                        :target-id="`${activeAnchor.filePath}:${activeAnchor.line}`"
                                        :commit-sha="activeAnchor.commitSha"
                                        :file-path="activeAnchor.filePath"
                                        :start-line="activeAnchor.line"
                                        :end-line="activeAnchor.line"
                                        :diff-side="activeAnchor.side"
                                        :pull-request-id="pullRequestId"
                                        :can-create="canComment"
                                        :can-moderate="canModerate"
                                        :current-user-id="currentUserId"
                                        compact
                                        @updated="emit('threads-updated')"
                                    />
                                </div>
                            </div>
                        </div>
                    </div>

                    <!-- Split Diff Mode -->
                    <div v-else class="overflow-x-auto font-mono text-[12px]">
                        <div v-for="(hunk, hIdx) in file.hunks" :key="hIdx">
                            <div class="bg-[var(--gf-surface-secondary)] px-3 py-1 text-[11px] text-[var(--gf-text-muted)]">{{ hunk.header }}</div>
                            <div
                                v-for="(row, rIdx) in buildSplitRows(hunk)"
                                :key="rIdx"
                                class="grid grid-cols-2 divide-x divide-[var(--gf-border)]/60 leading-relaxed"
                            >
                                <div class="flex min-w-0" :class="row.left ? lineClass(row.left.kind) : 'bg-[var(--gf-canvas)]/40'">
                                    <span class="w-10 shrink-0 select-none px-1.5 text-right text-[11px] text-[var(--gf-text-muted)]">{{ row.left?.oldLineNumber ?? '' }}</span>
                                    <span class="min-w-0 flex-1 whitespace-pre px-2">{{ row.left?.content ?? '' }}</span>
                                </div>
                                <div class="flex min-w-0" :class="row.right ? lineClass(row.right.kind) : 'bg-[var(--gf-canvas)]/40'">
                                    <span class="w-10 shrink-0 select-none px-1.5 text-right text-[11px] text-[var(--gf-text-muted)]">{{ row.right?.newLineNumber ?? '' }}</span>
                                    <span class="min-w-0 flex-1 whitespace-pre px-2">{{ row.right?.content ?? '' }}</span>
                                </div>
                            </div>
                        </div>
                    </div>
                </div>
            </section>
        </div>
    </div>
</template>
