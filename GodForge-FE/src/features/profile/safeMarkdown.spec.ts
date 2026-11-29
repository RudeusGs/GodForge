import { describe, expect, it } from 'vitest';
import { renderSafeMarkdown } from './safeMarkdown';

describe('renderSafeMarkdown (GFM + DOMPurify)', () => {
    it('renders full GitHub Flavored Markdown including technology tables, task lists, headings, code fences, and emoji', () => {
        const readme = `# Hi there, I'm RudeusGs 👋

## 🛠️ Technologies & tools

| Area | Technologies |
| --- | --- |
| Languages | C#, Java, Python, TypeScript, GDScript |
| Backend | ASP.NET Core, Entity Framework Core |
| Databases | PostgreSQL, SQL Server |

- [x] Complete profile audit
- [ ] Add more Godot plugins

~~Deprecated~~ and \`inline_code\`

\`\`\`gdscript
extends Node
func _ready():
    print("GodForge")
\`\`\`

---

*Stay curious.*`;

        const html = renderSafeMarkdown(readme);
        expect(html).toContain('<h1>');
        expect(html).toContain('RudeusGs 👋');
        expect(html).toContain('<table>');
        expect(html).toContain('<thead>');
        expect(html).toContain('<th>Area</th>');
        expect(html).toContain('<td>C#, Java, Python, TypeScript, GDScript</td>');
        expect(html).toContain('<td>PostgreSQL, SQL Server</td>');
        expect(html).toContain('gf-task-checked');
        expect(html).toContain('<s>Deprecated</s>');
        expect(html).toContain('<hr>');
        expect(html).toContain('gf-md-code-block');
        expect(html).toContain('gdscript');
        expect(html).not.toContain('<pre><code class="language-gdscript"><div');
    });

    it('prevents stored XSS, renders no executable tags/handlers, and blocks unsafe URL schemes', () => {
        const hostile = [
            '<script>alert("xss")</script>',
            '<img src=x onerror="alert(1)" />',
            '<svg onload="alert(2)"><script>alert(3)</script></svg>',
            '<iframe src="https://evil.test"></iframe>',
            '[Click me](javascript:alert(1))',
            '[Data link](data:text/html,<script>alert(1)</script>)',
            '![Bad SVG](https://example.com/evil.svg)',
            '![HTTP Img](http://example.com/pic.png)',
            '![Safe HTTPS Img](https://cdn.example.com/avatar.png)',
            '[Safe Link](https://godotengine.org)',
        ].join('\n\n');

        const html = renderSafeMarkdown(hostile);
        const container = document.createElement('div');
        container.innerHTML = html;

        // Zero executable elements or event-handler attributes in rendered DOM
        expect(container.querySelectorAll('script, iframe, svg, object, embed, style').length).toBe(0);
        expect(container.querySelectorAll('[onerror], [onload], [onclick]').length).toBe(0);

        // Only the safe HTTPS raster image is rendered
        const imgs = Array.from(container.querySelectorAll('img'));
        expect(imgs).toHaveLength(1);
        expect(imgs[0]?.getAttribute('src')).toBe('https://cdn.example.com/avatar.png');

        // Zero javascript: or data: links exist
        const anchors = Array.from(container.querySelectorAll('a'));
        expect(anchors.every(a => /^https?:\/\//i.test(a.getAttribute('href') ?? ''))).toBe(true);
        expect(anchors.some(a => a.getAttribute('href') === 'https://godotengine.org' && a.getAttribute('rel') === 'noopener noreferrer')).toBe(true);
    });
});
