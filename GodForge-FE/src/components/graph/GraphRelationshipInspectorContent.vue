<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    codeIntelligenceApi,
    type CodeReference,
    type CodeSymbol,
    type ModuleFileRelationship,
    type ModuleRelationshipEvidence,
    type RelationshipEvidence,
} from '@/api/codeIntelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { isPreviewableMediaPath } from '@/api/media.api';
import { isTextSourcePath, normalizeRepoPath } from '@/utils/codeTokenizer';
import { normalizeRelationKind } from '@/features/graph/relationLabels';
import { resolutionStatusTone, roleForReferenceKind } from '@/features/code-intelligence/sourceRanges';
import type { SelectedGraphRelationship } from '@/features/graph/graphTypes';
import GfBadge from '@/components/ui/GfBadge.vue';
import CodeRelationshipInspector from '@/components/code-intelligence/CodeRelationshipInspector.vue';
import CodeEvidenceViewer, { type LineHighlight } from '@/components/code-intelligence/CodeEvidenceViewer.vue';
import AssetPreview from '@/components/media/AssetPreview.vue';

const props = defineProps<{
    projectId: string;
    commitSha: string;
    relationship: SelectedGraphRelationship;
    fullscreen: boolean;
}>();

const emit = defineEmits<{
    (e: 'toggle-fullscreen'): void;
    (e: 'open-file', filePath: string): void;
    (e: 'focus-module', moduleKey: string): void;
}>();

const { t } = useI18n();

const evidenceLoading = ref(false);
const fileEvidence = ref<RelationshipEvidence | null>(null);
const moduleEvidence = ref<ModuleRelationshipEvidence | null>(null);
const activeFilePair = ref<{ sourceFilePath: string; targetFilePath: string } | null>(null);
const activeReference = ref<CodeReference | null>(null);

const sideBySideOpen = ref(false);
const sourceBlob = ref<{ path: string; content: string | null; loading: boolean; error: string | null }>({
    path: '',
    content: null,
    loading: false,
    error: null,
});
const targetBlob = ref<{ path: string; content: string | null; loading: boolean; error: string | null }>({
    path: '',
    content: null,
    loading: false,
    error: null,
});

let evidenceGen = 0;
let blobGen = 0;

async function loadFilePairEvidence(sourceFilePath: string, targetFilePath: string, page = 1) {
    const gen = ++evidenceGen;
    evidenceLoading.value = true;
    activeFilePair.value = { sourceFilePath, targetFilePath };
    try {
        const res = await codeIntelligenceApi.getRelationshipEvidence(props.projectId, {
            commitSha: props.commitSha,
            sourceFilePath: normalizeRepoPath(sourceFilePath),
            targetFilePath: normalizeRepoPath(targetFilePath),
            page,
        });
        if (gen !== evidenceGen) return;
        fileEvidence.value = res.data;
        activeReference.value = res.data.references[0] ?? null;
    } catch {
        if (gen === evidenceGen) {
            fileEvidence.value = null;
            activeReference.value = null;
        }
    } finally {
        if (gen === evidenceGen) evidenceLoading.value = false;
    }
}

async function loadModulePairEvidence(sourceModuleKey: string, targetModuleKey: string, page = 1) {
    const gen = ++evidenceGen;
    evidenceLoading.value = true;
    fileEvidence.value = null;
    activeFilePair.value = null;
    try {
        const res = await codeIntelligenceApi.getModuleRelationshipEvidence(
            props.projectId,
            sourceModuleKey,
            targetModuleKey,
            { commitSha: props.commitSha, page },
        );
        if (gen !== evidenceGen) return;
        moduleEvidence.value = res.data;
    } catch {
        if (gen === evidenceGen) moduleEvidence.value = null;
    } finally {
        if (gen === evidenceGen) evidenceLoading.value = false;
    }
}

async function loadSideBySideBlobs(srcPath: string, tgtPath: string) {
    const normSrc = normalizeRepoPath(srcPath);
    const normTgt = normalizeRepoPath(tgtPath);
    const gen = ++blobGen;

    sourceBlob.value = { path: normSrc, content: null, loading: isTextSourcePath(normSrc), error: null };
    targetBlob.value = { path: normTgt, content: null, loading: isTextSourcePath(normTgt), error: null };

    const tasks: Promise<void>[] = [];
    if (normSrc && isTextSourcePath(normSrc)) {
        tasks.push(
            repositoryApi.blob(props.projectId, props.commitSha, normSrc)
                .then(res => {
                    if (gen !== blobGen) return;
                    sourceBlob.value = { path: normSrc, content: res.data.content, loading: false, error: null };
                })
                .catch(() => {
                    if (gen !== blobGen) return;
                    sourceBlob.value = { path: normSrc, content: null, loading: false, error: t('intelligence.codeViewer.errorLoad') };
                }),
        );
    }
    if (normTgt && isTextSourcePath(normTgt)) {
        tasks.push(
            repositoryApi.blob(props.projectId, props.commitSha, normTgt)
                .then(res => {
                    if (gen !== blobGen) return;
                    targetBlob.value = { path: normTgt, content: res.data.content, loading: false, error: null };
                })
                .catch(() => {
                    if (gen !== blobGen) return;
                    targetBlob.value = { path: normTgt, content: null, loading: false, error: t('intelligence.codeViewer.errorLoad') };
                }),
        );
    }
    await Promise.all(tasks);
}

watch(
    () => [props.relationship.edgeId, props.projectId, props.commitSha] as const,
    () => {
        sideBySideOpen.value = false;
        activeReference.value = null;
        moduleEvidence.value = null;
        fileEvidence.value = null;

        if (props.relationship.isModuleEdge && props.relationship.sourceModuleKey && props.relationship.targetModuleKey) {
            void loadModulePairEvidence(props.relationship.sourceModuleKey, props.relationship.targetModuleKey);
        } else if (props.relationship.sourceFilePath && props.relationship.targetFilePath) {
            void loadFilePairEvidence(props.relationship.sourceFilePath, props.relationship.targetFilePath);
        }
    },
    { immediate: true },
);

function inspectModuleFilePair(pair: ModuleFileRelationship) {
    void loadFilePairEvidence(pair.sourceFilePath, pair.targetFilePath);
}

function handleSelectReference(reference: CodeReference) {
    activeReference.value = reference;
    if (!sideBySideOpen.value) {
        void openSideBySide();
    }
}

function openSideBySide() {
    const src = activeFilePair.value?.sourceFilePath ?? props.relationship.sourceFilePath;
    const tgt = activeFilePair.value?.targetFilePath ?? props.relationship.targetFilePath;
    if (!src || !tgt) return;
    sideBySideOpen.value = true;
    if (!props.fullscreen) emit('toggle-fullscreen');
    void loadSideBySideBlobs(src, tgt);
}

function handleOpenSymbol(symbol: CodeSymbol) {
    emit('open-file', symbol.filePath);
}

const sourceHighlights = computed<LineHighlight[]>(() => {
    const refItem = activeReference.value;
    if (!refItem) return [];
    return [{
        line: refItem.range.startLine,
        range: refItem.range,
        role: roleForReferenceKind(refItem.referenceKind),
    }];
});

const targetDeclaration = computed<CodeSymbol | null>(() => {
    const refItem = activeReference.value;
    if (!refItem?.targetSymbolId || !fileEvidence.value) return null;
    return fileEvidence.value.targetSymbols.find(s => s.symbolId === refItem.targetSymbolId) ?? null;
});

const targetHighlights = computed<LineHighlight[]>(() => {
    const decl = targetDeclaration.value;
    if (!decl) return [];
    return [{
        line: decl.identifierRange.startLine,
        range: decl.identifierRange,
        role: 'declaration',
    }];
});

const targetIsMedia = computed(() =>
    Boolean(targetBlob.value.path && isPreviewableMediaPath(targetBlob.value.path)),
);

const canInspectSideBySide = computed(() =>
    Boolean((activeFilePair.value?.sourceFilePath || props.relationship.sourceFilePath)
        && (activeFilePair.value?.targetFilePath || props.relationship.targetFilePath)),
);

function relationDisplayLabel(rel: string, layer: 'file' | 'symbol'): string {
    if (layer === 'symbol') {
        const known = [
            'method_call', 'function_call', 'property_read', 'property_write', 'property_read_write',
            'class_reference', 'instantiation', 'signal_emit', 'signal_connect', 'signal_disconnect', 'callback_reference',
            'inheritance', 'override', 'scene_script_attachment', 'resource_load', 'constant_usage',
        ];
        if (known.includes(rel)) return t(`intelligence.codeIntelligence.referenceKinds.${rel}`);
    }
    return t(`intelligence.graph.relations.${normalizeRelationKind(rel)}`);
}
</script>

<template>
    <div class="flex min-h-0 flex-1 flex-col space-y-3.5" data-testid="relationship-inspector">
        <!-- Source & Target Summary Card -->
        <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
            <div class="flex flex-wrap items-center justify-between gap-2">
                <div class="flex flex-wrap items-center gap-1.5">
                    <GfBadge tone="brand">
                        {{ t('intelligence.graph.edgeRelationsCount', { count: relationship.totalCount }) }}
                    </GfBadge>
                    <GfBadge :tone="resolutionStatusTone(relationship.resolutionStatus)">
                        {{ t(`intelligence.codeIntelligence.resolution.${relationship.resolutionStatus === 'mixed' ? 'unknown' : relationship.resolutionStatus}`) }}
                    </GfBadge>
                    <GfBadge v-if="relationship.missing" tone="danger">{{ t('intelligence.graph.missingBadge') }}</GfBadge>
                    <GfBadge v-else-if="relationship.cycle" tone="warning">{{ t('intelligence.graph.inCycleBadge') }}</GfBadge>
                </div>

                <button
                    v-if="canInspectSideBySide"
                    type="button"
                    class="workspace-button min-h-7 px-2.5 text-[11px]"
                    :aria-pressed="sideBySideOpen"
                    data-testid="toggle-side-by-side-btn"
                    @click="sideBySideOpen ? (sideBySideOpen = false) : openSideBySide()"
                >
                    <i class="bi bi-layout-split text-xs" aria-hidden="true" />
                    <span>{{ t('intelligence.graph.sideBySideSource') }}</span>
                </button>
            </div>

            <div class="mt-2.5 space-y-1 font-mono text-[11px]">
                <button
                    type="button"
                    class="flex w-full items-center gap-1.5 rounded px-1.5 py-1 text-left transition hover:bg-[var(--gf-surface-secondary)]"
                    @click="relationship.isModuleEdge && relationship.sourceModuleKey
                        ? emit('focus-module', relationship.sourceModuleKey)
                        : relationship.sourceFilePath && emit('open-file', relationship.sourceFilePath)"
                >
                    <i class="bi text-[var(--gf-brand)]" :class="relationship.isModuleEdge ? 'bi-folder2' : 'bi-file-earmark-code'" aria-hidden="true" />
                    <span class="truncate text-[var(--gf-text)]">{{ relationship.sourceFilePath || relationship.sourceLabel }}</span>
                </button>
                <div class="flex items-center gap-1.5 px-1.5 text-[10px] text-[var(--gf-text-muted)]">
                    <i class="bi bi-arrow-down" aria-hidden="true" />
                    <span>{{ t('intelligence.codeIntelligence.evidence.dependsOn') }}</span>
                </div>
                <button
                    type="button"
                    class="flex w-full items-center gap-1.5 rounded px-1.5 py-1 text-left transition hover:bg-[var(--gf-surface-secondary)]"
                    @click="relationship.isModuleEdge && relationship.targetModuleKey
                        ? emit('focus-module', relationship.targetModuleKey)
                        : relationship.targetFilePath && emit('open-file', relationship.targetFilePath)"
                >
                    <i class="bi text-[var(--gf-text-secondary)]" :class="relationship.isModuleEdge ? 'bi-folder2' : 'bi-file-earmark-code'" aria-hidden="true" />
                    <span class="truncate text-[var(--gf-text)]">{{ relationship.targetFilePath || relationship.targetLabel }}</span>
                </button>
            </div>
        </div>

        <!-- Relationship Breakdown -->
        <div v-if="relationship.relations.length" class="space-y-1.5">
            <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('intelligence.graph.relationshipBreakdown') }}
            </h3>
            <div class="flex flex-wrap gap-1.5">
                <span
                    v-for="item in relationship.relations"
                    :key="`${item.layer}:${item.relation}`"
                    class="inline-flex items-center gap-1.5 rounded border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1 text-[11px] text-[var(--gf-text)]"
                >
                    <span>{{ relationDisplayLabel(item.relation, item.layer) }}</span>
                    <span class="rounded bg-[var(--gf-surface-secondary)] px-1 font-mono text-[10px] font-semibold text-[var(--gf-brand)]">{{ item.count }}</span>
                </span>
            </div>
        </div>

        <!-- Side-by-Side Source Inspection (expands smoothly with full-width mode) -->
        <div
            v-if="sideBySideOpen"
            class="grid min-h-[340px] flex-1 gap-3 overflow-hidden"
            :class="fullscreen ? 'lg:grid-cols-2' : 'grid-cols-1'"
            data-testid="side-by-side-source-panel"
        >
            <div class="flex min-h-[280px] min-w-0 flex-col overflow-hidden">
                <CodeEvidenceViewer
                    :file-path="sourceBlob.path"
                    :commit-sha="commitSha"
                    :content="sourceBlob.content"
                    :loading="sourceBlob.loading"
                    :error="sourceBlob.error"
                    :highlights="sourceHighlights"
                    :focus-line="activeReference?.range.startLine ?? null"
                    :caption="t('intelligence.graph.sourceSideCaption')"
                />
            </div>
            <div class="flex min-h-[280px] min-w-0 flex-col overflow-hidden">
                <div v-if="targetIsMedia" class="h-full overflow-auto rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-2.5">
                    <AssetPreview
                        :project-id="projectId"
                        :commit-sha="commitSha"
                        :path="targetBlob.path"
                        compact
                    />
                </div>
                <CodeEvidenceViewer
                    v-else
                    :file-path="targetBlob.path"
                    :commit-sha="commitSha"
                    :content="targetBlob.content"
                    :loading="targetBlob.loading"
                    :error="targetBlob.error"
                    :highlights="targetHighlights"
                    :focus-line="targetDeclaration?.identifierRange.startLine ?? null"
                    :caption="t('intelligence.graph.targetSideCaption')"
                />
            </div>
        </div>

        <!-- Module Edge Expansion: Individual Underlying File Relationships -->
        <div v-if="relationship.isModuleEdge && moduleEvidence && !activeFilePair" class="space-y-2">
            <div class="flex items-center justify-between gap-2">
                <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.moduleEdge.title') }} ({{ moduleEvidence.totalFilePairs }})
                </h3>
                <div v-if="moduleEvidence.totalFilePairs > moduleEvidence.pageSize" class="flex items-center gap-1 text-[11px]">
                    <button
                        type="button"
                        class="workspace-button min-h-6 px-1.5 text-[11px]"
                        :disabled="moduleEvidence.page <= 1"
                        @click="loadModulePairEvidence(relationship.sourceModuleKey!, relationship.targetModuleKey!, moduleEvidence.page - 1)"
                    >
                        ‹
                    </button>
                    <span class="font-mono">{{ moduleEvidence.page }}</span>
                    <button
                        type="button"
                        class="workspace-button min-h-6 px-1.5 text-[11px]"
                        :disabled="moduleEvidence.page * moduleEvidence.pageSize >= moduleEvidence.totalFilePairs"
                        @click="loadModulePairEvidence(relationship.sourceModuleKey!, relationship.targetModuleKey!, moduleEvidence.page + 1)"
                    >
                        ›
                    </button>
                </div>
            </div>

            <ul class="space-y-1.5">
                <li
                    v-for="(pair, idx) in moduleEvidence.fileRelationships"
                    :key="`${pair.sourceFilePath}-${pair.targetFilePath}-${idx}`"
                >
                    <button
                        type="button"
                        class="w-full rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2.5 py-2 text-left transition hover:border-[var(--gf-brand)]"
                        @click="inspectModuleFilePair(pair)"
                    >
                        <div class="flex items-center justify-between gap-2">
                            <span class="truncate font-mono text-[11px] font-medium text-[var(--gf-text)]">{{ pair.sourceFilePath }}</span>
                            <GfBadge tone="neutral">{{ pair.referenceCount }}</GfBadge>
                        </div>
                        <div class="mt-0.5 flex items-center gap-1.5 font-mono text-[10px] text-[var(--gf-text-muted)]">
                            <i class="bi bi-arrow-right" aria-hidden="true" />
                            <span class="truncate">{{ pair.targetFilePath }}</span>
                        </div>
                    </button>
                </li>
            </ul>
        </div>

        <!-- Exact File Relationship Evidence -->
        <div v-if="activeFilePair" class="space-y-2">
            <button
                v-if="relationship.isModuleEdge"
                type="button"
                class="inline-flex items-center gap-1 text-xs font-medium text-[var(--gf-brand)] hover:underline"
                @click="activeFilePair = null; fileEvidence = null; sideBySideOpen = false"
            >
                <i class="bi bi-arrow-left text-[10px]" aria-hidden="true" />
                <span>{{ t('intelligence.graph.backToModuleRelationships') }}</span>
            </button>

            <CodeRelationshipInspector
                :evidence="fileEvidence"
                :loading="evidenceLoading"
                :active-reference-id="activeReference?.referenceId ?? null"
                @select-reference="handleSelectReference"
                @page="p => loadFilePairEvidence(activeFilePair!.sourceFilePath, activeFilePair!.targetFilePath, p)"
                @open-symbol="handleOpenSymbol"
                @open-source="path => emit('open-file', path)"
            />
        </div>
    </div>
</template>
