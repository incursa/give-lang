// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Python checks identity, slots and stage lifetimes. Preserve global sequence
// inside each ordinal, including simultaneous events and truncated prefixes.
const capture = JSON.parse(document.getElementById('traceData').textContent);
const staticFooter = document.querySelector('footer').textContent;
const rows = [];
const observed = new Map();
let ordinal = 0;
for (const e of capture?.events ?? []) {
    (rows[e.ordinal] ??= []).push(e);
    observed.set(e.slot,(observed.get(e.slot) ?? 0) + 1);
}

function time(ns) {
    if (ns < 1000) return ns + ' ns';
    const [unit, scale] = ns < 1e6 ? ['µs',1000] : ns < 1e9 ? ['ms',1e6] : ['s',1e9];
    return +(ns / scale).toFixed(3) + ' ' + unit;
}

function showRecording(name) {
    const measured = capture?.export === name;
    $('recording').hidden = !measured;
    document.querySelector('footer').textContent = !measured ? staticFooter :
        'The dependency map is static. The measured overlay shows recorded events only. This page executes no plan.';
    if (!measured) return false;
    const {events, truncated} = capture;
    const status = $('coverage');
    status.textContent = truncated ? 'Truncated · counts cover the prefix only' : 'Recorded events';
    status.className = truncated ? 'partial' : 'measured';
    status.title = 'Plan SHA-256 · ' + capture.planSha256;
    const count = phase => events.filter(e => e.phase === phase).length;
    const commits = events.filter(e => e.stage === 'commit' && e.phase === 'ok').length;
    $('stats').replaceChildren();
    for (const [label,value] of [['Events',events.length],['Admitted',rows.length],['Committed',commits],
        ['Transform skips',count('skip')],['Released',count('release')],['Failed',count('failed')],['Canceled',count('canceled')]]) {
        const cell = element('div');
        cell.append(element('span',label),element('b',value));
        $('stats').append(cell);
    }
    $('observations').hidden = !rows.length;
    $('recording').querySelector('.stepper').hidden = !rows.length;
    $('traceNote').textContent = rows.length ?
        'Times are relative to capture start. Bars show paired events. Thin marks may be widened. Select an event to inspect its plan slot.' :
        'No events recorded. This capture does not establish which stages ran.';
    if (rows.length) {
        $('ordinal').max = rows.length-1;
        $('total').textContent = 'of ' + (rows.length-1);
        $('earlier').onclick = () => showOrdinal(ordinal-1);
        $('later').onclick = () => showOrdinal(ordinal+1);
        $('ordinal').onchange = e => showOrdinal(e.target.valueAsNumber);
        showOrdinal(ordinal);
    }
    return true;
}

function showOrdinal(value) {
    if (Number.isInteger(value)) ordinal = Math.max(0, Math.min(value, rows.length-1));
    $('ordinal').value = ordinal;
    $('earlier').disabled = ordinal === 0;
    $('later').disabled = ordinal === rows.length-1;
    const items = rows[ordinal];
    const start = capture.events[0].nanoseconds;
    const end = capture.events.at(-1).nanoseconds;
    const span = Math.max(end-start,1);
    const first = Math.floor(ordinal/8)*8;
    const lanes = $('lanes');
    lanes.replaceChildren();
    const axis = element('div',null,'axis');
    for (const stamp of [start,start+Math.floor((end-start)/2),end]) axis.append(element('span',time(stamp)));
    lanes.append(axis);
    for (const row of rows.slice(first,first+8)) {
        const id = row[0].ordinal;
        const button = element('button',null,'lane');
        button.setAttribute('aria-pressed',id === ordinal);
        button.setAttribute('aria-label','Inspect ordinal ' + id);
        button.onclick = () => {
            showOrdinal(id);
            $('lanes').querySelector('[aria-pressed=true]').focus({preventScroll:true});
        };
        const track = element('span',null,'track');
        button.append(element('b','#'+id),track);
        function mark(from, to, cls) {
            const block = element('span',null,'barPart ' + cls);
            block.style.left = (from.nanoseconds-start)/span*100+'%';
            block.style.width = (to.nanoseconds-from.nanoseconds)/span*100+'%';
            block.title = from.stage + ' · ' + from.nanoseconds + ' ns · ' +
                (from===to ? from.phase : to.phase + ' · ' + time(to.nanoseconds-from.nanoseconds));
            track.append(block);
        }
        for (const event of row) {
            if (event.phase === 'skip') mark(event,event,'skip');
            if (event.phase !== 'admit' && event.phase !== 'start') continue;
            const terminal = row.find(e => e.stage === event.stage && e !== event);
            const failed = terminal && ['failed','canceled'].includes(terminal.phase);
            mark(event, terminal ?? event, terminal ? event.stage + (failed?' fault':'') : 'open');
        }
        lanes.append(button);
    }
    $('window').textContent = 'Ordinals ' + first + '–' + Math.min(first+7,rows.length-1) +
        ' · Gray spans mark admission to release. Orange rings mark missing ends. Red bars show failures or cancellations.';
    $('ordinalTitle').textContent = 'Ordinal ' + ordinal + ' · ' + items[0].bytes +
        ' B input · ' + items[0].reservedBytes + ' B reserved';
    const list = $('events');
    list.replaceChildren();
    for (const e of items) {
        const b = element('button',null,'observedEvent ' + e.stage);
        b.dataset.slot = e.slot;
        b.title = 'Sequence ' + e.sequence + ' · slot ' + e.slot + ' · ' + e.nanoseconds +
            ' ns · thread ' + e.thread + ' · ' + e.bytes + ' B';
        b.append(element('span','#'+e.sequence),element('b',e.stage+' · '+e.phase),
            element('span','T'+e.thread),element('span',time(e.nanoseconds)));
        b.onclick = () => {
            selectSlot(e.slot);
            $('focus').scrollIntoView({block:'nearest'});
        };
        list.append(b);
    }
    showObservation();
}

function showObservation() {
    if (!capture || $('recording').hidden) return;
    for (const b of $('events').children) b.setAttribute('aria-pressed',+b.dataset.slot === current);
    const info = $('explain');
    $('observedSlot')?.remove();
    const note = element('p');
    note.id = 'observedSlot';
    const phases = (rows[ordinal] ?? []).filter(e => e.slot === current);
    const summary = phases.map(e => e.phase).join(' → ') || 'no event recorded';
    const total = observed.get(current) ?? 0;
    note.textContent = 'Measured · ' + total + (total === 1 ? ' slot event' : ' slot events') + (capture.truncated ? ' in prefix' : '') +
        (rows.length ? ' · ordinal ' + ordinal + ' · ' + summary : '');
    info.prepend(note);
}
