<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { deliveryApi, type MyWorkSummary } from '@/api/delivery.api';
import { workspaceError } from '@/features/workspace/workspaceState';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

const { t } = useI18n();
const loading = ref(true);
const error = ref('');
const summary = ref<MyWorkSummary | null>(null);

async function load() {
    loading.value = true;
    error.value = '';
    try {
        summary.value = (await deliveryApi.getGlobalMyWork()).data;
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

onMounted(() => { void load(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="load">
        <div v-if="summary" class="space-y-5">
            <div>
                <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('delivery.myWork.title') }}</h1>
                <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.myWork.subtitle') }}</p>
            </div>

            <div class="grid gap-4 md:grid-cols-2">
                <!-- Action Required & Requested Reviews -->
                <section class="workspace-panel space-y-3">
                    <h2 class="text-sm font-semibold">{{ t('delivery.myWork.actionRequired') }} ({{ summary.actionRequired.length + summary.requestedReviews.length }})</h2>
                    <ul class="space-y-2 text-xs">
                        <li v-for="entry in summary.actionRequired" :key="entry.workItem.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                {{ entry.workItem.key }} · {{ entry.workItem.title }}
                            </router-link>
                            <div class="mt-1 flex items-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                <GfBadge tone="warning">{{ entry.actionReason }}</GfBadge>
                                <span>{{ entry.projectName }}</span>
                            </div>
                        </li>
                        <li v-for="rev in summary.requestedReviews" :key="rev.pullRequest.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectPullRequests', params: { organizationId: rev.organizationId, projectId: rev.projectId }, query: { pr: rev.pullRequest.id } }">
                                PR #{{ rev.pullRequest.number }} · {{ rev.pullRequest.title }}
                            </router-link>
                            <div class="mt-1 flex items-center gap-2 text-[11px] text-[var(--gf-text-muted)]">
                                <GfBadge tone="brand">{{ t('delivery.myWork.reviewRequested') }}</GfBadge>
                                <span>{{ rev.projectName }}</span>
                            </div>
                        </li>
                        <li v-if="summary.actionRequired.length === 0 && summary.requestedReviews.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                    </ul>
                </section>

                <!-- Overdue & Due Soon -->
                <section class="workspace-panel space-y-3">
                    <h2 class="text-sm font-semibold">{{ t('delivery.myWork.deadlines') }} ({{ summary.overdue.length + summary.dueSoon.length }})</h2>
                    <ul class="space-y-2 text-xs">
                        <li v-for="entry in summary.overdue" :key="entry.workItem.id" class="rounded border border-[var(--gf-danger)]/35 bg-[var(--gf-canvas)] p-2.5">
                            <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                {{ entry.workItem.key }} · {{ entry.workItem.title }}
                            </router-link>
                            <div class="mt-1 flex items-center gap-2 text-[11px]">
                                <GfBadge tone="danger">{{ t('delivery.myWork.overdue') }}</GfBadge>
                                <span class="font-mono text-[var(--gf-text-muted)]">{{ entry.workItem.dueDate }}</span>
                                <span class="text-[var(--gf-text-muted)]">{{ entry.projectName }}</span>
                            </div>
                        </li>
                        <li v-for="entry in summary.dueSoon" :key="entry.workItem.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <router-link class="font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                {{ entry.workItem.key }} · {{ entry.workItem.title }}
                            </router-link>
                            <div class="mt-1 flex items-center gap-2 text-[11px]">
                                <GfBadge tone="warning">{{ t('delivery.myWork.dueSoon') }}</GfBadge>
                                <span class="font-mono text-[var(--gf-text-muted)]">{{ entry.workItem.dueDate }}</span>
                                <span class="text-[var(--gf-text-muted)]">{{ entry.projectName }}</span>
                            </div>
                        </li>
                        <li v-if="summary.overdue.length === 0 && summary.dueSoon.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                    </ul>
                </section>

                <!-- All Assigned Work -->
                <section class="workspace-panel space-y-3">
                    <h2 class="text-sm font-semibold">{{ t('delivery.myWork.assigned') }} ({{ summary.assignedWork.length }})</h2>
                    <ul class="space-y-2 text-xs">
                        <li v-for="entry in summary.assignedWork" :key="entry.workItem.id" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-canvas)] p-2.5">
                            <router-link class="truncate font-medium text-[var(--gf-brand)] hover:underline" :to="{ name: 'projectWorkItems', params: { organizationId: entry.organizationId, projectId: entry.projectId }, query: { item: entry.workItem.key } }">
                                {{ entry.workItem.key }} · {{ entry.workItem.title }}
                            </router-link>
                            <div class="flex shrink-0 items-center gap-1">
                                <GfBadge v-if="entry.workItem.isBlocked" tone="danger">{{ t('delivery.work.blocked') }}</GfBadge>
                                <GfBadge tone="neutral">{{ entry.workItem.status }}</GfBadge>
                            </div>
                        </li>
                        <li v-if="summary.assignedWork.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                    </ul>
                </section>

                <!-- Mentioned Discussions -->
                <section class="workspace-panel space-y-3">
                    <h2 class="text-sm font-semibold">{{ t('delivery.myWork.mentions') }} ({{ summary.mentionedDiscussions.length }})</h2>
                    <ul class="space-y-2 text-xs">
                        <li v-for="th in summary.mentionedDiscussions" :key="th.id" class="rounded bg-[var(--gf-canvas)] p-2.5">
                            <div class="font-medium text-[var(--gf-text)]">{{ th.title || th.filePath || th.targetId }}</div>
                            <div class="mt-0.5 text-[11px] text-[var(--gf-text-muted)]">{{ th.contextType }} · {{ th.createdByDisplayName }}</div>
                        </li>
                        <li v-if="summary.mentionedDiscussions.length === 0" class="text-[var(--gf-text-muted)]">—</li>
                    </ul>
                </section>
            </div>
        </div>
    </ResourceState>
</template>
