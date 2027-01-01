// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {createHash} = require('node:crypto');

const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const digest = s => typeof s === 'string' && /^[0-9a-f]{64}$/.test(s);

function integer(value) {
    return typeof value === 'string' && /^(?:0|-?[1-9]\d{0,9})$/.test(value) &&
        +value >= -2147483648 && +value <= 2147483647;
}

function invalid() { throw new Error('Linked trace does not match the selected project, input and verified sources.'); }

// Offsets count UTF-16 units. VS Code clamps positions, so validate both
// boundaries using the original text before constructing any editor range.
function positions(text) {
    const starts = [0];
    for (const match of text.matchAll(/\r\n?|\n/g)) starts.push(match.index + match[0].length);
    return offset => {
        if (!Number.isInteger(offset) || offset < 0 || offset > text.length ||
            (text[offset-1] === '\r' && text[offset] === '\n') ||
            /[\uDC00-\uDFFF]/.test(text[offset] ?? '')) invalid();
        let lo = 0, hi = starts.length;
        while (lo + 1 < hi) {
            const mid = (lo+hi) >>> 1;
            if (starts[mid] <= offset) lo = mid;
            else hi = mid;
        }
        return {line:lo+1,column:offset-starts[lo]+1};
    };
}

// The Console binder sends raw spans. Scalar and compiler traces additionally
// send line numbers, which must agree before any location is used.
function ranges(texts) {
    const resolve = texts.map(positions);
    return (document,start,length) => {
        if (!Number.isInteger(document) || document < 0 || document >= texts.length ||
            !Number.isInteger(length) || length <= 0) invalid();
        const {line,column} = resolve[document](start);
        const end = resolve[document](start+length);
        return Object.freeze({document,line,column,endLine:end.line,endColumn:end.column});
    };
}

function locations(texts) {
    const range = ranges(texts);
    return span => {
        const {document,start,length} = span ?? {};
        const site = range(document,start,length);
        if (!same(site,span)) invalid();
        return site;
    };
}

const same = (a,b) => !!a && !!b && a.document === b.document &&
    a.line === b.line && a.column === b.column && a.endLine === b.endLine && a.endColumn === b.endColumn;

// A saved helper and a verified module are mutually exclusive inputs.
// Raw file digests include a possible BOM. Coordinates use the decoded text.
function pairMatches(trace,identity,texts) {
    const matches = (key,nullable=false) => trace[key] === identity[key] &&
        (digest(trace[key]) || (nullable && trace[key] === null));
    return matches('sourceSha256') && matches('manifestSha256') &&
        matches('librarySha256',true) && matches('libraryManifestSha256',true) && matches('moduleSha256',true) &&
        (trace.librarySha256 === null) !== (trace.moduleSha256 === null) &&
        (trace.moduleSha256 === null || trace.libraryManifestSha256 === null) &&
        Array.isArray(trace.sources) && trace.sources.length === 2 && texts.length === 2 &&
        texts.every((text,i)=>trace.sources[i] === hash(text));
}

function mainEntry(entry) {
    return typeof entry === 'string' && entry.length <= 512 && /^[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*\.main$/.test(entry);
}

function folderPair(reply,identity,texts) {
    return reply.moduleSha256 === null && pairMatches(reply,identity,texts) &&
        mainEntry(reply.entry) && digest(reply.planSha256);
}

function folderSources(reply,identity,texts) {
    return mainEntry(reply.entry) && digest(reply.packageSha256) && folderDocuments(reply,identity,texts);
}

function folderDocuments(reply,identity,texts) {
    return Array.isArray(reply.documents) &&
        reply.documents.length === texts.length && texts.length >= 2 && texts.length <= 16 &&
        require('node:util').isDeepStrictEqual(reply.documents,identity.documents) &&
        reply.documents.every((d,i) => digest(d?.sourceSha256) &&
            (digest(d.manifestSha256) || (i > 0 && d.manifestSha256 === null)) && d.textSha256 === hash(texts[i]));
}

const namedFailure = name => ['Overflow','DivisionByZero','Bounds','Contract','InvalidValue'].includes(name);

function inputReport(reply,identity,texts,input) {
    if (reply?.schema !== 'give.folder-source-result.v1' || !folderSources(reply,identity,texts) ||
        reply.mode !== 'prepared' || !integer(input) || !Number.isInteger(reply.input) ||
        String(reply.input) !== input ||
        !(reply.failure === null ? Number.isInteger(reply.result) && integer(String(reply.result)) :
            reply.result === null && namedFailure(reply.failure)))
        throw new Error('The result does not match the saved files and input.');
    const {entry,packageSha256,mode,result,failure}=reply;
    return {entry,packageSha256,mode,input:reply.input,result,failure};
}

// This command accepts a function name in the visible input box. The
// case file can describe values, never a package, location or command.
function componentName(value) {
    return typeof value === 'string' && value.length <= 512 && /^[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+$/.test(value);
}

function componentReport(reply,identity,texts,tests,entry) {
    const fail = () => { throw new Error('The component report does not match these saved files and function.'); };
    if (!componentName(entry) || reply?.schema !== 'give.folder-component-cases.v1' ||
        reply.entry !== entry || !folderDocuments(reply,identity,texts) ||
        reply.testsSha256 !== identity.testsSha256 || reply.testsSha256 !== hash(tests)) fail();
    const file = JSON.parse(tests.toString('utf8'));
    const {count,mismatch:m} = reply;
    if (file?.schema !== 'give.tests.v1' || !Array.isArray(file.cases) ||
        count !== file.cases.length || count < 1 || count > 256) fail();
    if (m !== null) {
        const preview = value => typeof value === 'string' && value.length > 0 && value.length <= 180 &&
            !/[\x00-\x1f\x7f]/.test(value);
        if (!Number.isInteger(m?.index) || m.index < 1 || m.index > count ||
            !['checked','prepared'].includes(m.mode) || !preview(m.expected) || !preview(m.actual) ||
            m.actual === m.expected || typeof m.path !== 'string' || m.path.length > 16384) fail();
        const row = file.cases[m.index-1];
        if (m.path === 'outcome') {
            if (Object.hasOwn(row,'failure') ? row.failure !== m.expected || !namedFailure(m.expected) :
                !namedFailure(m.actual)) fail();
        } else {
            if (!Object.hasOwn(row,'value') || !/^value(?:\.[a-zA-Z_]\w*|\[[0-9]+\])*$/.test(m.path)) fail();
            let expected = row.value;
            for (const [part] of m.path.slice(5).matchAll(/\.[a-zA-Z_]\w*|\[[0-9]+\]/g)) {
                const key = part[0] === '[' ? part.slice(1,-1) : part.slice(1);
                if (!expected || typeof expected !== 'object' || !Object.hasOwn(expected,key)) fail();
                expected = expected[key];
            }
            // A large scalar is represented by a bounded excerpt. Never
            // reinterpret an integer field as a JS number.
            if (!m.expected.includes('...')) {
                try { if (JSON.parse(m.expected) !== expected) fail(); }
                catch { fail(); }
            }
        }
    }
    return {entry,count,mismatch:m};
}

// Keep case indices, including repeated inputs. Only the bundled tool
// evaluates the program and checks the complete give.tests.v1 schema.
function caseReport(reply,identity,texts,tests) {
    const fail = () => { throw new Error('The case report does not match these saved files.'); };
    const retained = reply?.schema === 'give.folder-source-cases.v1';
    if (!(retained ? folderSources(reply,identity,texts) :
        reply?.schema === 'give.folder-cases.v1' && folderPair(reply,identity,texts)) ||
        !digest(reply.packageSha256) || !digest(reply.testsSha256) || reply.testsSha256 !== identity.testsSha256 ||
        reply.testsSha256 !== hash(tests)) fail();
    const {entry,planSha256,count,mismatch:m} = reply;
    const file = JSON.parse(tests.toString('utf8'));
    if (file?.schema !== 'give.tests.v1' || !Array.isArray(file.cases) || file.cases.length !== count ||
        count < 1 || count > 256) fail();
    if (m !== null) {
        const row = file.cases[m?.index-1];
        const outcome = value => integer(value) || namedFailure(value);
        if (!row || !Number.isInteger(m.index) || !Number.isInteger(m.input) ||
            !integer(row.input) || row.input !== String(m.input) || !['checked','prepared'].includes(m.mode) ||
            !outcome(m.expected) || !outcome(m.actual) || m.expected === m.actual ||
            m.expected !== (row.value ?? row.failure)) fail();
    }
    return {entry,packageSha256:reply.packageSha256,...(retained ? {} : {planSha256}),count,mismatch:m};
}

// The live host links one saved pair before it can listen. It supplies
// operation numbers and UTF-16 spans, never debugger paths or source text.
function httpMap(ready, identity, texts) {
    if (ready?.kind !== 'ready' || ready.schema !== 'give.http-debug.v1' ||
        !folderPair(ready,identity,texts) ||
        !Array.isArray(ready.operations) || !ready.operations.length || ready.operations.length > 256 ||
        !Number.isInteger(ready.resultSlot) || ready.resultSlot < 1 || ready.resultSlot > ready.operations.length)
        invalid();
    const location = locations(texts);
    const operations = ready.operations.map((item,i)=>{
        if (item?.slot !== i+1 || typeof item.operation !== 'string' ||
            !/^[\w.]+$/.test(item.operation) || item.operation.length > 512 ||
            typeof item.type !== 'string' || !item.type.length || item.type.length > 4096 ||
            !Array.isArray(item.inputs) || item.inputs.some(id=>!Number.isInteger(id) || id < 1 || id > i) ||
            !Array.isArray(item.path) || !item.path.length || item.path.length > 256) invalid();
        const sites = Object.freeze(item.path.map(location));
        return Object.freeze({slot:i+1, operation:item.operation, type:item.type,
            inputs:Object.freeze([...item.inputs]), sites, site:sites.at(-1)});
    });
    return Object.freeze({operations:Object.freeze(operations), entry:ready.entry,
        plan:ready.planSha256, resultSlot:ready.resultSlot, ...identity});
}

// Build events are observations of an initializer. Slots can recur across
// different evaluations, and the final verdict can arrive after the prefix.
function locateBuild(trace, identity, texts) {
    if (!trace || trace.schema !== 'give.linked-build.v1' || trace.stage !== 'compiler' ||
        ['application','input','output','failure','resultSlot','planSha256','activations',
            'eventActivations','activationTruncated'].some(key=>Object.hasOwn(trace,key)) ||
        !pairMatches(trace,identity,texts) ||
        !Array.isArray(trace.events) || trace.events.length > 4096 ||
        typeof trace.truncated !== 'boolean' || (trace.truncated && trace.events.length !== 4096) ||
        trace.success !== (trace.diagnostic === null)) invalid();

    const location = locations(texts);
    const d = trace.diagnostic;
    let diagnostic = null;
    if (d !== null) {
        if (!d || typeof d.code !== 'string' || !/^[A-Z]{2,4}\d{3,5}$/.test(d.code) ||
            !Number.isInteger(d.line) || d.line < 1 || !Number.isInteger(d.column) || d.column < 1) invalid();
        const site = d.site === null ? null : location(d.site);
        if (site && (d.line !== site.line || d.column !== site.column)) invalid();
        diagnostic = Object.freeze({code:d.code,line:d.line,column:d.column,site});
    }

    // A declaration can freeze only once, even though evaluator slots
    // repeat. The same declaration name and span can occur in both files.
    const frozen = new Set();
    const events = trace.events.map((e,index) => {
        if (!e || !['value','fault'].includes(e.phase) ||
            ['handledBy','caught','propagated','proven','fields'].some(key=>Object.hasOwn(e,key))) invalid();
        const anchor = location(e.initializerSite);
        const site = e.site === null ? null : location(e.site);
        const marker = e.operation === 'Freeze' || e.operation === 'Diagnostic';
        if ((site === null) !== (e.origin === 'initializer anchor') ||
            e.line !== (site ?? anchor).line || e.column !== (site ?? anchor).column ||
            !Number.isInteger(e.slot) || (marker ? e.slot !== 0 : e.slot < 1) ||
            (e.operation === 'Freeze') !== (e.origin === 'frozen result') ||
            (e.operation === 'Diagnostic') !== (e.origin === 'diagnostic') ||
            (marker && (!same(site,anchor) || e.iteration !== -1 || e.operands !== null ||
                e.function !== e.initializer)) ||
            (e.operation === 'Freeze' && e.phase !== 'value') ||
            (e.operation === 'Diagnostic' && (!index || trace.truncated ||
                index !== trace.events.length-1 || e.phase !== 'fault' ||
                !diagnostic || diagnostic.code !== e.value || !same(site,diagnostic.site)))) invalid();
        const key = anchor.document + ':' + e.initializerSite.start;
        if (frozen.has(key)) invalid();
        if (e.operation === 'Freeze') frozen.add(key);
        // The anchor names the constant. Only a site identifies an operation.
        const sites = Object.freeze(!site ? [] : same(site,anchor) ? [site] : [anchor,site]);
        return {...e,site,initializerSite:anchor,sites,
            ...(site ?? {document:-1,line:0,column:0,endLine:0,endColumn:0})};
    });
    return {...trace,diagnostic,events};
}

// Identity and texts are from the editor's live selection. A recording
// cannot nominate a path, create a virtual document or request a launch.
function locate(trace, identity, texts) {
    if (trace?.schema === 'give.linked-trace.v2') {
        if (trace.moduleSha256 !== null || !pairMatches(trace,identity,texts)) invalid();
    } else if (trace?.schema !== 'give.linked-trace.v1' || identity.librarySha256 != null ||
        identity.libraryManifestSha256 != null || Object.hasOwn(trace,'librarySha256') ||
        Object.hasOwn(trace,'libraryManifestSha256') ||
        !['sourceSha256','manifestSha256','moduleSha256'].every(k => digest(trace[k]) && trace[k] === identity[k]) ||
        !Array.isArray(trace.sources) || trace.sources.length !== texts.length ||
        !texts.every((s,i) => trace.sources[i] === hash(s))) invalid();

    if (trace.truncated !== false ||
        trace.activationTruncated !== false || trace.application || trace.stage ||
        !Array.isArray(trace.activations) || trace.activations.length !== 1 ||
        !Array.isArray(trace.events) || !trace.events.length || trace.events.length > 256 ||
        !Array.isArray(trace.origins) || !trace.origins.length || trace.origins.length > 256 ||
        !Number.isInteger(trace.resultSlot) || trace.resultSlot < 1 || trace.resultSlot > trace.origins.length ||
        typeof trace.entry !== 'string' || trace.entry.length > 512 || !/^[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*\.main$/.test(trace.entry) ||
        !integer(trace.input) || trace.input !== identity.input || !digest(trace.planSha256)) invalid();

    const location = locations(texts);
    const origins = trace.origins.map(chain => {
        if (!Array.isArray(chain) || !chain.length) invalid();
        return Object.freeze(chain.map(location));
    });

    // An activation settles a slot at most once. An escaping fault
    // unwinds through the selected result, even if a child raised it.
    const seen = new Set();
    for (const event of trace.events) {
        if (!Number.isInteger(event?.slot) || event.slot < 1 || event.slot > origins.length ||
            seen.has(event.slot) || typeof event.value !== 'string') invalid();
        seen.add(event.slot);
    }
    const result = trace.events.find(e => e.slot === trace.resultSlot);
    if (trace.failure === null ? !integer(trace.output) || result?.phase !== 'value' || result.value !== trace.output :
        typeof trace.failure !== 'string' || trace.output !== null || result !== trace.events.at(-1) ||
        result.phase !== 'fault' || result.value !== trace.failure) invalid();

    // The scalar evaluator unwinds a synchronous demand chain. Only the
    // complete, unhandled fault suffix authenticates these propagation steps.
    let first = trace.events.length;
    if (trace.failure !== null) {
        while (first && trace.events[first-1]?.phase === 'fault' && !trace.events[first-1].handledBy) {
            if (trace.events[first-1].value !== trace.failure) invalid();
            first--;
        }
        if (first === trace.events.length) invalid();
    }
    const events = trace.events.map((e,i) => {
        if (i < first && e.phase === 'fault' && !e.handledBy) invalid();
        const sites = origins[e.slot-1];
        return {...e, ...sites.at(-1), sites, propagated:i > first};
    });
    return {...trace,events};
}

function buildIssue(diagnostic) {
    const {code,line,column,site} = diagnostic;
    const file = site ? (site.document === 0 ? 'caller' : 'library') : 'unmapped source';
    return code + ' at ' + file + ' ' + line + ':' + column;
}

module.exports = {hash, ranges, locations, pairMatches, digest, integer, httpMap, caseReport, componentName, componentReport, inputReport, locate, locateBuild, buildIssue};
