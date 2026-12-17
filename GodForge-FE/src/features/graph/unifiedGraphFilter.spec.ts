import { describe, expect, it } from 'vitest';
import {
    QUICK_FILTER_PRESETS,
    applyQuickFilterPreset,
    buildActiveFilterChips,
    createDefaultUnifiedGraphFilter,
    isAdvancedFilterActive,
    removeFilterChip,
    toFilteredGraphRequest,
} from './unifiedGraphFilter';

describe('unifiedGraphFilter', () => {
    it('exposes all 11 quick filter presets with distinct IDs', () => {
        expect(QUICK_FILTER_PRESETS).toHaveLength(11);
        const ids = new Set(QUICK_FILTER_PRESETS.map(p => p.id));
        expect(ids.size).toBe(11);
    });

    it('applies Scene & Script preset with independent source=scene, target=gdscript/csharp and attaches relation', () => {
        const base = {
            ...createDefaultUnifiedGraphFilter('abc12345'),
            focusNodeKey: 'res://scenes/main.tscn',
            sourceModuleKeys: ['scenes'],
        };

        const applied = applyQuickFilterPreset(base, 'scene_script');

        expect(applied.activePresetId).toBe('scene_script');
        expect(applied.commitSha).toBe('abc12345');
        expect(applied.focusNodeKey).toBe('res://scenes/main.tscn');
        expect(applied.sourceModuleKeys).toEqual(['scenes']);
        expect(applied.sourceNodeTypes).toEqual(['scene']);
        expect(applied.targetNodeTypes).toEqual(['gdscript', 'csharp']);
        expect(applied.fileRelations).toEqual(['attaches']);
        expect(applied.symbolReferenceKinds).toEqual(['scene_script_attachment']);
        expect(isAdvancedFilterActive(applied)).toBe(true);
    });

    it('builds and removes active filter chips accurately', () => {
        const state = applyQuickFilterPreset(createDefaultUnifiedGraphFilter('deadbeef'), 'function_calls');
        const chips = buildActiveFilterChips(state);

        expect(chips.some(c => c.category === 'sourceType' && c.value === 'gdscript')).toBe(true);
        expect(chips.some(c => c.category === 'symbolRef' && c.value === 'method_call')).toBe(true);

        const targetChip = chips.find(c => c.category === 'symbolRef' && c.value === 'method_call')!;
        const updated = removeFilterChip(state, targetChip);

        expect(updated.symbolReferenceKinds).not.toContain('method_call');
        expect(updated.activePresetId).toBeNull();
    });

    it('serializes clean FilteredGraphFilterSpec omitting empty arrays', () => {
        const empty = createDefaultUnifiedGraphFilter('11112222');
        expect(isAdvancedFilterActive(empty)).toBe(false);

        const req = toFilteredGraphRequest(empty);
        expect(req.commitSha).toBe('11112222');
        expect(req.sourceNodeTypes).toBeUndefined();
        expect(req.targetNodeTypes).toBeUndefined();
        expect(req.fileRelationKinds).toBeUndefined();
        expect(req.missingOnly).toBe(false);
        expect(req.cyclesOnly).toBe(false);
        expect(req.fileExtensions).toBeUndefined();
    });

    it('builds, removes, and serializes fileExtensions filters cleanly', () => {
        const withExt = {
            ...createDefaultUnifiedGraphFilter('11112222'),
            fileExtensions: ['.gd', '.tscn'],
        };
        expect(isAdvancedFilterActive(withExt)).toBe(true);
        const chips = buildActiveFilterChips(withExt);
        expect(chips.filter(c => c.category === 'fileExtension').map(c => c.value)).toEqual(['.gd', '.tscn']);

        const req = toFilteredGraphRequest(withExt);
        expect(req.fileExtensions).toEqual(['.gd', '.tscn']);

        const removed = removeFilterChip(withExt, chips.find(c => c.value === '.gd')!);
        expect(removed.fileExtensions).toEqual(['.tscn']);
    });
});
