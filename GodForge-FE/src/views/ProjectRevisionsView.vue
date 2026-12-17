<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { onMounted, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type RevisionComparison, type RevisionValidation } from '@/api/intelligence.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatSeverityLabel, formatStatusLabel } from '@/i18n/labels';
import { localizeDeterministicFinding } from '@/i18n/findings';
import type { AppLocale } from '@/i18n';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const route = useRoute();
const { t, locale } = useI18n();
const { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion } = useProjectIntelligenceContext();

const validation = ref<RevisionValidation | null>(null);
const validationLoading = ref(false);
const baseSha = ref('');
const headSha = ref('');
const comparison = ref<RevisionComparison | null>(null);
const comparing = ref(false);
const compareError = ref('');

let validationGeneration = 0;
let comparisonGeneration = 0;
async function loadValidation(commitSha: string) {
    const gen = ++validationGeneration;
    validation.value = null;
    if (!project.value || !commitSha) { validation.value = null; return; }
    validationLoading.value = true;
    try {
        const result = (await intelligenceApi.getValidation(project.value.id, commitSha)).data;
        if (gen === validationGeneration) validation.value = result;
    } catch {
        if (gen === validationGeneration) validation.value = null;
    } finally {
        if (gen === validationGeneration) validationLoading.value = false;
    }
}

async function runCompare() {
    if (!project.value || !baseSha.value || !headSha.value || headSha.value === baseSha.value) return;
    const gen = ++comparisonGeneration;
    comparing.value = true;
    compareError.value = '';
    try {
        const result = (await intelligenceApi.compareRevisions(project.value.id, baseSha.value, headSha.value)).data;
        if (gen === comparisonGeneration) comparison.value = result;
    } catch {
        if (gen === comparisonGeneration) compareError.value = messageCatalog.global.t('feedback.couldNotCompareTheSelectedRevisions');
    } finally {
        if (gen === comparisonGeneration) comparing.value = false;
    }
}

async function init() {
    const ctx = await loadContext();
    if (!ctx) return;
    const qBase = typeof route.query.base === 'string' ? route.query.base.trim() : '';
    const qHead = typeof route.query.head === 'string' ? route.query.head.trim() : '';
    if (qBase && qHead && qBase !== qHead) {
        baseSha.value = qBase;
        headSha.value = qHead;
        await runCompare();
        return;
    }
    if (ctx.revisions.length >= 2) {
        headSha.value = ctx.commitSha;
        // The base is the OLDEST analyzed revision other than the head. Selecting the
        // oldest revision is what makes the comparison meaningful: it spans the whole
        // seeded history instead of only the most recent adjacent commit.
        const older = ctx.revisions.filter(r => r.commitSha !== ctx.commitSha);
        baseSha.value = (older.length ? older[older.length - 1]! : ctx.revisions[0]!).commitSha;
    } else if (ctx.revisions.length === 1) {
        headSha.value = ctx.commitSha;
        baseSha.value = ctx.revisions[0]!.commitSha;
    }
}

watch([baseSha, headSha], () => { comparisonGeneration++; comparing.value = false; comparison.value = null; compareError.value = ''; });
watch([selectedCommit, realtimeVersion], ([sha]) => { if (sha) void loadValidation(sha); });
onMounted(() => { void init(); });

const statusTone = (status?: string | null) => status === 'valid' ? 'success' : status === 'warning' ? 'warning' : status === 'invalid' || status === 'suspicious' ? 'danger' : 'neutral';
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('workspace.revisions.title') }}</h1>
            <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('workspace.revisions.subtitle') }}</p>

            <GfEmptyState v-if="revisions.length === 0" :title="t('workspace.revisions.emptyTitle')" :description="t('workspace.revisions.emptyDesc')" icon="bi-clock-history">
                <template #action>
                    <router-link class="gf-btn-primary" :to="{ name: 'projectRepository', params: { organizationId: org.id, projectId: project.id } }">
                        {{ t('workspace.project.openRepository') }}
                    </router-link>
                </template>
            </GfEmptyState>

            <div v-else class="space-y-6">
                <!-- Revision Comparison Bar -->
                <section class="workspace-panel">
                    <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.revisions.compareHeading') }}</h2>
                    <div class="mt-4 flex flex-wrap items-end gap-3">
                        <label class="min-w-48 flex-1 text-xs text-[var(--gf-text-secondary)]">
                            {{ t('workspace.revisions.baseCommit') }}
                            <select v-model="baseSha" class="workspace-input font-mono text-xs">
                                <option v-for="rev in revisions" :key="rev.commitSha" :value="rev.commitSha">{{ rev.shortSha }}{{ (rev.branchName || rev.branch) ? ` (${rev.branchName || rev.branch})` : '' }} — {{ rev.healthScore ?? rev.overallHealthScore ?? '—' }}</option>
                            </select>
                        </label>
                        <label class="min-w-48 flex-1 text-xs text-[var(--gf-text-secondary)]">
                            {{ t('workspace.revisions.headCommit') }}
                            <select v-model="headSha" class="workspace-input font-mono text-xs">
                                <option v-for="rev in revisions" :key="rev.commitSha" :value="rev.commitSha">{{ rev.shortSha }}{{ (rev.branchName || rev.branch) ? ` (${rev.branchName || rev.branch})` : '' }} — {{ rev.healthScore ?? rev.overallHealthScore ?? '—' }}</option>
                            </select>
                        </label>
                        <button type="button" class="gf-btn-primary text-xs" :disabled="comparing || !baseSha || !headSha || baseSha === headSha" @click="runCompare">
                            <i class="bi bi-arrow-left-right" aria-hidden="true" />
                            <span>{{ comparing ? t('workspace.revisions.comparing') : t('workspace.revisions.compareBtn') }}</span>
                        </button>
                    </div>
                    <p v-if="compareError" role="alert" class="mt-3 text-sm text-[var(--gf-danger)]">{{ compareError }}</p>

                    <div v-if="comparison" class="mt-5 space-y-4 border-t border-[var(--gf-border)] pt-5">
                        <div
                            v-if="comparison.compatibilityWarning || comparison.ruleSetCompatible === false"
                            role="alert"
                            class="rounded-lg border border-[var(--gf-warning)]/50 bg-[var(--gf-warning-soft)] px-4 py-3 text-xs text-[var(--gf-text)]"
                        >
                            <p class="font-semibold text-[var(--gf-warning)]">
                                <i class="bi bi-exclamation-triangle mr-1" aria-hidden="true" />
                                {{ comparison.compatibilityWarning }}
                            </p>
                        </div>

                        <div class="flex flex-wrap items-center gap-3">
                            <GfBadge tone="brand">{{ $t('ui.base') }} {{ comparison.baseCommitSha.slice(0, 8) }} ({{ comparison.baseHealthScore ?? '—' }})</GfBadge>
                            <span class="text-xs text-[var(--gf-text-muted)]">→</span>
                            <GfBadge tone="brand">{{ $t('ui.head') }} {{ comparison.headCommitSha.slice(0, 8) }} ({{ comparison.headHealthScore ?? '—' }})</GfBadge>
                            <GfBadge
                                v-if="comparison.baseHealthScore != null && comparison.headHealthScore != null"
                                :tone="comparison.healthScoreDelta > 0 ? 'success' : comparison.healthScoreDelta < 0 ? 'danger' : 'neutral'"
                            >
                                {{ t('workspace.revisions.scoreDelta', { delta: `${comparison.healthScoreDelta >= 0 ? '+' : ''}${comparison.healthScoreDelta}` }) }}
                            </GfBadge>
                            <GfBadge v-if="comparison.baseRuleSetVersion || comparison.headRuleSetVersion" tone="neutral">
                                Rules: {{ comparison.baseRuleSetVersion || '—' }} → {{ comparison.headRuleSetVersion || '—' }}
                            </GfBadge>
                        </div>

                        <div class="grid gap-4 md:grid-cols-2">
                            <div class="gf-card-elevated p-4">
                                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-danger)]">{{ t('workspace.revisions.newFindings', { count: comparison.newFindings.length }) }}</h3>
                                <ul v-if="comparison.newFindings.length" class="mt-2 space-y-1.5 text-xs">
                                    <li v-for="f in comparison.newFindings" :key="f.stableFindingKey" class="rounded bg-[var(--gf-canvas)] p-2">
                                        <span class="font-mono font-semibold">{{ f.ruleCode }}</span>: {{ f.message }}
                                    </li>
                                </ul>
                                <p v-else class="mt-2 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.revisions.noNewFindings') }}</p>
                            </div>
                            <div class="gf-card-elevated p-4">
                                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-success)]">{{ t('workspace.revisions.resolvedFindings', { count: comparison.resolvedFindings.length }) }}</h3>
                                <ul v-if="comparison.resolvedFindings.length" class="mt-2 space-y-1.5 text-xs">
                                    <li v-for="f in comparison.resolvedFindings" :key="f.stableFindingKey" class="rounded bg-[var(--gf-canvas)] p-2">
                                        <span class="font-mono font-semibold">{{ f.ruleCode }}</span>: {{ f.message }}
                                    </li>
                                </ul>
                                <p v-else class="mt-2 text-xs text-[var(--gf-text-muted)]">{{ t('workspace.revisions.noResolvedFindings') }}</p>
                            </div>
                        </div>

                        <div v-if="comparison.sceneChanges.length" class="gf-card-elevated p-4">
                            <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-secondary)]">{{ t('workspace.revisions.sceneChanges', { count: comparison.sceneChanges.length }) }}</h3>
                            <ul class="mt-2 space-y-2 text-xs">
                                <li v-for="sc in comparison.sceneChanges" :key="sc.scenePath" class="flex flex-wrap items-center justify-between gap-2 rounded bg-[var(--gf-canvas)] p-2.5">
                                    <span class="font-mono text-[var(--gf-text)]">{{ sc.scenePath }}</span>
                                    <span class="text-[var(--gf-text-secondary)]">+{{ sc.addedNodes.length }} / -{{ sc.removedNodes.length }} / ~{{ sc.modifiedNodes.length }}</span>
                                </li>
                            </ul>
                        </div>
                    </div>
                </section>

                <!-- Revision History Table + Validation Diagnostics -->
                <div class="grid gap-6 lg:grid-cols-5">
                    <section class="workspace-panel overflow-x-auto lg:col-span-3">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.revisions.analyzedRevisions') }}</h2>
                        <table class="mt-4 w-full text-left text-sm">
                            <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                                <tr>
                                    <th class="pb-2 pr-3">{{ t('workspace.revisions.colCommit') }}</th>
                                    <th class="pb-2 pr-3">{{ t('workspace.revisions.colBranch') }}</th>
                                    <th class="pb-2 pr-3">{{ t('workspace.revisions.colValidation') }}</th>
                                    <th class="pb-2 pr-3">{{ t('workspace.revisions.colScore') }}</th>
                                    <th class="pb-2">{{ t('workspace.revisions.colStructure') }}</th>
                                </tr>
                            </thead>
                            <tbody class="divide-y divide-[var(--gf-border)]">
                                <tr
                                    v-for="rev in revisions"
                                    :key="rev.snapshotId"
                                    class="cursor-pointer transition hover:bg-[var(--gf-canvas)]"
                                    :class="selectedCommit === rev.commitSha ? 'bg-[var(--gf-brand-soft)]/35' : ''"
                                    @click="selectedCommit = rev.commitSha"
                                >
                                    <td class="py-3 pr-3 font-mono text-xs font-semibold text-[var(--gf-brand)]">{{ rev.shortSha }}</td>
                                    <td class="py-3 pr-3 text-xs">{{ rev.branch }}</td>
                                    <td class="py-3 pr-3"><GfBadge :tone="statusTone(rev.validationStatus || rev.status)">{{ formatStatusLabel(rev.validationStatus || rev.status) }}</GfBadge></td>
                                    <td class="py-3 pr-3 font-mono font-semibold">{{ rev.overallHealthScore ?? '—' }}</td>
                                    <td class="py-3 text-xs text-[var(--gf-text-secondary)]">{{ rev.sceneCount }}s · {{ rev.scriptCount }}gd · {{ rev.assetCount }}a</td>
                                </tr>
                            </tbody>
                        </table>
                    </section>

                    <section class="workspace-panel lg:col-span-2">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.revisions.validationDiagnostics') }}</h2>
                        <p v-if="validationLoading" class="mt-4 text-xs text-[var(--gf-text-secondary)]">…</p>
                        <template v-else-if="validation">
                            <div class="mt-3 flex flex-wrap gap-2">
                                <GfBadge :tone="statusTone(validation.validationStatus)">{{ formatStatusLabel(validation.validationStatus) }}</GfBadge>
                                <GfBadge tone="neutral">{{ $t('ui.parserV') }}{{ validation.parserVersion }}</GfBadge>
                                <GfBadge v-if="validation.godotVersion && validation.godotVersion !== 'unknown'" tone="brand">Godot {{ validation.godotVersion }}</GfBadge>
                            </div>
                            <dl class="mt-4 grid grid-cols-2 gap-3 text-xs">
                                <div><dt class="text-[var(--gf-text-muted)]">{{ t('workspace.revisions.mainScene') }}</dt><dd class="mt-0.5 truncate font-mono">{{ validation.mainScene || validation.projectName || validation.godotProjectName || t('common.status.none') }}</dd></div>
                                <div><dt class="text-[var(--gf-text-muted)]">{{ t('workspace.revisions.filesScanned') }}</dt><dd class="mt-0.5 font-mono">{{ validation.fileCount ?? validation.totalFileCount ?? 0 }}</dd></div>
                            </dl>
                            <div class="mt-4 space-y-2">
                                <p v-if="validation.diagnostics.length === 0" class="rounded-lg border border-[var(--gf-success)]/30 bg-[var(--gf-success-soft)] p-3 text-xs text-[var(--gf-success)]">
                                    {{ $t('ui.cleanGodotStructureNoValidationWarnings') }}
                                </p>
                                <div v-for="(d, diagIdx) in validation.diagnostics" :key="d.id ?? `${d.code}:${d.filePath}:${d.line ?? d.lineNumber ?? diagIdx}`" class="gf-card-elevated p-3 text-xs">
                                    <div class="flex items-center justify-between gap-2">
                                        <span class="font-mono font-semibold">{{ d.code }}</span>
                                        <GfBadge :tone="d.severity === 'critical' ? 'danger' : d.severity === 'warning' ? 'warning' : 'neutral'">{{ formatSeverityLabel(d.severity) }}</GfBadge>
                                    </div>
                                    <p class="mt-1 font-medium text-[var(--gf-text)]">{{ localizeDeterministicFinding({ ruleCode: d.code, filePath: d.filePath, message: d.message }, locale as AppLocale).ruleName }}</p>
                                    <p class="mt-0.5 text-[var(--gf-text-secondary)]">{{ localizeDeterministicFinding({ ruleCode: d.code, filePath: d.filePath, message: d.message }, locale as AppLocale).message }}</p>
                                    <p v-if="d.filePath" class="mt-1 font-mono text-[11px] text-[var(--gf-text-muted)]">{{ d.filePath }}<span v-if="(d.line ?? d.lineNumber) != null">:{{ d.line ?? d.lineNumber }}</span></p>
                                </div>
                            </div>
                        </template>
                        <p v-else class="mt-4 text-xs text-[var(--gf-text-muted)]">{{ $t('ui.selectARevisionToInspectValidationDiagnostics') }}</p>
                    </section>
                </div>
            </div>
        </template>
    </ResourceState>
</template>
