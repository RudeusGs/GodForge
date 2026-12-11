<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { FilteredGraphResult } from '@/api/codeIntelligence.api';
import {
    ALL_FILE_RELATIONS,
    ALL_NODE_SUBTYPES,
    ALL_RESOLUTION_STATUSES,
    ALL_SYMBOL_REFERENCE_KINDS,
    COMMON_GODOT_EXTENSIONS,
    buildActiveFilterChips,
    cloneUnifiedGraphFilter,
    createDefaultUnifiedGraphFilter,
    type UnifiedGraphFilterState,
} from '@/features/graph/unifiedGraphFilter';
import GraphMultiSelect, { type MultiSelectOption } from './GraphMultiSelect.vue';

const props = defineProps<{
    modelValue: UnifiedGraphFilterState;
    result: FilteredGraphResult | null;
    loading: boolean;
    availableModules: string[];
    availableExtensions?: string[];
    availableRevisions: { commitSha: string; shortSha: string; branch: string | null }[];
    open: boolean;
}>();

const emit = defineEmits<{
    (e: 'update:modelValue', value: UnifiedGraphFilterState): void;
    (e: 'update:open', value: boolean): void;
    (e: 'apply'): void;
}>();

const { t } = useI18n();

const draft = ref<UnifiedGraphFilterState>(cloneUnifiedGraphFilter(props.modelValue));

watch(
    () => [props.open, props.modelValue] as const,
    ([isOpen]) => {
        if (isOpen) {
            draft.value = cloneUnifiedGraphFilter(props.modelValue);
        }
    },
    { deep: true },
);

const openSections = ref<Record<string, boolean>>({
    types: true,
    modules: true,
    relations: false,
    traversal: false,
    diagnostics: false,
});

function toggleSection(key: string) {
    openSections.value = { ...openSections.value, [key]: !openSections.value[key] };
}

const draftChipCount = computed(() => buildActiveFilterChips(draft.value).length);

const hasUnsavedChanges = computed(() =>
    JSON.stringify(draft.value) !== JSON.stringify(props.modelValue),
);

const typesCount = computed(() =>
    draft.value.sourceNodeTypes.length + draft.value.targetNodeTypes.length + draft.value.fileExtensions.length,
);
const modulesCount = computed(() =>
    draft.value.sourceModuleKeys.length + draft.value.targetModuleKeys.length + (draft.value.scopeMode !== 'all' ? 1 : 0),
);
const relationsCount = computed(() =>
    draft.value.fileRelations.length + draft.value.symbolReferenceKinds.length,
);
const traversalCount = computed(() =>
    (draft.value.direction !== 'both' ? 1 : 0)
    + (draft.value.depth > 1 ? 1 : 0)
    + draft.value.resolutionStatuses.length,
);
const diagnosticsCount = computed(() =>
    (draft.value.onlyMissing ? 1 : 0)
    + (draft.value.onlyCycles ? 1 : 0)
    + (draft.value.onlyWithFindings ? 1 : 0)
    + (draft.value.revisionChangeFilter ? 1 : 0),
);

const sourceTypeOptions = computed<MultiSelectOption[]>(() =>
    ALL_NODE_SUBTYPES.map(sub => ({
        value: sub,
        label: t(`intelligence.advancedFilter.nodeSubtypes.${sub}`),
        count: props.result?.sourceTypeFacets?.find(f => f.key === sub)?.count,
    })),
);

const targetTypeOptions = computed<MultiSelectOption[]>(() =>
    ALL_NODE_SUBTYPES.map(sub => ({
        value: sub,
        label: t(`intelligence.advancedFilter.nodeSubtypes.${sub}`),
        count: props.result?.targetTypeFacets?.find(f => f.key === sub)?.count,
    })),
);

const extensionOptions = computed<MultiSelectOption[]>(() => {
    const merged = new Set<string>(COMMON_GODOT_EXTENSIONS);
    for (const ext of props.availableExtensions ?? []) {
        if (ext.trim()) merged.add(ext.startsWith('.') ? ext.toLowerCase() : `.${ext.toLowerCase()}`);
    }
    return [...merged].sort().map(ext => ({ value: ext, label: ext }));
});

const moduleOptions = computed<MultiSelectOption[]>(() =>
    props.availableModules.map(mod => ({
        value: mod,
        label: mod,
        count: props.result?.moduleFacets?.find(f => f.key === mod)?.count,
    })),
);

const fileRelationOptions = computed<MultiSelectOption[]>(() =>
    ALL_FILE_RELATIONS.map(rel => ({
        value: rel,
        label: t(`intelligence.graph.relations.${rel}`),
    })),
);

const symbolRefOptions = computed<MultiSelectOption[]>(() =>
    ALL_SYMBOL_REFERENCE_KINDS.map(kind => ({
        value: kind,
        label: t(`intelligence.codeIntelligence.referenceKinds.${kind}`),
    })),
);

const resolutionOptions = computed<MultiSelectOption[]>(() =>
    ALL_RESOLUTION_STATUSES.map(rs => ({
        value: rs,
        label: t(`intelligence.codeIntelligence.resolution.${rs}`),
    })),
);

function updateDraft(patch: Partial<UnifiedGraphFilterState>) {
    draft.value = {
        ...draft.value,
        ...patch,
        activePresetId: null,
        page: 1,
    };
}

function handleSymbolRefsChange(next: string[]) {
    updateDraft({
        symbolReferenceKinds: next,
        includeSymbolReferences: next.length > 0 ? true : draft.value.includeSymbolReferences,
    });
}

function handleFileRelationsChange(next: string[]) {
    updateDraft({
        fileRelations: next,
        includeFileEdges: next.length > 0 ? true : draft.value.includeFileEdges,
    });
}

function applyDraft() {
    emit('update:modelValue', cloneUnifiedGraphFilter(draft.value));
    emit('apply');
    emit('update:open', false);
}

function resetDraft() {
    draft.value = cloneUnifiedGraphFilter(props.modelValue);
}

function clearAll() {
    const clean = createDefaultUnifiedGraphFilter(props.modelValue.commitSha);
    draft.value = clean;
    emit('update:modelValue', clean);
    emit('apply');
    emit('update:open', false);
}

function closeDrawer() {
    emit('update:open', false);
}

function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Escape' && props.open) {
        closeDrawer();
    }
}

onMounted(() => window.addEventListener('keydown', onKeyDown));
onUnmounted(() => window.removeEventListener('keydown', onKeyDown));
</script>

<template>
    <Teleport to="body">
        <div
            v-if="open"
            class="fixed inset-0 z-50 flex justify-end"
            data-testid="graph-advanced-filter"
        >
            <!-- Backdrop -->
            <button
                type="button"
                tabindex="-1"
                class="fixed inset-0 bg-black/25 backdrop-blur-[1px] transition-opacity"
                :aria-label="t('common.actions.close')"
                @click="closeDrawer"
            />

            <!-- Slide-over Filter Drawer -->
            <aside
                role="dialog"
                aria-modal="true"
                :aria-label="t('intelligence.advancedFilter.title')"
                class="relative z-10 flex h-full w-[400px] max-w-[94vw] flex-col border-l border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]"
                data-testid="advanced-filter-body"
            >
                <!-- Drawer Header -->
                <header class="flex shrink-0 items-center justify-between gap-2 border-b border-[var(--gf-border)] px-4 py-3">
                    <div class="flex items-center gap-2">
                        <i class="bi bi-funnel text-sm text-[var(--gf-brand)]" aria-hidden="true" />
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">
                            {{ t('intelligence.advancedFilter.title') }}
                        </h2>
                        <span
                            v-if="draftChipCount > 0"
                            class="rounded-full bg-[var(--gf-brand-soft)] px-1.5 py-0.5 font-mono text-[10px] font-semibold text-[var(--gf-brand)]"
                        >
                            {{ draftChipCount }}
                        </span>
                    </div>
                    <button
                        type="button"
                        class="gf-icon-btn"
                        :aria-label="t('common.actions.close')"
                        @click="closeDrawer"
                    >
                        <i class="bi bi-x-lg text-xs" aria-hidden="true" />
                    </button>
                </header>

                <!-- Independent Scrollable Accordion Body -->
                <div class="min-h-0 flex-1 divide-y divide-[var(--gf-border)] overflow-y-auto overscroll-contain">
                    <!-- Section 1: File Types & Extensions -->
                    <section>
                        <button
                            type="button"
                            class="flex w-full items-center justify-between px-4 py-2.5 text-left text-xs font-semibold text-[var(--gf-text)] hover:bg-[var(--gf-canvas)]"
                            :aria-expanded="openSections.types"
                            @click="toggleSection('types')"
                        >
                            <span class="flex items-center gap-2">
                                <i class="bi text-[10px] text-[var(--gf-text-muted)]" :class="openSections.types ? 'bi-chevron-down' : 'bi-chevron-right'" aria-hidden="true" />
                                <span>{{ t('intelligence.graph.filterGroupTypes') }}</span>
                            </span>
                            <span v-if="typesCount > 0" class="rounded bg-[var(--gf-brand-soft)] px-1.5 font-mono text-[10px] text-[var(--gf-brand)]">
                                {{ typesCount }}
                            </span>
                        </button>
                        <div v-show="openSections.types" class="space-y-3 px-4 pb-3.5 pt-1">
                            <GraphMultiSelect
                                :label="t('intelligence.advancedFilter.sourceTypes')"
                                :options="sourceTypeOptions"
                                :model-value="draft.sourceNodeTypes"
                                @update:model-value="updateDraft({ sourceNodeTypes: $event })"
                            />
                            <GraphMultiSelect
                                :label="t('intelligence.advancedFilter.targetTypes')"
                                :options="targetTypeOptions"
                                :model-value="draft.targetNodeTypes"
                                @update:model-value="updateDraft({ targetNodeTypes: $event })"
                            />
                            <GraphMultiSelect
                                :label="t('intelligence.graph.filterFileExtensions')"
                                :options="extensionOptions"
                                :model-value="draft.fileExtensions"
                                @update:model-value="updateDraft({ fileExtensions: $event })"
                            />
                        </div>
                    </section>

                    <!-- Section 2: Modules & Internal/External Scope -->
                    <section>
                        <button
                            type="button"
                            class="flex w-full items-center justify-between px-4 py-2.5 text-left text-xs font-semibold text-[var(--gf-text)] hover:bg-[var(--gf-canvas)]"
                            :aria-expanded="openSections.modules"
                            @click="toggleSection('modules')"
                        >
                            <span class="flex items-center gap-2">
                                <i class="bi text-[10px] text-[var(--gf-text-muted)]" :class="openSections.modules ? 'bi-chevron-down' : 'bi-chevron-right'" aria-hidden="true" />
                                <span>{{ t('intelligence.graph.filterGroupModules') }}</span>
                            </span>
                            <span v-if="modulesCount > 0" class="rounded bg-[var(--gf-brand-soft)] px-1.5 font-mono text-[10px] text-[var(--gf-brand)]">
                                {{ modulesCount }}
                            </span>
                        </button>
                        <div v-show="openSections.modules" class="space-y-3 px-4 pb-3.5 pt-1">
                            <div>
                                <label class="mb-1 block text-[11px] font-medium text-[var(--gf-text-secondary)]">
                                    {{ t('intelligence.advancedFilter.scope') }}
                                </label>
                                <select
                                    class="workspace-input mt-0 min-h-8 py-1 text-xs"
                                    :value="draft.scopeMode"
                                    @change="updateDraft({ scopeMode: ($event.target as HTMLSelectElement).value as UnifiedGraphFilterState['scopeMode'] })"
                                >
                                    <option value="all">{{ t('intelligence.advancedFilter.scopeModes.all') }}</option>
                                    <option value="internal_only">{{ t('intelligence.advancedFilter.scopeModes.internal_only') }}</option>
                                    <option value="cross_module_only">{{ t('intelligence.advancedFilter.scopeModes.cross_module_only') }}</option>
                                </select>
                            </div>
                            <GraphMultiSelect
                                v-if="moduleOptions.length > 0"
                                :label="t('intelligence.advancedFilter.sourceModule')"
                                :options="moduleOptions"
                                :model-value="draft.sourceModuleKeys"
                                @update:model-value="updateDraft({ sourceModuleKeys: $event })"
                            />
                            <GraphMultiSelect
                                v-if="moduleOptions.length > 0"
                                :label="t('intelligence.advancedFilter.targetModule')"
                                :options="moduleOptions"
                                :model-value="draft.targetModuleKeys"
                                @update:model-value="updateDraft({ targetModuleKeys: $event })"
                            />
                        </div>
                    </section>

                    <!-- Section 3: File Relations & Symbol References -->
                    <section>
                        <button
                            type="button"
                            class="flex w-full items-center justify-between px-4 py-2.5 text-left text-xs font-semibold text-[var(--gf-text)] hover:bg-[var(--gf-canvas)]"
                            :aria-expanded="openSections.relations"
                            @click="toggleSection('relations')"
                        >
                            <span class="flex items-center gap-2">
                                <i class="bi text-[10px] text-[var(--gf-text-muted)]" :class="openSections.relations ? 'bi-chevron-down' : 'bi-chevron-right'" aria-hidden="true" />
                                <span>{{ t('intelligence.graph.filterGroupRelations') }}</span>
                            </span>
                            <span v-if="relationsCount > 0" class="rounded bg-[var(--gf-brand-soft)] px-1.5 font-mono text-[10px] text-[var(--gf-brand)]">
                                {{ relationsCount }}
                            </span>
                        </button>
                        <div v-show="openSections.relations" class="space-y-3 px-4 pb-3.5 pt-1">
                            <div class="space-y-1.5">
                                <label class="inline-flex cursor-pointer items-center gap-1.5 text-[11px] font-medium text-[var(--gf-text-secondary)]">
                                    <input
                                        type="checkbox"
                                        :checked="draft.includeFileEdges"
                                        @change="updateDraft({ includeFileEdges: ($event.target as HTMLInputElement).checked })"
                                    />
                                    <span>{{ t('intelligence.advancedFilter.includeLayer') }}: {{ t('intelligence.advancedFilter.fileRelations') }}</span>
                                </label>
                                <GraphMultiSelect
                                    :label="t('intelligence.advancedFilter.fileRelations')"
                                    :options="fileRelationOptions"
                                    :model-value="draft.fileRelations"
                                    :searchable="false"
                                    @update:model-value="handleFileRelationsChange"
                                />
                            </div>
                            <div class="space-y-1.5 border-t border-[var(--gf-border)] pt-2.5">
                                <label class="inline-flex cursor-pointer items-center gap-1.5 text-[11px] font-medium text-[var(--gf-text-secondary)]">
                                    <input
                                        type="checkbox"
                                        :checked="draft.includeSymbolReferences"
                                        @change="updateDraft({ includeSymbolReferences: ($event.target as HTMLInputElement).checked })"
                                    />
                                    <span>{{ t('intelligence.advancedFilter.includeLayer') }}: {{ t('intelligence.advancedFilter.symbolReferences') }}</span>
                                </label>
                                <GraphMultiSelect
                                    :label="t('intelligence.advancedFilter.symbolReferences')"
                                    :options="symbolRefOptions"
                                    :model-value="draft.symbolReferenceKinds"
                                    @update:model-value="handleSymbolRefsChange"
                                />
                            </div>
                        </div>
                    </section>

                    <!-- Section 4: Traversal & Resolution -->
                    <section>
                        <button
                            type="button"
                            class="flex w-full items-center justify-between px-4 py-2.5 text-left text-xs font-semibold text-[var(--gf-text)] hover:bg-[var(--gf-canvas)]"
                            :aria-expanded="openSections.traversal"
                            @click="toggleSection('traversal')"
                        >
                            <span class="flex items-center gap-2">
                                <i class="bi text-[10px] text-[var(--gf-text-muted)]" :class="openSections.traversal ? 'bi-chevron-down' : 'bi-chevron-right'" aria-hidden="true" />
                                <span>{{ t('intelligence.graph.filterGroupTraversal') }}</span>
                            </span>
                            <span v-if="traversalCount > 0" class="rounded bg-[var(--gf-brand-soft)] px-1.5 font-mono text-[10px] text-[var(--gf-brand)]">
                                {{ traversalCount }}
                            </span>
                        </button>
                        <div v-show="openSections.traversal" class="space-y-3 px-4 pb-3.5 pt-1">
                            <div class="grid grid-cols-2 gap-2.5">
                                <label class="block">
                                    <span class="mb-1 block text-[11px] font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.advancedFilter.direction') }}</span>
                                    <select
                                        class="workspace-input mt-0 min-h-8 py-1 text-xs"
                                        :value="draft.direction"
                                        @change="updateDraft({ direction: ($event.target as HTMLSelectElement).value as UnifiedGraphFilterState['direction'] })"
                                    >
                                        <option value="both">{{ t('intelligence.advancedFilter.directions.both') }}</option>
                                        <option value="outgoing">{{ t('intelligence.advancedFilter.directions.outgoing') }}</option>
                                        <option value="incoming">{{ t('intelligence.advancedFilter.directions.incoming') }}</option>
                                    </select>
                                </label>
                                <label class="block">
                                    <span class="mb-1 block text-[11px] font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.graph.depthLabel') }}</span>
                                    <select
                                        class="workspace-input mt-0 min-h-8 py-1 font-mono text-xs"
                                        :value="draft.depth"
                                        @change="updateDraft({ depth: Number(($event.target as HTMLSelectElement).value) })"
                                    >
                                        <option v-for="d in [1, 2, 3, 4, 5, 6]" :key="d" :value="d">{{ d }}</option>
                                    </select>
                                </label>
                            </div>
                            <GraphMultiSelect
                                :label="t('intelligence.advancedFilter.resolution')"
                                :options="resolutionOptions"
                                :model-value="draft.resolutionStatuses"
                                :searchable="false"
                                @update:model-value="updateDraft({ resolutionStatuses: $event })"
                            />
                        </div>
                    </section>

                    <!-- Section 5: Diagnostics & Revision Diff -->
                    <section>
                        <button
                            type="button"
                            class="flex w-full items-center justify-between px-4 py-2.5 text-left text-xs font-semibold text-[var(--gf-text)] hover:bg-[var(--gf-canvas)]"
                            :aria-expanded="openSections.diagnostics"
                            @click="toggleSection('diagnostics')"
                        >
                            <span class="flex items-center gap-2">
                                <i class="bi text-[10px] text-[var(--gf-text-muted)]" :class="openSections.diagnostics ? 'bi-chevron-down' : 'bi-chevron-right'" aria-hidden="true" />
                                <span>{{ t('intelligence.graph.filterGroupDiagnostics') }}</span>
                            </span>
                            <span v-if="diagnosticsCount > 0" class="rounded bg-[var(--gf-brand-soft)] px-1.5 font-mono text-[10px] text-[var(--gf-brand)]">
                                {{ diagnosticsCount }}
                            </span>
                        </button>
                        <div v-show="openSections.diagnostics" class="space-y-3 px-4 pb-3.5 pt-1">
                            <div class="space-y-2 text-xs text-[var(--gf-text)]">
                                <label class="flex cursor-pointer items-center gap-2">
                                    <input
                                        type="checkbox"
                                        :checked="draft.onlyMissing"
                                        @change="updateDraft({ onlyMissing: ($event.target as HTMLInputElement).checked })"
                                    />
                                    <span>{{ t('intelligence.graph.filterMissingOnly') }}</span>
                                </label>
                                <label class="flex cursor-pointer items-center gap-2">
                                    <input
                                        type="checkbox"
                                        :checked="draft.onlyCycles"
                                        @change="updateDraft({ onlyCycles: ($event.target as HTMLInputElement).checked })"
                                    />
                                    <span>{{ t('intelligence.graph.filterCyclesOnly') }}</span>
                                </label>
                                <label class="flex cursor-pointer items-center gap-2">
                                    <input
                                        type="checkbox"
                                        :checked="draft.onlyWithFindings"
                                        @change="updateDraft({ onlyWithFindings: ($event.target as HTMLInputElement).checked })"
                                    />
                                    <span>{{ t('intelligence.advancedFilter.onlyWithFindings') }}</span>
                                </label>
                            </div>

                            <div v-if="availableRevisions.length >= 2" class="grid grid-cols-2 gap-2 border-t border-[var(--gf-border)] pt-2.5">
                                <label class="block">
                                    <span class="mb-1 block text-[11px] font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.advancedFilter.compareBase') }}</span>
                                    <select
                                        class="workspace-input mt-0 min-h-8 py-1 font-mono text-xs"
                                        :value="draft.baseCommitSha ?? ''"
                                        @change="updateDraft({ baseCommitSha: ($event.target as HTMLSelectElement).value || null })"
                                    >
                                        <option value="">—</option>
                                        <option v-for="rev in availableRevisions" :key="rev.commitSha" :value="rev.commitSha">
                                            {{ rev.shortSha }}{{ rev.branch ? ` (${rev.branch})` : '' }}
                                        </option>
                                    </select>
                                </label>
                                <label class="block">
                                    <span class="mb-1 block text-[11px] font-medium text-[var(--gf-text-secondary)]">{{ t('intelligence.advancedFilter.revisionDiff') }}</span>
                                    <select
                                        class="workspace-input mt-0 min-h-8 py-1 text-xs"
                                        :disabled="!draft.baseCommitSha"
                                        :value="draft.revisionChangeFilter ?? ''"
                                        @change="updateDraft({ revisionChangeFilter: ($event.target as HTMLSelectElement).value || null })"
                                    >
                                        <option value="">{{ t('intelligence.advancedFilter.diffModes.all') }}</option>
                                        <option value="changed_files">{{ t('intelligence.advancedFilter.diffModes.changed_files') }}</option>
                                        <option value="added_edges">{{ t('intelligence.advancedFilter.diffModes.added_edges') }}</option>
                                        <option value="removed_edges">{{ t('intelligence.advancedFilter.diffModes.removed_edges') }}</option>
                                    </select>
                                </label>
                            </div>
                        </div>
                    </section>
                </div>

                <!-- Sticky Footer: Clear, Reset, Apply -->
                <footer class="flex shrink-0 items-center justify-between gap-2 border-t border-[var(--gf-border)] bg-[var(--gf-canvas)] px-4 py-2.5">
                    <button
                        type="button"
                        class="text-xs font-medium text-[var(--gf-text-secondary)] hover:text-[var(--gf-danger)] hover:underline"
                        data-testid="filter-drawer-clear"
                        @click="clearAll"
                    >
                        {{ t('intelligence.graph.filterClearAction') }}
                    </button>
                    <div class="flex items-center gap-2">
                        <button
                            type="button"
                            class="workspace-button min-h-8 px-3 text-xs"
                            :disabled="!hasUnsavedChanges"
                            data-testid="filter-drawer-reset"
                            @click="resetDraft"
                        >
                            {{ t('intelligence.graph.filterResetAction') }}
                        </button>
                        <button
                            type="button"
                            class="gf-btn-primary min-h-8 px-3.5 text-xs"
                            :disabled="loading"
                            data-testid="filter-drawer-apply"
                            @click="applyDraft"
                        >
                            {{ t('intelligence.graph.filterApplyAction') }}
                        </button>
                    </div>
                </footer>
            </aside>
        </div>
    </Teleport>
</template>
