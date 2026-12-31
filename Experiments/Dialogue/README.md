# An ordered conversation

Use the .NET 10 SDK. From this directory, run

```sh
dotnet run -c Release
```

At the first prompt enter a name. At the second enter a city. To use scripted input and see the runtime trace, run

```sh
printf 'Ada\nBath\n' | dotnet run -c Release -- --trace
```

The terminal transcript on standard output is

```text
What is your name?
Which city are you in?
Hello, Ada from Bath
```

With `--trace`, standard error contains a JSON object with `status` and the callback `events`. It includes the export, slot, import, sequence number and phase. Input and result text stay out of this trace. The normal greeting intentionally echoes both answers, so use sample data.

## Why two reads stay in order

In [Meet](Rules/Conversation.msf), both reads use the same input stream. Neither needs the previous answer or the number returned from a write. The [manifest](Rules/Dialogue.msproj.json) declares both ReadLine and WriteLine as `ordered` on one resource named `terminal`. That declaration supplies the missing dependencies.

```text
terminal    WriteLine → ReadLine → WriteLine → ReadLine → WriteLine
               name       name       city       city      greeting
independent Greeting ────────────────────────────────────────┘
```

Each prompt must finish flushing before the next read begins. The final write must finish before the export returns, even though its acknowledgment is unused. The second export, Pause, consumes exactly one line despite ignoring the answer. A terminal read changes the stream position. Declaring it as an ordinary `read` would allow the runtime to omit or overlap it.

Greeting supplies a localized prefix for the answer. It can run independently of the terminal. Its normal implementation returns immediately. A test holds it open while both answers arrive. This illustrates why making the entire conversation serial would lose useful overlap.

## Sharing one reader and writer

The manifest orders operations within one invocation. The CLI owns the streams for one call. A host accepting multiple clients can opt into whole-conversation ownership in [Terminal.cs](Terminal.cs). Reuse one instance for each physical pair of streams.

```csharp
var terminal = new Terminal(reader, writer, shared: true);
var first = terminal.Meet(firstToken);
var second = terminal.Meet(secondToken);
await Task.WhenAll(first, second);
```

Why claim the entire conversation? The control test gives each read and write a separate claim on the same resource. While the first client flushes **Name A**, the second queues **Name B**. Both prompts appear before the first read, even though the individual operations never overlap.

With `shared: true`, the host holds a ResourceScope claim from entry through completion of Meet or Pause, including the final flush. Independent work such as Greeting still runs alongside the terminal operations within Meet. A canceled waiter starts no lookup, writes no prompt and consumes no line. A failed session releases its claim when the export settles. Completed writes and consumed lines remain visible. A host may need to resynchronize a partially completed conversation before admitting another client.

Distinct Terminal instances have independent scopes. Wrapping the same streams twice or writing to them outside this coordinator defeats the guarantee. The generated library and the original .msf program do not change.

## Compare the static plan with a run

From this directory in the research checkout, inspect the plan without invoking any callback.

```sh
dotnet run -c Release --project ../Library -- plan Rules/Dialogue.msproj.json
```

In the extracted preview, use `dotnet ../Tools/Monad.Library.dll plan Rules/Dialogue.msproj.json` instead. In this version of Meet the terminal steps have IDs 6, 7, 8, 9 and 14. Follow `previous` to see their order. The independent greeting lookup at slot 10 has no terminal predecessor. The two `roots` are the computed message at slot 13 and the completed final write at 14. Match the event `slot` in the trace to `activity.id` in the plan. Edits can change these IDs.

## Failure and tests

A blank line is an answer. End of input stops the conversation with exit code 2 and suppresses later prompts. Invalid arguments and handled I/O or data failures return 1. Completed writes remain visible. The host uses the console's native interrupt behavior. The cooperative cancellation test uses a controlled reader.

```sh
dotnet run -c Release -- --test
```

The checks run generated CIL against Unicode and blank input, EOF at either prompt, an ignored read, held reads and writes, a failed flush and cancellation. Three further session checks contrast method-only exclusion with two complete transcripts, a canceled waiter, a separate terminal and recovery after a failed flush. Explicit gates verify order and independent admission. A timeout catches stalls without asserting a particular duration.
