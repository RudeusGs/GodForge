import { computed, ref, type Ref } from 'vue';
import {
    codeIntelligenceApi,
    type ArchitectureOverview,
    type CallHierarchy,
    type CodeModule,
    type CodeReference,
    type CodeSymbol,
    type ModuleRelationshipEvidence,
    type RelationshipEvidence,
    type SignalRelationship,
    type SymbolDefinition,
    type SymbolReferences,
    type VariableUsage,
} from '@/api/codeIntelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { normalizeRepoPath } from '@/utils/codeTokenizer';

/**
 * The data layer of the Code Intelligence Studio.
 *
 * <para>
 * Every request is bound to the selected immutable revision, so a graph,
 * its symbols and the source shown next to them always describe the same
 * commit. A stale response can never overwrite a newer one: every request
 * class carries its own cancellation generation.
 * </para>
 */

/** A revision-bound source file loaded from the repository blob endpoint. */
export interface RevisionSource {
    path: string;
    commitSha: string;
    content: string;
    sizeBytes: number;
}

/** The maximum number of source files kept in memory at once. */
const MAX_SOURCE_CACHE = 12;

/** The maximum number of symbol search results requested per page. */
const SYMBOL_PAGE_SIZE = 50;

export function useCodeIntelligence(
    projectId: Ref<string>,
    selectedCommit: Ref<string>,
) {
    const architecture = ref<ArchitectureOverview | null>(null);
    const architectureLoading = ref(false);
    const architectureError = ref<string | null>(null);

    const symbolResults = ref<CodeSymbol[]>([]);
    const symbolTotal = ref(0);
    const symbolLoading = ref(false);
    const symbolQuery = ref('');
    const symbolKind = ref('');
    const symbolModuleKey = ref('');
    const symbolPage = ref(1);

    const definition = ref<SymbolDefinition | null>(null);
    const references = ref<SymbolReferences | null>(null);
    const evidence = ref<RelationshipEvidence | null>(null);
    const moduleEvidence = ref<ModuleRelationshipEvidence | null>(null);
    const callHierarchy = ref<CallHierarchy | null>(null);
    const variableUsage = ref<VariableUsage | null>(null);
    const signals = ref<SignalRelationship[]>([]);
    const signalPage = ref(1);
    const signalTotal = ref(0);
    const signalPageSize = ref(10);
    const signalLoading = ref(false);
    const signalError = ref(false);

    const sourceCache = new Map<string, RevisionSource>();
    const sourceLoading = ref(false);
    const sourceError = ref<string | null>(null);

    let architectureGen = 0;
    let symbolGen = 0;
    const detailGen = { definition: 0, references: 0, evidence: 0, moduleEvidence: 0, callHierarchy: 0, variableUsage: 0, signals: 0 };
    let sourceGen = 0;

    function clearDetails() {
        detailGen.definition++; detailGen.references++; detailGen.evidence++;
        detailGen.moduleEvidence++; detailGen.callHierarchy++; detailGen.variableUsage++;
        definition.value = null; references.value = null; evidence.value = null;
        moduleEvidence.value = null; callHierarchy.value = null; variableUsage.value = null;
    }

    function clearAll() {
        architectureGen++;
        symbolGen++;
        clearDetails();
        detailGen.signals++;
        sourceGen++;
        architecture.value = null;
        architectureError.value = null;
        symbolResults.value = [];
        symbolTotal.value = 0;
        definition.value = null;
        references.value = null;
        evidence.value = null;
        moduleEvidence.value = null;
        callHierarchy.value = null;
        variableUsage.value = null;
        signals.value = [];
        signalPage.value = 1; signalTotal.value = 0; signalLoading.value = false; signalError.value = false;
        sourceCache.clear();
        sourceError.value = null;
        sourceLoading.value = false;
    }

    /** Loads the architecture overview of the selected revision. */
    async function loadArchitecture(): Promise<ArchitectureOverview | null> {
        if (!projectId.value || !selectedCommit.value) {
            architecture.value = null;
            return null;
        }
        const gen = ++architectureGen;
        architectureLoading.value = true;
        architectureError.value = null;
        try {
            const res = await codeIntelligenceApi.getArchitecture(projectId.value, selectedCommit.value);
            if (gen !== architectureGen) return architecture.value;
            architecture.value = res.data ?? null;
            return architecture.value;
        } catch {
            if (gen === architectureGen) {
                architecture.value = null;
                architectureError.value = 'unavailable';
            }
            return null;
        } finally {
            if (gen === architectureGen) architectureLoading.value = false;
        }
    }

    /** Searches the symbol table of the selected revision. */
    async function searchSymbols(page = 1): Promise<void> {
        if (!projectId.value || !selectedCommit.value) {
            symbolResults.value = [];
            symbolTotal.value = 0;
            return;
        }
        const gen = ++symbolGen;
        symbolLoading.value = true;
        try {
            const res = await codeIntelligenceApi.searchSymbols(projectId.value, {
                commitSha: selectedCommit.value,
                q: symbolQuery.value.trim() || undefined,
                kind: symbolKind.value || undefined,
                moduleKey: symbolModuleKey.value || undefined,
                page,
                pageSize: SYMBOL_PAGE_SIZE,
            });
            if (gen !== symbolGen) return;
            symbolResults.value = res.data ?? [];
            symbolTotal.value = res.meta?.totalCount ?? symbolResults.value.length;
            symbolPage.value = page;
        } catch {
            if (gen === symbolGen) {
                symbolResults.value = [];
                symbolTotal.value = 0;
            }
        } finally {
            if (gen === symbolGen) symbolLoading.value = false;
        }
    }

    /** Resolves the declaration of a symbol ("go to definition"). */
    async function loadDefinition(symbolId: string): Promise<SymbolDefinition | null> {
        if (!projectId.value || !selectedCommit.value) return null;
        const gen = ++detailGen.definition;
        try {
            const res = await codeIntelligenceApi.getDefinition(projectId.value, {
                commitSha: selectedCommit.value,
                symbolId,
            });
            if (gen !== detailGen.definition) return null;
            definition.value = res.data ?? null;
            return definition.value;
        } catch {
            if (gen === detailGen.definition) definition.value = null;
            return null;
        }
    }

    /** Finds all indexed references to a symbol. */
    async function loadReferences(symbolId: string, kind?: string, page = 1): Promise<SymbolReferences | null> {
        if (!projectId.value || !selectedCommit.value) return null;
        const gen = ++detailGen.references;
        try {
            const res = await codeIntelligenceApi.getReferences(projectId.value, symbolId, {
                commitSha: selectedCommit.value,
                kind: kind || undefined,
                page,
                pageSize: 200,
            });
            if (gen !== detailGen.references) return null;
            references.value = res.data ?? null;
            return references.value;
        } catch {
            if (gen === detailGen.references) references.value = null;
            return null;
        }
    }

    /** Loads the evidence of the relationship between two files. */
    async function loadEvidence(sourceFilePath: string, targetFilePath: string, kind?: string, resolvedOnly = false, page = 1): Promise<RelationshipEvidence | null> {
        if (!projectId.value || !selectedCommit.value) return null;
        const gen = ++detailGen.evidence;
        try {
            const res = await codeIntelligenceApi.getRelationshipEvidence(projectId.value, {
                commitSha: selectedCommit.value,
                sourceFilePath,
                targetFilePath, kind, resolvedOnly, page,
            });
            if (gen !== detailGen.evidence) return null;
            evidence.value = res.data ?? null;
            return evidence.value;
        } catch {
            if (gen === detailGen.evidence) evidence.value = null;
            return null;
        }
    }

    /**
     * Loads the underlying file relationships of an aggregated module edge.
     *
     * The module edge is a projection of real file relationships; this
     * endpoint makes the projection reversible so the studio can drill down
     * from a module relationship to the file relationships it summarizes.
     */
    async function loadModuleEvidence(
        sourceModuleKey: string,
        targetModuleKey: string,
        page = 1,
    ): Promise<ModuleRelationshipEvidence | null> {
        if (!projectId.value || !selectedCommit.value) return null;
        const gen = ++detailGen.moduleEvidence;
        try {
            const res = await codeIntelligenceApi.getModuleRelationshipEvidence(
                projectId.value,
                sourceModuleKey,
                targetModuleKey,
                { commitSha: selectedCommit.value, page },
            );
            if (gen !== detailGen.moduleEvidence) return null;
            moduleEvidence.value = res.data ?? null;
            return moduleEvidence.value;
        } catch {
            if (gen === detailGen.moduleEvidence) moduleEvidence.value = null;
            return null;
        }
    }

    /** Loads the bounded call hierarchy of a function. */
    async function loadCallHierarchy(symbolId: string, depth = 1): Promise<CallHierarchy | null> {
        if (!projectId.value || !selectedCommit.value) return null;
        const gen = ++detailGen.callHierarchy;
        try {
            const res = await codeIntelligenceApi.getCallHierarchy(projectId.value, symbolId, {
                commitSha: selectedCommit.value,
                depth,
            });
            if (gen !== detailGen.callHierarchy) return null;
            callHierarchy.value = res.data ?? null;
            return callHierarchy.value;
        } catch {
            if (gen === detailGen.callHierarchy) callHierarchy.value = null;
            return null;
        }
    }

    /** Loads the usages of a variable or property. */
    async function loadVariableUsage(symbolId: string, page = 1): Promise<VariableUsage | null> {
        if (!projectId.value || !selectedCommit.value) return null;
        const gen = ++detailGen.variableUsage;
        try {
            const res = await codeIntelligenceApi.getVariableUsage(projectId.value, symbolId, {
                commitSha: selectedCommit.value, page,
            });
            if (gen !== detailGen.variableUsage) return null;
            variableUsage.value = res.data ?? null;
            return variableUsage.value;
        } catch {
            if (gen === detailGen.variableUsage) variableUsage.value = null;
            return null;
        }
    }

    /** Loads the signal relationships of the revision. */
    async function loadSignals(signalName?: string, page = 1): Promise<SignalRelationship[]> {
        if (!projectId.value || !selectedCommit.value) {
            signals.value = [];
            return [];
        }
        const gen = ++detailGen.signals;
        signalLoading.value = true; signalError.value = false;
        try {
            const res = await codeIntelligenceApi.getSignals(projectId.value, {
                commitSha: selectedCommit.value,
                signalName: signalName || undefined, page,
            });
            if (gen !== detailGen.signals) return [];
            signals.value = res.data ?? [];
            signalPage.value = res.meta?.page ?? page;
            signalTotal.value = res.meta?.totalCount ?? signals.value.length;
            signalPageSize.value = res.meta?.pageSize ?? 10;
            return signals.value;
        } catch {
            if (gen === detailGen.signals) { signals.value = []; signalError.value = true; }
            return [];
        } finally {
            if (gen === detailGen.signals) signalLoading.value = false;
        }
    }

    /**
     * Loads a revision-bound source file.
     *
     * The blob is fetched from the same commit the analysis was performed
     * against, so the source shown next to a symbol is always the source the
     * symbol was extracted from.
     */
    async function loadSource(rawPath: string): Promise<RevisionSource | null> {
        const path = normalizeRepoPath(rawPath);
        if (!projectId.value || !selectedCommit.value || !path) return null;

        const commitSha = selectedCommit.value;
        const cacheKey = `${projectId.value}:${commitSha}:${path}`;
        const cached = sourceCache.get(cacheKey);
        if (cached) return cached;

        const gen = sourceGen;
        const requestedProject = projectId.value;
        sourceLoading.value = true;
        sourceError.value = null;
        try {
            const res = await repositoryApi.blob(projectId.value, commitSha, path);
            if (gen !== sourceGen || requestedProject !== projectId.value || commitSha !== selectedCommit.value) return null;
            if (!res.data || res.data.commitSha.toLowerCase() !== commitSha.toLowerCase() || normalizeRepoPath(res.data.path) !== path) return null;
            const entry: RevisionSource = {
                path: normalizeRepoPath(res.data?.path ?? path) || path,
                commitSha: res.data?.commitSha || commitSha,
                content: res.data?.content ?? '',
                sizeBytes: res.data?.size ?? 0,
            };
            while (sourceCache.size >= MAX_SOURCE_CACHE) {
                const oldest = sourceCache.keys().next().value;
                if (!oldest) break;
                sourceCache.delete(oldest);
            }
            sourceCache.set(cacheKey, entry);
            return entry;
        } catch {
            if (gen === sourceGen) sourceError.value = 'unavailable';
            return null;
        } finally {
            if (gen === sourceGen) sourceLoading.value = false;
        }
    }

    /** The modules of the architecture overview, sorted by key. */
    const modules = computed<CodeModule[]>(() => architecture.value?.modules ?? []);

    /** The aggregated module relationships of the architecture overview. */
    const moduleEdges = computed(() => architecture.value?.edges ?? []);

    return {
        architecture,
        architectureLoading,
        architectureError,
        symbolResults,
        symbolTotal,
        symbolLoading,
        symbolQuery,
        symbolKind,
        symbolModuleKey,
        symbolPage,
        definition,
        references,
        evidence,
        moduleEvidence,
        callHierarchy,
        variableUsage,
        signals, signalPage, signalTotal, signalPageSize, signalLoading, signalError,
        sourceCache,
        sourceLoading,
        sourceError,
        modules,
        moduleEdges,
        clearAll,
        clearDetails,
        loadArchitecture,
        searchSymbols,
        loadDefinition,
        loadReferences,
        loadEvidence,
        loadModuleEvidence,
        loadCallHierarchy,
        loadVariableUsage,
        loadSignals,
        loadSource,
    };
}

/** Groups a reference collection by its source file, deterministically. */
export function groupReferencesByFile(references: readonly CodeReference[]): Map<string, CodeReference[]> {
    const result = new Map<string, CodeReference[]>();
    for (const reference of references) {
        const bucket = result.get(reference.sourceFilePath);
        if (bucket) bucket.push(reference);
        else result.set(reference.sourceFilePath, [reference]);
    }
    for (const bucket of result.values()) {
        bucket.sort((a, b) =>
            a.range.startLine - b.range.startLine ||
            a.range.startColumn - b.range.startColumn ||
            a.referenceKind.localeCompare(b.referenceKind));
    }
    return result;
}
