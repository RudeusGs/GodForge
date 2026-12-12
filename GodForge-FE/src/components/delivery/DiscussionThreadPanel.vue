<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type ReviewThread,
    type ReviewThreadDetail,
} from '@/api/delivery.api';
import { formatLocaleDate } from '@/i18n';
import { workspaceError } from '@/features/workspace/workspaceState';
import MarkdownRenderer from '@/components/ui/MarkdownRenderer.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = withDefaults(defineProps<{
    projectId: string;
    contextType: 'branch' | 'commit' | 'file' | 'source_range' | 'pull_request' | 'finding' | 'work_item';
    targetId: string;
    branchName?: string | null;
    commitSha?: string | null;
    filePath?: string | null;
    startLine?: number | null;
    endLine?: number | null;
    diffSide?: string | null;
    pullRequestId?: string | null;
    canCreate?: boolean;
    canModerate?: boolean;
    currentUserId?: string | null;
    compact?: boolean;
    organizationId?: string | null;
    highlightThreadId?: string | null;
}>(), {
    branchName: null,
    commitSha: null,
    filePath: null,
    startLine: null,
    endLine: null,
    diffSide: null,
    pullRequestId: null,
    canCreate: false,
    canModerate: false,
    currentUserId: null,
    compact: false,
    organizationId: null,
    highlightThreadId: null,
});

const emit = defineEmits<{
    (e: 'updated', threads: ReviewThread[]): void;
    (e: 'inspect-anchor', payload: { commitSha: string; filePath: string; startLine?: number | null }): void;
}>();

const { t } = useI18n();
const loading = ref(false);
const error = ref('');
const statusFilter = ref<'' | 'open' | 'resolved'>('');
const threads = ref<ReviewThread[]>([]);
const expandedDetails = ref<Record<string, ReviewThreadDetail>>({});
const replyDrafts = ref<Record<string, string>>({});
const editingCommentId = ref<string | null>(null);
const editDraft = ref('');
const showHistoryFor = ref<string | null>(null);
const copiedThreadId = ref<string | null>(null);

const newTitle = ref('');
const newContent = ref('');
const busy = ref(false);

const unresolvedCount = computed(() => threads.value.filter(th => th.status === 'open').length);

async function loadThreads() {
    if (!props.projectId || !props.targetId) return;
    loading.value = true;
    error.value = '';
    try {
        const res = await deliveryApi.listDiscussions(props.projectId, {
            contextType: props.contextType,
            targetId: props.targetId,
            branchName: props.contextType === 'branch' ? (props.branchName ?? undefined) : undefined,
            commitSha: props.contextType === 'source_range' || props.contextType === 'file' ? (props.commitSha ?? undefined) : undefined,
            filePath: props.filePath ?? undefined,
            pullRequestId: props.pullRequestId ?? undefined,
            status: statusFilter.value || undefined,
            page: 1,
            pageSize: 50,
        });
        threads.value = res.data ?? [];
        emit('updated', threads.value);
        // Auto-expand highlighted deep-link thread or first few threads.
        if (props.highlightThreadId && threads.value.some(th => th.id === props.highlightThreadId)) {
            void loadDetail(props.highlightThreadId);
        } else if (threads.value.length > 0 && threads.value.length <= 3) {
            for (const th of threads.value) {
                if (!expandedDetails.value[th.id]) {
                    void loadDetail(th.id);
                }
            }
        }
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function loadDetail(threadId: string) {
    try {
        const res = await deliveryApi.getDiscussion(props.projectId, threadId);
        expandedDetails.value = { ...expandedDetails.value, [threadId]: res.data };
    } catch (cause) {
        error.value = workspaceError(cause);
    }
}

async function createThread() {
    if (!props.canCreate || busy.value || !newContent.value.trim()) return;
    busy.value = true;
    error.value = '';
    try {
        const res = await deliveryApi.createDiscussion(props.projectId, {
            contextType: props.contextType,
            targetId: props.targetId,
            title: newTitle.value.trim() || null,
            content: newContent.value.trim(),
            branchName: props.branchName,
            commitSha: props.commitSha,
            filePath: props.filePath,
            startLine: props.startLine,
            endLine: props.endLine,
            diffSide: props.diffSide,
            pullRequestId: props.pullRequestId,
        });
        newTitle.value = '';
        newContent.value = '';
        expandedDetails.value = { ...expandedDetails.value, [res.data.thread.id]: res.data };
        await loadThreads();
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function submitReply(threadId: string) {
    const content = (replyDrafts.value[threadId] ?? '').trim();
    if (!content || busy.value) return;
    busy.value = true;
    error.value = '';
    try {
        const res = await deliveryApi.addComment(props.projectId, threadId, { content });
        replyDrafts.value[threadId] = '';
        expandedDetails.value = { ...expandedDetails.value, [threadId]: res.data };
        await loadThreads();
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function saveEdit(threadId: string, commentId: string, version: number) {
    if (!editDraft.value.trim() || busy.value) return;
    busy.value = true;
    error.value = '';
    try {
        const res = await deliveryApi.editComment(props.projectId, threadId, commentId, {
            content: editDraft.value.trim(),
            expectedVersion: version,
        });
        editingCommentId.value = null;
        editDraft.value = '';
        expandedDetails.value = { ...expandedDetails.value, [threadId]: res.data };
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function removeComment(threadId: string, commentId: string) {
    if (busy.value) return;
    busy.value = true;
    error.value = '';
    try {
        const res = await deliveryApi.deleteComment(props.projectId, threadId, commentId);
        expandedDetails.value = { ...expandedDetails.value, [threadId]: res.data };
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function toggleResolve(thread: ReviewThread) {
    if (busy.value) return;
    busy.value = true;
    error.value = '';
    try {
        const res = thread.status === 'open'
            ? await deliveryApi.resolveDiscussion(props.projectId, thread.id)
            : await deliveryApi.reopenDiscussion(props.projectId, thread.id);
        expandedDetails.value = { ...expandedDetails.value, [thread.id]: res.data };
        await loadThreads();
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}

async function copyPermalink(thread: ReviewThread) {
    try {
        let permalink = thread.permalink;
        if (props.organizationId && permalink.startsWith('/projects/')) {
            permalink = `/organizations/${props.organizationId}${permalink}`;
        }
        await navigator.clipboard?.writeText(window.location.origin + permalink);
        copiedThreadId.value = thread.id;
        setTimeout(() => {
            if (copiedThreadId.value === thread.id) copiedThreadId.value = null;
        }, 1500);
    } catch { /* ignore */ }
}

function anchorTone(status: string): 'success' | 'brand' | 'warning' | 'danger' | 'neutral' {
    switch (status) {
        case 'current': return 'success';
        case 'mapped': return 'brand';
        case 'outdated': return 'warning';
        case 'ambiguous': return 'danger';
        default: return 'neutral';
    }
}

watch(
    () => [props.projectId, props.contextType, props.targetId, props.commitSha, props.filePath, props.pullRequestId, statusFilter.value],
    () => { void loadThreads(); },
    { immediate: true },
);
</script>

<template>
    <div class="space-y-3">
        <div class="flex flex-wrap items-center justify-between gap-2">
            <div class="flex items-center gap-2">
                <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-secondary)]">
                    {{ t('delivery.discussions.heading') }}
                </h3>
                <GfBadge :tone="unresolvedCount > 0 ? 'warning' : 'neutral'">
                    {{ t('delivery.discussions.unresolvedCount', { count: unresolvedCount }) }}
                </GfBadge>
            </div>
            <div class="flex items-center gap-1.5 text-xs">
                <select v-model="statusFilter" class="workspace-input !py-1 text-xs">
                    <option value="">{{ t('delivery.discussions.filterAll') }}</option>
                    <option value="open">{{ t('delivery.discussions.filterOpen') }}</option>
                    <option value="resolved">{{ t('delivery.discussions.filterResolved') }}</option>
                </select>
                <button type="button" class="workspace-button !px-2 !py-1 text-xs" @click="loadThreads">
                    <i class="bi bi-arrow-clockwise" aria-hidden="true" />
                </button>
            </div>
        </div>

        <p v-if="error" role="alert" class="rounded-md border border-[var(--gf-danger)]/35 bg-[var(--gf-danger-soft)] px-3 py-2 text-xs text-[var(--gf-danger)]">
            {{ error }}
        </p>

        <!-- New thread composer -->
        <div v-if="canCreate" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
            <div v-if="filePath && startLine" class="mb-2 flex flex-wrap items-center gap-1.5 font-mono text-[11px] text-[var(--gf-text-muted)]">
                <i class="bi bi-code-square" aria-hidden="true" />
                <span>{{ filePath }}:{{ startLine }}<template v-if="endLine && endLine !== startLine">-{{ endLine }}</template></span>
                <GfBadge v-if="diffSide" tone="neutral">{{ diffSide }}</GfBadge>
                <span v-if="commitSha">@ {{ commitSha.slice(0, 8) }}</span>
            </div>
            <input
                v-if="!compact"
                v-model="newTitle"
                type="text"
                class="workspace-input mb-2 text-xs"
                :placeholder="t('delivery.discussions.titlePlaceholder')"
            />
            <textarea
                v-model="newContent"
                rows="2"
                class="workspace-input text-xs"
                :placeholder="t('delivery.discussions.commentPlaceholder')"
            />
            <div class="mt-2 flex items-center justify-between gap-2">
                <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.discussions.mentionHint') }}</span>
                <button type="button" class="gf-btn-primary !py-1 text-xs" :disabled="busy || !newContent.trim()" @click="createThread">
                    {{ t('delivery.discussions.startThread') }}
                </button>
            </div>
        </div>

        <!-- Threads list -->
        <p v-if="loading" class="text-xs text-[var(--gf-text-muted)]">{{ t('common.status.loading') }}</p>
        <p v-else-if="threads.length === 0" class="rounded-lg border border-dashed border-[var(--gf-border)] p-4 text-center text-xs text-[var(--gf-text-muted)]">
            {{ t('delivery.discussions.empty') }}
        </p>

        <div v-else class="space-y-2.5">
            <article
                v-for="th in threads"
                :key="th.id"
                class="rounded-lg border bg-[var(--gf-surface)] p-3"
                :class="highlightThreadId === th.id ? 'border-[var(--gf-brand)] ring-1 ring-[var(--gf-brand)]/40' : 'border-[var(--gf-border)]'"
            >
                <div class="flex flex-wrap items-start justify-between gap-2">
                    <div class="min-w-0 flex-1">
                        <div class="flex flex-wrap items-center gap-1.5">
                            <GfBadge :tone="th.status === 'open' ? 'warning' : 'success'">{{ th.status }}</GfBadge>
                            <GfBadge v-if="th.filePath" :tone="anchorTone(th.anchorStatus)">{{ th.anchorStatus }}</GfBadge>
                            <span class="text-xs font-semibold text-[var(--gf-text)]">
                                {{ th.title || (th.filePath ? `${th.filePath}${th.startLine ? `:${th.startLine}` : ''}` : th.contextType) }}
                            </span>
                        </div>
                        <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
                            <span>{{ th.createdByDisplayName }}</span>
                            <span>· {{ formatLocaleDate(th.createdAt) }}</span>
                            <span>· {{ th.commentCount }} {{ t('delivery.discussions.replies') }}</span>
                            <button
                                v-if="th.commitSha && th.filePath"
                                type="button"
                                class="font-mono text-[var(--gf-brand)] hover:underline"
                                @click="emit('inspect-anchor', { commitSha: th.commitSha, filePath: th.filePath, startLine: th.startLine })"
                            >
                                {{ th.commitSha.slice(0, 8) }}:{{ th.startLine ?? 1 }}
                            </button>
                        </div>
                    </div>
                    <div class="flex items-center gap-1">
                        <button type="button" class="workspace-button !px-2 !py-0.5 text-[11px]" @click="copyPermalink(th)">
                            {{ copiedThreadId === th.id ? t('delivery.discussions.copied') : t('delivery.discussions.permalink') }}
                        </button>
                        <button v-if="canCreate" type="button" class="workspace-button !px-2 !py-0.5 text-[11px]" :disabled="busy" @click="toggleResolve(th)">
                            {{ th.status === 'open' ? t('delivery.discussions.resolve') : t('delivery.discussions.reopen') }}
                        </button>
                        <button
                            type="button"
                            class="workspace-button !px-2 !py-0.5 text-[11px]"
                            @click="expandedDetails[th.id] ? (delete expandedDetails[th.id]) : loadDetail(th.id)"
                        >
                            {{ expandedDetails[th.id] ? t('delivery.discussions.collapse') : t('delivery.discussions.expand') }}
                        </button>
                    </div>
                </div>

                <!-- Original snippet & anchor mapping info -->
                <pre v-if="th.contextSnippet" class="mt-2 overflow-x-auto rounded bg-[var(--gf-canvas)] p-2 font-mono text-[11px] text-[var(--gf-text-secondary)]">{{ th.contextSnippet }}</pre>
                <p v-if="th.latestMapping && th.latestMapping.mappingStatus !== 'current'" class="mt-1.5 text-[11px] text-[var(--gf-warning)]">
                    {{ th.latestMapping.explanation }}
                </p>

                <!-- Expanded comments -->
                <div v-if="expandedDetails[th.id]" class="mt-3 space-y-2 border-t border-[var(--gf-border)] pt-2.5">
                    <div
                        v-for="c in expandedDetails[th.id]!.comments"
                        :key="c.id"
                        class="rounded-md bg-[var(--gf-canvas)] p-2.5 text-xs"
                    >
                        <div class="flex items-center justify-between gap-2 text-[11px] text-[var(--gf-text-muted)]">
                            <div class="flex items-center gap-1.5">
                                <span class="font-semibold text-[var(--gf-text)]">{{ c.authorDisplayName }}</span>
                                <span>{{ formatLocaleDate(c.createdAt) }}</span>
                                <span v-if="c.editCount > 0" class="italic">({{ t('delivery.discussions.edited', { count: c.editCount }) }})</span>
                            </div>
                            <div v-if="!c.isDeleted" class="flex items-center gap-1.5">
                                <button
                                    v-if="c.editHistory.length > 0"
                                    type="button"
                                    class="hover:underline"
                                    @click="showHistoryFor = showHistoryFor === c.id ? null : c.id"
                                >
                                    {{ t('delivery.discussions.history') }}
                                </button>
                                <button
                                    v-if="currentUserId === c.authorId || canModerate"
                                    type="button"
                                    class="hover:underline"
                                    @click="editingCommentId = c.id; editDraft = c.content"
                                >
                                    {{ t('delivery.discussions.edit') }}
                                </button>
                                <button
                                    v-if="currentUserId === c.authorId || canModerate"
                                    type="button"
                                    class="text-[var(--gf-danger)] hover:underline"
                                    @click="removeComment(th.id, c.id)"
                                >
                                    {{ t('delivery.discussions.delete') }}
                                </button>
                            </div>
                        </div>

                        <div v-if="editingCommentId === c.id" class="mt-2 space-y-1.5">
                            <textarea v-model="editDraft" rows="2" class="workspace-input text-xs" />
                            <div class="flex gap-1.5">
                                <button type="button" class="gf-btn-primary !py-0.5 text-xs" :disabled="busy" @click="saveEdit(th.id, c.id, c.version)">
                                    {{ t('common.actions.save') }}
                                </button>
                                <button type="button" class="workspace-button !py-0.5 text-xs" @click="editingCommentId = null">
                                    {{ t('common.actions.cancel') }}
                                </button>
                            </div>
                        </div>
                        <p v-else-if="c.isDeleted" class="mt-1 italic text-[var(--gf-text-muted)]">
                            {{ c.content }}<span v-if="c.moderationReason"> — {{ c.moderationReason }}</span>
                        </p>
                        <div v-else class="mt-1">
                            <MarkdownRenderer :content="c.content" />
                        </div>

                        <div v-if="showHistoryFor === c.id && c.editHistory.length" class="mt-2 space-y-1 border-t border-[var(--gf-border)] pt-1.5 text-[11px] text-[var(--gf-text-muted)]">
                            <div v-for="eh in c.editHistory" :key="eh.id" class="rounded bg-[var(--gf-surface)] p-1.5">
                                <span class="font-medium">{{ eh.editedByDisplayName }}</span> · {{ formatLocaleDate(eh.editedAt) }}
                                <p class="mt-0.5 whitespace-pre-wrap">{{ eh.previousContent }}</p>
                            </div>
                        </div>
                    </div>

                    <!-- Reply box -->
                    <div v-if="canCreate" class="flex gap-2 pt-1">
                        <input
                            v-model="replyDrafts[th.id]"
                            type="text"
                            class="workspace-input flex-1 text-xs"
                            :placeholder="t('delivery.discussions.replyPlaceholder')"
                            @keyup.enter="submitReply(th.id)"
                        />
                        <button
                            type="button"
                            class="workspace-button !py-1 text-xs"
                            :disabled="busy || !(replyDrafts[th.id] ?? '').trim()"
                            @click="submitReply(th.id)"
                        >
                            {{ t('delivery.discussions.replyBtn') }}
                        </button>
                    </div>
                </div>
            </article>
        </div>
    </div>
</template>
