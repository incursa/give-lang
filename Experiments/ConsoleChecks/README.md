# Give.Console contract checks

Run from the checkout root with .NET 10 and Python 3 on a POSIX host.

```sh
dotnet build Experiments/ConsoleChecks -c Release -m:2 -nr:false
dotnet Experiments/ConsoleChecks/bin/Release/net10.0/ConsoleChecks.dll
python3 -B Experiments/ConsoleChecks/check.py
./give test Experiments/ConsoleChecks/Prompt.gv
printf 'Ada\r\n23\n' | ./give run Experiments/ConsoleChecks/Prompt.gv -
```

The last command writes exactly `Name? Count? Ada: 23` with no final newline.
The Python check holds the input pipe open and waits for each prompt before
answering. [Prompt.gv](Prompt.gv) uses a serial main so an invalid count
prevents the independent name output. In an ordinary main, console calls
are ordered together and pure conversions follow the usual demand rules.

## Source and bytes

Use `import Give.Console;` with a public int main. Only main may perform
console effects. Output calls are statements. Read operations return values.

| Operation | Semantics |
| --- | --- |
| `Console.Write(value)` | Write UTF-8 verbatim and flush. No automatic separator. |
| `Console.WriteLine(value)` | Write the same text, append one LF byte, then flush. |
| `Console.WriteLine()` | Write and flush a single LF. |
| `Console.HasLine()` | Blocking lookahead for one scalar. True even for an empty line, false at EOF. Repeated probes preserve the scalar. |
| `Console.Read()` | Return one Unicode scalar as int, or −1 at EOF. This reads text, independent of keyboard or terminal events. |
| `Console.ReadLine()` | Consume through one terminator and return the preceding text, including an empty string for a blank line. Return a final unterminated nonempty line once. EOF with no remaining text fails with InvalidValue. |

All reads share one cursor. CR, LF and CRLF each yield one LF. CR submits
immediately and an optional following LF is skipped on the next demand.
Other scalars, including NUL, BOM and combining marks, are preserved. Each
ReadLine payload is limited to 1 MiB of UTF-8 excluding the terminator.
Malformed UTF-8 and oversized payloads fail with InvalidValue. Earlier writes
remain visible. I/O errors propagate separately from language value failures.

Text, int, long, extended integers, bit, char and bool use the same format as
interpolation. Use `ParseInt(Console.ReadLine())` for canonical signed decimal
int. Invalid syntax and out-of-range int input fail with InvalidValue.
Narrowing a parsed int to byte is checked and can fail with Overflow.

On Unix, use **LF between commands sharing an input file or pipe**. After
`ReadLine()` consumes an LF, the next command can read the next line.
CR submits immediately, even when the sender keeps the pipe open. The same
program skips a following LF on its next read. If it exits at CR, the LF
in a CRLF pair remains unread and can appear as an empty line to the next
command. `HasLine()` takes one scalar into the current program, and a
whole-input parameter consumes the stream.

The .NET runner advances shared output positions for each write, including
prompts before a failure. Closing a prompt's output pipe fails the write
before the program can read the answer.

## Authority and compatibility

Pass `-` for stdin or a file name for recorded input. Omitting the input on
`give run` still supplies /dev/null. A main parameter consumes the existing
single whole input and excludes console reads. A nullary output-only program
does not open the input. [Legacy.json](Legacy.json) pins the exact
`give.entries.v1` package and its `give.computation.v1` body for the Legacy
source in [Program.cs](Program.cs). A reader must reject a body with a
different schema prefix even if the outer package is valid.

ConsoleHost.Link accepts a single console main. The [portable console extension](../ConsolePortable/README.md) adds style,
capability and pure Unicode operations. The original five operations use
exact ordered contracts under `host.<namespace>.Console.` on the common
ungrouped `stdout` receiver. Write and WriteLine take text and have a hidden
int receipt. Read, ReadLine and HasLine have zero inputs and return int, text
and bool respectively. An older WriteLine-only host rejects new requirements.
The model grants no authority on its own. Hosts can refuse the link.

Linking performs no I/O. CreateRunner borrows the streams for a session.
Keep one runner per input cursor. A synchronous read can block until input
or EOF. A failed write or flush prevents later ordered reads. The runner
does not roll back bytes or sanitize terminal control characters.

[Style.gv](Style.gv) demonstrates a pure formatter over a trusted literal.
The caller explicitly chooses ANSI foreground color or plain text with a
bool. The example assumes a default foreground and restores that default.
There is no implicit terminal detection or markup interpretation. A browser
host could instead render separate styled text spans. This check covers
the .NET byte-stream host only.
