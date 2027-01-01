// All playback positions index a recorded trace. Only live runs invoke the host.
const $ = id => document.getElementById(id);
const tabs = Array.from(document.querySelectorAll('.tabs button'));
const seconds = ms => (ms / 1000).toFixed(3) + ' s';
const short = ms => (ms / 1000).toFixed(2) + ' s';
const append = (to, tag, text='', cls='') => {
    const el = document.createElement(tag);
    el.textContent = text;
    if (cls) el.className = cls;
    to.append(el);
    return el;
};
function option(select, title, value) { append(select, 'option', title).value = value; }

let app, nodes, reads, lanes, sourceLines, controls, inputSpecs;
let events=[], snapshots=[], live=false, replaying=false, position=0, tab=0;
let clock=0, frame=0, startTime=0, capacity=256, peak=0;
const site = id => app.sites[id];
const locationOf = id => site(id) ? site(id).function+' · L'+site(id).line : id;
const graphName = n => site(n.id).function === 'main' ? 'input.' + n.resource : site(n.id).function + '()';
function switchTab(i) {
    tab=i;
    tabs.forEach((btn,k)=>btn.setAttribute('aria-pressed',k===i));
    $('code').hidden=!!i;
    $('log').hidden=!i;
    showLog();
}
function showLog() {
    if (!tab) return;
    if(tab===3) {
        const resolved=Array.from(inputSpecs.values(),({name,provider,delayMs,cancelable})=>
            ({name,provider,delayMs,cancelable}));
        $('log').textContent='Resolved host inputs for this run\n\n'+JSON.stringify(resolved,null,2)+
            '\n\nDelayed timer inputs default to true. Explicit false keeps the read alive. External inputs default to false.';
        return;
    }
    const lines=[];
    for (const e of events.slice(0,position)) {
        const {kind,id,value,error,resource}=e;
        let text;
        if (tab===2) text=kind.padEnd(16)+id+(value!=null?' = '+value:'')+(error?' · '+error:'');
        else if (kind==='ok' && Object.hasOwn(app.manifest.outputs,resource)) text=app.manifest.outputs[resource]+' = '+value;
        else if (kind==='publish') text='Published result '+value;
        else if (kind==='failed') text='Failed '+(resource||id)+' · '+error;
        else if (kind==='cancel-request') text='Requested cancellation of '+resource;
        else if (kind==='canceled') text=resource+(error?' · '+error:' acknowledged cancellation');
        else if (kind==='drain') text='All work settled';
        else if (kind==='start' && nodes.get(id)?.op==='read') text='Started reading '+resource;
        else continue;
        lines.push(seconds(e.ms).padStart(9)+'   '+text);
    }
    $('log').textContent=lines.join('\n')||'Run the program to see its output.';
    $('log').scrollTop=$('log').scrollHeight;
}
tabs.forEach((button,i)=>button.onclick=()=>switchTab(i));

function buildSource() {
    $('code').replaceChildren();
    sourceLines=[null];
    for (const line of app.source.trimEnd().split(/\r\n?|\n/)) {
        const row=append($('code'),'span','','line');
        append(row,'span',sourceLines.length,'n');
        for (const s of line.split(/(\/\/.*|\b(?:serial|int|var|if|else|return)\b|\b(?:input|output)\.\w+|\b\d+\b)/g)) {
            if (!s) continue;
            const cls=s.startsWith('//')?'comment':/^(input|output)\./.test(s)?'host':
                /^\d+$/.test(s)?'num':/^(serial|int|var|if|else|return)$/.test(s)?'kw':'';
            append(row,'span',s,cls);
        }
        sourceLines.push(row);
    }
    for (const n of reads) {
        const s=site(n.id), spec=inputSpecs.get(n.resource);
        const row=sourceLines[s.line];
        if (spec.delayMs) append(row,'span','  '+spec.delayMs+' ms  ·  '+(spec.cancelable?'cancelable':'keep'),'ann');
        row.title=s.calls.join(' → ')+' · input.'+n.resource+' · '+spec.delayMs+' ms';
    }
    $('code').scrollTop=0;
}
function focusLine(no) {
    const row=sourceLines[no], pane=$('code');
    if (!row) return;
    const y=row.getBoundingClientRect().top-pane.getBoundingClientRect().top;
    if (y<0 || y>pane.clientHeight-row.offsetHeight) pane.scrollTop+=y-pane.clientHeight/3;
}
function buildLanes() {
    lanes=[];
    $('lanes').replaceChildren();
    for (const n of reads) {
        const spec=inputSpecs.get(n.resource), origin=site(n.id);
        const button=append($('lanes'),'button','','lane');
        button.title='Show '+origin.calls.join(' → ')+' at line '+origin.line;
        button.onclick=()=>{ switchTab(0);focusLine(origin.line); };
        const row=append(button,'div','','labels');
        append(row,'strong',graphName(n));
        const state=append(row,'span','','duration');
        const track=append(button,'div','','track');
        const plan=append(track,'i'), bar=append(track,'b'), marker=append(track,'em');
        const note=append(button,'small');
        lanes.push({n,spec,state,plan,bar,marker,button,note});
    }
    const axis=append($('lanes'),'div','','axis');
    append(axis,'span','0 s');
    append(axis,'span','', 'mid');
    append(axis,'span','', 'end');
    // Keep the time scale fixed during the run. Capacity can stretch the
    // fully parallel critical path up to the sum of all the delays.
    const finish = new Map();
    let bound=0, sum=0;
    for (const n of app.graph.nodes) {
        let wait=0;
        for(const id of [...n.success,...n.order,...n.inputs,...n.guards.map(g=>g.id)])
            wait=Math.max(wait,finish.get(id));
        const delay=n.op==='read'?inputSpecs.get(n.resource).delayMs:0;
        finish.set(n.id,wait+delay);
        sum+=delay;
        bound=Math.max(bound,wait+delay);
    }
    const delays=lanes.filter(l=>l.spec.delayMs).map(l=>l.spec.delayMs);
    if (capacity<delays.length) {
        const slots=new Array(capacity).fill(0);
        for (const d of delays) slots[slots.indexOf(Math.min(...slots))]+=d;
        bound=Math.max(bound,...slots);
    }
    lanes.bound=Math.max(1, bound);
    lanes.hasDelays=sum>0;
}
function paintClock() {
    $('clock').textContent=seconds(clock);
    const extent=Math.max(lanes.bound,clock,events.at(-1)?.ms??0);
    const x=t=>Math.min(100,t*100/extent)+'%';
    $('lanes').querySelector('.mid').textContent=short(extent/2);
    $('lanes').querySelector('.end').textContent=short(extent);
    for(const l of lanes) {
        const {begin,end,bar,plan,marker,spec}=l;
        const left=begin?.ms??0;
        const width=Math.max(0,(end?.ms??clock)-left);
        marker.hidden=!position;
        marker.style.left='min(calc(100% - 2px), '+x(clock)+')';
        bar.style.left=plan.style.left=x(left);
        bar.style.width=begin?'max(3px, '+x(width)+')':'0';
        plan.style.width=begin?x(spec.delayMs):'0';
        if (begin && !end) l.state.textContent=(l.requested?'Stop requested':'Running')+' · '+short(width);
    }
    $('scrub').value=events.length?Math.round(1000*clock/Math.max(.001,live?extent:events.at(-1).ms)):0;
}
function render() {
    const history=events.slice(0,position), last=history.at(-1);
    const starts=new Map(), states=new Map(), requests=new Set(), failures=[];
    let published, drain, active=0;
    peak=0;
    const highlights=new Map();
    function highlight(no,kind,weight) {
        if ((highlights.get(no)?.weight??0)<=weight) highlights.set(no,{kind,weight});
    }
    $('metrics').replaceChildren();
    for (const e of history) {
        const n=nodes.get(e.id);
        if (e.kind==='publish') { published=e; continue; }
        if (e.kind==='drain') { drain=e; continue; }
        if (e.kind==='cancel-request') { requests.add(e.id); continue; }
        if (e.kind==='start') {
            starts.set(e.id,e);
            if(n.op==='read' && inputSpecs.get(n.resource).delayMs)peak=Math.max(peak,++active);
            continue;
        }
        states.set(e.id,e);
        if (n.op==='read' && starts.has(e.id) && inputSpecs.get(n.resource).delayMs) active--;
        if(e.kind==='failed')failures.push(e);
        if(e.kind==='ok' && n.op==='write') {
            const m=append($('metrics'),'div','','metric');
            append(m,'span',app.manifest.outputs[e.resource]);
            append(m,'b',e.value);
        }
    }
    for(const [id] of starts) {
        const s=site(id), kind=states.get(id)?.kind??(requests.has(id)?'requested':'running');
        const weight={failed:6,canceled:5,requested:4,running:3,ok:2}[kind]??1;
        highlight(s.line,kind,weight);
        for (const line of s.callLines) highlight(line,kind,weight);
    }
    for (const [id,e] of states) if(!starts.has(id))
        highlight(site(id).line,e.kind,e.kind==='canceled'?5:1);
    const current=last && last.kind!=='drain' && !live ? site(last.id)?.line:null;
    for(let i=1;i<sourceLines.length;i++)
        sourceLines[i].className='line '+(highlights.get(i)?.kind??'')+(current===i?' current':'');
    if (current && !tab && !replaying) focusLine(current);
    const snapshot=snapshots.findLast(s=>s.at<=position);
    for(const l of lanes) {
        const {n,spec}=l;
        l.begin=starts.get(n.id); l.end=states.get(n.id); l.requested=requests.has(n.id);
        const kind=l.end?.kind??(l.begin?(l.requested?'requested':'running'):'waiting');
        l.button.className='lane '+kind;
        let message='';
        if(l.end) {
            const label={ok:'Returned '+l.end.value,failed:'Failed',skipped:'Skipped',blocked:'Blocked',canceled:'Canceled'}[kind];
            l.state.textContent=label+' · '+short(l.end.ms);
            if(kind==='canceled')message=l.begin?'Stop acknowledged':'Unused before start';
            if(kind==='failed')message=l.end.error;
        } else if (!l.begin) {
            const prior=n.success.find(id=>!states.has(id));
            l.state.textContent=!position?'Ready':prior?'Waiting for success':active>=capacity&&spec.delayMs?'Queued for capacity':'Waiting';
        } else if(l.requested) message='Waiting for provider acknowledgement';
        else if(spec.cancelable&&snapshot?.ids.includes(n.id))message='Still needed';
        const policy=spec.cancelable?'cancel if unused':'keep until settled';
        l.note.textContent=['L'+site(n.id).line,'input.'+n.resource,spec.delayMs+' ms',policy,message].filter(Boolean).join(' · ');
    }
    const status=drain?(failures.length||!published?'Failed':'Complete'):published?'Result available':position||live?'Running':'Ready';
    $('status').textContent=(!live && position<events.length?'Replay · ':'')+status;
    $('status').className=status==='Failed'?'fail':'';
    $('active').textContent=lanes.hasDelays?(active+' active · peak '+peak+' · '+(capacity===256?'no cap':'limit '+capacity)):'Immediate inputs';
    $('result').textContent=published?.value??(live?'Waiting':'—');
    $('timing').textContent=[published?'Published at '+seconds(published.ms):'',drain?'Settled at '+seconds(drain.ms):''].filter(Boolean).join(' · ');
    $('notice').textContent=failures.map(e=>(e.resource||e.id)+' · '+e.error).join(' / ');
    let text='Run to follow the highlighted lines. Choose any lane to locate its read.';
    if(last) {
        text=locationOf(last.id)+' · '+last.kind+(last.value!=null?' · '+last.value:'');
        if(last.kind==='drain') {
            const stopped=lanes.find(l=>l.end?.kind==='canceled');
            if (stopped) text=graphName(stopped.n)+(stopped.begin?
                ' stopped at '+short(stopped.end.ms)+' after the last use disappeared. The striped segment shows the unused delay.':
                ' was released before it started.');
            else if (requests.size) text='The provider settled after a stop request. Its outcome is still recorded.';
            else if (failures.length) text=published?'The result survived a separate failure.':'A required operation failed. Inspect All events to see what was blocked.';
            else text=peak>1?peak+' delayed reads overlapped. Compare their start times in All events.':'All work settled. Use the arrows to inspect individual operations.';
        } else if (published && active) text='The result is ready. '+active+' delayed read'+(active===1?' is':'s are')+' still open.';
        else if(active && live)text=active+' delayed read'+(active===1?' is':'s are')+' in progress. Blue lines mark the active calls and their input sites.';
    }
    $('explain').textContent=text;
    $('step').textContent=position+' / '+events.length;
    $('back').disabled=live||!position;
    $('next').disabled=live||position===events.length;
    $('play').disabled=$('scrub').disabled=live||!events.length;
    $('play').textContent=replaying?'Pause':'Replay';
    paintClock();
    showLog();
}

function stopPlayback() {
    cancelAnimationFrame(frame);
    replaying=false;
}
function seek(count, time) {
    stopPlayback();
    position=Math.max(0,Math.min(events.length,count));
    clock=time??events[position-1]?.ms??0;
    render();
}
function countAt(t) {
    const i=events.findIndex(e=>e.ms>t);
    return i<0?events.length:i;
}
$('back').onclick=()=>seek(position-1);
$('next').onclick=()=>seek(position+1);
$('scrub').oninput=()=>{
    const t=Number($('scrub').value)/1000*events.at(-1).ms;
    seek(countAt(t),t);
};
$('play').onclick=()=>{
    if(replaying){seek(position,clock);return;}
    if(position===events.length)seek(0);
    replaying=true;
    const origin=performance.now()-clock;
    render();
    function tick() {
        clock=Math.min(performance.now()-origin,events.at(-1).ms);
        const count=countAt(clock);
        if(count===events.length){seek(count);return;}
        if(count!==position){position=count;render();}else paintClock();
        frame=requestAnimationFrame(tick);
    }
    frame=requestAnimationFrame(tick);
};

function resetTrace() {
    stopPlayback();
    events=[];snapshots=[];clock=position=0;
    capacity=Number($('capacity').value);
    inputSpecs=new Map(app.manifest.inputs.map(i=>[i.name,{...i}]));
    for(const field of document.querySelectorAll('[data-delay]')){
        if(field.validity.valid)inputSpecs.get(field.dataset.delay).delayMs=field.valueAsNumber;
    }
    buildSource();buildLanes();switchTab(0);render();
}

function choose(index) {
    if(live)return;
    app=apps[index];
    nodes=new Map(app.graph.nodes.map(n=>[n.id,n]));
    reads=app.graph.nodes.filter(n=>n.op==='read');
    $('picker').value=index;
    Array.from($('shortcuts').children).forEach((b,i)=>b.setAttribute('aria-pressed',i===index));
    const m=app.manifest;
    $('title').textContent=m.title;
    $('description').textContent=m.description;
    $('fields').replaceChildren();$('fault').replaceChildren();$('ignore').replaceChildren();
    document.querySelectorAll('.delayfield').forEach(f=>f.remove());
    $('settings').open=false;
    $('capacity').value=256;
    $('capacity').parentElement.hidden=!m.inputs.some(i=>i.delayMs);
    option($('fault'),'None','');option($('ignore'),'None','');
    for(const i of m.inputs){
        const label=append($('fields'),'label',i.label);
        const input=append(label,i.choices?'select':'input');
        input.name=i.name;
        if(i.choices)i.choices.forEach((word,k)=>option(input,(k+1)+' · '+word,k+1));
        else {input.type='number';input.min=-2147483648;input.max=2147483647;input.required=true;}
        input.value=i.value;
        option($('fault'),'Read · '+i.name,i.name);
        if(i.cancelable)option($('ignore'),i.name,i.name);
        if(i.delayMs){
            const label=append($('options'),'label',i.name+' delay (ms)','delayfield');
            const delay=append(label,'input');
            delay.type='number';delay.min=1;delay.max=10000;delay.required=true;
            delay.value=i.delayMs;delay.dataset.delay=i.name;
            $('options').insertBefore(label,$('policy'));
        }
    }
    for(const key of Object.keys(m.outputs))option($('fault'),'Write · '+key,key);
    $('ignoreLabel').hidden=$('ignore').options.length===1;
    $('policy').textContent='Delayed timers default to cancellation when unused. Other providers require explicit permission. Reset restores the original delays.';
    controls=document.querySelectorAll('header button, header select, form button, form input, form select');
    resetTrace();
}
apps.forEach((a,i)=>option($('picker'),a.manifest.title,i));
$('picker').hidden=apps.length===1;
if(apps.length>1)for(const [i,a] of apps.slice(0,3).entries()){
    const b=append($('shortcuts'),'button',a.manifest.title);
    b.onclick=()=>choose(i);
}
$('picker').onchange=()=>choose(Number($('picker').value));
$('form').oninput=()=>{ if(!live)resetTrace(); };
$('reset').onclick=()=>choose(apps.indexOf(app));
$('form').onsubmit=async e=>{
    e.preventDefault();
    if(live)return;
    resetTrace();
    const values=Object.fromEntries(Array.from(document.querySelectorAll('#fields input,#fields select'),
        field=>[field.name,Number(field.value)]));
    const options={fail:$('fault').value||null,ignoreCancel:$('ignore').value||null,maxReads:capacity,
        onDemand:ids=>{snapshots.push({at:events.length,ids});}};
    const manifest={...app.manifest,inputs:[...inputSpecs.values()]};
    controls.forEach(b=>b.disabled=true);
    live=true;
    try {
        const evalNode=await loadAppWasm(app);
        startTime=performance.now();
        function tick(){
            clock=performance.now()-startTime;
            if(position!==events.length){position=events.length;render();}else paintClock();
            frame=requestAnimationFrame(tick);
        }
        frame=requestAnimationFrame(tick);
        const report=await runApp(app.graph,manifest,evalNode,values,options,e=>{
            events.push(e);
            if(e.kind==='ok'&&Object.hasOwn(app.manifest.outputs,e.resource))
                console.log(app.manifest.outputs[e.resource],e.value);
        });
        live=false;
        seek(report.events.length);
    }catch(error){
        stopPlayback();live=false;
        $('notice').textContent=error.message;
        $('status').textContent='Error';
    }finally{controls.forEach(b=>b.disabled=false);}
};
choose(0);
