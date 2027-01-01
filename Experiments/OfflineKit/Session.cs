// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Offline;

// Both launchers read the ordinary Give wire and use the same checked runner.
// A handoff carries only one entry and never a path to source or a host table.
internal sealed class Session
{
    private readonly ConsoleHost? console;
    private readonly ScalarPlan? scalar;
    public bool IsConsole => console != null;
    public bool TakesInteger { get; }

    private static ConsoleHost Link(EntryPackage package)
    {
        var host = ConsoleHost.Link(package);
        if (host.Linked.Entry.Inputs is not ([] or ["int"])) throw new InvalidDataException(Signatures);
        return host;
    }

    public Session(EntryPackage package)
    {
        console = Link(package);
        TakesInteger = !console.Linked.Entry.Inputs.IsEmpty;
    }

    public Session(byte[] plan)
    {
        var root = JsonElement.Parse(plan, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (root.GetProperty("schema").GetString()?.StartsWith("give.entries.", StringComparison.Ordinal) == true)
        {
            console = Link(EntryPackage.Read(plan));
            TakesInteger = !console.Linked.Entry.Inputs.IsEmpty;
        }
        else
        {
            scalar = ScalarPlan.Read(plan);
            if (scalar.Input is not (null or "int") || scalar.Output != "int")
                throw new InvalidDataException(Signatures);
            TakesInteger = scalar.Input != null;
        }
    }

    public const string Signatures = "Use one Give file with int main() or int main(int n), optionally importing Give.Console.";

    public static byte[] ReadFile(string path, int limit)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Expected a regular file: {path}");
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException($"File too large: {path}");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() >= 0) throw new InvalidDataException($"File changed while reading: {path}");
        return bytes;
    }

    public int Execute(object? input, Stream? stdin, Stream stdout, ConsoleCapabilities capabilities = default)
    {
        if (scalar != null) return (int)ScalarRunner.RunChecked(scalar, input);
        var runner = console!.CreateRunner(console.ReadsInput ? stdin : null, stdout, capabilities);
        int status = (int)runner.RunChecked(TakesInteger ? [input!] : []);
        if (status is < 0 or > 125) throw new InvalidOperationException("Expected a Console exit status of 0 through 125.");
        return status;
    }

    public int Run(string[] args)
    {
        if (args.Length != (TakesInteger ? 1 : 0))
            throw new InvalidDataException(TakesInteger ? "Supply one integer argument, or - to read it from stdin."
                : "This program takes no arguments.");
        object? value = null;
        if (TakesInteger)
        {
            string text = args[0];
            if (text == "-")
            {
                using var pipe = Console.OpenStandardInput();
                var bytes = new byte[257];
                int n = pipe.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                if (n == bytes.Length) throw new InvalidDataException("Expected at most 256 bytes of integer input.");
                text = Encoding.UTF8.GetString(bytes, 0, n).Trim(' ', '\t', '\n', '\r');
            }
            value = Integral.Read("int", text);
        }
        using Stream? stdin = console?.ReadsInput == true ? Input() : null;
        using var stdout = Output(1);
        var terminal = ConsoleCapabilities.Terminal(!Console.IsOutputRedirected, !Console.IsInputRedirected,
            Environment.GetEnvironmentVariable("TERM"), Environment.GetEnvironmentVariable("NO_COLOR"));
        try
        {
            int result = Execute(value, stdin, stdout, terminal);
            if (IsConsole) return result;
            stdout.Write(Encoding.UTF8.GetBytes(Integral.Format(result) + "\n"));
            return 0;
        }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure)
        {
            Error(failure.ToString());
            return 1;
        }
    }

    // Use the wide console API only for actual Windows terminals. The
    // program's byte streams are UTF-8 regardless of the console code page.
    private static Stream Input()
    {
        if (Console.IsInputRedirected) return Console.OpenStandardInput();
        if (!OperatingSystem.IsWindows())
            return new FileStream(new SafeFileHandle(0, ownsHandle: false), FileAccess.Read, bufferSize: 1);

        Console.InputEncoding = Encoding.Unicode;
        return Encoding.CreateTranscodingStream(Console.OpenStandardInput(), Encoding.Unicode, Encoding.UTF8);
    }

    private static Stream Output(int descriptor)
    {
        if (!OperatingSystem.IsWindows()) return new UnixOutput(descriptor);
        bool redirected = descriptor == 1 ? Console.IsOutputRedirected : Console.IsErrorRedirected;
        if (!redirected) Console.OutputEncoding = Encoding.Unicode;
        Stream stream = descriptor == 1 ? Console.OpenStandardOutput() : Console.OpenStandardError();
        return redirected ? stream : Encoding.CreateTranscodingStream(stream, Encoding.Unicode, Encoding.UTF8);
    }

    public static void Info(string message) => WriteLine(1, message);
    public static void Error(string message) => WriteLine(2, message);

    private static void WriteLine(int descriptor, string message)
    {
        using var output = Output(descriptor);
        output.Write(Encoding.UTF8.GetBytes(message + "\n"));
    }

    public static int Launch(Func<int> action)
    {
        try { return action(); }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException
            or InvalidOperationException or KeyNotFoundException or NotSupportedException or JsonException)
        {
            Error(e.Message);
            return 1;
        }
    }
}
