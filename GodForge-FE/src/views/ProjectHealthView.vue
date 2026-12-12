<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { resolveUserFacingError } from '@/i18n/errors';
import { workspaceError } from '@/features/workspace/workspaceState';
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
const { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion } = useProjectIntelligenceContext();

const { canSuppressFindings } = useProjectPermissions({ role: () => project.value?.currentUserRole, mutable: () => org.value?.status === 'active' && project.value?.status === 'active' });
const healthError = ref('');
let healthGen = 0;
const health = ref<RevisionHealth | null>(null);
const healthLoading = ref(false);
const severityFilter = ref('all');
const search = ref('');
const page = ref(1);
const pageSize = ref(10);
const pageSizeOptions = [10, 20, 50] as const;
const findingsPanelRef = ref<HTMLElement | null>(null);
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
    const gen = ++healthGen;
    sourceGen++;
    healthError.value = '';
    health.value = null;
    sourcePath.value = '';
    suppressTarget.value = null;
    if (!project.value || !sha) { healthLoading.value = false; return; }
    healthLoading.value = true;
    try {
        const result = (await intelligenceApi.getHealth(project.value.id, sha)).data;
        if (gen === healthGen) health.value = result;
    } catch (cause) {
        if (gen === healthGen && resolveUserFacingError(cause).code !== 'HEALTH_REPORT_NOT_FOUND') healthError.value = workspaceError(cause);
    } finally {
        if (gen === healthGen) healthLoading.value = false;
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

const totalFindings = computed(() => filteredFindings.value.length);
const totalPages = computed(() => Math.max(1, Math.ceil(totalFindings.value / pageSize.value)));
const pageRangeStart = computed(() => (totalFindings.value === 0 ? 0 : (page.value - 1) * pageSize.value + 1));
const pageRangeEnd = computed(() => Math.min(page.value * pageSize.value, totalFindings.value));
const paginatedFindings = computed(() => {
    const start = (page.value - 1) * pageSize.value;
    return filteredFindings.value.slice(start, start + pageSize.value);
});

const visiblePageTokens = computed<Array<number | 'ellipsis'>>(() => {
    const total = totalPages.value;
    const current = page.value;
    if (total <= 7) {
        return Array.from({ length: total }, (_, idx) => idx + 1);
    }
    const tokens: Array<number | 'ellipsis'> = [1];
    const start = Math.max(2, current - 1);
    const end = Math.min(total - 1, current + 1);
    if (start > 2) tokens.push('ellipsis');
    for (let p = start; p <= end; p++) tokens.push(p);
    if (end < total - 1) tokens.push('ellipsis');
    tokens.push(total);
    return tokens;
});

function goToPage(nextPage: number) {
    const clamped = Math.max(1, Math.min(totalPages.value, nextPage));
    if (clamped === page.value) return;
    page.value = clamped;
    findingsPanelRef.value?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' });
}

watch([severityFilter, search, pageSize, selectedCommit], () => {
    page.value = 1;
});

watch(totalPages, nextTotal => {
    if (page.value > nextTotal) page.value = nextTotal;
});

async function confirmSuppress() {
    if (!project.value || !canSuppressFindings.value || !suppressTarget.value || !suppressReason.value.trim()) return;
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

watch([selectedCommit, realtimeVersion], ([sha]) => { if (sha) void loadHealth(sha); });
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

            <div v-if="healthLoading" role="status" class="workspace-panel">{{ t('common.shell.loading') }}</div>
            <div v-else-if="healthError" role="alert" class="workspace-panel text-[var(--gf-danger)]">{{ healthError }} <button class="workspace-button" @click="loadHealth(selectedCommit)">{{ t('common.actions.retry') }}</button></div>
            <GfEmptyState v-else-if="!health" :title="t('intelligence.health.emptyTitle')" :description="t('intelligence.health.emptyDesc')" icon="bi-heart-pulse" />

            <div v-else-if="health" class="space-y-4">
                <!-- Compact summary strip: one score, the severity breakdown, revision and analysis state. -->
                <section class="health-summary" :aria-label="t('intelligence.health.overallScore')">
                    <div class="health-summary-score">
                        <span class="health-summary-label">{{ t('intelligence.health.overallScore') }}</span>
                        <span
                            class="health-summary-value font-mono"
                            :class="health.overallScore >= 85 ? 'text-[var(--gf-success)]' : health.overallScore >= 65 ? 'text-[var(--gf-warning)]' : 'text-[var(--gf-danger)]'"
                        >{{ health.overallScore }}</span>
                        <span class="health-summary-unit">/ 100</span>
                    </div>

                    <dl class="health-summary-counts">
                        <div class="health-summary-count">
                            <dt><i class="bi bi-octagon-fill text-[var(--gf-danger)]" aria-hidden="true" /> {{ t('ui.severity') }} · {{ t('ui.critical') }}</dt>
                            <dd class="font-mono">{{ health.criticalCount }}</dd>
                        </div>
                        <div class="health-summary-count">
                            <dt><i class="bi bi-triangle-fill text-[var(--gf-warning)]" aria-hidden="true" /> {{ t('ui.severity') }} · {{ t('ui.warning') }}</dt>
                            <dd class="font-mono">{{ health.warningCount }}</dd>
                        </div>
                        <div class="health-summary-count">
                            <dt><i class="bi bi-info-circle-fill text-[var(--gf-text-muted)]" aria-hidden="true" /> {{ t('ui.severity') }} · {{ t('ui.info') }}</dt>
                            <dd class="font-mono">{{ health.infoCount }}</dd>
                        </div>
                    </dl>

                    <div class="health-summary-meta">
                        <span class="health-summary-meta-label">{{ t('intelligence.health.analysisStatus') }}</span>
                        <GfBadge :tone="health.executionMode === 'incremental' ? 'success' : 'brand'">{{ formatStatusLabel(health.executionMode) }}</GfBadge>
                        <GfBadge tone="neutral">v{{ health.ruleSetVersion }}</GfBadge>
                        <span v-if="health.reparsedFileCount != null" class="font-mono text-[10px] text-[var(--gf-text-muted)]">
                            {{ health.reparsedFileCount }} {{ $t('ui.parsed') }} {{ health.reusedFileCount ?? 0 }} {{ $t('ui.reused') }}<template v-if="health.parseDurationMs != null"> · {{ health.parseDurationMs }}ms</template>
                        </span>
                    </div>
                </section>

                <!-- Category scores: compact inline meters, not cards. -->
                <section class="health-categories" :aria-label="t('intelligence.health.categoryScores')">
                    <p class="health-categories-heading">{{ t('intelligence.health.categoryScores') }}</p>
                    <div class="health-categories-grid">
                        <div
                            v-for="cat in [
                                { label: t('workspace.project.catStructure'), value: health.structureScore },
                                { label: t('workspace.project.catDependency'), value: health.dependencyScore },
                                { label: t('workspace.project.catAssetHygiene'), value: health.assetScore },
                                { label: t('workspace.project.catSecurity'), value: health.securityScore },
                                { label: t('workspace.project.catMaintainability'), value: health.maintainabilityScore },
                            ]"
                            :key="cat.label"
                            class="health-category"
                        >
                            <span class="health-category-label">{{ cat.label }}</span>
                            <span class="health-category-value font-mono">{{ cat.value }}</span>
                            <span class="health-category-track" role="presentation">
                                <span
                                    class="health-category-fill"
                                    :style="{
                                        width: `${Math.max(0, Math.min(100, cat.value))}%`,
                                        backgroundColor: cat.value >= 85 ? 'var(--gf-success)' : cat.value >= 65 ? 'var(--gf-warning)' : 'var(--gf-danger)',
                                    }"
                                />
                            </span>
                        </div>
                    </div>
                </section>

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
                <section ref="findingsPanelRef" class="workspace-panel">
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

                    <div class="mt-4 min-w-0">
                        <table class="health-findings-table w-full table-fixed text-left text-sm">
                            <colgroup><col style="width:11%"/><col style="width:30%"/><col style="width:22%"/><col style="width:29%"/><col style="width:8%"/></colgroup>
                            <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                                <tr>
                                    <th class="pb-2 pr-3">{{ $t('ui.severity') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('intelligence.health.issueColumn') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.location') }}</th>
                                    <th class="pb-2 pr-3">{{ $t('ui.findingAndRecommendation') }}</th>
                                    <th class="pb-2">{{ $t('ui.actions') }}</th>
                                </tr>
                            </thead>
                            <tbody class="divide-y divide-[var(--gf-border)]">
                                <tr v-for="f in paginatedFindings" :key="f.id" :class="f.isSuppressed ? 'opacity-55' : ''">
                                    <td :data-label="$t('ui.severity')" class="py-3 pr-3 align-top">
                                        <GfBadge :tone="f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'neutral'">{{ formatSeverityLabel(f.severity) }}</GfBadge>
                                    </td>
                                    <td :data-label="$t('intelligence.health.issueColumn')" class="py-3 pr-3 align-top">
                                        <!-- Natural localized issue name is the primary text; the technical rule code is secondary. -->
                                        <p class="text-[13px] font-semibold leading-snug text-[var(--gf-text)]">
                                            {{ localizeDeterministicFinding(f, locale as AppLocale).ruleName }}
                                        </p>
                                        <p class="mt-0.5 font-mono text-[11px] text-[var(--gf-text-muted)]" :title="f.ruleCode">
                                            {{ f.ruleCode }}
                                        </p>
                                        <p class="mt-0.5 text-[11px] text-[var(--gf-text-secondary)]">
                                            {{ localizeDeterministicFinding(f, locale as AppLocale).categoryLabel }}
                                        </p>
                                    </td>
                                    <td :data-label="$t('ui.location')" class="py-3 pr-3 align-top font-mono text-xs text-[var(--gf-text-secondary)]">
                                        <button
                                            v-if="f.filePath && isTextSourcePath(normalizeRepoPath(f.filePath))"
                                            type="button"
                                            class="health-path-link text-left text-[var(--gf-brand)] hover:underline"
                                            :title="f.filePath"
                                            @click="openFindingSource(f.filePath!)"
                                        >
                                            {{ f.filePath }}
                                        </button>
                                        <span v-else :title="f.filePath || undefined">{{ f.filePath || $t('ui.project') }}</span>
                                        <div v-if="f.nodePath" class="truncate text-[11px] text-[var(--gf-text-muted)]" :title="f.nodePath">{{ f.nodePath }}</div>
                                    </td>
                                    <td :data-label="$t('ui.findingAndRecommendation')" class="py-3 pr-3 align-top text-xs">
                                        <p class="font-medium text-[var(--gf-text)]">{{ localizeDeterministicFinding(f, locale as AppLocale).message }}</p>
                                        <p v-if="localizeDeterministicFinding(f, locale as AppLocale).recommendation" class="mt-1 text-[var(--gf-text-secondary)]">
                                            {{ localizeDeterministicFinding(f, locale as AppLocale).recommendation }}
                                        </p>
                                    </td>
                                    <td :data-label="$t('ui.actions')" class="py-3 align-top">
                                        <div class="flex flex-wrap gap-1.5">
                                            <button
                                                v-if="f.filePath && isTextSourcePath(normalizeRepoPath(f.filePath))"
                                                type="button"
                                                class="workspace-button min-h-7 px-2 py-1 text-[11px]"
                                                @click="openFindingSource(f.filePath!)"
                                            >
                                                {{ t('intelligence.health.openSource') }}
                                            </button>
                                            <router-link
                                                v-if="org && project"
                                                :to="{
                                                    name: 'projectFindings',
                                                    params: { organizationId: org.id, projectId: project.id },
                                                    query: { finding: f.stableFindingKey, commit: selectedCommit || undefined },
                                                }"
                                                class="workspace-button min-h-7 px-2 py-1 text-[11px]"
                                            >
                                                {{ t('common.nav.findings') }}
                                            </router-link>
                                            <button v-if="!f.isSuppressed && canSuppressFindings" type="button" class="workspace-button min-h-7 px-2 py-1 text-[11px]" @click="suppressTarget = f">
                                                {{ t('intelligence.health.suppressBtn') }}
                                            </button>
                                            <GfBadge v-else-if="f.isSuppressed" tone="neutral">{{ $t('ui.suppressed') }}</GfBadge>
                                        </div>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                        <p v-if="filteredFindings.length === 0" class="py-8 text-center text-sm text-[var(--gf-text-muted)]">{{ $t('ui.noFindingsMatchTheCurrentFilter') }}</p>

                        <nav
                            v-else
                            :aria-label="$t('ui.pagination')"
                            class="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-[var(--gf-border)] pt-3.5 text-xs text-[var(--gf-text-secondary)]"
                        >
                            <div class="flex flex-wrap items-center gap-3">
                                <span class="font-mono text-[11px] text-[var(--gf-text-muted)]">
                                    {{ t('intelligence.health.showingRange', { start: pageRangeStart, end: pageRangeEnd, total: totalFindings }) }}
                                </span>
                                <label class="inline-flex items-center gap-1.5 text-[11px] text-[var(--gf-text-muted)]">
                                    <span>{{ t('intelligence.health.perPage') }}</span>
                                    <select
                                        v-model.number="pageSize"
                                        :aria-label="t('intelligence.health.perPage')"
                                        class="workspace-input mt-0 h-7 w-16 px-2 py-0.5 font-mono text-xs"
                                    >
                                        <option v-for="size in pageSizeOptions" :key="size" :value="size">{{ size }}</option>
                                    </select>
                                </label>
                            </div>

                            <div v-if="totalPages > 1" class="flex flex-wrap items-center gap-1">
                                <button
                                    type="button"
                                    class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                                    :disabled="page <= 1"
                                    @click="goToPage(page - 1)"
                                >
                                    {{ $t('ui.previous') }}
                                </button>
                                <template v-for="(token, idx) in visiblePageTokens" :key="`${token}-${idx}`">
                                    <span v-if="token === 'ellipsis'" class="px-1.5 font-mono text-[var(--gf-text-muted)]" aria-hidden="true">…</span>
                                    <button
                                        v-else
                                        type="button"
                                        class="workspace-button min-h-7 min-w-7 justify-center px-2 py-1 font-mono text-xs"
                                        :class="token === page ? 'border-[var(--gf-brand)] bg-[var(--gf-brand)] text-[var(--gf-brand-contrast)]' : ''"
                                        :aria-current="token === page ? 'page' : undefined"
                                        @click="goToPage(token)"
                                    >
                                        {{ token }}
                                    </button>
                                </template>
                                <button
                                    type="button"
                                    class="workspace-button min-h-7 px-2.5 py-1 text-xs"
                                    :disabled="page >= totalPages"
                                    @click="goToPage(page + 1)"
                                >
                                    {{ $t('ui.next') }}
                                </button>
                            </div>
                        </nav>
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
.health-findings-table td, .health-findings-table th { overflow-wrap:anywhere; min-width:0; }
.health-findings-table td button { max-width:100%; white-space:normal; overflow-wrap:anywhere; }
.health-path-link { display:block; max-width:100%; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }

/* Compact summary strip — no cards, one horizontal band. */
.health-summary {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 20px;
  padding: 10px 14px;
  border: 1px solid var(--gf-border);
  border-radius: var(--gf-radius-md);
  background: var(--gf-surface);
}

.health-summary-score { display:flex; align-items:baseline; gap:6px; flex:none; }
.health-summary-label {
  font-size: 10px;
  font-weight: 650;
  letter-spacing: 0.07em;
  text-transform: uppercase;
  color: var(--gf-text-muted);
}
.health-summary-value { font-size: 26px; font-weight: 700; line-height: 1; }
.health-summary-unit { font-size: 11px; color: var(--gf-text-muted); }

.health-summary-counts { display:flex; flex-wrap:wrap; gap:4px 16px; margin:0; }
.health-summary-count { display:flex; align-items:center; gap:6px; }
.health-summary-count dt { display:flex; align-items:center; gap:5px; font-size: 11px; color: var(--gf-text-secondary); }
.health-summary-count dd { margin:0; font-size: 13px; font-weight: 700; color: var(--gf-text); }
.health-summary-count dt i { font-size: 8px; }

.health-summary-meta { display:flex; flex-wrap:wrap; align-items:center; gap:6px; margin-left:auto; }
.health-summary-meta-label {
  font-size: 10px;
  font-weight: 650;
  letter-spacing: 0.07em;
  text-transform: uppercase;
  color: var(--gf-text-muted);
}

/* Category scores: inline meters on a shared baseline. */
.health-categories { padding: 0 2px; }
.health-categories-heading {
  font-size: 10px;
  font-weight: 650;
  letter-spacing: 0.07em;
  text-transform: uppercase;
  color: var(--gf-text-muted);
  margin-bottom: 6px;
}
.health-categories-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
  gap: 10px 18px;
}
.health-category { display:grid; grid-template-columns: 1fr auto; gap:2px 8px; min-width:0; }
.health-category-label { font-size: 11px; color: var(--gf-text-secondary); overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
.health-category-value { font-size: 12px; font-weight: 700; color: var(--gf-text); }
.health-category-track { grid-column: 1 / -1; height: 3px; border-radius: 999px; background: var(--gf-surface-secondary); overflow:hidden; }
.health-category-fill { display:block; height: 100%; border-radius: 999px; }

@media (max-width: 1100px) {
.health-findings-table, .health-findings-table tbody, .health-findings-table tr, .health-findings-table td { display:block; width:100%; }
.health-findings-table colgroup, .health-findings-table thead { display:none; }
.health-findings-table tr { padding:10px 0; }
.health-findings-table td { display:grid; grid-template-columns:minmax(80px,24%) minmax(0,1fr); gap:8px; padding:5px 0; }
.health-findings-table td::before { content:attr(data-label); font: 600 11px/1.5 system-ui; color:var(--gf-text-muted); grid-row:1 / span 4; }
.health-findings-table td > * { grid-column:2; }
}
</style>
