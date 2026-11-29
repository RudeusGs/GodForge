<script setup lang="ts">
import { computed } from 'vue';
import { renderSafeMarkdown } from '@/features/profile/safeMarkdown';

const props = defineProps<{
    content?: string | null;
    emptyText?: string;
}>();

const html = computed(() => renderSafeMarkdown(props.content));
</script>

<template>
    <div v-if="html" class="gf-markdown" v-html="html" />
    <p v-else-if="emptyText" class="text-xs text-[var(--gf-text-muted)]">{{ emptyText }}</p>
</template>

<style scoped>
.gf-markdown {
    color: var(--gf-text-secondary);
    font-size: 0.875rem;
    line-height: 1.65;
    word-break: break-word;
}

.gf-markdown :deep(h1),
.gf-markdown :deep(h2),
.gf-markdown :deep(h3),
.gf-markdown :deep(h4),
.gf-markdown :deep(h5),
.gf-markdown :deep(h6) {
    color: var(--gf-text);
    font-weight: 700;
    line-height: 1.3;
    margin-top: 1.25em;
    margin-bottom: 0.5em;
}

.gf-markdown :deep(h1) {
    font-size: 1.4rem;
    padding-bottom: 0.35rem;
    border-bottom: 1px solid var(--gf-border);
}

.gf-markdown :deep(h2) {
    font-size: 1.15rem;
    padding-bottom: 0.25rem;
    border-bottom: 1px solid var(--gf-border);
}

.gf-markdown :deep(h3) {
    font-size: 1rem;
}

.gf-markdown :deep(h4),
.gf-markdown :deep(h5),
.gf-markdown :deep(h6) {
    font-size: 0.9rem;
}

.gf-markdown :deep(> :first-child) {
    margin-top: 0;
}

.gf-markdown :deep(p) {
    margin: 0.65em 0;
}

.gf-markdown :deep(strong) {
    color: var(--gf-text);
    font-weight: 600;
}

.gf-markdown :deep(a) {
    color: var(--gf-brand);
    text-decoration: none;
}

.gf-markdown :deep(a:hover) {
    text-decoration: underline;
}

.gf-markdown :deep(ul) {
    list-style: disc;
    padding-left: 1.45rem;
    margin: 0.6em 0;
}

.gf-markdown :deep(ol) {
    list-style: decimal;
    padding-left: 1.45rem;
    margin: 0.6em 0;
}

.gf-markdown :deep(li) {
    margin: 0.28em 0;
}

.gf-markdown :deep(li.gf-task-item) {
    list-style: none;
    margin-left: -1.35rem;
    display: flex;
    align-items: baseline;
    gap: 0.45rem;
}

.gf-markdown :deep(.gf-task-box) {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 0.95rem;
    height: 0.95rem;
    border-radius: 3px;
    border: 1px solid var(--gf-border-strong);
    background: var(--gf-canvas);
    font-size: 0.65rem;
    flex-shrink: 0;
}

.gf-markdown :deep(.gf-task-checked) {
    border-color: var(--gf-brand);
    background: var(--gf-brand);
    color: #fff;
}

.gf-markdown :deep(blockquote) {
    margin: 0.85em 0;
    padding: 0.35rem 0.9rem;
    border-left: 3px solid var(--gf-brand);
    background: var(--gf-canvas);
    border-radius: 0 0.375rem 0.375rem 0;
    color: var(--gf-text-muted);
}

.gf-markdown :deep(hr) {
    border: 0;
    border-top: 1px solid var(--gf-border);
    margin: 1.25rem 0;
}

.gf-markdown :deep(code) {
    font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
    font-size: 0.82em;
    background: var(--gf-surface-secondary);
    border: 1px solid var(--gf-border);
    border-radius: 4px;
    padding: 0.1rem 0.35rem;
    color: var(--gf-text);
}

.gf-markdown :deep(.gf-md-code-block) {
    margin: 0.85em 0;
    border: 1px solid var(--gf-border);
    border-radius: 0.5rem;
    background: var(--gf-canvas);
    overflow: hidden;
}

.gf-markdown :deep(.gf-md-code-lang) {
    padding: 0.25rem 0.75rem;
    font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
    font-size: 0.68rem;
    text-transform: uppercase;
    letter-spacing: 0.04em;
    color: var(--gf-text-muted);
    border-bottom: 1px solid var(--gf-border);
    background: var(--gf-surface);
}

.gf-markdown :deep(.gf-md-code-block pre) {
    margin: 0;
    padding: 0.75rem 0.9rem;
    overflow-x: auto;
}

.gf-markdown :deep(.gf-md-code-block code) {
    border: 0;
    background: transparent;
    padding: 0;
    font-size: 0.78rem;
    line-height: 1.55;
}

.gf-markdown :deep(table) {
    display: block;
    width: 100%;
    max-width: 100%;
    overflow-x: auto;
    border-collapse: collapse;
    margin: 0.9em 0;
    font-size: 0.82rem;
}

.gf-markdown :deep(thead) {
    background: var(--gf-surface-secondary);
}

.gf-markdown :deep(th),
.gf-markdown :deep(td) {
    border: 1px solid var(--gf-border);
    padding: 0.5rem 0.75rem;
    text-align: left;
    vertical-align: top;
}

.gf-markdown :deep(th) {
    color: var(--gf-text);
    font-weight: 600;
}

.gf-markdown :deep(tbody tr:nth-child(even)) {
    background: var(--gf-canvas);
}

.gf-markdown :deep(img) {
    max-width: 100%;
    height: auto;
    border-radius: 0.5rem;
    border: 1px solid var(--gf-border);
}

.gf-markdown :deep(del),
.gf-markdown :deep(s) {
    opacity: 0.7;
}
</style>
