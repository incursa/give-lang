// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using LocalRequests;

try
{
    using var source = Console.OpenStandardInput();
    var input = new Commands(source);
    if (args is ["--package", var action, .. var options]) await PackageCases.Run(action, options, source);
    else if (args is ["--folder-component", var entry, var component, .. var dependencies])
        PackageCases.TestComponent(entry, component, dependencies);
    else if (args is ["--folder-test", var caller, .. var helpers]) await PackageCases.Bound(caller, helpers);
    else if (args is ["--folder-run", var root, .. var libraries]) await PackageCases.RunBound(root, libraries, "-", source);
    else if (args is ["--editor"]) await Demo.Run(input);
    else if (args.Length is 1 or 2 && (args.Length == 1 || args[1] is "--lose-reply" or "--drop-write"))
        await Terminal.Run(args[0], args.Length == 1 ? null : args[1], input);
    else throw new ArgumentException("Expected application.json [--lose-reply|--drop-write].");
    return 0;
}
catch (Exception error) when (error is not OutOfMemoryException)
{
    Console.Error.WriteLine("Local request stopped. " + error.Message.Split('\n')[0]);
    return 1;
}

namespace LocalRequests
{
    // Read a bounded ASCII command. An oversized line is discarded as a
    // unit. EOF can close a session but can never authorize a partial write.
    internal sealed class Commands(Stream input)
    {
        private readonly byte[] buffer = new byte[4096];
        private int cursor, end;

        internal async Task<string?> Read(int limit)
        {
            var line = new StringBuilder();
            bool invalid = false;
            while (true)
            {
                if (cursor == end)
                {
                    end = await input.ReadAsync(buffer);
                    cursor = 0;
                    if (end == 0)
                    {
                        if (invalid || line.Length != 0) throw new InvalidDataException("Incomplete command.");
                        return null;
                    }
                }
                byte ch = buffer[cursor++];
                if (ch == '\n') return invalid ? "" : line.ToString().TrimEnd('\r');
                if (line.Length >= limit || ch is < 32 and not 13 or > 126 ||
                    line.Length != 0 && line[^1] == '\r') invalid = true;
                else if (!invalid) line.Append((char)ch);
            }
        }

        internal static void Reply(object value) =>
            Console.WriteLine(JsonSerializer.Serialize(value, JsonSerializerOptions.Web));
    }
}
