import { i18n as messageCatalog } from '@/i18n';
export type TokenKind = 'plain' | 'keyword' | 'type' | 'string' | 'comment' | 'number' | 'section';

export interface CodeToken {
    kind: TokenKind;
    text: string;
}

const TEXT_EXTENSIONS = new Set([
    '.gd', '.cs', '.tscn', '.tres', '.gdshader', '.shader', '.godot',
    '.cfg', '.import', '.json', '.md', '.txt', '.yml', '.yaml', '.toml',
    '.xml', '.csproj', '.sln', '.gitignore', '.gitattributes', '.csv', '.ini',
]);

const BINARY_EXTENSIONS = new Set([
    '.png', '.jpg', '.jpeg', '.webp', '.bmp', '.tga', '.svg', '.ico', '.exr', '.hdr',
    '.wav', '.ogg', '.mp3', '.flac', '.glb', '.gltf', '.fbx', '.obj', '.dae', '.blend',
    '.ttf', '.otf', '.woff', '.woff2', '.scn', '.res', '.pck', '.zip', '.exe', '.dll', '.so', '.dylib',
]);

export function normalizeRepoPath(rawPath: string | null | undefined): string {
    if (!rawPath) return '';
    let path = rawPath.trim().replace(/\\/g, '/');
    if (path.toLowerCase().startsWith('res://')) {
        path = path.slice('res://'.length);
    }
    path = path.replace(/^\/+/, '');
    if (path.includes('..')) return '';
    return path;
}

export function isBinaryAssetPath(rawPath: string | null | undefined): boolean {
    const path = normalizeRepoPath(rawPath).toLowerCase();
    if (!path) return false;
    const dot = path.lastIndexOf('.');
    if (dot < 0) return false;
    return BINARY_EXTENSIONS.has(path.slice(dot));
}

export function isTextSourcePath(rawPath: string | null | undefined): boolean {
    const path = normalizeRepoPath(rawPath).toLowerCase();
    if (!path) return false;
    if (path === 'project.godot') return true;
    const dot = path.lastIndexOf('.');
    if (dot < 0) return false;
    const ext = path.slice(dot);
    if (BINARY_EXTENSIONS.has(ext)) return false;
    return TEXT_EXTENSIONS.has(ext);
}

export function detectLanguageLabel(rawPath: string | null | undefined): string {
    const path = normalizeRepoPath(rawPath).toLowerCase();
    if (path.endsWith('.gd')) return 'GDScript';
    if (path.endsWith('.cs')) return 'C#';
    if (path.endsWith('.tscn')) return messageCatalog.global.t('feedback.godotSceneTscn');
    if (path.endsWith('.tres')) return messageCatalog.global.t('feedback.godotResourceTres');
    if (path.endsWith('.gdshader') || path.endsWith('.shader')) return 'GDShader';
    if (path === 'project.godot' || path.endsWith('.godot') || path.endsWith('.cfg') || path.endsWith('.import')) return messageCatalog.global.t('feedback.godotConfig');
    if (path.endsWith('.json')) return 'JSON';
    if (path.endsWith('.md')) return 'Markdown';
    return 'Text';
}

const GD_KEYWORDS = new Set([
    'extends', 'class_name', 'func', 'var', 'const', 'signal', 'enum', 'static',
    'if', 'elif', 'else', 'for', 'while', 'match', 'break', 'continue', 'pass',
    'return', 'await', 'yield', 'and', 'or', 'not', 'in', 'is', 'as', 'true', 'false', 'null',
    'preload', 'load', 'self', 'super', '@export', '@onready', '@tool', '@rpc',
]);

const CS_KEYWORDS = new Set([
    'using', 'namespace', 'public', 'private', 'protected', 'internal', 'sealed', 'partial',
    'class', 'struct', 'record', 'interface', 'enum', 'void', 'async', 'await', 'override',
    'virtual', 'static', 'readonly', 'const', 'var', 'new', 'return', 'if', 'else', 'for',
    'foreach', 'while', 'switch', 'case', 'break', 'continue', 'try', 'catch', 'finally',
    'true', 'false', 'null', 'this', 'base',
]);

const SHADER_KEYWORDS = new Set([
    'shader_type', 'render_mode', 'uniform', 'varying', 'const', 'void', 'float', 'int',
    'bool', 'vec2', 'vec3', 'vec4', 'mat2', 'mat3', 'mat4', 'sampler2D', 'if', 'else',
    'for', 'return', 'discard', 'true', 'false',
]);

const GODOT_TYPES = new Set([
    'Node', 'Node2D', 'Node3D', 'Control', 'CharacterBody2D', 'CharacterBody3D', 'Area2D',
    'RigidBody2D', 'Sprite2D', 'TileMapLayer', 'Camera2D', 'CanvasLayer', 'Resource',
    'PackedScene', 'Vector2', 'Vector3', 'Color', 'String', 'Dictionary', 'Array', 'Signal',
    'float', 'int', 'bool', 'void', 'ExtResource', 'SubResource',
]);

export function tokenizeCodeLine(line: string, filePath: string): CodeToken[] {
    if (!line) return [{ kind: 'plain', text: '' }];
    const lower = filePath.toLowerCase();
    const isGd = lower.endsWith('.gd');
    const isCs = lower.endsWith('.cs');
    const isShader = lower.endsWith('.gdshader') || lower.endsWith('.shader');
    const isConfig = lower.endsWith('.tscn') || lower.endsWith('.tres') || lower.endsWith('.godot') || lower.endsWith('.cfg') || lower.endsWith('.import');
    const isJson = lower.endsWith('.json');

    const trimmed = line.trimStart();
    if ((isGd || isConfig) && trimmed.startsWith('#') || (isConfig && trimmed.startsWith(';'))) {
        return [{ kind: 'comment', text: line }];
    }
    if ((isCs || isShader) && trimmed.startsWith('//')) {
        return [{ kind: 'comment', text: line }];
    }
    if (isConfig && trimmed.startsWith('[') && trimmed.endsWith(']')) {
        return [{ kind: 'section', text: line }];
    }

    const keywords = isGd ? GD_KEYWORDS : isCs ? CS_KEYWORDS : isShader ? SHADER_KEYWORDS : null;
    const tokens: CodeToken[] = [];
    // Safe non-backtracking scan: strings, comments, annotations, identifiers, numbers, or single char
    const regex = /"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*'|#.*$|\/\/.*$|@[A-Za-z_]\w*|\b[A-Za-z_]\w*\b|\b\d+(?:\.\d+)?\b|[^"'#@/A-Za-z0-9_]+|./g;
    let match: RegExpExecArray | null;

    while ((match = regex.exec(line)) !== null) {
        const text = match[0];
        let kind: TokenKind = 'plain';
        if ((text.startsWith('"') && text.endsWith('"')) || (text.startsWith("'") && text.endsWith("'"))) {
            kind = isJson && line.slice(match.index + text.length).trimStart().startsWith(':') ? 'keyword' : 'string';
        } else if ((text.startsWith('#') && (isGd || isConfig)) || (text.startsWith('//') && (isCs || isShader))) {
            kind = 'comment';
        } else if (text.startsWith('@') && isGd) {
            kind = 'keyword';
        } else if (/^\d/.test(text)) {
            kind = 'number';
        } else if (keywords?.has(text)) {
            kind = 'keyword';
        } else if (GODOT_TYPES.has(text)) {
            kind = 'type';
        } else if (isJson && (text === 'true' || text === 'false' || text === 'null')) {
            kind = 'keyword';
        }
        const prev = tokens[tokens.length - 1];
        if (prev && prev.kind === kind) prev.text += text;
        else tokens.push({ kind, text });
    }

    return tokens.length ? tokens : [{ kind: 'plain', text: line }];
}
