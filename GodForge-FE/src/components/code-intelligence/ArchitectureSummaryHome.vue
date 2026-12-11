<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ArchitectureSummary } from '@/api/codeIntelligence.api';
import GfBadge from '@/components/ui/GfBadge.vue';

const props = defineProps<{
    summary: ArchitectureSummary | null;
    loading: boolean;
    error: boolean;
    canExport: boolean;
}>();

const emit = defineEmits<{
    (e: 'retry'): void;
    (e: 'open-module', moduleKey: string): void;
    (e: 'open-file', filePath: string): void;
    (e: 'open-module-edge', sourceModuleKey: string, targetModuleKey: string): void;
    (e: 'navigate-mode', mode: 'architecture' | 'matrix' | 'paths' | 'hotspots' | 'symbols' | 'signals'): void;
    (e: 'open-full-graph'): void;
    (e: 'open-export', presetScope?: 'full_project' | 'modules' | 'findings'): void;
}>();

const { t } = useI18n();
const moduleQuery = ref('');

const filteredHierarchy = computed(() => {
    const list = props.summary?.moduleHierarchy ?? [];
    const q = moduleQuery.value.trim().toLowerCase();
    if (!q) return list;
    return list.filter(m => m.moduleKey.toLowerCase().includes(q) || m.label.toLowerCase().includes(q));
});
</script>

<template>
    <div class="min-h-0 flex-1 overflow-auto p-4" data-testid="architecture-summary-home">
        <div v-if="loading" class="py-10 text-center text-sm text-[var(--gf-text-muted)]" role="status">
            {{ t('intelligence.exploration.loadingSummary') }}
        </div>
        <div v-else-if="error || !summary" class="flex flex-col items-center justify-center gap-3 py-12 text-center">
            <p class="text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.exploration.summaryUnavailable') }}</p>
            <button type="button" class="workspace-button" @click="emit('retry')">{{ t('common.actions.retry') }}</button>
        </div>
        <div v-else class="mx-auto max-w-7xl space-y-5">
            <!-- Compact Header & Direct Entry Actions -->
            <div class="flex flex-wrap items-start justify-between gap-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-4">
                <div class="min-w-0 space-y-1">
                    <div class="flex flex-wrap items-center gap-2">
                        <h2 class="text-base font-semibold text-[var(--gf-text)]">
                            {{ summary.projectName || t('intelligence.exploration.homeTitle') }}
                        </h2>
                        <GfBadge tone="neutral">{{ summary.commitSha.slice(0, 8) }}</GfBadge>
                        <GfBadge v-if="summary.godotVersion" tone="brand">Godot {{ summary.godotVersion }}</GfBadge>
                        <GfBadge v-if="summary.stats.analysisMode" tone="neutral">{{ summary.stats.analysisMode }}</GfBadge>
                    </div>
                    <div class="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-[var(--gf-text-secondary)]">
                        <span v-if="summary.projectRootPath">
                            <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.godotRoot') }}:</span>
                            <code class="ml-1 font-mono text-[var(--gf-text)]">{{ summary.projectRootPath }}</code>
                        </span>
                        <span v-if="summary.mainScene">
                            <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.mainScene') }}:</span>
                            <button type="button" class="ml-1 font-mono text-[var(--gf-brand)] hover:underline" @click="emit('open-file', summary.mainScene!)">
                                {{ summary.mainScene }}
                            </button>
                        </span>
                        <span>
                            <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.coverage') }}:</span>
                            <strong class="ml-1 font-mono text-[var(--gf-text)]">{{ summary.stats.resolutionCoveragePercent }}%</strong>
                        </span>
                    </div>
                </div>

                <div class="flex flex-wrap items-center gap-1.5">
                    <button type="button" class="workspace-button min-h-8 text-xs" @click="emit('navigate-mode', 'architecture')">
                        <i class="bi bi-folder2-open" aria-hidden="true" /> {{ t('intelligence.exploration.entryModules') }}
                    </button>
                    <button type="button" class="workspace-button min-h-8 text-xs" @click="emit('navigate-mode', 'matrix')">
                        <i class="bi bi-grid-3x3" aria-hidden="true" /> {{ t('intelligence.exploration.entryMatrix') }}
                    </button>
                    <button type="button" class="workspace-button min-h-8 text-xs" @click="emit('navigate-mode', 'paths')">
                        <i class="bi bi-signpost-split" aria-hidden="true" /> {{ t('intelligence.exploration.entryPaths') }}
                    </button>
                    <button type="button" class="workspace-button min-h-8 text-xs" @click="emit('navigate-mode', 'hotspots')">
                        <i class="bi bi-activity" aria-hidden="true" /> {{ t('intelligence.exploration.entryHotspots') }}
                    </button>
                    <button type="button" class="workspace-button min-h-8 text-xs" @click="emit('navigate-mode', 'symbols')">
                        <i class="bi bi-search" aria-hidden="true" /> {{ t('intelligence.exploration.entrySymbols') }}
                    </button>
                    <button type="button" class="workspace-button min-h-8 text-xs" @click="emit('open-full-graph')">
                        <i class="bi bi-diagram-3" aria-hidden="true" /> {{ t('intelligence.exploration.entryFullGraph') }}
                    </button>
                    <button
                        v-if="canExport"
                        type="button"
                        class="workspace-button-primary min-h-8 gap-1.5 text-xs"
                        data-testid="home-export-ai-btn"
                        @click="emit('open-export', 'full_project')"
                    >
                        <i class="bi bi-box-arrow-up-right" aria-hidden="true" /> {{ t('intelligence.aiExport.triggerButton') }}
                    </button>
                </div>
            </div>

            <!-- Revision-Bound Deterministic Totals Strip (Independent of UI Pagination) -->
            <div class="grid grid-cols-2 gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3 sm:grid-cols-4 lg:grid-cols-6" data-testid="summary-totals-grid">
                <div class="rounded bg-[var(--gf-canvas)] px-2.5 py-2">
                    <div class="text-[10px] uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statFiles') }}</div>
                    <div class="mt-0.5 font-mono text-base font-semibold text-[var(--gf-text)]">{{ summary.stats.indexedFiles }}</div>
                    <div class="text-[10px] text-[var(--gf-text-muted)]">{{ summary.stats.moduleCount }} {{ t('intelligence.exploration.statModulesShort') }}</div>
                </div>
                <div class="rounded bg-[var(--gf-canvas)] px-2.5 py-2">
                    <div class="text-[10px] uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statScenesScripts') }}</div>
                    <div class="mt-0.5 font-mono text-base font-semibold text-[var(--gf-text)]">{{ summary.stats.sceneCount }} / {{ summary.stats.scriptCount }}</div>
                    <div class="text-[10px] text-[var(--gf-text-muted)]">{{ summary.stats.resourceCount }} {{ t('intelligence.exploration.statResourcesShort') }}</div>
                </div>
                <div class="rounded bg-[var(--gf-canvas)] px-2.5 py-2">
                    <div class="text-[10px] uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statFunctionsClasses') }}</div>
                    <div class="mt-0.5 font-mono text-base font-semibold text-[var(--gf-text)]">{{ summary.stats.functionCount }} / {{ summary.stats.classCount }}</div>
                    <div class="text-[10px] text-[var(--gf-text-muted)]">{{ summary.stats.symbolCount }} {{ t('intelligence.exploration.statSymbolsShort') }}</div>
                </div>
                <div class="rounded bg-[var(--gf-canvas)] px-2.5 py-2">
                    <div class="text-[10px] uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statVarsSignals') }}</div>
                    <div class="mt-0.5 font-mono text-base font-semibold text-[var(--gf-text)]">{{ summary.stats.variableCount }} / {{ summary.stats.signalCount }}</div>
                    <div class="text-[10px] text-[var(--gf-text-muted)]">{{ summary.autoloads.length }} autoloads</div>
                </div>
                <div class="rounded bg-[var(--gf-canvas)] px-2.5 py-2">
                    <div class="text-[10px] uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statReferences') }}</div>
                    <div class="mt-0.5 font-mono text-base font-semibold text-[var(--gf-text)]">{{ summary.stats.referenceCount }}</div>
                    <div class="text-[10px] text-[var(--gf-text-muted)]">{{ summary.stats.fileDependencyCount }} {{ t('intelligence.exploration.statFileDepsShort') }}</div>
                </div>
                <div class="rounded bg-[var(--gf-canvas)] px-2.5 py-2">
                    <div class="text-[10px] uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.statCyclesFindings') }}</div>
                    <div class="mt-0.5 font-mono text-base font-semibold" :class="summary.stats.cycleCount > 0 || summary.stats.criticalFindingCount > 0 ? 'text-[var(--gf-warning)]' : 'text-[var(--gf-text)]'">
                        {{ summary.stats.cycleCount }} / {{ summary.stats.findingCount }}
                    </div>
                    <div class="text-[10px] text-[var(--gf-text-muted)]">{{ summary.stats.criticalFindingCount }} {{ t('intelligence.exploration.statCriticalShort') }}</div>
                </div>
            </div>

            <!-- Main Two-Column Developer-Tool Layout -->
            <div class="grid gap-4 lg:grid-cols-3">
                <!-- Left 2 Columns: Module Hierarchy Table -->
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3 lg:col-span-2">
                    <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
                        <div>
                            <h3 class="text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                                {{ t('intelligence.exploration.moduleHierarchy') }} ({{ summary.moduleHierarchy.length }})
                            </h3>
                        </div>
                        <input
                            v-model="moduleQuery"
                            type="search"
                            class="workspace-input mt-0 min-h-7 w-56 py-0.5 text-xs"
                            :placeholder="t('intelligence.exploration.searchModulesPlaceholder')"
                        />
                    </div>
                    <div class="max-h-80 overflow-auto rounded border border-[var(--gf-border)]">
                        <table class="w-full border-collapse text-left text-xs">
                            <thead class="sticky top-0 bg-[var(--gf-surface-secondary)] text-[10px] uppercase text-[var(--gf-text-muted)]">
                                <tr>
                                    <th class="px-2.5 py-1.5">{{ t('intelligence.exploration.colModule') }}</th>
                                    <th class="px-2 py-1.5 text-right">{{ t('intelligence.codeIntelligence.architecture.files') }}</th>
                                    <th class="px-2 py-1.5 text-right">{{ t('intelligence.codeIntelligence.architecture.scripts') }}</th>
                                    <th class="px-2 py-1.5 text-right">{{ t('intelligence.codeIntelligence.architecture.scenes') }}</th>
                                    <th class="px-2 py-1.5 text-right">{{ t('intelligence.exploration.colInOut') }}</th>
                                    <th class="px-2 py-1.5">{{ t('intelligence.exploration.colFlags') }}</th>
                                </tr>
                            </thead>
                            <tbody class="divide-y divide-[var(--gf-border)]">
                                <tr
                                    v-for="mod in filteredHierarchy"
                                    :key="mod.moduleKey"
                                    class="cursor-pointer hover:bg-[var(--gf-surface-secondary)]"
                                    @click="emit('open-module', mod.moduleKey)"
                                >
                                    <td class="px-2.5 py-1.5">
                                        <div class="font-medium text-[var(--gf-text)]">{{ mod.label }}</div>
                                        <div class="font-mono text-[10px] text-[var(--gf-text-muted)]">{{ mod.moduleKey }}</div>
                                    </td>
                                    <td class="px-2 py-1.5 text-right font-mono">{{ mod.fileCount }}</td>
                                    <td class="px-2 py-1.5 text-right font-mono">{{ mod.scriptCount }}</td>
                                    <td class="px-2 py-1.5 text-right font-mono">{{ mod.sceneCount }}</td>
                                    <td class="px-2 py-1.5 text-right font-mono text-[var(--gf-text-secondary)]">
                                        {{ mod.incomingModuleCount }} / {{ mod.outgoingModuleCount }}
                                    </td>
                                    <td class="px-2 py-1.5">
                                        <div class="flex flex-wrap gap-1">
                                            <GfBadge v-if="mod.inCycle" tone="warning">{{ t('intelligence.exploration.flagCycle') }}</GfBadge>
                                            <GfBadge v-if="mod.criticalFindingCount > 0" tone="danger">{{ mod.criticalFindingCount }} crit</GfBadge>
                                        </div>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                    </div>
                </section>

                <!-- Right Column: Autoloads + Major Cross-Module Deps -->
                <div class="space-y-4">
                    <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                        <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                            {{ t('intelligence.exploration.autoloads') }} ({{ summary.autoloads.length }})
                        </h3>
                        <p v-if="!summary.autoloads.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                        <ul v-else class="max-h-36 space-y-1 overflow-auto text-xs">
                            <li v-for="al in summary.autoloads" :key="al.symbolId">
                                <button type="button" class="flex w-full items-center justify-between gap-2 rounded px-2 py-1 text-left hover:bg-[var(--gf-surface-secondary)]" @click="emit('open-file', al.filePath)">
                                    <span class="font-semibold text-[var(--gf-brand)]">{{ al.name }}</span>
                                    <span class="truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ al.filePath }}</span>
                                </button>
                            </li>
                        </ul>
                    </section>

                    <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                        <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                            {{ t('intelligence.exploration.crossModuleDeps') }}
                        </h3>
                        <p v-if="!summary.majorCrossModuleDependencies.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                        <ul v-else class="max-h-44 space-y-1 overflow-auto text-xs">
                            <li v-for="(edge, idx) in summary.majorCrossModuleDependencies.slice(0, 10)" :key="idx">
                                <button
                                    type="button"
                                    class="flex w-full items-center justify-between gap-2 rounded px-2 py-1 text-left hover:bg-[var(--gf-surface-secondary)]"
                                    @click="emit('open-module-edge', edge.sourceModuleKey, edge.targetModuleKey)"
                                >
                                    <span class="truncate font-mono text-[11px]">{{ edge.sourceModuleKey }} → {{ edge.targetModuleKey }}</span>
                                    <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ edge.referenceCount }} refs · {{ edge.fileEdgeCount }} files</span>
                                </button>
                            </li>
                        </ul>
                    </section>
                </div>
            </div>

            <!-- Secondary Row: Most Referenced Scripts, Shared Resources, Cycles & Limitations -->
            <div class="grid gap-4 lg:grid-cols-3">
                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.exploration.mostReferencedScripts') }}
                    </h3>
                    <p v-if="!summary.mostReferencedScripts.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="space-y-1 text-xs">
                        <li v-for="sc in summary.mostReferencedScripts.slice(0, 8)" :key="sc.filePath">
                            <button type="button" class="flex w-full items-center justify-between gap-2 rounded px-2 py-1 text-left hover:bg-[var(--gf-surface-secondary)]" @click="emit('open-file', sc.filePath)">
                                <span class="truncate font-mono text-[11px]">{{ sc.filePath }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-brand)]">{{ sc.incomingReferenceCount }} refs</span>
                            </button>
                        </li>
                    </ul>
                </section>

                <section class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <h3 class="mb-2 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.exploration.sharedResources') }}
                    </h3>
                    <p v-if="!summary.sharedResources.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noneDetected') }}</p>
                    <ul v-else class="space-y-1 text-xs">
                        <li v-for="res in summary.sharedResources.slice(0, 8)" :key="res.filePath">
                            <button type="button" class="flex w-full items-center justify-between gap-2 rounded px-2 py-1 text-left hover:bg-[var(--gf-surface-secondary)]" @click="emit('open-file', res.filePath)">
                                <span class="truncate font-mono text-[11px]">{{ res.filePath }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ res.referencingFileCount }} files</span>
                            </button>
                        </li>
                    </ul>
                </section>

                <section class="space-y-3 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)] p-3">
                    <div>
                        <h3 class="mb-1.5 text-xs font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                            {{ t('intelligence.exploration.cycleGroups') }} ({{ summary.circularDependencyGroups.length }})
                        </h3>
                        <p v-if="!summary.circularDependencyGroups.length" class="text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.exploration.noCycles') }}</p>
                        <ul v-else class="space-y-1 text-xs">
                            <li v-for="cg in summary.circularDependencyGroups.slice(0, 5)" :key="cg.groupIndex" class="rounded bg-[var(--gf-canvas)] px-2 py-1">
                                <span class="font-medium text-[var(--gf-warning)]">#{{ cg.groupIndex }}</span>
                                <span class="ml-1.5 font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ cg.modules.join(' ↔ ') }} ({{ cg.nodeKeys.length }})</span>
                            </li>
                        </ul>
                    </div>

                    <div v-if="summary.limitations.length > 0" class="border-t border-[var(--gf-border)] pt-2">
                        <h4 class="mb-1 text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                            {{ t('intelligence.exploration.limitations') }}
                        </h4>
                        <ul class="list-disc space-y-0.5 pl-4 text-[11px] text-[var(--gf-text-secondary)]">
                            <li v-for="(lim, i) in summary.limitations" :key="i">{{ lim }}</li>
                        </ul>
                    </div>
                </section>
            </div>
        </div>
    </div>
</template>
