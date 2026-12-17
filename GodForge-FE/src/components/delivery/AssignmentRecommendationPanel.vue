<script setup lang="ts">
import { onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { deliveryApi, type WorkItemRecommendations } from '@/api/delivery.api';
import { workspaceError } from '@/features/workspace/workspaceState';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    projectId: string;
    workItemKey: string;
    canAssign?: boolean;
    canSelectReviewer?: boolean;
    busy?: boolean;
}>();

const emit = defineEmits<{
    (e: 'assign', userId: string): void;
    (e: 'select-reviewer', userId: string): void;
}>();

const { t, te } = useI18n();
const loading = ref(false);
const error = ref('');
const data = ref<WorkItemRecommendations | null>(null);

async function load() {
    if (!props.projectId || !props.workItemKey) return;
    loading.value = true;
    error.value = '';
    try {
        data.value = (await deliveryApi.getWorkItemRecommendations(props.projectId, props.workItemKey)).data;
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

function confidenceTone(level: string): 'success' | 'warning' | 'neutral' {
    if (level === 'high') return 'success';
    if (level === 'medium') return 'warning';
    return 'neutral';
}

function formatExplanation(key: string, params: Record<string, string>) {
    return te(key) ? t(key, params) : key;
}

watch(() => [props.projectId, props.workItemKey], () => { void load(); });
onMounted(() => { void load(); });
</script>

<template>
    <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 space-y-3 text-xs">
        <div class="flex items-center justify-between gap-2">
            <div>
                <h4 class="font-semibold text-[var(--gf-text)]">{{ t('delivery.recommend.title') }}</h4>
                <p class="text-[11px] text-[var(--gf-text-muted)]">{{ t('delivery.recommend.subtitle') }}</p>
            </div>
            <button type="button" class="workspace-button !px-2 !py-0.5 text-[11px]" :disabled="loading" @click="load">
                <i class="bi bi-arrow-clockwise" aria-hidden="true" />
            </button>
        </div>

        <p v-if="error" class="text-[var(--gf-danger)]">{{ error }}</p>
        <p v-else-if="loading && !data" class="text-[var(--gf-text-muted)]">{{ t('common.status.loading') }}</p>

        <template v-else-if="data">
            <div v-if="data.assigneeRecommendations.length === 0" class="text-[var(--gf-text-muted)]">
                {{ t('delivery.recommend.noCandidates') }}
            </div>
            <ul v-else class="space-y-2">
                <li
                    v-for="cand in data.assigneeRecommendations.slice(0, 5)"
                    :key="cand.userId"
                    class="rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] p-2.5 space-y-1.5"
                >
                    <div class="flex flex-wrap items-center justify-between gap-2">
                        <div class="flex flex-wrap items-center gap-1.5">
                            <span class="font-semibold text-[var(--gf-text)]">{{ cand.displayName }}</span>
                            <GfBadge tone="brand">{{ cand.totalScore.toFixed(1) }} / 100</GfBadge>
                            <GfBadge :tone="confidenceTone(cand.confidenceLevel)">
                                {{ t('delivery.recommend.completeness', { pct: cand.dataCompletenessPercent }) }}
                            </GfBadge>
                            <GfBadge :tone="cand.capacityState === 'overallocated' ? 'danger' : 'neutral'">
                                {{ cand.capacityState }}
                            </GfBadge>
                        </div>
                        <button
                            v-if="canAssign"
                            type="button"
                            class="gf-btn-primary !px-2.5 !py-0.5 text-[11px]"
                            :disabled="busy"
                            @click="emit('assign', cand.userId)"
                        >
                            {{ t('delivery.recommend.assignBtn') }}
                        </button>
                    </div>
                    <div class="grid grid-cols-2 gap-1.5 sm:grid-cols-4 font-mono text-[10px] text-[var(--gf-text-muted)]">
                        <span>{{ t('delivery.recommend.capFit') }}: {{ cand.capacityFitScore }}</span>
                        <span>{{ t('delivery.recommend.skillMatch') }}: {{ cand.skillMatchScore }}</span>
                        <span>{{ t('delivery.recommend.moduleFam') }}: {{ cand.moduleFamiliarityScore }}</span>
                        <span>{{ t('delivery.recommend.avail') }}: {{ cand.scheduleAvailabilityScore }}</span>
                    </div>
                    <ul class="space-y-0.5 text-[11px] text-[var(--gf-text-secondary)]">
                        <li v-for="(exp, idx) in cand.explanations" :key="idx">• {{ formatExplanation(exp.key, exp.params) }}</li>
                    </ul>
                </li>
            </ul>

            <div v-if="data.reviewerRecommendations.length > 0" class="border-t border-[var(--gf-border)] pt-2.5 space-y-1.5">
                <h5 class="text-[11px] font-semibold uppercase tracking-wide text-[var(--gf-text-muted)]">
                    {{ t('delivery.recommend.suggestedReviewers') }}
                </h5>
                <div class="flex flex-wrap gap-1.5">
                    <button
                        v-for="rev in data.reviewerRecommendations.slice(0, 4)"
                        :key="rev.userId"
                        type="button"
                        class="workspace-button !px-2 !py-1 text-[11px]"
                        :disabled="!canSelectReviewer || busy"
                        @click="emit('select-reviewer', rev.userId)"
                    >
                        {{ rev.displayName }} · {{ rev.totalScore.toFixed(0) }} ({{ rev.pendingReviewCount }} PR)
                    </button>
                </div>
            </div>
        </template>
    </div>
</template>
