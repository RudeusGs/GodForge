<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { CodeReference, CodeSymbol, RelationshipEvidence } from '@/api/codeIntelligence.api';
import {
    describeRelationship,
    parseResolutionEvidence,
    resolutionStatusTone,
} from '@/features/code-intelligence/sourceRanges';
import GfBadge from '@/components/ui/GfBadge.vue';

/**
 * The Code Relationship Inspector.
 *
 * <para>
 * The inspector shows the <em>evidence</em> of a relationship: the actual
 * references that connect two files, the symbols that establish them, their
 * exact source locations and the deterministic resolution state of each
 * reference.
 * </para>
 *
 * <para>
 * It never states a relationship that the analyzer did not prove. An
 * unresolved or ambiguous reference stays visible with its real status.
 * </para>
 */

const props = defineProps<{
    evidence: RelationshipEvidence | null;
    loading?: boolean;
    /** The reference the user selected inside the evidence list. */
    activeReferenceId?: string | null;
}>();

const emit = defineEmits<{
    (e: 'select-reference', reference: CodeReference): void;
    (e: 'page', page: number): void;
    (e: 'open-symbol', symbol: CodeSymbol): void;
    (e: 'open-source', path: string, line: number | null): void;
}>();

const { t, locale } = useI18n();
const tr = (en: string, vi: string) => locale.value.startsWith('vi') ? vi : en;

const references = computed<CodeReference[]>(() => props.evidence?.references ?? []);
const sourceSymbols = computed<CodeSymbol[]>(() => props.evidence?.sourceSymbols ?? []);
const targetSymbols = computed<CodeSymbol[]>(() => props.evidence?.targetSymbols ?? []);

/** The deterministic explanation of the selected relationship. */
const explanation = computed(() => {
    const evidence = props.evidence;
    if (!evidence) return '';
    const reference = references.value.find(r => r.referenceId === props.activeReferenceId) ?? references.value[0];
    if (!reference) return '';
    const sourceSymbol = sourceSymbols.value.find(s => s.symbolId === reference.sourceSymbolId);
    const targetSymbol = targetSymbols.value.find(s => s.symbolId === reference.targetSymbolId);
    return describeRelationship(
        sourceSymbol?.qualifiedName ?? null,
        targetSymbol?.qualifiedName ?? reference.targetName,
        reference.referenceKind,
        reference.resolutionStatus,
    );
});

/** The evidence detail of the selected reference. */
const activeEvidence = computed(() => {
    const reference = references.value.find(r => r.referenceId === props.activeReferenceId) ?? references.value[0];
    if (!reference) return null;
    return parseResolutionEvidence(reference.evidenceJson);
});

/** The i18n key of a reference kind. */
function referenceKindKey(kind: string): string {
    const known = [
        'method_call', 'function_call', 'property_read', 'property_write', 'property_read_write',
        'class_reference', 'instantiation', 'signal_emit', 'signal_connect', 'signal_disconnect', 'callback_reference',
        'inheritance', 'override', 'scene_script_attachment', 'resource_load', 'constant_usage',
    ];
    return known.includes(kind) ? kind : 'other';
}

/** The i18n key of a resolution status. */
function resolutionKey(status: string): string {
    const known = ['resolved', 'multiple_candidates', 'inferred', 'dynamic', 'unresolved', 'external'];
    return known.includes(status) ? status : 'unknown';
}
</script>

<template>
    <div class="space-y-3">
        <div v-if="loading" class="space-y-2" role="status">
            <div class="h-3.5 w-3/4 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            <div class="h-3.5 w-1/2 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
        </div>

        <div v-else-if="!evidence" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-muted)]">
            {{ t('intelligence.codeIntelligence.evidence.empty') }}
        </div>

        <template v-else>
            <!-- Relationship header -->
            <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                <div class="flex flex-wrap items-center gap-1.5">
                    <GfBadge tone="brand">{{ evidence.relationKind === 'mixed' ? tr('Multiple relationship types', 'Nhiều loại quan hệ') : t(`intelligence.codeIntelligence.referenceKinds.${referenceKindKey(evidence.relationKind)}`) }}</GfBadge>
                    <GfBadge :tone="resolutionStatusTone(evidence.resolutionStatus)">
                        {{ evidence.resolutionStatus === 'mixed' ? tr('Mixed resolution states', 'Nhiều trạng thái xác định') : t(`intelligence.codeIntelligence.resolution.${resolutionKey(evidence.resolutionStatus)}`) }}
                    </GfBadge>
                    <GfBadge tone="neutral">{{ t('intelligence.codeIntelligence.evidence.referenceCount', { count: evidence.referenceCount }) }}</GfBadge>
                </div>

                <div class="mt-2 flex flex-wrap items-center justify-between gap-2 text-xs"><span>{{ tr('Page', 'Trang') }} {{ evidence.page }}/{{ Math.max(1, Math.ceil(evidence.referenceCount / evidence.pageSize)) }}</span><div class="flex gap-1"><button class="workspace-button" :disabled="evidence.page <= 1" @click="emit('page', evidence.page - 1)">{{ tr('Previous', 'Trước') }}</button><button class="workspace-button" :disabled="evidence.page * evidence.pageSize >= evidence.referenceCount" @click="emit('page', evidence.page + 1)">{{ tr('Next', 'Sau') }}</button></div></div>
                <div class="mt-2 space-y-1 font-mono text-[11px]">
                    <button
                        type="button"
                        class="flex w-full items-center gap-1.5 rounded px-1.5 py-1 text-left hover:bg-[var(--gf-surface-secondary)]"
                        @click="emit('open-source', evidence.sourceFilePath, null)"
                    >
                        <i class="bi bi-file-earmark-code text-[var(--gf-text-muted)]" aria-hidden="true" />
                        <span class="truncate text-[var(--gf-text)]">{{ evidence.sourceFilePath }}</span>
                    </button>
                    <div class="flex items-center gap-1.5 px-1.5 text-[var(--gf-text-muted)]">
                        <i class="bi bi-arrow-right" aria-hidden="true" />
                        <span>{{ t('intelligence.codeIntelligence.evidence.dependsOn') }}</span>
                    </div>
                    <button
                        type="button"
                        class="flex w-full items-center gap-1.5 rounded px-1.5 py-1 text-left hover:bg-[var(--gf-surface-secondary)]"
                        @click="emit('open-source', evidence.targetFilePath, null)"
                    >
                        <i class="bi bi-file-earmark-code text-[var(--gf-text-muted)]" aria-hidden="true" />
                        <span class="truncate text-[var(--gf-text)]">{{ evidence.targetFilePath }}</span>
                    </button>
                </div>
            </div>

            <!-- Deterministic explanation -->
            <div class="rounded-lg border border-[var(--gf-brand)]/30 bg-[var(--gf-brand-soft)] p-3">
                <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.evidence.explanation') }}
                </h3>
                <p class="mt-1 text-xs text-[var(--gf-text)]">{{ explanation }}</p>
                <p v-if="activeEvidence?.detail" class="mt-1.5 font-mono text-[10px] text-[var(--gf-text-muted)]">
                    {{ activeEvidence.detail }}
                </p>
            </div>

            <!-- Underlying references -->
            <div>
                <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.evidence.underlyingReferences', { count: references.length }) }}
                </h3>
                <ul v-if="references.length" class="mt-1.5 space-y-1">
                    <li v-for="reference in references" :key="reference.referenceId">
                        <button
                            type="button"
                            class="w-full rounded-md border px-2.5 py-1.5 text-left transition"
                            :class="reference.referenceId === activeReferenceId
                                ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)]'
                                : 'border-[var(--gf-border)] bg-[var(--gf-surface)] hover:border-[var(--gf-brand)]/60'"
                            @click="emit('select-reference', reference)"
                        >
                            <div class="flex flex-wrap items-center gap-1.5">
                                <span class="font-mono text-[10px] text-[var(--gf-text-muted)]">
                                    {{ reference.range.startLine }}:{{ reference.range.startColumn }}
                                </span>
                                <GfBadge tone="neutral">{{ t(`intelligence.codeIntelligence.referenceKinds.${referenceKindKey(reference.referenceKind)}`) }}</GfBadge>
                                <GfBadge :tone="resolutionStatusTone(reference.resolutionStatus)">
                                    {{ t(`intelligence.codeIntelligence.resolution.${resolutionKey(reference.resolutionStatus)}`) }}
                                </GfBadge>
                                <GfBadge v-if="reference.candidateCount > 1" tone="warning">
                                    {{ t('intelligence.codeIntelligence.evidence.candidateCount', { count: reference.candidateCount }) }}
                                </GfBadge>
                            </div>
                            <p v-if="reference.targetName" class="mt-0.5 truncate font-mono text-[11px] text-[var(--gf-text)]">
                                → {{ reference.targetName }}
                            </p>
                        </button>
                    </li>
                </ul>
                <p v-else class="mt-1 text-[11px] text-[var(--gf-text-muted)]">—</p>
            </div>

            <!-- Symbols that establish the relationship -->
            <div v-if="sourceSymbols.length || targetSymbols.length" class="grid gap-3 sm:grid-cols-2">
                <div v-if="sourceSymbols.length">
                    <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.evidence.sourceSymbols') }}
                    </h3>
                    <ul class="mt-1.5 space-y-1">
                        <li v-for="symbol in sourceSymbols.slice(0, 12)" :key="symbol.symbolId">
                            <button
                                type="button"
                                class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                                @click="emit('open-symbol', symbol)"
                            >
                                <span class="truncate font-mono text-[11px] text-[var(--gf-text)]">{{ symbol.qualifiedName }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ symbol.identifierRange.startLine }}</span>
                            </button>
                        </li>
                    </ul>
                </div>
                <div v-if="targetSymbols.length">
                    <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.evidence.targetSymbols') }}
                    </h3>
                    <ul class="mt-1.5 space-y-1">
                        <li v-for="symbol in targetSymbols.slice(0, 12)" :key="symbol.symbolId">
                            <button
                                type="button"
                                class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                                @click="emit('open-symbol', symbol)"
                            >
                                <span class="truncate font-mono text-[11px] text-[var(--gf-text)]">{{ symbol.qualifiedName }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ symbol.identifierRange.startLine }}</span>
                            </button>
                        </li>
                    </ul>
                </div>
            </div>
        </template>
    </div>
</template>
