<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type HealthFindingItem, type RevisionHealth } from '@/api/intelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatSeverityLabel, formatStatusLabel } from '@/i18n/labels';
import { localizeDeterministicFinding } from '@/i18n/findings';
import type { AppLocale } from '@/i18n';
import { isTextSourcePath, normalizeRepoPath } from '@/utils/codeTokenizer';
import ResourceState from '@/components/workspace/ResourceState.vue';
import StudioCodeViewer from '@/components/studio/StudioCodeViewer.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const { t, locale } = useI18n();
const { org, project, revisions, selectedCommit, loading, error, loadContext } = useProjectIntelligenceContext();

const health = ref<RevisionHealth | null>(null);
const healthLoading = ref(false);
const severityFilter = ref('all');
const search = ref('');
const suppressTarget = ref<HealthFindingItem | null>(null);
const suppressReason = ref('');
const suppressFeedback = ref('');

// Inline read-only source preview for finding filePath
const sourcePath = ref('');
const sourceContent = ref<string | null>(null);
const sourceSize = ref<number | undefined>(undefined);
const sourceLoading = ref(false);
const sourceError = ref<string | null>(null);
const sourceFullscreen = ref(false);
let sourceGen = 0;

async function openFindingSource(rawPath: string) {
    if (!project.value || !selectedCommit.value || !rawPath) return;
    const normalized = normalizeRepoPath(rawPath);
    if (!isTextSourcePath(normalized)) return;
    sourcePath.value = normalized;
    sourceContent.value = null;
    sourceError.value = null;
    sourceLoading.value = true;
    const gen = ++sourceGen;
    try {
        const res = (await repositoryApi.blob(project.value.id, selectedCommit.value, normalized)).data;
        if (gen !== sourceGen) return;
        sourceContent.value = res.content;
        sourceSize.value = res.size;
    } catch {
        if (gen !== sourceGen) return;
        sourceError.value = t('intelligence.codeViewer.errorLoad');
    } finally {
        if (gen === sourceGen) sourceLoading.value = false;
    }
}

async function loadHealth(sha: string) {
    if (!project.value || !sha) { health.value = null; return; }
    healthLoading.value = true;
    sourcePath.value = '';
    try {
        health.value = (await intelligenceApi.getHealth(project.value.id, sha)).data;
    } catch {
        health.value = null;
    } finally {
        healthLoading.value = false;
    }
}

const filteredFindings = computed(() => {
    const list = health.value?.findings ?? [];
    return list.filter(f => {
        if (severityFilter.value !== 'all' && f.severity.toLowerCase() !== severityFilter.value) return false;
        if (search.value.trim()) {
            const q = search.value.trim().toLowerCase();
            return f.ruleCode.toLowerCase().includes(q) || f.message.toLowerCase().includes(q) || (f.filePath ?? '').toLowerCase().includes(q);
        }
        return true;
    });
});

async function confirmSuppress() {
    if (!project.value || !suppressTarget.value || !suppressReason.value.trim()) return;
    try {
        await intelligenceApi.suppressFinding(project.value.id, suppressTarget.value.stableFindingKey, {
            ruleCode: suppressTarget.value.ruleCode,
            filePath: suppressTarget.value.filePath,
            nodePath: suppressTarget.value.nodePath,
            reason: suppressReason.value.trim(),
        });
        suppressFeedback.value = messageCatalog.global.t('feedback.suppressedRuleForFuture', { rule: suppressTarget.value.ruleCode });
        suppressTarget.value = null;
        suppressReason.value = '';
        await loadHealth(selectedCommit.value);
    } catch {
        suppressFeedback.value = messageCatalog.global.t('feedback.failedToSuppressFinding');
    }
}

async function init() {
    await loadContext();
}

watch(selectedCommit, (sha) => { if (sha) void loadHealth(sha); });
onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <div class="flex flex-wrap items-center justify-between gap-4">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('intelligence.health.title') }}</h1>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.health.subtitle') }}</p>
                </div>
                <select v-if="revisions.length" v-model="selectedCommit" :aria-label="$t('ui.revision')" class="workspace-input mt-0 max-w-xs font-mono text-xs">
                    <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                </select>
            </div>

            <GfEmptyState v-if="!healthLoading && !health" :title="t('intelligence.health.emptyTitle')" :description="t('intelligence.health.emptyDesc')" icon="bi-heart-pulse" />

            <div v-else-if="health" class="space-y-5">
                <!-- Overall + 5 Category Scores -->
                <div class="health-metrics">
                    <div class="flex flex-wrap items-center gap-x-3 border-b border-[var(--gf-border)] py-2">
                        <p class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.health.overallScore') }}</p>
                        <p class="font-mono text-2xl font-bold" :class="health.overallScore >= 85 ? 'text-[var(--gf-success)]' : health.overallScore >= 65 ? 'text-[var(--gf-warning)]' : 'text-[var(--gf-danger)]'">
                            {{ health.overallScore }}
                        </p>
                        <div class="mt-2 flex flex-wrap justify-center gap-1">
                            <GfBadge :tone="health.executionMode === 'incremental' ? 'success' : 'brand'">{{ formatStatusLabel(health.executionMode) }}</GfBadge>
                            <GfBadge tone="neutral">v{{ health.ruleSetVersion }}</GfBadge>
                        </div>
                        <p v-if="health.reparsedFileCount != null" class="mt-1.5 font-mono text-[10px] text-[var(--gf-text-muted)]">
                            {{ health.reparsedFileCount }} {{ $t('ui.parsed') }} {{ health.reusedFileCount ?? 0 }} {{ $t('ui.reused') }}<template v-if="health.parseDurationMs != null"> · {{ health.parseDurationMs }}ms</template>
                        </p>
                    </div>
                    <div
                        v-for="cat in [
                            { label: t('workspace.project.catStructure'), value: health.structureScore },
                            { label: t('workspace.project.catDependency'), value: health.dependencyScore },
                            { label: t('workspace.project.catAssetHygiene'), value: health.assetScore },
                            { label: t('workspace.project.catSecurity'), value: health.securityScore },
                            { label: t('workspace.project.catMaintainability'), value: health.maintainabilityScore },
                        ]"
                        :key="cat.label"
                        class="min-w-0 py-2"
                    >
                        <p class="text-xs font-medium text-[var(--gf-text-secondary)]">{{ cat.label }}</p>
                        <p class="mt-2 font-mono text-2xl font-bold text-[var(--gf-text)]">{{ cat.value }}</p>
                        <div class="mt-3 h-1.5 w-full overflow-hidden rounded-full bg-[var(--gf-surface-secondary)]">
                            <div class="h-full rounded-full" :style="{ width: `${cat.value}%`, backgroundColor: cat.value >= 85 ? 'var(--gf-success)' : cat.value >= 65 ? 'var(--gf-warning)' : 'var(--gf-danger)' }" />
                        </div>
                    </div>
                </div>

                <!-- Inline Source Preview Drawer when a finding's file is opened -->
                <section v-if="sourcePath" class="overflow-hidden rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)]">
                    <div class="flex items-center justify-between border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-2">
                        <span class="font-mono text-xs font-semibold text-[var(--gf-brand)]">{{ sourcePath }}</span>
                        <button type="button" class="gf-icon-btn h-7 w-7" :aria-label="t('common.actions.close')" @click="sourcePath = ''">
                            <i class="bi bi-x-lg text-xs" aria-hidden="true" />
                        </button>
                    </div>
                    <div class="finding-source" :class="{ expanded: sourceFullscreen }">
                        <StudioCodeViewer
                            :file-path="sourcePath"
                            :content="sourceContent"
                            :commit-sha="selectedCommit"
                            :size-bytes="sourceSize"
                            :loading="sourceLoading"
                            :error="sourceError"
                            expandable
                            :expanded="sourceFullscreen"
                            @toggle-expand="sourceFullscreen = !sourceFullscreen"
                        />
                    </div>
                </section>

                <!-- Findings Filter + Table -->
                <section class="workspace-panel">
                    <div class="flex flex-wrap items-center justify-between gap-3">
                        <div class="flex flex-wrap items-center gap-1.5">
                            <button
                                v-for="sev in ['all', 'critical', 'warning', 'info']"
                                :key="sev"
                                type="button"
                                class="workspace-button min-h-8 px-3 text-xs"
                                :class="severityFilter === sev ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                                :aria-current="severityFilter === sev ? 'page' : undefined"
                                @click="severityFilter = sev"
                            >
                                {{ sev === 'all' ? t('intelligence.health.allSeverities') : formatSeverityLabel(sev) }}
                            </button>
                        </div>
                        <input v-model="search" type="search" :placeholder="t('intelligence.health.searchFindings')" class="workspace-input mt-0 h-8 max-w-xs text-xs" />
                    </div>

                    <p v-if="suppressFeedback" role="status" class="mt-3 text-xs text-[var(--gf-brand)]">{{ suppressFeedback }}</p>

                    <div class="mt-4 overflow-x-auto">
                        <table class="w-full text-left text-sm">
                            <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                                <tr>
                                    <th class="pb-2 pr-3">{{ $t('ui.severity') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.rule') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.location') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.findingAndRecommendation') }}</th>
                                    <th class="pb-2">{{ $t('ui.actions') }}</th>
                                </tr>
                            </thead>
                            <tbody class="divide-y divide-[var(--gf-border)]">
                                <tr v-for="f in filteredFindings" :key="f.id" :class="f.isSuppressed ? 'opacity-55' : ''">
                                    <td class="py-3 pr-3 align-top">
                                        <GfBadge :tone="f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'neutral'">{{ formatSeverityLabel(f.severity) }}</GfBadge>
                                    </td>
                                    <td class="py-3 pr-3 align-top font-mono text-xs">
                                        {{ f.ruleCode }}
                                        <div class="mt-0.5 font-sans text-[11px] font-medium text-[var(--gf-text-secondary)]">
                                            {{ localizeDeterministicFinding(f, locale as AppLocale).ruleName }}
                                        </div>
                                        <div class="mt-0.5 font-sans text-[11px] text-[var(--gf-text-muted)]">
                                            {{ localizeDeterministicFinding(f, locale as AppLocale).categoryLabel }}
                                        </div>
                                    </td>
                                    <td class="py-3 pr-3 align-top font-mono text-xs text-[var(--gf-text-secondary)]">
                                        <button
                                            v-if="f.filePath && isTextSourcePath(normalizeRepoPath(f.filePath))"
                                            type="button"
                                            class="text-left text-[var(--gf-brand)] hover:underline"
                                            @click="openFindingSource(f.filePath!)"
                                        >
                                            {{ f.filePath }}
                                        </button>
                                        <span v-else>{{ f.filePath || $t('ui.project') }}</span>
                                        <div v-if="f.nodePath" class="text-[11px] text-[var(--gf-text-muted)]">{{ f.nodePath }}</div>
                                    </td>
                                    <td class="py-3 pr-3 align-top text-xs">
                                        <p class="font-medium text-[var(--gf-text)]">{{ localizeDeterministicFinding(f, locale as AppLocale).message }}</p>
                                        <p v-if="localizeDeterministicFinding(f, locale as AppLocale).recommendation" class="mt-1 text-[var(--gf-text-secondary)]">{{ localizeDeterministicFinding(f, locale as AppLocale).recommendation }}</p>
                                    </td>
                                    <td class="py-3 align-top">
                                        <div class="flex flex-wrap gap-1.5">
                                            <button
                                                v-if="f.filePath && isTextSourcePath(normalizeRepoPath(f.filePath))"
                                                type="button"
                                                class="workspace-button min-h-7 px-2 py-1 text-[11px]"
                                                @click="openFindingSource(f.filePath!)"
                                            >
                                                {{ t('intelligence.health.openSource') }}
                                            </button>
                                            <button v-if="!f.isSuppressed" type="button" class="workspace-button min-h-7 px-2 py-1 text-[11px]" @click="suppressTarget = f">
                                                {{ t('intelligence.health.suppressBtn') }}
                                            </button>
                                            <GfBadge v-else tone="neutral">{{ $t('ui.suppressed') }}</GfBadge>
                                        </div>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                        <p v-if="filteredFindings.length === 0" class="py-8 text-center text-sm text-[var(--gf-text-muted)]">{{ $t('ui.noFindingsMatchTheCurrentFilter') }}</p>
                    </div>
                </section>

                <!-- Suppression Modal -->
                <div v-if="suppressTarget" class="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4 backdrop-blur-[2px]" role="dialog" aria-modal="true" :aria-label="$t('ui.suppressFinding')">
                    <div class="w-full max-w-md rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-6 shadow-[var(--gf-shadow-float)]">
                        <h3 class="text-base font-semibold text-[var(--gf-text)]">{{ $t('ui.suppressFinding') }} {{ suppressTarget.ruleCode }}</h3>
                        <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.provideAnAuditableJustificationSuppressionsDoNot') }}</p>
                        <textarea v-model="suppressReason" rows="3" class="workspace-input mt-3" :placeholder="$t('ui.explainWhyThisFindingIsAcceptedOr')" />
                        <div class="mt-4 flex justify-end gap-2">
                            <button type="button" class="workspace-button" @click="suppressTarget = null">{{ t('common.actions.cancel') }}</button>
                            <button type="button" class="gf-btn-primary" :disabled="!suppressReason.trim()" @click="confirmSuppress">{{ t('common.actions.confirm') }}</button>
                        </div>
                    </div>
                </div>
            </div>
        </template>
    </ResourceState>
</template>

<style scoped>
.health-metrics{display:grid;grid-template-columns:repeat(auto-fit,minmax(105px,1fr));gap:0 18px}.health-metrics>:first-child{grid-column:1/-1}
</style>
