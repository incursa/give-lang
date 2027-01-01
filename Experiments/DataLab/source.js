// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// JavaScript string offsets and compiler TextSpans both count UTF-16 units.
// The graph supplies all mappings. Token colors are presentation only.
function sourceView(container, text, nodes, select) {
    const parts = [];
    const positions = [];
    const boundaries = new Set([0, text.length]);
    const ranges = [];
    for (const node of nodes) {
        for (const span of [node.span, ...node.callSites]) {
            const end = span.start + span.length;
            ranges.push({ start: span.start, end, id: node.id });
            boundaries.add(span.start);
            boundaries.add(end);
        }
    }
    ranges.sort((a, b) => (a.end - a.start) - (b.end - b.start));
    const offsets = [...boundaries].sort((a, b) => a - b);
    container.replaceChildren();
    const lines = text.split(/\r\n?|\n/);
    if (lines.at(-1) === "") lines.pop();
    let start = 0;
    for (const line of lines) {
        const row = document.createElement("div");
        row.className = "line";
        row.dataset.line = positions.length + 1;
        positions.push({ row, start });
        const end = start + line.length;
        let from = start;
        for (const to of [...offsets.filter(i => start < i && i < end), end]) {
            const ids = [...new Set(ranges.filter(r => r.start <= from && to <= r.end).map(r => r.id))];
            const part = document.createElement("span");
            if (ids.length) {
                part.className = "mapped";
                part.title = "Inspect " + ids.map(id => "#" + id).join(", ");
                part.onclick = () => select(ids);
            }
            const tokens = text.slice(from, to).split(/(\b(?:text|int|lines|bytes|serial|if|else|return|var|\d+)\b)/);
            tokens.forEach((token, i) => {
                if (i % 2 === 0) return part.append(token);
                const colored = document.createElement("span");
                colored.className = /^\d/.test(token) ? "number" : "keyword";
                colored.textContent = token;
                part.append(colored);
            });
            parts.push({ element: part, from, to });
            row.append(part);
            from = to;
        }
        container.append(row);
        start = end + (text.startsWith("\r\n", end) ? 2 : 1);
    }

    function location(span, caller) {
        const index = positions.findLastIndex(line => line.start <= span.start);
        const line = positions[index];
        const link = document.createElement("button");
        link.className = caller ? "caller" : "leaf";
        link.textContent = "L" + (index + 1) + ":" + (span.start - line.start + 1);
        link.title = "UTF-16 [" + span.start + ", " + (span.start + span.length) + ")";
        link.onclick = () => reveal(span);
        return link;
    }

    function reveal(span) {
        const part = parts.find(p => p.from === span.start);
        if (!part) return;
        const box = part.element.getBoundingClientRect();
        const visible = container.getBoundingClientRect();
        if (box.top < visible.top || box.bottom > visible.bottom)
            container.scrollTop += box.top - visible.top - visible.height / 3;
        if (box.left < visible.left + 38 || box.right > visible.right)
            container.scrollLeft += box.left - visible.left - 50;
    }

    function highlight(node) {
        for (const { element, from, to } of parts) {
            const inside = span => span && from >= span.start && to <= span.start + span.length;
            element.classList.toggle("caller", node.callSites.some(inside));
            element.classList.toggle("leaf", Boolean(inside(node.span)));
        }
        if (node.span) reveal(node.span);
    }
    return { location, highlight };
}
