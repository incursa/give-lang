// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Demo;
using Monad.Runtime;

namespace Dialogue;

// Reuse one shared instance for all clients of the same pair of streams.
internal sealed class Terminal(TextReader input, TextWriter output, bool shared = false)
{
    private readonly ResourceScope? sessions = shared ? new() : null;
    internal const string NamePrompt = "What is your name?";
    internal const string CityPrompt = "Which city are you in?";
    private const string Stream = "stdin";

    public Task<string> Meet(CancellationToken token, Func<string, CancellationToken, Task<string>>? greeting = null) =>
        Session(ct => Conversation.Meet(NamePrompt, CityPrompt, Stream, "en", " from ",
            WriteLine, ReadLine, greeting ?? Greeting, ct), token);

    public Task<int> Pause(CancellationToken token) =>
        Session(ct => Conversation.Pause("Press Enter to continue.", Stream, "Ready.", WriteLine, ReadLine, ct), token);

    private Task<T> Session<T>(Func<CancellationToken, Task<T>> body, CancellationToken token) =>
        sessions == null ? body(token) : sessions.RunAsync(["terminal"], body, token);

    private async Task<int> WriteLine(string message, CancellationToken token)
    {
        await output.WriteLineAsync(message.AsMemory(), token);
        await output.FlushAsync(token);
        return 1;
    }

    private async Task<string> ReadLine(string stream, CancellationToken token)
    {
        if (stream != Stream) throw new InvalidDataException("Unknown input stream.");
        // Console.In can perform a blocking read even via its async API. Yield
        // first so the caller can admit independent work before a person types.
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        return await input.ReadLineAsync(token) ?? throw new EndOfStreamException();
    }

    private static Task<string> Greeting(string locale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(locale == "en" ? "Hello, " : throw new InvalidDataException("Unknown locale."));
    }
}
