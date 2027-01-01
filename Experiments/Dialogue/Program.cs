// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Dialogue;
using Monad.Runtime;

if (args is ["--test"])
{
    await Checks.Run().WaitAsync(TimeSpan.FromSeconds(15));
    return 0;
}
if (args is not ([] or ["--trace"]))
{
    Console.Error.WriteLine("Use no arguments, --trace or --test.");
    return 1;
}

using var trace = args.Length != 0 ? CallbackTrace.Begin() : null;
string status;
int exit;
try
{
    await new Terminal(Console.In, Console.Out).Meet(CancellationToken.None);
    (status, exit) = ("ok", 0);
}
catch (EndOfStreamException)
{
    (status, exit) = ("eof", 2);
}
catch (Exception error) when (error is IOException or InvalidDataException)
{
    (status, exit) = ("failed", 1);
}

if (trace != null)
    Console.Error.WriteLine(JsonSerializer.Serialize(new { status, events = trace.Snapshot() }, JsonSerializerOptions.Web));
else if (exit != 0)
    Console.Error.WriteLine(exit == 2 ? "Input ended before both answers were received." : "Terminal operation failed.");
return exit;
