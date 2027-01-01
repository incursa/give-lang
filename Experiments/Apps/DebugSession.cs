// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace Monad.Apps;

/// <summary>
/// A single scheduler owns graph mutation. Its observer runs synchronously at
/// transition boundaries. The debugger can hold admission and publication here
/// without claiming to freeze external providers or undo their side effects.
/// </summary>
internal sealed class DebugSession(string path, string source, TextReader input, TextWriter output)
{
    private sealed class StopRequested : Exception;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private void Send<T>(T message)
    {
        output.WriteLine(JsonSerializer.Serialize(message, Json));
        output.Flush();
    }

    private void Observe(Transition transition)
    {
        Send(transition);
        switch (input.ReadLine())
        {
            case "next": return;
            case "stop" or null: throw new StopRequested();
            default: throw new InvalidDataException("Expected next or stop on the debugger input stream.");
        }
    }

    public async Task<int> Run(Package app, Func<int,int,int,int> eval, IReadOnlyDictionary<string,int> values,
        Settings settings, bool record)
    {
        // The header and sequence points come from the same compilation as eval.
        // Input overrides are visible as configuration, never as completed reads.
        var manifest = app.Manifest with
        {
            Inputs = app.Manifest.Inputs.Select(i => i with { Value = values[i.Name] }).ToArray()
        };
        var map = DebugOrigins.Create(path, source, app.Sites!);
        Send(new { kind = "program", path, source, app.Graph, app.Sites, manifest, settings, recorded = record,
            map.Documents, map.Origins });
        try
        {
            if (record)
            {
                // An interactive stop can change the race between a timer and a
                // cancellation request. Collect one ordinary run before stepping.
                var report = await Runtime.Run(app.Graph, manifest, eval, values, settings);
                foreach (var transition in report.Events) Observe(transition);
            }
            else await Runtime.Run(app.Graph, manifest, eval, values, settings, Observe);
        }
        catch (StopRequested)
        {
            // Runtime.Run's finally drains all providers started by this invocation.
        }
        return 0;
    }
}
