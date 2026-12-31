'use strict';

const $ = id => document.getElementById(id);
function el(tag, text, cls) {
    const item = document.createElement(tag);
    if (text != null) item.textContent = text;
    if (cls) item.className = cls;
    return item;
}
function svg(parent, tag, attrs, text) {
    const item = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [key, value] of Object.entries(attrs)) item.setAttribute(key, value);
    if (text != null) item.textContent = text;
    parent.append(item);
    return item;
}
const show = value => value ?? 'Unknown';
function duration(ns) {
    if (ns == null) return 'Unknown';
    const [scale,unit] = ns >= 1e9 ? [1e9,'s'] : ns >= 1e6 ? [1e6,'ms'] : ns >= 1e3 ? [1e3,'µs'] : [1,'ns'];
    return +(ns / scale).toFixed(2) + ' ' + unit;
}
const title = n => '#' + n.id + ' ' + n.name;
const records = [];
let trace, task, cursor, mode = 'diagram', tickX;
function metric(label, value) {
    const cell = el('div', null, 'metric');
    const [count, unit] = String(show(value)).split(' ');
    const strong = el('strong', count);
    if (unit) strong.append(el('span', ' ' + unit));
    cell.append(el('small', label), strong);
    return cell;
}

function showTrace(index) {
    const record = records[index];
    trace = record.model;
    $('empty').hidden = true;
    $('workspace').hidden = false;
    $('files').value = index;
    $('files').hidden = records.length < 2;
    const t = trace;
    $('category').textContent = t.track === 'A' ? 'A · Matched kernels' :
        t.track === 'B' ? 'B · Whole application' : 'Unclassified trace';
    $('name').textContent = t.scheduler && t.name === 'skew' ? 'Skew · synthetic DAG' :
        t.pair ? 'CPU-A · ' + t.name : t.name;
    $('meta').textContent = [record.file, t.scheduler ? 'Logical workers' : 'Thread events',
        t.nodes.length + (t.scheduler ? ' slots' : ' intervals'), 'Worker limit ' + show(t.workers),
        t.rounds == null ? '' : t.rounds.toLocaleString('en-US') + ' rounds',
        t.repeat == null ? '' : t.repeat + ' repetitions'].filter(Boolean).join('  ·  ');
    const failures = t.nodes.filter(n => ['failed','stopped','blocked','abandoned'].includes(n.state));
    $('status').textContent = failures.length ? failures.length + ' unsuccessful or blocked' : 'Instrumented run';
    $('metrics').replaceChildren(metric('Elapsed', duration(t.elapsed)), metric('Critical path', duration(t.critical)),
        metric('Peak available', t.potential), metric('Peak running', t.peak), metric('Skipped', t.skipped));
    $('tasks').replaceChildren(...t.nodes.map(n => new Option('#' + n.id, n.id)));
    $('tasks').disabled = !t.nodes.length;
    task = t.ran.reduce((best,n) => !best || n.duration > best.duration ? n : best, null) ?? t.nodes[0];
    $('time').max = t.points.length - 1;
    cursor = t.points.findIndex(p => p.running === t.peak && p.available === t.potential);
    if (cursor < 0) cursor = t.points.findIndex(p => p.running === t.peak);
    mode = t.graph ? 'diagram' : 'table';
    $('diagram').disabled = !t.graph;
    $('interpretation').textContent = (t.potential == null ? 'Available work is unknown. ' :
        'Available includes running and ready tasks. ') + (t.peak == null ? 'Running count is unknown. ' : '') +
        'Select a bar to inspect a task. Use the arrows to step through timestamps.';
    $('notesBody').replaceChildren(...[
        t.scheduler ? 'Slots cover the supplied graph. A worker is a logical lane, not a core. Worker 0 is the caller.' :
            'Only instrumented CPU regions are shown. IDs here number intervals. Edges, eligibility, unrecorded work, skips and success are unknown.',
        ...(t.pair ? ['The time axis spans all recorded repetitions. Probe timing and sample medians are separate measurements.'] : []),
        ...(t.nested ? ['Overlapping regions on one thread make aggregate concurrency and summed work unknown.'] : []),
        'Available counts [ready, end). Running counts [start, end). Equal timestamps are combined. Very short bars are drawn at least one pixel wide.',
        'Waiting means ready but not started. Lock waits, idle-worker requests, work transfers and OS scheduling are not recorded.',
        'The critical path is one longest dependency chain weighted by observed execution times. It excludes queue waits and skipped work. It is not an estimate of achievable speedup.',
        'Summed task time ' + duration(t.work) + ' · Helper dispatches ' + show(t.queued) +
            ' · Reported peak ' + show(t.reportedPeak) + '. Admission through publication can include time outside the measured task body.',
        'Time with both ready work and spare worker capacity · ' + duration(t.spareReady) +
            '. This includes dispatch and synchronization. The graph combines input and completion dependencies.',
        'Instrumented observations are exploratory. Scheduling contention and tracing overhead can affect results.'
    ].map(line => el('p',line)));
    drawTimeline();
    drawGraph();
    inspect();
}

function inspect() {
    const panel = $('detail');
    if (!task) return panel.replaceChildren(el('p', 'No task intervals were recorded.'));
    $('tasks').value = task.id;
    const badges = el('div', null, 'badges');
    badges.append(el('span', task.state, 'badge ' + task.state));
    if (task.critical) badges.append(el('span', 'Critical path', 'badge path'));
    const list = el('dl');
    const timings = [
        ['Ready',task.ready],['Started',task.start],['Finished',task.end],['Wait to start',task.wait],['Duration',task.duration]
    ];
    for (const [label, ns] of timings) {
        const row = el('div'), value = el('dd', duration(ns));
        if (ns != null) value.title = ns + ' ns';
        row.append(el('dt',label), value);
        list.append(row);
    }
    const lane = task.unstarted ? 'No execution' : (trace.scheduler ? 'Worker ' : 'Thread ') + show(task.lane);
    panel.replaceChildren(badges, el('h3',title(task)),el('p',lane),list);
    if (task.reason) panel.append(el('p','Dispatch reason · ' + task.reason));
    for (const [label, ids] of [['Depends on',task.deps],['Feeds',task.users]]) {
        const links = el('div',null,'links');
        if (!trace.graph || !ids.length) links.append(el('p', trace.graph ? 'None' : 'Unknown'));
        else for (const id of ids) {
            const button = el('button', title(trace.byId.get(id)));
            button.onclick = () => select(id, true);
            links.append(button);
        }
        panel.append(el('h4',label),links);
    }
}

function select(id, reveal = false) {
    task = trace.byId.get(id);
    if (task.start != null) cursor = trace.points.findIndex(p => p.t === task.start);
    inspect();
    drawTimeline();
    for (const n of $('graph').querySelectorAll('[data-id]')) {
        const selected = +n.dataset.id === id;
        if (mode === 'diagram') n.setAttribute('aria-pressed', selected);
        else n.classList.toggle('selected', selected);
        if (selected && reveal) {
            const scroller = $('graph');
            const box = n.getBoundingClientRect(), view = scroller.getBoundingClientRect();
            if (box.left < view.left || box.right > view.right) scroller.scrollLeft += box.x - view.x - view.width/2 + box.width/2;
            if (box.top < view.top || box.bottom > view.bottom) scroller.scrollTop += box.y - view.y - view.height/2;
        }
    }
}

function scrub(index) {
    cursor = Math.max(0, Math.min(index, trace.points.length - 1));
    const p = trace.points[cursor];
    $('time').value = cursor;
    $('time').setAttribute('aria-valuetext', p.t + ' nanoseconds');
    $('prev').disabled = cursor === 0;
    $('next').disabled = cursor === trace.points.length - 1;
    $('cursorStats').replaceChildren(el('b', duration(p.t)), el('span', 'Available ' + show(p.available)),
        el('span','Running ' + show(p.running)));
    const activity = $('activity');
    activity.replaceChildren();
    for (const [label,known,active] of [
        ['Running', p.running != null, n => n.start <= p.t && p.t < n.end],
        ['Waiting', p.available != null, n => n.ready <= p.t && p.t < n.start]
    ]) {
        const list = el('div',null,'links');
        list.append(el('b',label));
        const tasks = known ? trace.ran.filter(active) : [];
        if (!tasks.length) list.append(el('span',known ? 'None' : 'Unknown'));
        for (const n of tasks) {
            const link = el('button',title(n));
            link.onclick = () => select(n.id,true);
            list.append(link);
        }
        activity.append(list);
    }
    const line = $('cursor');
    if (line) line.setAttribute('transform','translate(' + tickX(p.t) + ' 0)');
}

function drawTimeline() {
    if (!trace) return;
    const host = $('timeline');
    host.replaceChildren();
    const t = trace;
    const lanes = [...t.lanes.keys()];
    if (t.scheduler && t.workers != null) for (let i=0; i<t.workers; i++) if (!t.lanes.has(i)) lanes.push(i);
    lanes.sort((a,b) => (a ?? Infinity) - (b ?? Infinity));
    const w = Math.max(264, host.clientWidth), left = 76, right = w-14, top = 12, base = 132;
    const height = base + 42 + 35*lanes.length;
    const chart = svg(host,'svg',{width:'100%',height,viewBox:'0 0 '+w+' '+height,role:'img',
        'aria-label':'Task counts over time and recorded worker intervals'});
    const max = Math.max(t.peak ?? 0,t.potential ?? 0,t.workers ?? 0,1);
    const x = tickX = ns => left + (right-left)*ns/Math.max(t.horizon,1);
    const y = count => base - (base-top)*count/max;
    const step = Math.max(1,Math.ceil(max/4));
    for (let i=0; i<=max; i+=step) {
        svg(chart,'line',{x1:left,x2:right,y1:y(i),y2:y(i),stroke:'#e4e9f1'});
        svg(chart,'text',{x:left-10,y:y(i)+4,'text-anchor':'end'},i);
    }
    const ticks = Math.min(t.horizon, w > 620 ? 5 : w > 410 ? 3 : 2);
    for (let i=0; i<=ticks; ++i) {
        const ns = Math.round(t.horizon*i/Math.max(1,ticks));
        svg(chart,'line',{x1:x(ns),x2:x(ns),y1:top,y2:height-4,stroke:'#e2e8f3','stroke-dasharray':'3 4'});
        svg(chart,'text',{x:x(ns),y:base+21,'text-anchor':i===0?'start':i===ticks?'end':'middle'},duration(ns));
    }
    for (const [key,color] of [['available','#314ede'],['running','#007d76']]) {
        if (t.points[0][key] == null) continue;
        let d = 'M'+left+' '+base;
        for (const p of t.points) d += 'H'+x(p.t)+'V'+y(p[key]);
        svg(chart,'path',{d:d+'Z',fill:color,opacity:key==='available'?0.08:0.15});
        svg(chart,'path',{d,stroke:color,fill:'none','stroke-width':2.3,'stroke-dasharray':key==='available'?'5 3':'none'});
    }
    if (t.workers != null) svg(chart,'line',{x1:left,x2:right,y1:y(t.workers),y2:y(t.workers),stroke:'#8292ae',
        'stroke-dasharray':'2 5','stroke-width':2});
    if (t.peak == null) svg(chart,'text',{x:(left+right)/2,y:base/2,'text-anchor':'middle'},'Concurrency unknown');
    lanes.forEach((lane,i) => {
        const sy = base+35+i*35;
        svg(chart,'text',{x:0,y:sy+17},lane==null?'Unknown':(t.scheduler?'Worker ':'T ')+lane);
        svg(chart,'rect',{x:left,y:sy,width:right-left,height:25,rx:4,fill:'#edf1f7'});
        for (const n of t.lanes.get(lane) ?? []) {
            const width = Math.max(1,x(n.end)-x(n.start));
            const group = svg(chart,'g',{class:'taskBar','data-id':n.id});
            svg(group,'title',{},title(n)+' · '+duration(n.duration));
            svg(group,'rect',{x:x(n.start),y:sy,width,height:25,rx:Math.min(4,width/3),
                fill:n===task?'#314ede':n.state==='failed'?'#b53b33':'#087f78'});
            if (width>29) svg(group,'text',{x:x(n.start)+7,y:sy+16,class:'barText'},
                title(n).length*7+16 < width ? title(n) : '#'+n.id);
            group.onclick = e => { e.stopPropagation(); select(n.id,true); };
        }
    });
    svg(chart,'line',{id:'cursor',x1:0,x2:0,y1:2,y2:height-4,stroke:'#38415b',
        'stroke-dasharray':'4 3','pointer-events':'none'});
    chart.onclick = e => {
        const bounds = chart.getBoundingClientRect();
        const pos = (e.clientX-bounds.left)*w/bounds.width;
        scrub(t.points.findLastIndex(p => x(p.t)<=pos));
    };
    scrub(cursor);
}

function drawGraph() {
    if (!trace) return;
    const host = $('graph');
    host.replaceChildren();
    for (const id of ['diagram','table']) $(id).setAttribute('aria-pressed',id===mode);
    $('graphKey').hidden = mode !== 'diagram';
    $('graphNote').textContent = trace.path.length ?
        'Critical path · ' + trace.path.map(id=>'#'+id).join(' → ') + ' · ' + duration(trace.critical) :
        'Critical path unknown. Dependency edges or task timings are missing.';
    if (mode === 'table') {
        const table = el('table'), head = el('tr');
        for (const label of ['Task','State',trace.scheduler?'Worker':'Thread','Ready','Start','End','Duration'])
            head.append(el('th',label));
        table.append(head);
        for (const n of trace.nodes) {
            const row = el('tr',null,n===task?'selected':'');
            row.dataset.id = n.id;
            const button = el('button',title(n));
            button.onclick = () => select(n.id);
            const cell = el('td');
            cell.append(button);
            row.append(cell,el('td',n.state),el('td',show(n.lane)));
            for (const ns of [n.ready,n.start,n.end,n.duration]) row.append(el('td',duration(ns)));
            table.append(row);
        }
        host.append(table);
        return;
    }
    const ranks = [];
    for (const n of trace.nodes) (ranks[n.rank] ??= []).push(n);
    const columns = ranks.length, rows = Math.max(...ranks.map(level=>level.length));
    const dx = Math.min(198,Math.max(130,Math.floor((host.clientWidth-8)/columns)));
    const dy = 76, nodeWidth = Math.min(146,dx-36), nodeHeight = 54;
    const width = Math.max(host.clientWidth,columns*dx+8), height = rows*dy+30;
    const net = el('div',null,'network');
    net.style.width = width+'px';
    net.style.height = height+'px';
    const canvas = svg(net,'svg',{width,height,'aria-hidden':'true'});
    const positions = new Map();
    ranks.forEach((level,r) => level.forEach((n,i) => {
        const left = (width - columns*dx)/2 + dx*r + (dx-nodeWidth)/2;
        const top = 24 + (rows-level.length)*dy/2 + i*dy;
        positions.set(n.id,{x:left,y:top+nodeHeight/2});
        const button = el('button',null,'node '+n.state+(n.critical?' path':''));
        button.style.cssText = 'left:'+left+'px;top:'+top+'px;width:'+nodeWidth+'px;height:'+nodeHeight+'px';
        button.setAttribute('aria-pressed',n===task);
        button.dataset.id = n.id;
        button.title = title(n) + ' · ' + n.state;
        button.append(el('b',title(n)),el('small',n.unstarted?n.state:duration(n.duration)));
        button.onclick = () => select(n.id);
        net.append(button);
    }));
    const edges = [];
    for (const n of trace.nodes) for (const id of n.deps) {
        const p = trace.byId.get(id), critical = n.critical && n.parent === p;
        const {x,y} = positions.get(n.id), prev = positions.get(id);
        const sx = prev.x + nodeWidth, sy = prev.y;
        const middle = (sx+x)/2;
        // Route edges that bypass entire columns above the intervening boxes.
        const via = 5 + (n.id % 4)*4;
        const d = 'M'+sx+' '+sy + (n.rank-p.rank === 1
            ? 'C'+middle+' '+sy+' '+middle+' '+y+' '+x+' '+y
            : 'h10V'+via+'H'+(x-10)+'V'+y+'H'+x);
        edges.push({critical, d, skipped:n.state==='skipped'});
    }
    for (const edge of edges.sort((a,b)=>Number(a.critical)-Number(b.critical))) {
        svg(canvas,'path',{d:edge.d,fill:'none',stroke:edge.critical?'#c37b10':'#9aa9c1',
            'stroke-width':edge.critical?2.6:1.5,'stroke-linejoin':'round','stroke-dasharray':edge.skipped?'4 3':'none'});
    }
    host.append(net);
}

$('load').onclick = () => $('upload').click();
$('files').onchange = () => showTrace(+$('files').value);
$('tasks').onchange = () => select(+$('tasks').value,true);
$('prev').onclick = () => scrub(cursor-1);
$('next').onclick = () => scrub(cursor+1);
$('time').oninput = () => scrub(+$('time').value);
for (const id of ['diagram','table']) $(id).onclick = () => { mode = id; drawGraph(); };
function add(file,data, activate=true) {
    const model = analyze(data);
    $('files').add(new Option(file,records.length));
    records.push({file, model});
    if (activate) showTrace(records.length-1);
}
function report(file, error) {
    $('alert').hidden = false;
    $('alert').textContent = file + ' · ' + error.message;
}
async function load(files) {
    $('alert').hidden = true;
    for (const file of files) {
        try {
            if (file.size > 16*1024*1024) throw new Error('File exceeds the 16 MiB limit');
            add(file.name, JSON.parse(await file.text()));
        } catch (error) { report(file.name,error); }
    }
}
$('upload').onchange = e => { load([...e.target.files]); e.target.value=''; };
window.ondragover = e => e.preventDefault();
window.ondrop = e => { e.preventDefault(); load([...e.dataTransfer.files]); };
for (const {file,data} of JSON.parse($('evidence').textContent)) {
    try { add(file,data,false); } catch (error) { report(file,error); }
}
if (records.length) showTrace(0);
let lastWidth;
new ResizeObserver(entries => {
    const width = entries[0].contentRect.width;
    if (width === lastWidth) return;
    lastWidth = width;
    drawTimeline();
    drawGraph();
}).observe($('timeline'));
