// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const http = require('node:http');
const {once} = require('node:events');

function post(url,n) {
    const req=http.request(url+'/run',{method:'POST',agent:false,headers:{'Content-Type':'application/json'}});
    let received=false;
    const reply=once(req,'response').then(async ([r])=>{
        received=true;
        let text='';
        for await (const chunk of r) text+=chunk;
        return [r.statusCode,text ? JSON.parse(text) : null];
    });
    reply.catch(()=>{});
    req.end(JSON.stringify({input:n}));
    return {req,reply,received:()=>received};
}

module.exports = {post};
