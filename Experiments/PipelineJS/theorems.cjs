// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// node Experiments/PipelineJS/theorems.cjs [ordinal|progressions|rates|keep|lemma|use] > model.json
// Construct the neutral wire directly. Proof checking belongs to the consumer.
const assert = require("node:assert/strict");
const variable = (name,type) => ({op:"Var",type,args:[],name});
function integer(number) {
    assert(Number.isInteger(number) && number >= -2147483648 && number <= 2147483647);
    return {op:"Const",type:"int",args:[],number};
}
function binary(op,type,left,right) {
    return (a,b) => {
        assert.equal(a.type,left,op);
        assert.equal(b.type,right,op);
        return {op,type,args:[a,b]};
    };
}
const read = binary("ColumnGet.int","int","int[]","int");
const bounds = binary("InBounds","bool","int[]","int");
const add = binary("Add","int","int","int");
const eq = binary("Eq","bool","int","int");
function every(column,name,predicate) {
    assert.equal(column.type,"int[]");
    const body = predicate(variable(name,"int"));
    assert.equal(body.type,"bool");
    return {op:"ForAll",type:"bool",args:[column,body],name};
}
function step(kind,references,args,lemma) {
    const result = {kind,references,arguments:args};
    if (lemma !== undefined) result.lemma = lemma;
    return result;
}
function theorem(name,signature,derive,rewrite="forward") {
    const parameters = Object.entries(signature).map(([name,type])=>({name,type}));
    const {premises,conclusion,steps} = derive(...parameters.map(p=>variable(p.name,p.type)));
    return {name,parameters,premises,conclusion,steps,rewrite};
}

// Apply the same row formula once to the bound index and once to the
// caller's index. The proof cites the quantified premise and the bounds.
function lookup(column,index,binder,formula,lemma) {
    const claim = i=>eq(read(column,i),formula(i));
    const proof = lemma ? step("Use",[0,1],[column,index],lemma)
                        : step("Instantiate",[0,1],[index]);
    return {premises:[every(column,binder,claim),bounds(column,index)],
        conclusion:claim(index),steps:[proof]};
}
const identity = i=>i;
const ordinal = theorem("Give.Collections.OrdinalRead",{c:"int[]",i:"int"},
    (c,i)=>lookup(c,i,"j",identity));
function progressions(namespace) {
    return [
        theorem(namespace + ".DoubleRate",{rates:"int[]",x:"int"},
            (rates,x)=>lookup(rates,x,"row",i=>add(i,i))),
        theorem(namespace + ".ShiftedRate",{rates:"int[]",x:"int"},
            (rates,x)=>lookup(rates,x,"row",i=>add(i,integer(7))))
    ];
}
const keep = theorem("Check.Arithmetic.KeepLeft",{x:"int"},x=>({
    premises:[],conclusion:eq(add(x,integer(0)),x),steps:[step("AddZero",[],[x])]
}));
const lemma = theorem("Check.Rows.ReadLemma",{c:"int[]",i:"int"},
    (c,i)=>lookup(c,i,"j",identity),"none");
const use = theorem("Check.Reuse.ViaLemma",{data:"int[]",key:"int"},
    (data,key)=>lookup(data,key,"j",identity,"Check.Rows.ReadLemma"));

const examples = {ordinal:[ordinal],progressions:progressions("Give.Progressions"),
    rates:progressions("Give.Rates"),keep:[keep],lemma:[lemma],use:[lemma,use]};
function encode(which) {
    if (!Object.hasOwn(examples,which)) throw new Error("Expected ordinal, progressions, rates, keep, lemma or use.");
    return Buffer.from(JSON.stringify({schema:"give.theorems.v1",theorems:examples[which]}),"utf8");
}
if (require.main === module) {
    if (process.argv.length > 3) throw new Error("Expected one example name.");
    process.stdout.write(encode(process.argv[2] ?? "ordinal"));
}
module.exports = {encode};
