import {
    CODE_REFERENCE_KINDS,
    CODE_RESOLUTION_STATUSES,
    FILE_RELATION_TYPES,
    GRAPH_NODE_SUBTYPES,
    type FilteredGraphFilterSpec,
} from '@/api/codeIntelligence.api';

export type GraphQuickPresetId =
    | 'scene_script'
    | 'scene_composition'
    | 'script_dependencies'
    | 'function_calls'
    | 'state_access'
    | 'signal_flow'
    | 'asset_usage'
    | 'module_dependencies'
    | 'circular_dependencies'
    | 'missing_resources'
    | 'change_impact';

export type GraphPresetGroup = 'structure' | 'code' | 'quality';

export interface UnifiedGraphFilterState {
    activePresetId: GraphQuickPresetId | null;
    commitSha: string | null;
    baseCommitSha: string | null;
    sourceNodeTypes: string[];
    targetNodeTypes: string[];
    fileExtensions: string[];
    fileRelations: string[];
    symbolReferenceKinds: string[];
    sourceModuleKeys: string[];
    targetModuleKeys: string[];
    scopeMode: 'all' | 'internal_only' | 'cross_module_only';
    focusNodeKey: string | null;
    direction: 'both' | 'outgoing' | 'incoming';
    depth: number;
    resolutionStatuses: string[];
    onlyMissing: boolean;
    onlyCycles: boolean;
    onlyWithFindings: boolean;
    findingSeverity: string | null;
    revisionChangeFilter: string | null;
    search: string;
    includeFileEdges: boolean;
    includeSymbolReferences: boolean;
    page: number;
    pageSize: number;
}

export interface GraphQuickPresetDefinition {
    id: GraphQuickPresetId;
    i18nKey: string;
    group: GraphPresetGroup;
    icon: string;
    patch: Partial<UnifiedGraphFilterState>;
}

export interface ActiveFilterChip {
    id: string;
    category:
        | 'preset'
        | 'sourceType'
        | 'targetType'
        | 'fileExtension'
        | 'fileRelation'
        | 'symbolRef'
        | 'sourceModule'
        | 'targetModule'
        | 'scope'
        | 'direction'
        | 'depth'
        | 'resolution'
        | 'flag'
        | 'search'
        | 'revisionDiff';
    value: string;
    labelKey?: string;
    rawValue?: string;
}

export const ALL_NODE_SUBTYPES = [...GRAPH_NODE_SUBTYPES];
export const ALL_FILE_RELATIONS = [...FILE_RELATION_TYPES];
export const ALL_SYMBOL_REFERENCE_KINDS = [...CODE_REFERENCE_KINDS];
export const ALL_RESOLUTION_STATUSES = [...CODE_RESOLUTION_STATUSES];

export const COMMON_GODOT_EXTENSIONS = [
    '.tscn',
    '.scn',
    '.gd',
    '.cs',
    '.tres',
    '.res',
    '.gdshader',
    '.png',
    '.webp',
    '.svg',
    '.jpg',
    '.ogg',
    '.wav',
    '.mp3',
    '.ttf',
    '.glb',
] as const;

export const QUICK_FILTER_PRESETS: readonly GraphQuickPresetDefinition[] = [
    {
        id: 'scene_script',
        i18nKey: 'sceneScript',
        group: 'structure',
        icon: 'bi-link-45deg',
        patch: {
            sourceNodeTypes: ['scene'],
            targetNodeTypes: ['gdscript', 'csharp'],
            fileRelations: ['attaches'],
            symbolReferenceKinds: ['scene_script_attachment'],
            includeFileEdges: true,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'scene_composition',
        i18nKey: 'sceneComposition',
        group: 'structure',
        icon: 'bi-layers',
        patch: {
            sourceNodeTypes: ['scene'],
            targetNodeTypes: ['scene'],
            fileRelations: ['instances'],
            symbolReferenceKinds: [],
            includeFileEdges: true,
            includeSymbolReferences: false,
        },
    },
    {
        id: 'script_dependencies',
        i18nKey: 'scriptDependencies',
        group: 'structure',
        icon: 'bi-file-earmark-code',
        patch: {
            sourceNodeTypes: ['gdscript', 'csharp'],
            targetNodeTypes: ['gdscript', 'csharp'],
            fileRelations: ['extends', 'preload', 'load', 'references'],
            symbolReferenceKinds: ['inheritance', 'class_reference', 'instantiation', 'method_call', 'function_call'],
            includeFileEdges: true,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'function_calls',
        i18nKey: 'functionCalls',
        group: 'code',
        icon: 'bi-terminal',
        patch: {
            sourceNodeTypes: ['gdscript', 'csharp'],
            targetNodeTypes: ['gdscript', 'csharp'],
            fileRelations: [],
            symbolReferenceKinds: ['method_call', 'function_call', 'callback_reference'],
            includeFileEdges: false,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'state_access',
        i18nKey: 'stateAccess',
        group: 'code',
        icon: 'bi-braces',
        patch: {
            sourceNodeTypes: ['gdscript', 'csharp'],
            targetNodeTypes: ['gdscript', 'csharp'],
            fileRelations: [],
            symbolReferenceKinds: ['property_read', 'property_write', 'property_read_write'],
            includeFileEdges: false,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'signal_flow',
        i18nKey: 'signalFlow',
        group: 'code',
        icon: 'bi-broadcast',
        patch: {
            sourceNodeTypes: ['scene', 'gdscript', 'csharp'],
            targetNodeTypes: ['scene', 'gdscript', 'csharp'],
            fileRelations: [],
            symbolReferenceKinds: ['signal_emit', 'signal_connect', 'signal_disconnect', 'callback_reference'],
            includeFileEdges: false,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'asset_usage',
        i18nKey: 'assetUsage',
        group: 'structure',
        icon: 'bi-images',
        patch: {
            sourceNodeTypes: ['scene', 'gdscript', 'csharp', 'resource'],
            targetNodeTypes: ['resource', 'texture', 'shader', 'audio', 'font', 'animation', 'asset'],
            fileRelations: ['uses', 'preload', 'load', 'references'],
            symbolReferenceKinds: ['resource_load'],
            includeFileEdges: true,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'module_dependencies',
        i18nKey: 'moduleDependencies',
        group: 'structure',
        icon: 'bi-diagram-3',
        patch: {
            scopeMode: 'cross_module_only',
            includeFileEdges: true,
            includeSymbolReferences: true,
        },
    },
    {
        id: 'circular_dependencies',
        i18nKey: 'circularDependencies',
        group: 'quality',
        icon: 'bi-arrow-repeat',
        patch: {
            onlyCycles: true,
            includeFileEdges: true,
            includeSymbolReferences: false,
        },
    },
    {
        id: 'missing_resources',
        i18nKey: 'missingResources',
        group: 'quality',
        icon: 'bi-exclamation-triangle',
        patch: {
            onlyMissing: true,
            includeFileEdges: true,
            includeSymbolReferences: false,
        },
    },
    {
        id: 'change_impact',
        i18nKey: 'changeImpact',
        group: 'quality',
        icon: 'bi-bullseye',
        patch: {
            direction: 'incoming',
            depth: 2,
            includeFileEdges: true,
            includeSymbolReferences: true,
        },
    },
];

export function createDefaultUnifiedGraphFilter(commitSha: string | null = null): UnifiedGraphFilterState {
    return {
        activePresetId: null,
        commitSha,
        baseCommitSha: null,
        sourceNodeTypes: [],
        targetNodeTypes: [],
        fileExtensions: [],
        fileRelations: [],
        symbolReferenceKinds: [],
        sourceModuleKeys: [],
        targetModuleKeys: [],
        scopeMode: 'all',
        focusNodeKey: null,
        direction: 'both',
        depth: 1,
        resolutionStatuses: [],
        onlyMissing: false,
        onlyCycles: false,
        onlyWithFindings: false,
        findingSeverity: null,
        revisionChangeFilter: null,
        search: '',
        includeFileEdges: true,
        includeSymbolReferences: false,
        page: 1,
        pageSize: 100,
    };
}

export function cloneUnifiedGraphFilter(state: UnifiedGraphFilterState): UnifiedGraphFilterState {
    return {
        ...state,
        sourceNodeTypes: [...state.sourceNodeTypes],
        targetNodeTypes: [...state.targetNodeTypes],
        fileExtensions: [...state.fileExtensions],
        fileRelations: [...state.fileRelations],
        symbolReferenceKinds: [...state.symbolReferenceKinds],
        sourceModuleKeys: [...state.sourceModuleKeys],
        targetModuleKeys: [...state.targetModuleKeys],
        resolutionStatuses: [...state.resolutionStatuses],
    };
}

/**
 * Applies a quick filter preset while preserving the active revision, focus node,
 * and module scoping so the developer stays in context.
 */
export function applyQuickFilterPreset(
    current: UnifiedGraphFilterState,
    presetId: GraphQuickPresetId,
): UnifiedGraphFilterState {
    const preset = QUICK_FILTER_PRESETS.find(p => p.id === presetId);
    if (!preset) return current;

    const reset = createDefaultUnifiedGraphFilter(current.commitSha);
    return {
        ...reset,
        baseCommitSha: current.baseCommitSha,
        focusNodeKey: current.focusNodeKey,
        sourceModuleKeys: [...current.sourceModuleKeys],
        targetModuleKeys: [...current.targetModuleKeys],
        pageSize: current.pageSize,
        ...preset.patch,
        activePresetId: presetId,
        page: 1,
    };
}

export function isAdvancedFilterActive(state: UnifiedGraphFilterState): boolean {
    return Boolean(
        state.activePresetId ||
        state.sourceNodeTypes.length > 0 ||
        state.targetNodeTypes.length > 0 ||
        state.fileExtensions.length > 0 ||
        state.fileRelations.length > 0 ||
        state.symbolReferenceKinds.length > 0 ||
        state.sourceModuleKeys.length > 0 ||
        state.targetModuleKeys.length > 0 ||
        state.scopeMode !== 'all' ||
        state.direction !== 'both' ||
        state.depth > 1 ||
        state.resolutionStatuses.length > 0 ||
        state.onlyMissing ||
        state.onlyCycles ||
        state.onlyWithFindings ||
        state.findingSeverity ||
        state.revisionChangeFilter ||
        state.includeSymbolReferences ||
        !state.includeFileEdges ||
        state.search.trim().length > 0 ||
        Boolean(state.focusNodeKey),
    );
}

export function buildActiveFilterChips(state: UnifiedGraphFilterState): ActiveFilterChip[] {
    const chips: ActiveFilterChip[] = [];

    for (const t of state.sourceNodeTypes) {
        chips.push({ id: `src:${t}`, category: 'sourceType', value: t });
    }
    for (const t of state.targetNodeTypes) {
        chips.push({ id: `tgt:${t}`, category: 'targetType', value: t });
    }
    for (const ext of state.fileExtensions) {
        chips.push({ id: `ext:${ext}`, category: 'fileExtension', value: ext, rawValue: ext });
    }
    for (const r of state.fileRelations) {
        chips.push({ id: `frel:${r}`, category: 'fileRelation', value: r });
    }
    for (const k of state.symbolReferenceKinds) {
        chips.push({ id: `sref:${k}`, category: 'symbolRef', value: k });
    }
    for (const m of state.sourceModuleKeys) {
        chips.push({ id: `smod:${m}`, category: 'sourceModule', value: m, rawValue: m });
    }
    for (const m of state.targetModuleKeys) {
        chips.push({ id: `tmod:${m}`, category: 'targetModule', value: m, rawValue: m });
    }
    if (state.scopeMode !== 'all') {
        chips.push({ id: `scope:${state.scopeMode}`, category: 'scope', value: state.scopeMode });
    }
    if (state.direction !== 'both') {
        chips.push({ id: `dir:${state.direction}`, category: 'direction', value: state.direction });
    }
    if (state.depth > 1) {
        chips.push({ id: `depth:${state.depth}`, category: 'depth', value: String(state.depth) });
    }
    for (const rs of state.resolutionStatuses) {
        chips.push({ id: `res:${rs}`, category: 'resolution', value: rs });
    }
    if (state.onlyMissing) chips.push({ id: 'flag:missing', category: 'flag', value: 'missing' });
    if (state.onlyCycles) chips.push({ id: 'flag:cycles', category: 'flag', value: 'cycles' });
    if (state.onlyWithFindings) chips.push({ id: 'flag:findings', category: 'flag', value: 'findings' });
    if (state.findingSeverity) chips.push({ id: `flag:sev:${state.findingSeverity}`, category: 'flag', value: `severity:${state.findingSeverity}` });
    if (state.revisionChangeFilter) chips.push({ id: `diff:${state.revisionChangeFilter}`, category: 'revisionDiff', value: state.revisionChangeFilter });
    if (state.search.trim()) chips.push({ id: 'search', category: 'search', value: state.search.trim(), rawValue: state.search.trim() });

    return chips;
}

export function removeFilterChip(
    state: UnifiedGraphFilterState,
    chip: ActiveFilterChip,
): UnifiedGraphFilterState {
    const next: UnifiedGraphFilterState = {
        ...cloneUnifiedGraphFilter(state),
        activePresetId: null,
        page: 1,
    };

    switch (chip.category) {
        case 'sourceType':
            next.sourceNodeTypes = next.sourceNodeTypes.filter(v => v !== chip.value);
            break;
        case 'targetType':
            next.targetNodeTypes = next.targetNodeTypes.filter(v => v !== chip.value);
            break;
        case 'fileExtension':
            next.fileExtensions = next.fileExtensions.filter(v => v !== chip.value);
            break;
        case 'fileRelation':
            next.fileRelations = next.fileRelations.filter(v => v !== chip.value);
            break;
        case 'symbolRef':
            next.symbolReferenceKinds = next.symbolReferenceKinds.filter(v => v !== chip.value);
            break;
        case 'sourceModule':
            next.sourceModuleKeys = next.sourceModuleKeys.filter(v => v !== chip.value);
            break;
        case 'targetModule':
            next.targetModuleKeys = next.targetModuleKeys.filter(v => v !== chip.value);
            break;
        case 'scope':
            next.scopeMode = 'all';
            break;
        case 'direction':
            next.direction = 'both';
            break;
        case 'depth':
            next.depth = 1;
            break;
        case 'resolution':
            next.resolutionStatuses = next.resolutionStatuses.filter(v => v !== chip.value);
            break;
        case 'flag':
            if (chip.value === 'missing') next.onlyMissing = false;
            else if (chip.value === 'cycles') next.onlyCycles = false;
            else if (chip.value === 'findings') next.onlyWithFindings = false;
            else if (chip.value.startsWith('severity:')) next.findingSeverity = null;
            break;
        case 'revisionDiff':
            next.revisionChangeFilter = null;
            break;
        case 'search':
            next.search = '';
            break;
    }

    return next;
}

export function toFilteredGraphRequest(state: UnifiedGraphFilterState): FilteredGraphFilterSpec {
    const severities: string[] = [];
    if (state.findingSeverity) {
        severities.push(state.findingSeverity);
    } else if (state.onlyWithFindings) {
        severities.push('critical', 'warning', 'info');
    }

    return {
        commitSha: state.commitSha || undefined,
        baseCommitSha: state.baseCommitSha || undefined,
        sourceNodeTypes: state.sourceNodeTypes.length > 0 ? state.sourceNodeTypes : undefined,
        targetNodeTypes: state.targetNodeTypes.length > 0 ? state.targetNodeTypes : undefined,
        fileExtensions: state.fileExtensions.length > 0 ? state.fileExtensions : undefined,
        fileRelationKinds: state.fileRelations.length > 0 ? state.fileRelations : undefined,
        symbolReferenceKinds: state.symbolReferenceKinds.length > 0 ? state.symbolReferenceKinds : undefined,
        sourceModuleKeys: state.sourceModuleKeys.length > 0 ? state.sourceModuleKeys : undefined,
        targetModuleKeys: state.targetModuleKeys.length > 0 ? state.targetModuleKeys : undefined,
        scopeMode: state.scopeMode,
        focusNodeKey: state.focusNodeKey || undefined,
        direction: state.direction,
        depth: state.depth,
        resolutionStatuses: state.resolutionStatuses.length > 0 ? state.resolutionStatuses : undefined,
        missingOnly: state.onlyMissing,
        cyclesOnly: state.onlyCycles,
        findingSeverities: severities.length > 0 ? severities : undefined,
        revisionChangeFilter: state.revisionChangeFilter || undefined,
        search: state.search.trim() || undefined,
        page: state.page,
        pageSize: state.pageSize,
    };
}
