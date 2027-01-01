// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {StringDecoder} = require('node:string_decoder');
const {stripVTControlCharacters} = require('node:util');

// The runner still owns the subprocess, timeout, cancellation and byte caps.
// This transient terminal is a plain-text view of its pipes, without a shell.
function giveTerminal(api, name, stdin, stop, capture) {
    const output = new api.EventEmitter();
    const close = new api.EventEmitter();
    const decoder = new StringDecoder('utf8');
    const beforeOpen = [];
    let active = false, ended = false, finished = false;
    let line = '', bytes = 0;
    // A carriage return can arrive at the end of one pipe chunk or paste.
    // Render or submit it immediately and drop only its paired line feed.
    function normalizedLines() {
        let afterCR = false;
        return text => {
            if (!text) return '';
            if (afterCR && text[0] === '\n') text = text.slice(1);
            afterCR = text.endsWith('\r');
            return text.replace(/\r\n?/g,'\n');
        };
    }
    const readLines = normalizedLines(), writeLines = normalizedLines();
    function display(text) {
        if (!text) return;
        if (active) output.fire(text);
        else beforeOpen.push(text);
    }
    function program(text) {
        // Do not interpret application strings as terminal control sequences.
        display(writeLines(text).replace(/[\x00-\x08\x0b-\x1f\x7f-\x9f]/g,'\ufffd').replace(/\n/g,'\r\n'));
    }
    function cancel() {
        if (finished) return;
        ended = true;
        stop(new Error('Give input canceled.'));
    }
    function input(data) {
        if (ended || finished) return;
        let echo = '';
        // Deliver one LF per Enter. A pasted CRLF is a single line break.
        for (const ch of readLines(stripVTControlCharacters(data))) {
            if (ch === '\x03') { cancel(); break; }
            if (ch === '\x04') {
                ended = true;
                if (line) capture?.input(Buffer.byteLength(line));
                stdin.end(line, 'utf8');
                echo += '\r\n';
                break;
            }
            if (ch === '\x7f' || ch === '\b') {
                if (line.length) {
                    const last = line.charCodeAt(line.length - 1);
                    const cut = line.length - (last >= 0xdc00 && last <= 0xdfff ? 2 : 1);
                    bytes -= Buffer.byteLength(line.slice(cut));
                    line = line.slice(0,cut);
                    echo += '\b \b';
                }
                continue;
            }
            if (ch !== '\n' && ch !== '\t' && /[\x00-\x1f\x80-\x9f]/.test(ch)) continue;
            bytes += Buffer.byteLength(ch);
            if (bytes > 1048576 || /[\ud800-\udfff]/u.test(ch)) {
                ended = true;
                stop(new Error('Expected UTF-8 input up to 1 MiB.'));
                break;
            }
            if (ch === '\n') {
                capture?.input(Buffer.byteLength(line)+1);
                stdin.write(line + '\n','utf8');
                line = '';
                echo += '\r\n';
            } else {
                line += ch;
                echo += ch;
            }
        }
        display(echo);
    }
    const pty = {
        onDidWrite:output.event, onDidClose:close.event,
        open() {
            active = true;
            display('Give · Enter submits a line. Ctrl+D ends input. Ctrl+C cancels.\r\n');
            for (const text of beforeOpen) display(text);
            beforeOpen.length = 0;
            if (finished) close.fire();
        },
        handleInput:input,
        close:cancel
    };
    const terminal = api.window.createTerminal({name:'Give · ' + name, pty, isTransient:true});
    terminal.show();
    return {
        write(chunk) { program(decoder.write(chunk)); },
        finish() {
            if (finished) return;
            finished = true;
            program(decoder.end());
            if (active) close.fire();
        }
    };
}

module.exports = {giveTerminal};
