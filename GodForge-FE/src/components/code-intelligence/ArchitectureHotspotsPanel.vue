<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    codeIntelligenceApi,
    type ArchitectureHotspots,
} from '@/api/codeIntelligence.api';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    projectId: string;
    commitSha: string;
    revisions: { commitSha: string; shortSha: string; branch: string | null }[];
}>();

const emit = defineEmits<{
    (e: 'open-file', filePath: string): void;
    (e: 'open-module', moduleKey: string): void;
    (e: 'open-symbol', symbolId: string): void;
}>();

const { t } = useI18n();
const baseCommitSha = ref('');
const loading = ref(false);
const error = ref(false);
const hotspots = ref<ArchitectureHotspots | null>(null);

let reqGen = 0;

async function loadHotspots() {
    if (!props.projectId) return;
    const gen = ++reqGen;
    loading.value = true;
    error.value = false;
    try {
        const res = await codeIntelligenceApi.getArchitectureHotspots(props.projectId, {
            commitSha: props.commitSha || undefined,
            baseCommitSha: baseCommitSha.value || undefined,
            limit: 12,
        });
        if (gen !== reqGen) return;
        hotspots.value = res.data;
    } catch {
        if (gen === reqGen) error.value = true;
    } finally {
        if (gen === reqGen) loading.value = false;
    }
}

watch(() => [props.projectId, props.commitSha, baseCommitSha.value], () => {
    void loadHotspots();
}, { immediate: true });
</script>

<template>
    <div class="min-h-0 flex-1 overflow-auto p-4" data-testid="architecture-hotspots-panel">
        <div class="mx-auto max-w-7xl space-y-4">
            <div class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] px-3.5 py-2.5 text-xs">
                <div>
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.hotspots.title') }}</h2>
                    <p class="mt-0.5 text-[11px] text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.disclaimer') }}</p>
                </div>
                <label v-if="revisions.length >= 2" class="inline-flex items-center gap-1.5">
                    <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.impactBaseCommit') }}:</span>
                    <select v-model="baseCommitSha" class="workspace-input mt-0 min-h-7 py-0.5 font-mono text-xs">
                        <option value="">—</option>
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                </label>
            </div>

            <div v-if="loading" class="py-10 text-center text-sm text-[var(--gf-text-muted)]" role="status">{{ t('common.states.loading') }}</div>
            <div v-else-if="error || !hotspots" class="py-10 text-center">
                <button type="button" class="workspace-button" @click="loadHotspots">{{ t('common.actions.retry') }}</button>
            </div>
            <div v-else class="grid gap-4 lg:grid-cols-2">
                <!-- Highest Fan-In -->
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.highestFanIn') }}</h3>
                    <p v-if="!hotspots.highestFileFanIn.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="f in hotspots.highestFileFanIn" :key="`in-${f.nodeKey}`" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-file', f.filePath)">
                                <span class="truncate font-mono text-[11px]">{{ f.filePath }}</span>
                                <span class="shrink-0 font-mono text-[11px] font-semibold text-[var(--gf-brand)]">↓ {{ f.inDegree }}</span>
                            </button>
                        </li>
                    </ul>
                </section>

                <!-- Highest Fan-Out -->
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.highestFanOut') }}</h3>
                    <p v-if="!hotspots.highestFileFanOut.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="f in hotspots.highestFileFanOut" :key="`out-${f.nodeKey}`" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-file', f.filePath)">
                                <span class="truncate font-mono text-[11px]">{{ f.filePath }}</span>
                                <span class="shrink-0 font-mono text-[11px] font-semibold text-[var(--gf-text-secondary)]">↑ {{ f.outDegree }}</span>
                            </button>
                        </li>
                    </ul>
                </section>

                <!-- Most Referenced Functions -->
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.mostReferencedFunctions') }}</h3>
                    <p v-if="!hotspots.mostReferencedFunctions.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="fn in hotspots.mostReferencedFunctions" :key="fn.symbolId" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-symbol', fn.symbolId)">
                                <span class="min-w-0">
                                    <span class="block truncate font-mono text-[11px] font-medium">{{ fn.qualifiedName }}</span>
                                    <span class="block truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ fn.filePath }}</span>
                                </span>
                                <GfBadge tone="brand">{{ fn.referenceCount }} refs</GfBadge>
                            </button>
                        </li>
                    </ul>
                </section>

                <!-- Most Accessed Variables -->
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.mostAccessedVariables') }}</h3>
                    <p v-if="!hotspots.mostAccessedVariables.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="v in hotspots.mostAccessedVariables" :key="v.symbolId" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-symbol', v.symbolId)">
                                <span class="min-w-0">
                                    <span class="block truncate font-mono text-[11px] font-medium">{{ v.qualifiedName }}</span>
                                    <span class="block truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ v.filePath }}</span>
                                </span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-secondary)]">
                                    R:{{ v.readCount }} W:{{ v.writeCount }} RW:{{ v.readWriteCount }}
                                </span>
                            </button>
                        </li>
                    </ul>
                </section>

                <!-- Cyclic Modules & Critical Finding Modules -->
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.cyclicModules') }}</h3>
                    <p v-if="!hotspots.circularDependencyModules.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noCycles') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="m in hotspots.circularDependencyModules" :key="`cyc-${m.moduleKey}`" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-module', m.moduleKey)">
                                <span class="truncate font-mono text-[11px]">{{ m.moduleKey }}</span>
                                <GfBadge tone="warning">{{ m.metricCount }} cycles</GfBadge>
                            </button>
                        </li>
                    </ul>
                </section>

                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.criticalFindingModules') }}</h3>
                    <p v-if="!hotspots.criticalFindingModules.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="m in hotspots.criticalFindingModules" :key="`crit-${m.moduleKey}`" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-module', m.moduleKey)">
                                <span class="truncate font-mono text-[11px]">{{ m.moduleKey }}</span>
                                <GfBadge tone="danger">{{ m.criticalFindingCount }} critical</GfBadge>
                            </button>
                        </li>
                    </ul>
                </section>

                <!-- Frequently Changed Files -->
                <section v-if="hotspots.frequentlyChangedFiles.length > 0" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.frequentlyChanged') }}</h3>
                    <ul class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="f in hotspots.frequentlyChangedFiles" :key="`ch-${f.filePath}`" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-file', f.filePath)">
                                <span class="truncate font-mono text-[11px]">{{ f.filePath }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ f.metricCount }} revisions</span>
                            </button>
                        </li>
                    </ul>
                </section>

                <!-- Potentially Affected Modules -->
                <section v-if="hotspots.potentiallyAffectedModules.length > 0" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.hotspots.potentiallyAffected') }}</h3>
                    <ul class="divide-y divide-[var(--gf-border)] text-xs">
                        <li v-for="m in hotspots.potentiallyAffectedModules" :key="`aff-${m.moduleKey}`" class="py-1.5">
                            <button type="button" class="flex w-full items-center justify-between gap-2 text-left hover:text-[var(--gf-brand)]" @click="emit('open-module', m.moduleKey)">
                                <span class="truncate font-mono text-[11px]">{{ m.moduleKey }}</span>
                                <GfBadge tone="brand">{{ m.metricCount }} hits</GfBadge>
                            </button>
                        </li>
                    </ul>
                </section>
            </div>
        </div>
    </div>
</template>
