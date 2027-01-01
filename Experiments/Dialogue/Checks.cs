// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace Dialogue;

internal static class Checks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static async Task Run()
    {
        await Transcript("Zoë\r\n東京\r\n", "Hello, Zoë from 東京");
        await Transcript("\n\n", "Hello,  from ");
        await Eof("", Terminal.NamePrompt + "\n");
        await Eof("One\n", Terminal.NamePrompt + "\n" + Terminal.CityPrompt + "\n");
        await UnusedRead();
        await OrderedAndIndependent();
        await FailedFlush();
        await CanceledInput();
        Console.WriteLine("PASS 8 dialogue checks including ordered prompts, unused input, overlap, EOF, failure and cancellation");
        await PerMethodControl();
        await SharedConversations();
        await RecoverSession();
        Console.WriteLine("PASS 3 session checks including interleaving control, shared ownership and recovery");
    }

    private static async Task Transcript(string lines, string expected)
    {
        using var input = new StringReader(lines + "next\n");
        using var output = new StringWriter { NewLine = "\n" };
        var answer = await new Terminal(input, output).Meet(default);
        Check(answer == expected && input.ReadLine() == "next", "Wrong answer or extra input consumed");
        Check(output.ToString() == $"{Terminal.NamePrompt}\n{Terminal.CityPrompt}\n{expected}\n", "Wrong transcript");
    }

    private static async Task Eof(string lines, string expected)
    {
        using var input = new StringReader(lines);
        using var output = new StringWriter { NewLine = "\n" };
        try
        {
            await new Terminal(input, output).Meet(default);
            throw new InvalidOperationException("EOF treated as an answer");
        }
        catch (EndOfStreamException) { }
        Check(output.ToString() == expected, "A later prompt or greeting escaped after EOF");
    }

    private static async Task UnusedRead()
    {
        using var input = new StringReader("ignored\nnext\n");
        using var output = new StringWriter { NewLine = "\n" };
        var status = await new Terminal(input, output).Pause(default);
        Check(status == 1 && input.ReadLine() == "next" &&
            output.ToString() == "Press Enter to continue.\nReady.\n", "Unused operations were dropped");
    }

    private sealed class Gate<T>
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<T> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Start(CancellationToken token)
        {
            Started.SetResult();
            return Done.Task.WaitAsync(token);
        }
    }

    private sealed class Input(int count = 2) : TextReader
    {
        private int index;
        public Gate<string?>[] Reads { get; } = [.. Enumerable.Range(0, count).Select(_ => new Gate<string?>())];
        public override ValueTask<string?> ReadLineAsync(CancellationToken token) =>
            new(Reads[Interlocked.Increment(ref index) - 1].Start(token));
    }

    private sealed class Output(int count = 3) : StringWriter
    {
        private int index;
        public Gate<int>[] Flushes { get; } = [.. Enumerable.Range(0, count).Select(_ => new Gate<int>())];
        public override Task FlushAsync(CancellationToken token) =>
            Flushes[Interlocked.Increment(ref index) - 1].Start(token);
    }

    private static async Task OrderedAndIndependent()
    {
        using var trace = CallbackTrace.Begin();
        using var input = new Input();
        using var output = new Output();
        var greeting = new Gate<string>();
        var result = new Terminal(input, output).Meet(default, (_, token) => greeting.Start(token));

        // A fully serial export would stall here. Neither the flush nor the
        // independent lookup may depend on the other one completing.
        await Task.WhenAll(greeting.Started.Task, output.Flushes[0].Started.Task);
        Check(!input.Reads[0].Started.Task.IsCompleted, "Read before first prompt was flushed");
        output.Flushes[0].Done.SetResult(1);
        await input.Reads[0].Started.Task;
        Check(!output.Flushes[1].Started.Task.IsCompleted, "Second prompt before first answer");
        input.Reads[0].Done.SetResult("Ada");
        await output.Flushes[1].Started.Task;
        Check(!input.Reads[1].Started.Task.IsCompleted, "Read before second prompt was flushed");
        output.Flushes[1].Done.SetResult(1);
        await input.Reads[1].Started.Task;
        input.Reads[1].Done.SetResult("Bath");
        Check(!output.Flushes[2].Started.Task.IsCompleted, "Greeting printed before lookup");
        greeting.Done.SetResult("Welcome, ");
        await output.Flushes[2].Started.Task;
        Check(!result.IsCompleted, "Returned before the unconsumed final write finished");
        output.Flushes[2].Done.SetResult(1);
        Check(await result == "Welcome, Ada from Bath", "Independent lookup was ignored");

        var terminal = trace.Snapshot().Where(e => e.Import != "Greeting").Select(e => e.Import + "/" + e.Phase);
        Check(terminal.SequenceEqual(new[] { "WriteLine/start", "WriteLine/ok", "ReadLine/start", "ReadLine/ok",
            "WriteLine/start", "WriteLine/ok", "ReadLine/start", "ReadLine/ok", "WriteLine/start", "WriteLine/ok" }),
            "Terminal callbacks were dropped, overlapped or reordered");
    }

    private static async Task FailedFlush()
    {
        using var input = new StringReader("still here\n");
        using var output = new Output();
        var result = new Terminal(input, output).Meet(default);
        await output.Flushes[0].Started.Task;
        var error = new IOException("Unable to flush");
        output.Flushes[0].Done.SetException(error);
        try { await result; throw new InvalidOperationException("Expected write failure"); }
        catch (IOException failed) when (failed == error) { }
        Check(input.ReadLine() == "still here", "Write failure consumed input");
    }

    private static async Task CanceledInput()
    {
        using var input = new Input();
        using var output = new StringWriter { NewLine = "\n" };
        using var stop = new CancellationTokenSource();
        var result = new Terminal(input, output).Meet(stop.Token);
        await input.Reads[0].Started.Task;
        stop.Cancel();
        try { await result; throw new InvalidOperationException("Expected cancellation"); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token && result.IsCanceled) { }
        Check(output.ToString() == Terminal.NamePrompt + "\n", "Continuation escaped cancellation");
    }

    // Each callback claims the same resource. While A holds its first flush,
    // B queues its first prompt. B therefore enters before A's first read.
    private static async Task PerMethodControl()
    {
        var methods = new ResourceScope();
        var events = new List<string>();
        var held = new Gate<int>();
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> Write(string message, CancellationToken token)
        {
            var call = methods.RunAsync(["terminal"], ct =>
            {
                events.Add(message);
                return message == "Name A" ? held.Start(ct) : Task.FromResult(1);
            }, token);
            if (message == "Name B") queued.SetResult();
            return call;
        }
        Task<string> Read(string stream, CancellationToken token) =>
            methods.RunAsync(["terminal"], _ =>
            {
                events.Add("Read " + stream);
                return Task.FromResult("answer");
            }, token);
        Task<string> Meet(string id) => Demo.Conversation.Meet("Name " + id, "City " + id, id, "en", " from ",
            Write, Read, (_, _) => Task.FromResult("Hello, "), default);

        var first = Meet("A");
        await held.Started.Task;
        var second = Meet("B");
        await queued.Task;
        held.Done.SetResult(1);
        await Task.WhenAll(first, second);
        Check(events.Count == 10 && events[0] == "Name A" && events[1] == "Name B",
            "Method-only control did not expose interleaved prompts");
    }

    private static async Task SharedConversations()
    {
        using var input = new Input(4);
        using var output = new Output(6) { NewLine = "\n" };
        var terminal = new Terminal(input, output, shared: true);
        var first = terminal.Meet(default);
        await output.Flushes[0].Started.Task;
        using var stop = new CancellationTokenSource();
        int lookups = 0;
        var waiter = terminal.Meet(stop.Token, (_, _) =>
        {
            Interlocked.Increment(ref lookups);
            return Task.FromResult("Unexpected, ");
        });
        var second = terminal.Meet(default);
        await stop.CancelAsync();
        try { await waiter; throw new InvalidOperationException("Queued session survived cancellation"); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token && waiter.IsCanceled) { }
        Check(lookups == 0 && !input.Reads[0].Started.Task.IsCompleted &&
            output.ToString() == Terminal.NamePrompt + "\n", "Waiting client touched the terminal");

        using var otherInput = new StringReader("Kim\nOslo\n");
        using var otherOutput = new StringWriter();
        var other = new Terminal(otherInput, otherOutput, shared: true);
        Check(await other.Meet(default) == "Hello, Kim from Oslo", "Unrelated terminal could not progress");

        async Task Finish(int index, string name, string city, Task<string> session)
        {
            int flush = index * 3, read = index * 2;
            await output.Flushes[flush].Started.Task;
            output.Flushes[flush].Done.SetResult(1);
            await input.Reads[read].Started.Task;
            input.Reads[read].Done.SetResult(name);
            await output.Flushes[flush + 1].Started.Task;
            output.Flushes[flush + 1].Done.SetResult(1);
            await input.Reads[read + 1].Started.Task;
            input.Reads[read + 1].Done.SetResult(city);
            await output.Flushes[flush + 2].Started.Task;
            if (index == 0)
                Check(!output.Flushes[3].Started.Task.IsCompleted, "Second session entered before final flush");
            output.Flushes[flush + 2].Done.SetResult(1);
            Check(await session == $"Hello, {name} from {city}", "Answers crossed sessions");
        }

        await Finish(0, "Ada", "Bath", first);
        await Finish(1, "Jo", "Tokyo", second);
        const string prompts = Terminal.NamePrompt + "\n" + Terminal.CityPrompt + "\n";
        Check(output.ToString() == prompts + "Hello, Ada from Bath\n" + prompts + "Hello, Jo from Tokyo\n",
            "Interleaved session transcript");
    }

    private static async Task RecoverSession()
    {
        using var input = new StringReader("ignored\nnext\n");
        using var output = new Output { NewLine = "\n" };
        var terminal = new Terminal(input, output, shared: true);
        var failed = terminal.Meet(default);
        await output.Flushes[0].Started.Task;
        var pause = terminal.Pause(default);
        Check(!output.Flushes[1].Started.Task.IsCompleted, "Pause bypassed Meet ownership");
        var error = new IOException("first prompt failed");
        output.Flushes[0].Done.SetException(error);
        try { await failed; throw new InvalidOperationException("Lost first session failure"); }
        catch (IOException actual) when (actual == error) { }
        foreach (var flush in output.Flushes.Skip(1))
        {
            await flush.Started.Task;
            flush.Done.SetResult(1);
        }
        Check(await pause == 1 && input.ReadLine() == "next" &&
            output.ToString() == Terminal.NamePrompt + "\nPress Enter to continue.\nReady.\n",
            "Session did not recover after failed prompt");
    }
}
