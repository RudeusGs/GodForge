<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type AiAdvisoryDto, type AiAdvisoryResponse, type AiFindingItem } from '@/api/intelligence.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { useJobMonitor } from '@/features/intelligence/useJobMonitor';
import { workspaceError } from '@/features/workspace/workspaceState';
import { resolveUserFacingError } from '@/i18n/errors';
import type { AppLocale } from '@/i18n';
import { localizeCategoryLabel, localizeOutputLocaleLabel } from '@/i18n/findings';
import { formatSeverityLabel, formatStatusLabel } from '@/i18n/labels';
import { normalizeRepoPath } from '@/utils/codeTokenizer';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

type LocalePreference = 'follow' | AppLocale;
const props = defineProps<{ embedded?: boolean }>();

const { t, locale } = useI18n();
const router = useRouter();
const { org, project, revisions, selectedCommit, loading, error, loadContext, canAnalyze } = useProjectIntelligenceContext();

const localePreference = ref<LocalePreference>('follow');
const effectiveLocale = computed<AppLocale>(() =>
    localePreference.value === 'follow' ? (locale.value as AppLocale) : localePreference.value,
);
const currentAppLocaleLabel = computed(() => (locale.value === 'vi-VN' ? 'Tiếng Việt' : 'English'));
const effectiveLanguageShort = computed(() =>
    effectiveLocale.value === 'vi-VN'
        ? (locale.value === 'vi-VN' ? 'Tiếng Việt' : 'Vietnamese')
        : (locale.value === 'vi-VN' ? 'Tiếng Anh' : 'English'),
);

const response = ref<AiAdvisoryResponse | null>(null);
const sentRequest = ref<{ sha: string; locale: AppLocale } | null>(null);
const advisoryLoading = ref(false);
// True when the revision simply has no advisory yet. The backend answers
// ADVISORY_NOT_FOUND (404) for that case, which is a normal empty state and not a
// failure, so it must not be rendered as a broken-resource error panel.
const advisoryMissing = ref(false);
const showAlternate = ref(false);
const triggering = ref(false);
const statusNotice = ref('');
const errorNotice = ref('');

// Track in-flight job locale independently of the UI language so switching locale
// mid-run never cancels, alters, or mislabels the running job.
const { jobId: inFlightJobId, track } = useJobMonitor();
const inFlightJobLocale = ref<AppLocale | null>(null);

// The exact job id of the advisory generation currently being awaited. The job monitor
// polls by id, but the advisory reload must also be bound to THAT job: a completion
// callback for a superseded job must never overwrite the advisory shown for the job
// the user is actually waiting on.
const activeAdvisoryJob = ref<{
    jobId: string;
    projectId: string;
    commitSha: string;
    locale: AppLocale;
} | null>(null);

const displayedAdvisory = computed<AiAdvisoryDto | null>(() => {
    if (response.value?.advisory) return response.value.advisory;
    if (showAlternate.value && response.value?.alternateAdvisory) return response.value.alternateAdvisory;
    return null;
});

const displayedFindings = computed<AiFindingItem[]>(() => {
    if (response.value?.advisory) return response.value.findings ?? [];
    if (showAlternate.value && response.value?.alternateAdvisory) return response.value.alternateFindings ?? [];
    return [];
});

const isShowingAlternate = computed(() =>
    !response.value?.advisory && showAlternate.value && Boolean(response.value?.alternateAdvisory),
);

const missingRequestedLocale = computed(() =>
    Boolean(response.value && response.value.matchedRequestedLocale === false && !response.value.advisory),
);

const alternateLocaleShort = computed(() => {
    const alt = response.value?.alternateAdvisory;
    if (!alt) return '';
    if (alt.isLegacyLocale || !alt.outputLocale) {
        return locale.value === 'vi-VN' ? 'bản cũ' : 'legacy';
    }
    return alt.outputLocale === 'vi-VN'
        ? (locale.value === 'vi-VN' ? 'Tiếng Việt' : 'Vietnamese')
        : (locale.value === 'vi-VN' ? 'Tiếng Anh' : 'English');
});

const missingLocaleMessage = computed(() => {
    const alt = response.value?.alternateAdvisory;
    if (!alt || alt.isLegacyLocale || !alt.outputLocale) {
        return t('intelligence.ai.missingLocaleWithLegacy', { language: effectiveLanguageShort.value });
    }
    if (effectiveLocale.value === 'vi-VN' && alt.outputLocale === 'en-US') {
        return t('intelligence.ai.missingVietnameseWithEn');
    }
    if (effectiveLocale.value === 'en-US' && alt.outputLocale === 'vi-VN') {
        return t('intelligence.ai.missingEnglishWithVi');
    }
    return t('intelligence.ai.missingLocaleWithLegacy', { language: effectiveLanguageShort.value });
});

let generation = 0;
/**
 * Loads the advisory for a locale.
 *
 * The previously displayed advisory is KEPT visible while the new one is loading.
 * Blanking the panel on every refresh made a background reload look like the advisory
 * had been lost, and made a still-running generation look "completed".
 */
async function loadAdvisory(targetLocale?: AppLocale) {
    if (!project.value) return;
    const requestedLocale = targetLocale ?? effectiveLocale.value;
    const gen = ++generation;
    advisoryLoading.value = true;
    try {
        const res = await intelligenceApi.getAiAdvisory(
            project.value.id,
            selectedCommit.value || 'latest',
            requestedLocale,
        );
        if (gen !== generation) return;
        response.value = res.data ?? null;
        advisoryMissing.value = false;
        showAlternate.value = false;
    } catch (cause) {
        if (gen !== generation) return;
        // ADVISORY_NOT_FOUND / PROJECT_NOT_FOUND mean "this revision has no advisory yet".
        // That is a normal empty state, so it is surfaced as such instead of an error.
        const resolved = resolveUserFacingError(cause);
        if (resolved.code === 'ADVISORY_NOT_FOUND' || resolved.code === 'NOT_FOUND') {
            advisoryMissing.value = true;
            response.value = null;
            errorNotice.value = '';
            return;
        }
        errorNotice.value = workspaceError(cause);
    } finally {
        if (gen === generation) advisoryLoading.value = false;
    }
}

async function triggerAdvisory(explicitLocale?: AppLocale) {
    if (!project.value || !canAnalyze.value || triggering.value || inFlightJobId.value) return;
    const jobCommit = selectedCommit.value;
    const projectId = project.value.id;
    if (!jobCommit) return;
    const targetLocale = explicitLocale ?? effectiveLocale.value;
    triggering.value = true;
    statusNotice.value = '';
    errorNotice.value = '';
    try {
        const res = await intelligenceApi.triggerAiAdvisory(
            project.value.id,
            jobCommit,
            { analysisProfile: 'health_overview', outputLocale: targetLocale },
        );
        const jobId = res.data.jobId;
        if (!jobId) {
            errorNotice.value = workspaceError(new Error('The server did not return a job identifier.'));
            return;
        }
        statusNotice.value = t('feedback.aiJobQueued', { jobId: jobId.slice(0, 8) });
        inFlightJobLocale.value = targetLocale;
        sentRequest.value = { sha: jobCommit, locale: targetLocale };
        // Bind the reload to THIS job, commit and locale. A completion callback for a
        // different job is discarded.
        activeAdvisoryJob.value = { jobId, projectId, commitSha: jobCommit, locale: targetLocale };
        track(projectId, jobId, async () => {
            const active = activeAdvisoryJob.value;
            if (!active || active.jobId !== jobId) return;
            statusNotice.value = '';
            activeAdvisoryJob.value = null;
            // Only reload when the user is still looking at the same project, revision
            // and advisory language. Otherwise the newly generated advisory would
            // replace an unrelated view.
            if (
                effectiveLocale.value === active.locale &&
                selectedCommit.value === active.commitSha &&
                project.value?.id === active.projectId
            ) {
                await loadAdvisory(active.locale);
            }
        }, message => {
            const active = activeAdvisoryJob.value;
            if (active && active.jobId !== jobId) return;
            activeAdvisoryJob.value = null;
            statusNotice.value = '';
            errorNotice.value = message;
        });
    } catch (cause) {
        errorNotice.value = workspaceError(cause);
    } finally {
        triggering.value = false;
    }
}

function parseEvidenceRefs(json: string): string[] {
    try {
        const parsed = JSON.parse(json);
        return Array.isArray(parsed) ? parsed.filter((x): x is string => typeof x === 'string') : [];
    } catch {
        return [];
    }
}

function openEvidencePath(rawPath: string) {
    if (!org.value || !project.value) return;
    const normalized = normalizeRepoPath(rawPath);
    if (!normalized || !normalized.includes('.')) return;
    const sha = displayedAdvisory.value?.commitSha || selectedCommit.value;
    void router.push({
        name: 'projectRepository',
        params: { organizationId: org.value.id, projectId: project.value.id },
        query: { path: normalized, commitSha: sha },
    });
}

async function init() {
    const ctx = await loadContext();
    if (ctx) await loadAdvisory();
}

// Language switching ONLY looks up existing advisories — never auto-triggers Gemini!
//
// The watcher deliberately does NOT clear the in-flight job notice. A job that is
// generating a Vietnamese advisory must keep running (and keep its notice) when the
// user switches the interface language to English: the job's output locale is bound
// to the JOB, not to the interface language.
watch([selectedCommit, effectiveLocale], () => { response.value = null; errorNotice.value = ''; advisoryMissing.value = false; void loadAdvisory(); });
onMounted(() => { void init(); });

</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div v-if="project && org" :class="props.embedded ? 'advisory-chat' : ''">
            <div class="flex flex-wrap items-start justify-between gap-4">
                <div v-if="!props.embedded">
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ project.name }} · {{ t('intelligence.ai.title') }}</h1>
                    <p class="mt-1 text-sm text-[var(--gf-text-secondary)]">{{ t('intelligence.ai.subtitle') }}</p>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                    <select
                        v-if="revisions.length"
                        v-model="selectedCommit"
                        :aria-label="$t('ui.revision')"
                        class="workspace-input mt-0 h-9 max-w-full w-auto font-mono text-xs"
                    >
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                    <select
                        v-model="localePreference"
                        :aria-label="t('intelligence.ai.outputLocaleLabel')"
                        class="workspace-input mt-0 h-9 max-w-full w-auto text-xs"
                    >
                        <option value="follow">{{ t('intelligence.ai.followAppLocale', { locale: currentAppLocaleLabel }) }}</option>
                        <option value="vi-VN">{{ t('intelligence.ai.localeVi') }}</option>
                        <option value="en-US">{{ t('intelligence.ai.localeEn') }}</option>
                    </select>
                    <button type="button" class="gf-btn-primary text-xs" v-if="canAnalyze && selectedCommit" :disabled="triggering || !!inFlightJobId" @click="triggerAdvisory()">
                        <i class="bi bi-stars" aria-hidden="true" />
                        <span>{{ triggering ? t('intelligence.ai.requesting') : props.embedded ? t('common.notifications.assistantRequest') : t('intelligence.ai.generateInLocale', { language: effectiveLanguageShort }) }}</span>
                    </button>
                </div>
            </div>

            <p v-if="props.embedded && sentRequest && sentRequest.sha === selectedCommit && sentRequest.locale === effectiveLocale" class="assistant-user-message">{{ t('common.notifications.assistantRequest') }} · {{ sentRequest.sha.slice(0, 8) }}</p>
            <!-- Explicit Advisory Boundary Notice -->
            <div v-if="!props.embedded" class="mt-4 mb-5 rounded-lg border border-[var(--gf-accent)]/40 bg-[var(--gf-accent-soft)] p-4 text-xs text-[var(--gf-text)]">
                <p class="font-semibold text-[var(--gf-accent)]">{{ t('intelligence.ai.boundaryTitle') }}</p>
                <p class="mt-1 text-[var(--gf-text-secondary)]">{{ t('intelligence.ai.boundaryBody') }}</p>
            </div>

            <p v-if="inFlightJobId && inFlightJobLocale" role="status" class="mb-4 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-xs text-[var(--gf-text)]">
                <i class="bi bi-hourglass-split mr-1.5" aria-hidden="true" />
                {{ t('intelligence.ai.inFlightNotice', { jobId: inFlightJobId.slice(0, 8), language: localizeOutputLocaleLabel(inFlightJobLocale, locale as AppLocale) }) }}
            </p>
            <p v-else-if="statusNotice" role="status" class="mb-4 rounded-lg border border-[var(--gf-brand)]/40 bg-[var(--gf-brand-soft)] px-4 py-2.5 text-sm text-[var(--gf-text)]">{{ statusNotice }}</p>
            <p v-if="errorNotice" role="alert" class="mb-4 rounded-lg border border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] px-4 py-2.5 text-sm text-[var(--gf-warning)]">{{ errorNotice }}</p>

            <!-- Missing Requested Language Banner with Explicit Generate / View Alternate Actions -->
            <section
                v-if="missingRequestedLocale"
                class="mb-5 rounded-xl border border-[var(--gf-warning)]/45 bg-[var(--gf-warning-soft)] p-5"
                data-testid="ai-missing-locale-banner"
            >
                <div class="flex flex-wrap items-start justify-between gap-4">
                    <div class="min-w-0 flex-1">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">
                            {{ t('intelligence.ai.missingLocaleTitle', { language: effectiveLanguageShort }) }}
                        </h2>
                        <p class="mt-1 text-xs leading-5 text-[var(--gf-text-secondary)]">
                            {{ missingLocaleMessage }}
                        </p>
                    </div>
                    <div class="flex flex-wrap items-center gap-2">
                        <button type="button" class="gf-btn-primary text-xs" v-if="canAnalyze && selectedCommit" :disabled="triggering || !!inFlightJobId" @click="triggerAdvisory(effectiveLocale)">
                            <i class="bi bi-stars" aria-hidden="true" />
                            <span>{{ t('intelligence.ai.generateInLocale', { language: effectiveLanguageShort }) }}</span>
                        </button>
                        <button
                            v-if="response?.alternateAdvisory"
                            type="button"
                            class="workspace-button text-xs"
                            @click="showAlternate = !showAlternate"
                        >
                            {{ showAlternate
                                ? t('intelligence.ai.hideAlternateBtn')
                                : t('intelligence.ai.viewAlternateBtn', { language: alternateLocaleShort }) }}
                        </button>
                    </div>
                </div>
            </section>

            <section v-if="!missingRequestedLocale || showAlternate" class="workspace-panel" :class="props.embedded ? 'assistant-reply' : ''">
                <p v-if="props.embedded" class="mb-3 text-xs font-semibold text-[var(--gf-brand)]"><i class="bi bi-stars mr-1" aria-hidden="true" />{{ t('common.notifications.assistantTitle') }}</p>
                <p v-if="advisoryLoading && !response" class="text-sm text-[var(--gf-text-secondary)]">…</p>
                <template v-else-if="displayedAdvisory">
                    <!-- Alternate-language or legacy provenance warning -->
                    <div
                        v-if="isShowingAlternate"
                        class="mb-4 rounded-lg border border-[var(--gf-warning)]/40 bg-[var(--gf-warning-soft)] px-4 py-3 text-xs text-[var(--gf-text)]"
                        data-testid="ai-alternate-banner"
                    >
                        <p class="font-semibold text-[var(--gf-warning)]">
                            {{ displayedAdvisory.isLegacyLocale || !displayedAdvisory.outputLocale
                                ? t('intelligence.ai.legacyBannerTitle')
                                : t('intelligence.ai.alternateBannerTitle', { language: localizeOutputLocaleLabel(displayedAdvisory.outputLocale, locale as AppLocale) }) }}
                        </p>
                        <p class="mt-0.5 text-[var(--gf-text-secondary)]">
                            {{ displayedAdvisory.isLegacyLocale || !displayedAdvisory.outputLocale
                                ? t('intelligence.ai.legacyBannerBody', { targetLanguage: effectiveLanguageShort })
                                : t('intelligence.ai.alternateBannerBody', { language: localizeOutputLocaleLabel(displayedAdvisory.outputLocale, locale as AppLocale), targetLanguage: effectiveLanguageShort }) }}
                        </p>
                    </div>
                    <div
                        v-else-if="displayedAdvisory.isLegacyLocale || !displayedAdvisory.outputLocale"
                        class="mb-4 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-canvas)] px-4 py-3 text-xs text-[var(--gf-text-secondary)]"
                    >
                        <p class="font-semibold text-[var(--gf-text)]">{{ t('intelligence.ai.legacyBannerTitle') }}</p>
                        <p class="mt-0.5">{{ t('intelligence.ai.legacyBannerBody', { targetLanguage: effectiveLanguageShort }) }}</p>
                    </div>

                    <div class="flex flex-wrap items-center justify-between gap-3 border-b border-[var(--gf-border)] pb-4">
                        <div class="flex flex-wrap items-center gap-2">
                            <GfBadge :tone="displayedAdvisory.status === 'completed' || displayedAdvisory.status === 'Completed' ? 'success' : displayedAdvisory.status === 'failed' || displayedAdvisory.status === 'Failed' ? 'danger' : 'warning'" dot>
                                {{ formatStatusLabel(displayedAdvisory.status) }}
                            </GfBadge>
                            <GfBadge tone="brand" data-testid="ai-output-locale-badge">
                                <i class="bi bi-translate" aria-hidden="true" />
                                {{ localizeOutputLocaleLabel(displayedAdvisory.outputLocale, locale as AppLocale) }}
                            </GfBadge>
                            <GfBadge tone="accent">{{ displayedAdvisory.provider }} · {{ displayedAdvisory.model }}</GfBadge>
                            <GfBadge v-if="displayedAdvisory.promptVersion" tone="neutral">{{ $t('ui.prompt') }} {{ displayedAdvisory.promptVersion }}</GfBadge>
                            <GfBadge v-if="displayedAdvisory.inputTokenCount != null" tone="neutral">
                                {{ displayedAdvisory.inputTokenCount }} {{ $t('ui.inLabel') }} {{ displayedAdvisory.outputTokenCount ?? 0 }} {{ $t('ui.outTokens') }}
                            </GfBadge>
                        </div>
                        <span class="font-mono text-xs text-[var(--gf-text-muted)]">SHA {{ displayedAdvisory.commitSha.slice(0, 8) }}</span>
                    </div>

                    <div v-if="response?.availableLocales && response.availableLocales.length > 0" class="mt-3 flex flex-wrap items-center gap-2 text-xs text-[var(--gf-text-muted)]">
                        <span>{{ t('intelligence.ai.availableLanguagesLabel') }}</span>
                        <GfBadge v-for="loc in response.availableLocales" :key="loc" :tone="loc === displayedAdvisory.outputLocale ? 'brand' : 'neutral'">
                            {{ localizeOutputLocaleLabel(loc, locale as AppLocale) }}
                        </GfBadge>
                    </div>

                    <div v-if="displayedAdvisory.summary" class="mt-5">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.ai.summaryHeading') }}</h2>
                        <p class="mt-2 whitespace-pre-wrap text-sm leading-6 text-[var(--gf-text-secondary)]">{{ displayedAdvisory.summary }}</p>
                    </div>

                    <div class="mt-6">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.ai.recommendationsHeading', { count: displayedFindings.length }) }}</h2>
                        <div v-if="displayedFindings.length > 0" class="mt-3 space-y-3">
                            <article v-for="f in displayedFindings" :key="f.id" class="gf-card-elevated p-4">
                                <div class="flex flex-wrap items-center justify-between gap-2">
                                    <div class="flex flex-wrap items-center gap-2">
                                        <GfBadge :tone="f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'brand'">{{ formatSeverityLabel(f.severity) }}</GfBadge>
                                        <GfBadge tone="neutral">{{ localizeCategoryLabel(f.category, locale as AppLocale) }}</GfBadge>
                                        <h3 class="text-sm font-semibold text-[var(--gf-text)]">{{ f.title }}</h3>
                                    </div>
                                    <span v-if="f.confidence != null" class="font-mono text-xs text-[var(--gf-text-muted)]">
                                        {{ t('intelligence.ai.confidenceLabel', { pct: Math.round(f.confidence * 100) }) }}
                                    </span>
                                </div>
                                <p class="mt-2 text-xs leading-5 text-[var(--gf-text-secondary)]">{{ f.description }}</p>
                                <p v-if="f.recommendation" class="mt-2 rounded-lg bg-[var(--gf-canvas)] px-3 py-2 text-xs text-[var(--gf-text)]">
                                    <strong class="text-[var(--gf-brand)]">{{ t('intelligence.ai.recommendationLabel') }}</strong> {{ f.recommendation }}
                                </p>
                                <div v-if="parseEvidenceRefs(f.evidenceRefsJson).length" class="mt-2.5 flex flex-wrap items-center gap-1.5">
                                    <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('intelligence.ai.evidenceLabel') }}</span>
                                    <button
                                        v-for="path in parseEvidenceRefs(f.evidenceRefsJson)"
                                        :key="path"
                                        type="button"
                                        class="rounded border border-[var(--gf-border-strong)] bg-[var(--gf-canvas)] px-2 py-0.5 font-mono text-[11px] text-[var(--gf-brand)] transition hover:border-[var(--gf-brand)]"
                                        @click="openEvidencePath(path)"
                                    >
                                        {{ path }}
                                    </button>
                                </div>
                            </article>
                        </div>
                        <p v-else class="mt-2 text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.ai.noFindings') }}</p>
                    </div>
                </template>
                <div v-else-if="advisoryMissing" class="rounded-lg border border-dashed border-[var(--gf-border-strong)] bg-[var(--gf-canvas)] p-8 text-center" data-testid="ai-advisory-empty-state">
                    <i class="bi bi-stars text-2xl text-[var(--gf-accent)]" aria-hidden="true" />
                    <p class="mt-3 text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.ai.emptyTitle') }}</p>
                    <p class="mx-auto mt-1.5 max-w-lg text-xs text-[var(--gf-text-secondary)]">{{ t('intelligence.ai.emptyDesc') }}</p>
                    <button
                        v-if="canAnalyze && selectedCommit"
                        type="button"
                        class="gf-btn-primary mt-4 text-xs"
                        :disabled="triggering || !!inFlightJobId"
                        @click="triggerAdvisory()"
                    >
                        <i class="bi bi-stars" aria-hidden="true" />
                        <span>{{ triggering ? t('intelligence.ai.requesting') : t('intelligence.ai.generateInLocale', { language: effectiveLanguageShort }) }}</span>
                    </button>
                </div>
                <div v-else class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-8 text-center">
                    <i class="bi bi-stars text-2xl text-[var(--gf-accent)]" aria-hidden="true" />
                    <p class="mt-3 text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.ai.emptyTitle') }}</p>
                    <p class="mx-auto mt-1.5 max-w-lg text-xs text-[var(--gf-text-secondary)]">{{ t('intelligence.ai.emptyDesc') }}</p>
                </div>
            </section>
        </div>
    </ResourceState>
</template>

<style scoped>
.advisory-chat { min-width:0; overflow-wrap:anywhere; }
.advisory-chat :deep(.workspace-panel) { padding:14px; }
.advisory-chat .assistant-user-message { margin:16px 0 12px auto; width:fit-content; max-width:90%; padding:10px 14px; border-radius:14px 14px 3px 14px; background:var(--gf-brand); color:var(--gf-brand-contrast); font-size:13px; }
.advisory-chat .assistant-reply { margin-top:14px; border-radius:3px 14px 14px 14px; }
.advisory-chat :deep(.gf-card-elevated) { box-shadow:none; padding:10px; }
</style>
