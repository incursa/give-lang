// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// GIVECOL1 data only. Load frozen.js first. The caller approves the table
// pin, every ordered reference and the independent schema of each slot.
(() => {
    "use strict";
    const {load:loadTable,LimitError} = globalThis.GiveFrozen;
    const MiB = 1 << 20, header = 44;
    const defaults = Object.freeze({count:MiB, bytes:16*MiB, totalCount:2*MiB, totalBytes:32*MiB});
    const encoder = new TextEncoder();
    const decoder = new TextDecoder("utf-8",{fatal:true,ignoreBOM:true});
    const hex = b => Array.from(b,n=>n.toString(16).padStart(2,"0")).join("");
    const sha = async b => hex(new Uint8Array(await crypto.subtle.digest("SHA-256",b)));
    const identity = (...parts) => sha(encoder.encode(["give.frozen.type.v1",...parts].join("\0")));
    const widths = new Map([["bool",1],["bit",1],["char",4],["byte",1],["sbyte",1],
        ["short",2],["ushort",2],["int",4],["uint",4],["long",8],["ulong",8],
        ["bytes",0],["text",0],["lines",0]]);
    const signed = new Set(["sbyte","short","int","long"]);
    const typed = Object.getPrototypeOf(Uint8Array.prototype);
    const getter = k => Object.getOwnPropertyDescriptor(typed,k).get;
    function octets(value) {
        if (getter(Symbol.toStringTag).call(value) !== "Uint8Array") throw new TypeError("Expected Uint8Array.");
        return new Uint8Array(getter("buffer").call(value),getter("byteOffset").call(value),getter("length").call(value));
    }
    function check(ok,message) { if (!ok) throw new Error(message); }
    function exact(value,keys) {
        if (!value || typeof value !== "object" || Array.isArray(value) ||
            Reflect.ownKeys(value).length !== keys.length || !keys.every(k=>Object.hasOwn(value,k)))
            throw new TypeError("Wrong collection fields.");
    }
    const digest = s => typeof s === "string" && /^[0-9a-f]{64}$/.test(s);

    // Parse the approved port itself. No field types, offsets or assertions
    // about producer predicates come from the payload.
    function record(port,producer,names) {
        const split = port.indexOf("@"), owner = port.slice(split);
        check(split >= 7 && split <= 65536 && port.startsWith("record.") &&
            owner.length <= 206 && /^@unit\.[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*$/.test(owner),
            "Invalid record owner or descriptor.");
        const token = /[A-Za-z_]\w{0,199}/y;
        let pos = 7;
        function label() {
            token.lastIndex = pos;
            const match = token.exec(port);
            check(match,"Invalid record label.");
            pos = token.lastIndex;
            return match[0];
        }
        function product(depth) {
            check(depth <= 32,"Record depth exceeded.");
            const start = pos, name = label(), fields = [], keys = new Set();
            while (port[pos] === ".") {
                pos++;
                const key = label();
                check(!keys.has(key) && port[pos++] === ".","Invalid record field.");
                keys.add(key);
                let type;
                if (port[pos] === "(") {
                    pos++;
                    type = product(depth+1);
                    check(port[pos++] === ")","Unclosed record.");
                } else {
                    const leaf = label();
                    check(widths.has(leaf),"Invalid record leaf.");
                    type = {port:leaf};
                }
                fields.push([key,type]);
            }
            const layout = "record."+port.slice(start,pos)+owner;
            const key = owner+"\0"+name;
            check(fields.length && (!names.has(key) || names.get(key) === layout),"Conflicting record layout.");
            names.set(key,layout);
            check(names.size <= 1024,"Too many producer layouts.");
            return {port:layout,producer,fields};
        }
        const result = product(1);
        check(pos === split,"Trailing record data.");
        return result;
    }

    function declarations(schemas) {
        const producers = new Map();
        function shape(value) {
            const port = value?.port;
            if (widths.has(port)) {
                exact(value,["port"]);
                return {port};
            }
            exact(value,["port","producer"]);
            const producer = value.producer;
            check(typeof port === "string" && port.length <= 65742 && digest(producer),"Invalid record shape.");
            if (!producers.has(producer)) producers.set(producer,{names:new Map(),shapes:new Map()});
            const {names,shapes} = producers.get(producer);
            if (!shapes.has(port)) shapes.set(port,record(port,producer,names));
            return shapes.get(port);
        }
        return Array.from({length:schemas.length},(_,i)=>{
            const s = schemas[i];
            const kind = s?.kind;
            check(["Array","Set","Map"].includes(kind),"Unknown collection kind.");
            exact(s,kind === "Map" ? ["kind","item","value"] : ["kind","item"]);
            return {kind,item:shape(s.item),value:kind === "Map" ? shape(s.value) : null};
        });
    }

    function minimum(t) {
        if (!t) return 0;
        if (!t.fields) return widths.get(t.port) || 4; // Variable leaves start with an int32.
        return t.fields.reduce((n,[,child])=>n+minimum(child),0);
    }

    function compare(left,right) {
        const n = Math.min(left.length,right.length);
        for (let i=0;i<n;i++) if (left[i] !== right[i]) return left[i]-right[i];
        return left.length-right.length;
    }

    // Encode a search key with the same LE prefixes as a stored item.
    // A well-formed scalar text/lines input can exceed the storage bound.
    function needle(type,key) {
        const parts = [];
        let size = 0;
        function put(bytes) {
            size += bytes.length;
            check(size <= 4*MiB,"Oversized record key.");
            parts.push(bytes);
        }
        function length(n) {
            const b = new Uint8Array(4);
            new DataView(b.buffer).setInt32(0,n,true);
            return b;
        }
        function text(s) {
            check(typeof s === "string" && s.length <= MiB && !/[\uD800-\uDFFF]/u.test(s),"Invalid text key.");
            return encoder.encode(s);
        }
        function write(t,v) {
            if (t.fields) {
                exact(v,["port","producer","fields"]);
                check(t.port === v.port && t.producer === v.producer,"Wrong record key identity.");
                const fields = v.fields;
                exact(fields,t.fields.map(([k])=>k));
                for (const [k,child] of t.fields) write(child,fields[k]);
                return;
            }
            const p = t.port, width = widths.get(p);
            if (width) {
                const b = new Uint8Array(8);
                if (p === "bool") {
                    check(typeof v === "boolean","Expected Boolean key.");
                    b[0] = Number(v);
                } else if (p === "char") {
                    check(typeof v === "string" && v.length && v.length <= 2 && !/[\uD800-\uDFFF]/u.test(v) &&
                        String.fromCodePoint(v.codePointAt(0)) === v,"Invalid char key.");
                    new DataView(b.buffer).setInt32(0,v.codePointAt(0),true);
                } else {
                    const bits = p === "bit" ? 1 : width*8;
                    const fit = signed.has(p) ? BigInt.asIntN : BigInt.asUintN;
                    check(typeof v === "bigint" && fit(bits,v) === v,"Invalid integer key.");
                    new DataView(b.buffer).setBigUint64(0,v,true);
                }
                put(b.subarray(0,width));
                return;
            }
            const chunks = [];
            let bytes = 0;
            if (p === "lines") {
                check(Array.isArray(v) && v.length <= 65536,"Invalid lines key.");
                let units = 0;
                const count = v.length;
                for (let i=0;i<count;i++) {
                    const line = v[i];
                    check(typeof line === "string" && (units += line.length) <= MiB,"Oversized lines key.");
                    const data = text(line);
                    bytes += 4+data.length;
                    if (bytes <= MiB) chunks.push(length(data.length),data);
                }
            } else {
                const data = p === "text" ? text(v) : octets(v);
                bytes = data.length;
                if (bytes <= MiB) chunks.push(p === "bytes" && t !== type ? data.slice() : data);
            }
            if (bytes > MiB && t === type && p !== "bytes") return false;
            check(bytes <= MiB,"Oversized leaf key.");
            put(length(bytes));
            for (const data of chunks) put(data);
        }
        if (write(type,key) === false) return null;
        const result = new Uint8Array(size);
        let pos = 0;
        for (const part of parts) { result.set(part,pos); pos+=part.length; }
        return result;
    }

    function open({kind,item,value,view,count,typeId}) {
        const bytes = new Uint8Array(view.count);
        view.copyTo(bytes);
        const words = new DataView(bytes.buffer);
        const starts = new Uint32Array(count+1);
        const values = value && new Uint32Array(count);
        let pos = header;
        function take(n,end) {
            check(n >= 0 && n <= end-pos,"Truncated or invalid collection extent.");
            const start = pos;
            pos += n;
            return start;
        }
        function read(t,end,emit) {
            if (t.fields) {
                if (!emit) {
                    for (const [,child] of t.fields) read(child,end,false);
                    return;
                }
                const entries = t.fields.map(([k,child])=>[k,read(child,end,true)]);
                return {port:t.port,producer:t.producer,fields:Object.fromEntries(entries)};
            }
            const p = t.port, width = widths.get(p);
            if (width) {
                const start = take(width,end);
                if (p === "bool" || p === "bit") {
                    check(bytes[start] <= 1,"Noncanonical bit or bool.");
                    if (emit) return p === "bool" ? !!bytes[start] : BigInt(bytes[start]);
                } else if (p === "char") {
                    const n = words.getInt32(start,true);
                    check(n >= 0 && n <= 0x10ffff && (n < 0xd800 || n > 0xdfff),"Invalid Unicode scalar.");
                    if (emit) return String.fromCodePoint(n);
                } else if (emit) {
                    let n = 0n;
                    for (let i=width-1;i>=0;i--) n = n*256n+BigInt(bytes[start+i]);
                    return signed.has(p) ? BigInt.asIntN(width*8,n) : n;
                }
                return;
            }
            const n = words.getInt32(take(4,end),true);
            check(n <= MiB,"Oversized frozen leaf.");
            const start = take(n,end);
            if (p === "text") return decoder.decode(bytes.subarray(start,pos));
            if (p === "bytes") return emit ? bytes.slice(start,pos) : undefined;
            const lines = emit ? [] : undefined;
            const stop = pos;
            pos = start;
            for (let i=0;pos<stop;i++) {
                check(i < 65536,"Too many frozen lines.");
                const length = words.getInt32(take(4,stop),true);
                const at = take(length,stop);
                const line = decoder.decode(bytes.subarray(at,pos));
                if (emit) lines.push(line);
            }
            return lines;
        }
        const key = i => bytes.subarray(starts[i],values ? values[i] : starts[i+1]);
        for (let i=0;i<count;i++) {
            starts[i] = pos;
            read(item,Math.min(bytes.length,pos+4*MiB),false);
            starts[i+1] = pos;
            if (values) values[i] = pos;
            if (i && kind !== "Array") check(compare(key(i-1),key(i)) < 0,"Unordered or duplicate keys.");
            if (value) read(value,Math.min(bytes.length,pos+4*MiB),false);
        }
        starts[count] = pos;
        check(pos === bytes.length,"Trailing collection data.");
        function index(i) {
            if (!Number.isInteger(i) || i < 0 || i >= count)
                throw Object.assign(new RangeError("Invalid collection index."),{code:3n});
        }
        function keyed() { if (kind === "Array") throw new TypeError("An array has no keys."); }
        function at(i) {
            index(i);
            pos = values ? values[i] : starts[i];
            return read(value ?? item,starts[i+1],true);
        }
        function keyAt(i) {
            keyed();
            index(i);
            pos = starts[i];
            return read(item,values ? values[i] : starts[i+1],true);
        }
        function find(k) {
            keyed();
            const encoded = needle(item,k);
            if (!encoded) return -1;
            let lo = 0, hi = count;
            while (lo < hi) {
                const mid = (lo+hi)>>>1, order = compare(key(mid),encoded);
                if (order === 0) return mid;
                if (order < 0) lo = mid+1;
                else hi = mid;
            }
            return -1;
        }
        return Object.freeze({kind,typeId,count,at,keyAt,contains:k=>find(k)>=0,
            tryGet(k) { const i=find(k); return i<0 ? null : at(i); }});
    }

    // GiveFrozen deliberately hides backing offsets. Check overlaps using a
    // separately authenticated directory snapshot, never mutable input rows.
    async function disjoint(frame,table,slots) {
        if (slots.size < 2) return;
        const base = 16+40*table.blobCount;
        const bytes = frame.slice(0,base+112*table.bindingCount);
        check(await sha(bytes) === table.pin,"Changed frozen directory.");
        const data = new DataView(bytes.buffer);
        const ranges = [];
        for (const {slot,view} of slots.values()) {
            const row = base+112*slot;
            const blob = bytes.subarray(row+64,row+96);
            const start = Number(data.getBigInt64(row+96,true));
            ranges.push({blob,start,end:start+view.count});
        }
        ranges.sort((a,b)=>compare(a.blob,b.blob) || a.start-b.start);
        for (let i=1;i<ranges.length;i++) {
            const a=ranges[i-1], b=ranges[i];
            check(compare(a.blob,b.blob) || a.end <= b.start,"Overlapping collection windows.");
        }
    }

    async function load(frame,pin,expected,schemas,limits={}) {
        if (!limits || typeof limits !== "object" || Array.isArray(limits)) throw new TypeError("Invalid limits.");
        const policy = {...defaults};
        for (const key of Reflect.ownKeys(limits)) {
            if (key === "table") continue;
            const n = limits[key];
            if (!Object.hasOwn(defaults,key) || !Number.isSafeInteger(n) || n < 0)
                throw new TypeError("Invalid collection limit.");
            policy[key]=n;
        }
        function allow(key,n) {
            if (n > policy[key]) throw new LimitError(key,n,policy[key]);
        }
        check(Array.isArray(schemas) && Array.isArray(expected) && schemas.length === expected.length &&
            schemas.length <= 65536,"Expected one schema and reference per collection.");
        const types = declarations(schemas);
        const input = octets(frame);
        const table = await loadTable(input,pin,expected,limits.table);

        // Recompute each distinct schema commitment from the trusted definition.
        const ids = new Map();
        async function schemaId({kind,item,value}) {
            function shapeId(t) {
                const scope = t.producer ? "package."+t.producer : "scalar";
                return identity("owned-tree-le.v1",scope,t.port);
            }
            return identity("collection-le.v1",kind,await shapeId(item),value ? await shapeId(value) : "");
        }
        const slots = new Map(), ordered = [];
        let totalBytes = 0, totalCount = 0;
        for (let i=0;i<table.bindingCount;i++) {
            const ref = table.referenceAt(i), type = types[i];
            const {kind,item,value} = type;
            const name = [kind,item.port,item.producer,value?.port,value?.producer].join("\0");
            if (!ids.has(name)) ids.set(name,await schemaId(type));
            check(ref.typeId === ids.get(name),"Wrong collection schema at slot "+i+".");
            ordered.push(ref.id);
            if (slots.has(ref.id)) continue;
            const view = table.resolve(i,ref);
            check(view.count >= header && view.count <= 64*MiB,"Invalid collection extent.");
            allow("bytes",view.count);
            const h = view.slice(0,header).toArray();
            check(String.fromCharCode(...h.subarray(0,8)) === "GIVECOL1" &&
                hex(h.subarray(8,40)) === ref.typeId,"Wrong collection header.");
            const count = new DataView(h.buffer).getInt32(40,true);
            check(count >= 0 && count <= MiB && count*(minimum(item)+minimum(value)) <= view.count-header,
                "Invalid collection count.");
            allow("count",count);
            allow("totalCount",totalCount+=count);
            allow("totalBytes",totalBytes+=view.count);
            slots.set(ref.id,{...type,slot:i,view,count,typeId:ref.typeId});
        }
        await disjoint(input,table,slots);
        // All headers and budgets passed before any row index is allocated.
        for (const [id,entry] of slots) slots.set(id,open(entry));
        return Object.freeze(ordered.map(id=>slots.get(id)));
    }
    globalThis.GiveCollections = Object.freeze({load,defaults});
})();
