<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    codeIntelligenceApi,
    type DependencyPathResult,
} from '@/api/codeIntelligence.api';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    projectId: string;
    commitSha: string;
    availableModules: string[];
}>();

const emit = defineEmits<{
    (e: 'open-file', filePath: string, line?: number | null): void;
    (e: 'open-module', moduleKey: string): void;
}>();

const { t } = useI18n();

const sourceType = ref<'file' | 'module' | 'symbol'>('file');
const sourceId = ref('');
const targetType = ref<'file' | 'module' | 'symbol'>('file');
const targetId = ref('');
const maxDepth = ref(6);
const includeReverse = ref(false);
const includeSymbolRefs = ref(true);

const loading = ref(false);
const errorMsg = ref('');
const result = ref<DependencyPathResult | null>(null);

async function runSearch() {
    if (!props.projectId || !sourceId.value.trim() || !targetId.value.trim()) return;
    loading.value = true;
    errorMsg.value = '';
    try {
        const res = await codeIntelligenceApi.findDependencyPaths(props.projectId, {
            commitSha: props.commitSha || undefined,
            sourceType: sourceType.value,
            sourceId: sourceId.value.trim(),
            targetType: targetType.value,
            targetId: targetId.value.trim(),
            maxDepth: maxDepth.value,
            maxPaths: 5,
            includeReverse: includeReverse.value,
            includeSymbolRefs: includeSymbolRefs.value,
        });
        result.value = res.data;
    } catch {
        errorMsg.value = t('intelligence.paths.searchFailed');
        result.value = null;
    } finally {
        loading.value = false;
    }
}

function swapEndpoints() {
    const st = sourceType.value;
    const sid = sourceId.value;
    sourceType.value = targetType.value;
    sourceId.value = targetId.value;
    targetType.value = st;
    targetId.value = sid;
}

function statusTone(status: DependencyPathResult['status']) {
    if (status === 'found') return 'success';
    if (status === 'search_incomplete') return 'warning';
    return 'neutral';
}
</script>

<template>
    <div class="min-h-0 flex-1 overflow-auto p-4" data-testid="dependency-path-finder">
        <div class="mx-auto max-w-5xl space-y-4">
            <form class="space-y-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-4 text-xs" @submit.prevent="runSearch">
                <div>
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.paths.title') }}</h2>
                    <p class="mt-0.5 text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.paths.subtitle') }}</p>
                </div>

                <div class="grid gap-3 md:grid-cols-[1fr_auto_1fr] md:items-end">
                    <div class="space-y-1.5">
                        <div class="flex items-center justify-between gap-2">
                            <span class="font-semibold text-[var(--gf-text)]">{{ t('intelligence.paths.sourceLabel') }}</span>
                            <select v-model="sourceType" class="workspace-input mt-0 min-h-6 py-0 text-[11px]">
                                <option value="file">{{ t('intelligence.paths.types.file') }}</option>
                                <option value="module">{{ t('intelligence.paths.types.module') }}</option>
                                <option value="symbol">{{ t('intelligence.paths.types.symbol') }}</option>
                            </select>
                        </div>
                        <select v-if="sourceType === 'module' && availableModules.length > 0" v-model="sourceId" class="workspace-input mt-0 w-full font-mono text-xs" data-testid="path-source-input">
                            <option value="">{{ t('intelligence.paths.selectModule') }}</option>
                            <option v-for="m in availableModules" :key="`ps-${m}`" :value="m">{{ m }}</option>
                        </select>
                        <input
                            v-else
                            v-model="sourceId"
                            type="text"
                            class="workspace-input mt-0 w-full font-mono text-xs"
                            data-testid="path-source-input"
                            :placeholder="sourceType === 'symbol' ? t('intelligence.paths.symbolPlaceholder') : t('intelligence.paths.filePlaceholder')"
                        />
                    </div>

                    <button type="button" class="workspace-button min-h-8 px-2" :title="t('intelligence.paths.swap')" @click="swapEndpoints">
                        <i class="bi bi-arrow-left-right" aria-hidden="true" />
                    </button>

                    <div class="space-y-1.5">
                        <div class="flex items-center justify-between gap-2">
                            <span class="font-semibold text-[var(--gf-text)]">{{ t('intelligence.paths.targetLabel') }}</span>
                            <select v-model="targetType" class="workspace-input mt-0 min-h-6 py-0 text-[11px]">
                                <option value="file">{{ t('intelligence.paths.types.file') }}</option>
                                <option value="module">{{ t('intelligence.paths.types.module') }}</option>
                                <option value="symbol">{{ t('intelligence.paths.types.symbol') }}</option>
                            </select>
                        </div>
                        <select v-if="targetType === 'module' && availableModules.length > 0" v-model="targetId" class="workspace-input mt-0 w-full font-mono text-xs" data-testid="path-target-input">
                            <option value="">{{ t('intelligence.paths.selectModule') }}</option>
                            <option v-for="m in availableModules" :key="`pt-${m}`" :value="m">{{ m }}</option>
                        </select>
                        <input
                            v-else
                            v-model="targetId"
                            type="text"
                            class="workspace-input mt-0 w-full font-mono text-xs"
                            data-testid="path-target-input"
                            :placeholder="targetType === 'symbol' ? t('intelligence.paths.symbolPlaceholder') : t('intelligence.paths.filePlaceholder')"
                        />
                    </div>
                </div>

                <div class="flex flex-wrap items-center gap-4 pt-1">
                    <label class="inline-flex items-center gap-1.5">
                        <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.paths.maxDepth') }}</span>
                        <select v-model.number="maxDepth" class="workspace-input mt-0 min-h-7 py-0.5 text-xs">
                            <option v-for="d in [2, 3, 4, 5, 6, 8, 10]" :key="d" :value="d">{{ d }}</option>
                        </select>
                    </label>
                    <label class="inline-flex items-center gap-1.5">
                        <input v-model="includeReverse" type="checkbox" />
                        <span>{{ t('intelligence.paths.includeReverse') }}</span>
                    </label>
                    <label class="inline-flex items-center gap-1.5">
                        <input v-model="includeSymbolRefs" type="checkbox" />
                        <span>{{ t('intelligence.paths.includeSymbolRefs') }}</span>
                    </label>
                    <button
                        type="submit"
                        class="workspace-button-primary ml-auto min-h-8 px-4 text-xs"
                        :disabled="loading || !sourceId.trim() || !targetId.trim()"
                        data-testid="find-paths-submit"
                    >
                        <i class="bi bi-signpost-split" aria-hidden="true" />
                        {{ loading ? t('common.status.loading') : t('intelligence.paths.findButton') }}
                    </button>
                </div>
            </form>

            <p v-if="errorMsg" class="rounded border border-[var(--gf-danger)]/40 bg-[var(--gf-danger)]/10 p-3 text-xs text-[var(--gf-danger)]">
                {{ errorMsg }}
            </p>

            <div v-if="result" class="space-y-3" data-testid="path-finder-result">
                <div class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3.5 py-2.5 text-xs">
                    <div class="flex flex-wrap items-center gap-2">
                        <GfBadge :tone="statusTone(result.status)">
                            {{ t(`intelligence.paths.statuses.${result.status}`) }}
                        </GfBadge>
                        <span class="text-[var(--gf-text-secondary)]">
                            {{ t('intelligence.paths.visitedSummary', { visited: result.visitedNodeCount, budget: result.traversalBudget, depth: result.maxDepth }) }}
                        </span>
                    </div>
                    <span v-if="result.reason" class="text-[11px] text-[var(--gf-text-muted)]">{{ result.reason }}</span>
                </div>

                <div v-if="result.paths.length > 0" class="space-y-2">
                    <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.paths.forwardPaths') }} ({{ result.paths.length }})
                    </h3>
                    <div v-for="(path, pIdx) in result.paths" :key="`fwd-${pIdx}`" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3 text-xs">
                        <div class="mb-2 flex items-center justify-between">
                            <span class="font-semibold text-[var(--gf-text)]">#{{ pIdx + 1 }} · {{ t('intelligence.paths.hops', { count: path.hops }) }}</span>
                        </div>
                        <ol class="space-y-1.5">
                            <li v-for="(edge, eIdx) in path.edges" :key="eIdx" class="flex flex-wrap items-center gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                <button
                                    type="button"
                                    class="font-mono text-[11px] text-[var(--gf-text)] hover:text-[var(--gf-brand)] hover:underline"
                                    @click="sourceType === 'module' ? emit('open-module', edge.sourceKey) : (edge.sourceFilePath || sourceType === 'file') ? emit('open-file', edge.sourceFilePath || edge.sourceKey, edge.sourceRange?.startLine ?? null) : undefined"
                                >
                                    {{ edge.sourceLabel }}
                                </button>
                                <span class="inline-flex items-center gap-1 rounded bg-[var(--gf-brand-soft)] px-1.5 py-0.5 font-mono text-[10px] font-semibold text-[var(--gf-brand)]">
                                    → {{ edge.relationKind }}
                                </span>
                                <button
                                    type="button"
                                    class="font-mono text-[11px] text-[var(--gf-text)] hover:text-[var(--gf-brand)] hover:underline"
                                    @click="targetType === 'module' ? emit('open-module', edge.targetKey) : targetType === 'file' ? emit('open-file', edge.targetKey, null) : undefined"
                                >
                                    {{ edge.targetLabel }}
                                </button>
                                <span class="ml-auto flex items-center gap-1.5 text-[10px] text-[var(--gf-text-muted)]">
                                    <GfBadge tone="neutral">{{ edge.relationshipLayer }}</GfBadge>
                                    <span v-if="edge.sourceRange?.startLine">L{{ edge.sourceRange.startLine }}</span>
                                </span>
                            </li>
                        </ol>
                    </div>
                </div>

                <div v-if="result.reversePaths.length > 0" class="space-y-2">
                    <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.paths.reversePaths') }} ({{ result.reversePaths.length }})
                    </h3>
                    <div v-for="(path, pIdx) in result.reversePaths" :key="`rev-${pIdx}`" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3 text-xs">
                        <div class="mb-2 font-semibold text-[var(--gf-text)]">#{{ pIdx + 1 }} · {{ t('intelligence.paths.hops', { count: path.hops }) }}</div>
                        <ol class="space-y-1.5">
                            <li v-for="(edge, eIdx) in path.edges" :key="eIdx" class="flex flex-wrap items-center gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                <span class="font-mono text-[11px]">{{ edge.sourceLabel }}</span>
                                <span class="rounded bg-[var(--gf-surface-secondary)] px-1.5 py-0.5 font-mono text-[10px] text-[var(--gf-brand)]">→ {{ edge.relationKind }}</span>
                                <span class="font-mono text-[11px]">{{ edge.targetLabel }}</span>
                                <span class="ml-auto text-[10px] text-[var(--gf-text-muted)]">{{ edge.relationshipLayer }}</span>
                            </li>
                        </ol>
                    </div>
                </div>
            </div>
        </div>
    </div>
</template>
