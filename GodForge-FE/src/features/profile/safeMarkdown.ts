import MarkdownIt from 'markdown-it';
import DOMPurify from 'dompurify';
import { tokenizeCodeLine } from '@/utils/codeTokenizer';

function escapeHtml(raw: string): string {
    return raw
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;')
        .replace(/'/g, '&#39;');
}

export function isSafeHttpUrl(raw: string | null | undefined, httpsOnly = false): boolean {
    if (!raw || !raw.trim()) return false;
    try {
        const parsed = new URL(raw.trim());
        if (httpsOnly) return parsed.protocol === 'https:';
        return parsed.protocol === 'https:' || parsed.protocol === 'http:';
    } catch {
        return false;
    }
}

function highlightCodeBlock(code: string, lang: string): string {
    const cleanLang = (lang || '').trim().toLowerCase();
    const fakePath = cleanLang ? `snippet.${cleanLang}` : 'snippet.txt';
    const lines = code.replace(/\r\n/g, '\n').split('\n');
    if (lines.length > 1 && lines[lines.length - 1] === '') lines.pop();

    const rendered = lines.map((line) => {
        const tokens = tokenizeCodeLine(line, fakePath);
        return tokens
            .map((tok) => {
                const escaped = escapeHtml(tok.text);
                return tok.kind === 'plain' ? escaped : `<span class="gf-tok-${tok.kind}">${escaped}</span>`;
            })
            .join('');
    });

    const langLabel = cleanLang ? `<div class="gf-md-code-lang">${escapeHtml(cleanLang)}</div>` : '';
    return `<div class="gf-md-code-block">${langLabel}<pre><code>${rendered.join('\n')}</code></pre></div>`;
}

const md = new MarkdownIt({
    html: false,
    linkify: true,
    typographer: false,
    breaks: false,
});

md.renderer.rules.fence = (tokens, idx) => {
    const token = tokens[idx];
    if (!token) return '';
    const lang = (token.info || '').trim().split(/\s+/)[0] ?? '';
    return highlightCodeBlock(token.content, lang);
};

// Enforce strict URL policy in markdown-it link/image validators BEFORE DOMPurify runs
md.validateLink = (url: string) => isSafeHttpUrl(url, false);

// Add safe GFM task-list rendering (`- [ ]` / `- [x]`) via core rule
md.core.ruler.after('inline', 'gf_task_lists', (state) => {
    const tokens = state.tokens;
    for (let i = 2; i < tokens.length; i++) {
        const token = tokens[i];
        if (!token || token.type !== 'inline' || !token.children || token.children.length === 0) continue;
        const prev = tokens[i - 1];
        const prevPrev = tokens[i - 2];
        if (!prev || prev.type !== 'paragraph_open' || !prevPrev || prevPrev.type !== 'list_item_open') continue;

        const firstChild = token.children[0];
        if (!firstChild || firstChild.type !== 'text') continue;

        const match = firstChild.content.match(/^\[([ xX])\]\s+(.*)$/);
        if (!match) continue;

        const checked = match[1]?.toLowerCase() === 'x';
        firstChild.content = match[2] ?? '';

        const marker = new state.Token('html_inline', '', 0);
        marker.content = checked
            ? '<span class="gf-task-box gf-task-checked" role="img" aria-label="Completed">✓</span>'
            : '<span class="gf-task-box" role="img" aria-label="Incomplete"></span>';
        token.children.unshift(marker);
        prevPrev.attrJoin('class', 'gf-task-item');
    }
});

// Enforce rel="noopener noreferrer" + target="_blank" on all rendered links
const defaultLinkOpen = md.renderer.rules.link_open ?? ((tokens, idx, options, _env, self) => self.renderToken(tokens, idx, options));
md.renderer.rules.link_open = (tokens, idx, options, env, self) => {
    const token = tokens[idx];
    if (token) {
        token.attrSet('target', '_blank');
        token.attrSet('rel', 'noopener noreferrer');
    }
    return defaultLinkOpen(tokens, idx, options, env, self);
};

// Enforce HTTPS-only safe image policy (reject data:, javascript:, svg, http)
md.renderer.rules.image = (tokens, idx) => {
    const token = tokens[idx];
    if (!token) return '';
    const src = String(token.attrGet('src') ?? '');
    const alt = String(token.content || token.attrGet('alt') || '');
    if (!isSafeHttpUrl(src, true) || /\.svg(\?|#|$)/i.test(src)) {
        return `<span class="gf-md-blocked-img">${escapeHtml(alt || src)}</span>`;
    }
    return `<img src="${escapeHtml(src)}" alt="${escapeHtml(alt)}" loading="lazy" referrerpolicy="no-referrer" />`;
};

const ALLOWED_TAGS = [
    'h1', 'h2', 'h3', 'h4', 'h5', 'h6',
    'p', 'br', 'hr', 'blockquote', 'pre', 'code',
    'ul', 'ol', 'li', 'strong', 'b', 'em', 'i', 'del', 's',
    'a', 'img', 'table', 'thead', 'tbody', 'tr', 'th', 'td',
    'div', 'span',
];

const ALLOWED_ATTR = [
    'href', 'target', 'rel', 'src', 'alt', 'title',
    'loading', 'referrerpolicy', 'class', 'role', 'aria-label', 'align',
];

let purifyHookInstalled = false;

function ensurePurifyHook() {
    if (purifyHookInstalled || typeof window === 'undefined') return;
    purifyHookInstalled = true;
    DOMPurify.addHook('afterSanitizeAttributes', (node) => {
        if (node.tagName === 'A') {
            const href = node.getAttribute('href');
            if (!isSafeHttpUrl(href, false)) {
                node.removeAttribute('href');
            } else {
                node.setAttribute('target', '_blank');
                node.setAttribute('rel', 'noopener noreferrer');
            }
        }
        if (node.tagName === 'IMG') {
            const src = node.getAttribute('src');
            if (!isSafeHttpUrl(src, true) || /\.svg(\?|#|$)/i.test(src ?? '')) {
                node.remove();
            } else {
                node.setAttribute('loading', 'lazy');
                node.setAttribute('referrerpolicy', 'no-referrer');
            }
        }
    });
}

/**
 * Renders full GitHub Flavored Markdown (tables, H1-H6, nested lists, task lists,
 * blockquotes, strikethrough, code fences, inline code, safe links & HTTPS images)
 * using markdown-it and sanitizes output strictly via DOMPurify.
 */
export function renderSafeMarkdown(markdown?: string | null): string {
    if (!markdown || !markdown.trim()) return '';

    ensurePurifyHook();
    const rawHtml = md.render(markdown);
    return DOMPurify.sanitize(rawHtml, {
        ALLOWED_TAGS,
        ALLOWED_ATTR,
        ALLOW_DATA_ATTR: false,
        ALLOW_UNKNOWN_PROTOCOLS: false,
    });
}
