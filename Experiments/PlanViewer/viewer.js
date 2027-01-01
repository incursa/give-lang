// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const $ = id => document.getElementById(id);
const data = JSON.parse($('data').textContent);
const inspected = data.schema === 'monad.inspect.v1';
const doc = inspected ? data.document : data;
const sources = new Map((inspected ? data.sources : []).map(s => [s.path, s.text]));
let plan, meta, locations, current, edges, uses;

function element(tag, text, cls) {
    const el = document.createElement(tag);
    if (cls) el.className = cls;
    if (text != null) el.textContent = text;
    return el;
}
const activity = id => plan.steps[id-1].activity;
const tag = text => element('span',text,'tag');

function jump(id, text, cls = 'chip') {
    const a = activity(id);
    const button = element('button',text,cls);
    button.dataset.slot = id;
    button.title = '#' + id + ' ' + a.name + ' · ' + a.type;
    button.onclick = () => selectSlot(id);
    return button;
}

function link(id, label, cls) {
    const a = activity(id);
    const button = jump(id, null, cls);
    const detail = element('div');
    detail.append(element('b',a.name), element('small',label));
    button.append(element('span','#'+id,'index'),detail);
    button.title += ' · ' + label;
    return button;
}

// Display permission checks in plan order. Keep repeated value operands separate.
function dependencies({activity:a, previous, predecessors}) {
    const result = [];
    const add = (id, label, kind) => result.push({id,label,kind});
    if (previous != null) add(previous, 'Previous · ' + a.resource, 'order');
    for (const id of predecessors ?? []) {
        const groups = a.groups.filter(g => activity(id).groups.includes(g));
        add(id, 'Group predecessor · ' + groups.join(', '), 'order');
    }
    for (const g of a.guards) add(Math.abs(g), 'Guard ' + (g > 0 ? '+':'') + g + (g > 0 ? ' · nonzero':' · zero'), 'guard');
    for (const id of a.after) add(id, 'After · success or skip', 'after');
    a.inputs.forEach((id,i) => add(id, a.form === 'select' ?
        ['Condition','If nonzero','If zero'][i] : 'Input ' + (i+1), 'input'));
    return result;
}

function showTargets() {
    const host = $('target');
    host.replaceChildren();
    host.hidden = !meta;
    if (!meta) return;
    const {cpu,cil,stream} = meta;
    if (cil) {
        const body = element('div',null,'row');
        body.append(element('b','Scalar CIL'),tag(cil.strategy),element('span',cil.reason));
        if (cil.blockingSlot != null)
            body.append(jump(cil.blockingSlot,activity(cil.blockingSlot).name+' #'+cil.blockingSlot));
        if (cil.inlineHint) body.append(tag('Inlining requested'));
        body.append(element('span','· Expanded result size ' + BigInt(cil.expandedOccurrences).toLocaleString('en-US')));
        if (cil.sharedSlots?.length)
            body.append(jump(cil.sharedSlots[0], cil.sharedSlots.length + ' shared across branches · first #' + cil.sharedSlots[0]));
        if (cil.unreachable.length)
            body.append(jump(cil.unreachable[0], cil.unreachable.length + ' unreachable · first #' + cil.unreachable[0]));
        host.append(body);
        const d = cil.async;
        if (d) {
            const graph = element('div',null,'row');
            graph.append(element('b','Async graph'),element('span',
                d.liveSlots+' reachable slots · '+d.callbackSites+' callbacks · '+d.guardedSlots+
                ' guarded slots · '+d.guardEdges+' guards · '+d.orderedEdges+' order edges · '+
                d.afterEdges+' prerequisites · '+d.completionRoots+' extra roots · '+
                d.joinSites+' possible joins · '+d.sharedInputs+' shared inputs'));
            if (d.independentSlot != null)
                graph.append(jump(d.independentSlot,'Independent of #'+d.independentSlot));
            const state = element('div',null,'row');
            state.append(element('b','Per-call storage'));
            if (cil.strategy === 'async-sequence') {
                state.append(element('span',d.providerFields+' provider fields · '+d.resumeSites+
                    ' resume sites · '+d.savedSlots.length+' saved value'+(d.savedSlots.length===1?'':'s')+
                    ' · no slot array'));
                if (d.savedSlots.length)
                    state.append(jump(d.savedSlots[0],'First saved value #'+d.savedSlots[0]));
            } else if (cil.strategy === 'async-independent') {
                state.append(element('span','Two independent reads · no slot array'));
                for (const id of activity(plan.result).inputs)
                    state.append(jump(id,'Read #'+id));
            } else {
                state.append(element('span',d.objectArrayLength+' argument cells · '+d.slotArrayLength+
                    ' slot cells · at most '+d.lazyCellLimit+' demand caches'));
            }
            if (cil.reason.endsWith('-budget'))
                state.append(element('span','Analysis limit '+d.analysisBudget+' · guard limit '+d.guardBudget));
            host.append(graph,state);
        }
    }
    const row = element('div',null,'row');
    row.append(element('b','CPU scheduling'),tag(cpu.strategy),element('span',cpu.reason));
    for (const key of ['left','right']) if (cpu[key] != null)
        row.append(jump(cpu[key],key+' #'+cpu[key]));
    row.append(element('span','· Grain threshold ' + cpu.grainNanoseconds.toLocaleString('en-US') + ' ns'));
    host.append(row);
    if (stream) {
        const roles = element('div',null,'row');
        roles.append(element('b','Stream'),tag(stream.method),tag(stream.decisions));
        if (stream.owned) roles.append(tag(stream.owned));
        for (const key of ['project','decide','tag','transform','payload','commit'])
            roles.append(jump(stream[key],key + ' #' + stream[key]));
        roles.append(element('span', 'Nonzero decision → tag ' + (stream.invert ? 0 : 1) +
            ' · ' + stream.ordering + ' · ' + stream.lifetime + ' · ' + stream.release));
        host.append(roles);
    }
}

function showSource() {
    $('raw').hidden = !!meta;
    $('code').hidden = !meta;
    $('sites').replaceChildren();
    if (!meta) return;
    const site = locations.get(current);
    function reveal(loc, button) {
        for (const b of $('sites').children) b.setAttribute('aria-pressed',b === button);
        $('position').textContent = loc.file + ':' + loc.line + ':' + loc.column;
        const source = sources.get(loc.file);
        const code = $('code');
        code.replaceChildren();
        // Find the context in the unmodified UTF-16 snapshot before splitting
        // lines. Only insert text nodes, even if the source contains markup.
        const end = loc.start + loc.length;
        const lines = source.split(/\r\n|\n|\r/);
        let offset = 0;
        for (let i=0; i<lines.length; ++i) {
            const text = lines[i];
            const stop = offset + text.length;
            if (i >= loc.line - 5) {
                const row = element('span',null,'line');
                row.append(element('i',i+1));
                if (offset < end && stop > loc.start) {
                    const lo = Math.max(loc.start-offset,0), hi = Math.min(end-offset,text.length);
                    row.append(text.slice(0,lo), element('mark',text.slice(lo,hi)),text.slice(hi));
                } else row.append(text);
                code.append(row);
            }
            offset = stop + (source.startsWith('\r\n',stop) ? 2 : 1);
            if (offset >= end && i >= loc.line + 4) break;
        }
        const mark = code.querySelector('mark');
        code.scrollLeft = mark ? Math.max(0, mark.getBoundingClientRect().left - code.getBoundingClientRect().left - 130) : 0;
        code.scrollTop = 0;
    }
    [site.location,...site.callSites].forEach((loc,i) => {
        const b = element('button', i ? 'Caller ' + i + ' · ' + loc.line + ':' + loc.column : 'Operation','site');
        b.title = loc.file + ':' + loc.line + ':' + loc.column;
        b.onclick = () => reveal(loc,b);
        $('sites').append(b);
        if (!i) reveal(loc,b);
    });
}

function selectSlot(id) {
    current = id;
    const a = activity(id);
    $('prev').disabled = id === 1;
    $('next').disabled = id === plan.steps.length;
    const box = $('focus');
    box.replaceChildren(element('small','#' + id + '  /  ' + a.form),element('strong',a.name),
        element('small',a.type + ' · ' + a.effect + (a.literal != null ?
            (a.form === 'argument' ? ' · position ' + (a.literal+1) : ' · ' + a.literal) : '')),element('br'));
    if (plan.roots.includes(id)) box.append(tag(id === plan.result ? 'Result root' : 'Root'));
    if (a.resource != null) box.append(tag(a.resource));
    if (a.groups) for (const g of a.groups) box.append(tag(g));
    for (const [key,items] of [['in',edges[id]], ['out',uses[id]]]) {
        const target = $(key);
        target.replaceChildren(...items.map(e => link(e.id,e.label,'edge '+e.kind)));
        if (!items.length) target.append(element('p','None'));
        target.scrollTop = 0;
    }
    const info = $('explain');
    info.replaceChildren();
    const note = text => info.append(element('p',text));
    if (a.name === 'Lines' && a.bytes != null) {
        // build.py checked every frame. Count the headers without displaying
        // item contents, even for control characters and very long lines.
        const raw = atob(a.bytes);
        let items = 0;
        for (let i = 0; i < raw.length; items++) {
            const length = raw.charCodeAt(i) + raw.charCodeAt(i+1) * 256 +
                raw.charCodeAt(i+2) * 65536 + raw.charCodeAt(i+3) * 16777216;
            i += 4 + length;
        }
        note(items + (items === 1 ? ' item' : ' items') + ' · ' + raw.length + ' framed bytes · immutable');
        note((raw.length - items * 4) + ' UTF-8 payload bytes');
    } else if (a.bytes != null) {
        const bytes = atob(a.bytes);
        const preview = Array.from(bytes.slice(0,48), c => c.charCodeAt(0).toString(16).padStart(2,'0')).join(' ');
        note(bytes.length + (bytes.length === 1 ? ' byte' : ' bytes') + ' · immutable');
        if (bytes.length) note(preview + (bytes.length > 48 ? ' …' : ''));
    }
    if (a.text != null) {
        const size = new TextEncoder().encode(a.text).length;
        let scalars = 0, preview = '';
        for (const point of a.text) if (++scalars <= 120) preview += point;
        note(JSON.stringify(preview) + (scalars > 120 ? ' …' : ''));
        const count = (n,label) => n + ' ' + label + (n === 1 ? '' : 's');
        note([count(size,'UTF-8 byte'), count(scalars,'Unicode scalar'), count(a.text.length,'UTF-16 unit')].join(' · '));
    }
    if (plan.roots.includes(id)) note('Completion root. The invocation must wait for this slot to settle.');
    if (meta?.cil?.sharedSlots?.includes(id))
        note('This calculation is shared across branches. The first demand stores its value for this invocation.');
    if (meta?.cil?.unreachable.includes(id))
        note('No result or completion root depends on this slot. Its value is never demanded. Arguments still cross the public boundary.');
    if (a.effect === 'ordered') {
        note('Resource ' + a.resource + '. Ordered predecessors must succeed or skip before guards are tested.');
        if (a.groups) note('Claim ' + a.groups.join(', ') + ' together. The same receiver shares one provider scope. Distinct receivers require distinct scopes.');
    }
    if (a.guards.length) note('Guards are tested in order. An unselected branch skips this operation.');
    if (a.after.length) note('After guards, all After dependencies must succeed or skip.');
    if (a.form === 'select') note('The condition selects exactly one value input. The other input need not be ready.');
    if (!info.childElementCount) note('No explicit ordering or guard on this slot. The plan describes possible work, not actual execution.');
    showSource();
    showObservation();
    for (const b of document.querySelectorAll('.item,.chip')) b.setAttribute('aria-pressed', +b.dataset.slot === id);
    const active = $('slots').querySelector('[aria-pressed=true]');
    if (active.hidden) {
        $('search').value = '';
        filter();
    }
    const rect = active.getBoundingClientRect(), panel = $('slots').getBoundingClientRect();
    if (rect.bottom > panel.bottom || rect.top < panel.top) $('slots').scrollTop += rect.top-panel.top-6;
}

function filter() {
    const query = $('search').value.trim().toLowerCase();
    let count = 0;
    for (const b of $('slots').children) {
        const a = activity(+b.dataset.slot);
        b.hidden = !['#'+a.id,a.name,a.type,a.effect,a.resource,
            meta?.cil?.sharedSlots?.includes(a.id) ? 'shared' : '',
            meta?.cil?.unreachable.includes(a.id) ? 'unreachable' : '',...(a.groups ?? [])].join(' ').toLowerCase().includes(query);
        if (!b.hidden) count++;
    }
    $('count').textContent = count + ' / ' + plan.steps.length;
}

function choose() {
    const entry = doc.exports[+$('exports').value];
    plan = entry.plan;
    // Plan.Create defaults an omitted effect to pure.
    for (const {activity:a} of plan.steps) a.effect ??= 'pure';
    meta = inspected ? data.exports.find(e => e.name === entry.name) : null;
    locations = new Map(meta?.slots.map(s => [s.id,s]));
    edges = [[], ...plan.steps.map(dependencies)];
    uses = edges.map(() => []);
    edges.forEach((list,id) => list.forEach(edge => uses[edge.id].push({...edge,id})));
    const measured = showRecording(entry.name);
    $('schema').textContent = 'Static plan  /  ' + doc.schema + (meta ? '  /  Source linked' : '  /  Source free');
    $('name').textContent = entry.name;
    const count = (n, word) => n + ' ' + word + (n === 1 ? '' : 's');
    $('summary').textContent = count(plan.steps.length,'slot') + ' · ' +
        count(plan.roots.length,'completion root') + (measured ? ' · Measured trace attached' : ' · No execution data');
    $('roots').replaceChildren(element('b','Completion'));
    for (const id of plan.roots) $('roots').append(jump(id,(id===plan.result?'Result #':'Root #')+id,
        id===plan.result?'chip result':'chip'));
    $('slots').replaceChildren();
    $('search').value = '';
    for (const {activity:a} of plan.steps) {
        const button = link(a.id, a.resource ?? a.type + ' · ' + a.effect,'item');
        if (plan.roots.includes(a.id)) button.append(element('span',a.id===plan.result?'RESULT':'ROOT','root'));
        $('slots').append(button);
    }
    filter();
    showTargets();
    selectSlot(plan.result);
}
$('exports').replaceChildren(...doc.exports.map((e,i) => new Option(e.name,i)));
if (capture) $('exports').selectedIndex = doc.exports.findIndex(e => e.name === capture.export);
$('exports').onchange = choose;
$('search').oninput = filter;
$('prev').onclick = () => selectSlot(current-1);
$('next').onclick = () => selectSlot(current+1);
choose();
