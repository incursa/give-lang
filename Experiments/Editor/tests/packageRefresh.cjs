// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
// Exercise the bidirectional protocol directly. Hold the first refresh reply
// while the server handles edits and fresh full requests on unchanged siblings.
const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {once} = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');
const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');

async function check(support) {
    const proc = spawn('dotnet', [server], {stdio: ['pipe','pipe','inherit']});
    const exit = once(proc, 'exit');
    const reader = new rpc.StreamMessageReader(proc.stdout);
    const writer = new rpc.StreamMessageWriter(proc.stdin);
    const connection = rpc.createMessageConnection(reader, writer);
    let unblock;
    const blocked = new Promise(resolve => { unblock = resolve; });
    const responses = [];
    const write = writer.write.bind(writer);
    writer.write = message => {
        const result = write(message);
        if (message.method === undefined && message.id !== undefined) responses.push(message);
        return result;
    };
    let refresh = 0;
    connection.onRequest('workspace/semanticTokens/refresh', async () => {
        const id = ++refresh;
        if (id === 1) await blocked;
        if (id === 2) throw new rpc.ResponseError(-32603, 'Client temporarily unavailable');
        return null;
    });
    connection.onNotification('textDocument/publishDiagnostics', () => {});
    connection.listen();
    const supplier = {uri: 'file:///shop/Supply.gv', version: 1};
    const consumer = {uri: 'file:///shop/Buy.gv', version: 1};
    const source = 'namespace Supply;public int CountBoxes(int x){return x+1;}';
    const caller = 'namespace Buy;import Supply;public int main(int x){return CountBoxes(x);}';
    const open = (doc,text) => connection.sendNotification('textDocument/didOpen', {
        textDocument:{...doc, languageId:'monadsharp', text}
    });
    const change = text => {
        supplier.version++;
        return connection.sendNotification('textDocument/didChange', {
            textDocument:{...supplier}, contentChanges:[{text}]
        });
    };
    const bind = textDocuments => connection.sendRequest('monadsharp/givePackage', {textDocuments});
    const tokens = async () => (await connection.sendRequest('textDocument/semanticTokens/full',
        {textDocument:consumer})).data;
    // Each RPC is a stream barrier. Avoid assumptions about ordering between
    // a JSON-RPC handler returning a promise and the next message dispatch.
    async function acknowledged(n) {
        if (!support) return;
        while (responses.length < n) await tokens();
        await tokens();
    }
    const timeout = setTimeout(() => proc.kill(), 30000);
    try {
        const capabilities = support == null ? {} : {workspace:{semanticTokens:{refreshSupport:support}}};
        await connection.sendRequest('initialize', {capabilities});
        await connection.sendNotification('initialized', {});
        await open(supplier,source);
        await open(consumer,caller);
        assert.deepEqual(await tokens(), []);
        assert.equal(refresh,0);

        assert.equal((await bind([consumer,supplier])).valid,true);
        const good = await tokens();
        assert.ok(good.length > 0);
        assert.equal(refresh, support ? 1 : 0);
        await change(source.replace('return x','return missing'));
        assert.deepEqual(await tokens(), []);
        await change(source);
        assert.deepEqual(await tokens(), good);
        await change(source + ' ');
        assert.deepEqual(await tokens(), good);
        assert.equal(refresh, support ? 1 : 0, 'do not queue an RPC per edit');
        assert.deepEqual(responses, []);
        unblock();

        await acknowledged(2);
        assert.equal(refresh,support ? 2 : 0,'only one catch-up refresh');
        if (support) {
            assert.equal(responses[0].result,null);
            assert.equal(responses[1].error.code,-32603);
            assert.notEqual(responses[0].id,responses[1].id);
        }
        // Error replies free the pending request, too. A stale bind must
        // neither detach the current package nor trigger another refresh.
        await assert.rejects(bind([consumer,{...supplier, version:1}]), {code:-32801});
        assert.deepEqual(await tokens(),good);
        assert.equal(refresh,support ? 2 : 0);
        await bind([]);
        assert.deepEqual(await tokens(),[]);
        await acknowledged(3);
        assert.equal(refresh,support ? 3 : 0);
        await bind([supplier,consumer]);
        assert.deepEqual(await tokens(),good);
        await acknowledged(4);
        await connection.sendNotification('textDocument/didClose',{textDocument:supplier});
        assert.deepEqual(await tokens(),[]);
        await acknowledged(5);
        assert.equal(refresh,support ? 5 : 0);
        assert.equal(consumer.version,1);
        await connection.sendRequest('shutdown');
        await connection.sendNotification('exit');
        assert.deepEqual(await exit,[0,null]);
    } finally {
        clearTimeout(timeout);
        unblock();
        connection.dispose();
        if (proc.exitCode == null && proc.signalCode == null) proc.kill();
    }
}

(async () => {
    for (const support of [true, false, undefined]) await check(support);
    console.log('PASS package token refresh capability, held acknowledgment, coalescing, errors and detach');
})().catch(error => {console.error(error);process.exitCode=1;});
