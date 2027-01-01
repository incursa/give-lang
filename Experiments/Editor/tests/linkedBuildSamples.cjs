// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Deliberately give both Exercise.gv files the same line, column and UTF-16
// offset for Square(...) and the operation it evaluates. Include CRLF and 📐.
function squares(consoleApp, argument='5', operator='*') {
    const gap = ' '.repeat(argument === '50000' ? 5 : 3);
    const helper = ['namespace MathTools;', '//  📐XY', 'public int Square(int n)', '{',
        '                      return n'+gap+operator+gap+'n;', '}', ''].join('\r\n');
    const choice = argument === 'skip';
    const call = choice ? 'Select(false)' : 'Square(' + argument + ')';
    const main = consoleApp ? [
        'public serial int main() {',
        '    Console.Write("Number? ");',
        '    int input = ParseInt(Console.ReadLine());',
        '    Console.WriteLine("Total: " + (Baseline + Square(input)));',
        '    return 0;',
        '}'
    ] : ['public int main(int input) {', '    return Baseline + Square(input);', '}'];
    const caller = ['namespace Learn;', 'import MathTools;',
        consoleApp ? 'import Give.Console;' : '// pure computation.', '',
        'private const int Baseline = ' + call + ';', '', ...main,
        ...(choice ? ['private int Select(bool large) {', ...(consoleApp ?
            ['    if (large) {','        return Square(50000);','    }'] :
            ['    if (large) { return Square(50000); }']),
            '    return Square(5);', '}'] : []), ''].join('\r\n');
    return {caller,helper};
}

function bins(fault, count=6000, padding=0) {
    const helper = ['namespace MathTools;', 'public int CountBins(int n) {', '    int count = 0;',
        '    for (var i = 0; i < n; i++) { count = count + 1; }',
        '    return count + ' + (fault ? '2147483647' : '0') + ';', '}', ''].join('\n');
    const caller = ['namespace Clerk;', 'import MathTools;',
        ...Array.from({length:padding},(_,i)=>'private const int Pad'+i+' = 1;'),
        'private const int Quantity = CountBins(' + count + ');',
        'public int main(int n) { return Quantity + n; }', ''].join('\n');
    return {caller,helper};
}

function split() {
    const helper = ['namespace MathTools;', 'public int CountCrates(int n) {',
        ...Array.from({length:128},(_,i)=>'    int v' + i + ' = ' + (i ? 'v'+(i-1) : 'n') + ' + 1;'),
        '    return v127;', '}', ''].join('\n');
    const caller = ['namespace Client;', 'import Give.Console;', 'import MathTools;',
        'private const int Base = CountCrates(5);', 'public serial int main() { Console.WriteLine(Base); return 0; }',
        ''].join('\n');
    return {caller,helper};
}

module.exports = {squares,bins,split};
