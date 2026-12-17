import { describe, expect, it } from 'vitest';
import { localizeCategoryLabel, localizeDeterministicFinding, localizeOutputLocaleLabel } from './findings';

describe('deterministic findings localization', () => {
    it('localizes known Godot rules into Vietnamese while preserving paths, hashes, and rule codes', () => {
        const orphan = localizeDeterministicFinding({
            ruleCode: 'GODOT_ORPHAN_ASSET',
            category: 'asset',
            filePath: 'assets/textures/unused.png',
            message: "Asset 'assets/textures/unused.png' is not referenced by any parsed scene, resource, or script.",
            recommendation: 'Remove unused assets.',
        }, 'vi-VN');

        expect(orphan.ruleName).toBe('Tài nguyên chưa được tham chiếu');
        expect(orphan.categoryLabel).toBe('Tài nguyên');
        expect(orphan.message).toContain('assets/textures/unused.png');
        expect(orphan.message).toContain('không được tham chiếu');
        expect(orphan.recommendation).toContain('Asset Vault');

        const dup = localizeDeterministicFinding({
            ruleCode: 'GODOT_DUPLICATE_ASSET',
            category: 'asset',
            filePath: 'assets/a.png',
            message: 'Duplicate asset bytes detected across 2 paths (SHA-256 86309aab20b8): assets/a.png, assets/b.png.',
            recommendation: 'Deduplicate files.',
        }, 'vi-VN');

        expect(dup.message).toContain('86309aab20b8');
        expect(dup.message).toContain('assets/a.png, assets/b.png');
        expect(dup.message).toContain('trùng lặp');

        const modernOrphan = localizeDeterministicFinding({
            ruleCode: 'GODOT_ORPHAN_ASSET',
            category: 'asset',
            filePath: 'assets/textures/unused2.png',
            message: "Asset 'assets/textures/unused2.png' has no static references found in parsed scenes, resources, or scripts.",
        }, 'vi-VN');
        expect(modernOrphan.message).toContain('assets/textures/unused2.png');
        expect(modernOrphan.message).toContain('không được tham chiếu');
    });

    it('preserves English messages and falls back safely for unknown rule codes', () => {
        const en = localizeDeterministicFinding({
            ruleCode: 'GODOT_CIRCULAR_DEPENDENCY',
            category: 'dependency',
            message: 'Circular dependency cycle detected: a.tscn -> b.tscn -> a.tscn',
            recommendation: 'Break the cycle using signals.',
        }, 'en-US');

        expect(en.ruleName).toBe('Circular Dependency Detected');
        expect(en.categoryLabel).toBe('Dependency');
        expect(en.message).toContain('a.tscn -> b.tscn -> a.tscn');

        const unknown = localizeDeterministicFinding({
            ruleCode: 'GODOT_FUTURE_RULE',
            category: 'security',
            message: 'Opaque raw evidence res://scripts/x.gd:12',
            recommendation: 'Manual check.',
        }, 'vi-VN');

        expect(unknown.ruleName).toBe('GODOT_FUTURE_RULE');
        expect(unknown.message).toBe('Opaque raw evidence res://scripts/x.gd:12');
        expect(localizeCategoryLabel('security', 'vi-VN')).toBe('Bảo mật');
    });

    it('formats output locale badges cleanly including legacy unspecified locales', () => {
        expect(localizeOutputLocaleLabel('vi-VN', 'vi-VN')).toBe('Tiếng Việt (vi-VN)');
        expect(localizeOutputLocaleLabel('en-US', 'vi-VN')).toBe('Tiếng Anh (en-US)');
        expect(localizeOutputLocaleLabel(null, 'vi-VN')).toBe('Bản cũ (chưa gán ngôn ngữ)');
        expect(localizeOutputLocaleLabel(null, 'en-US')).toBe('Legacy (unspecified locale)');
    });
});
