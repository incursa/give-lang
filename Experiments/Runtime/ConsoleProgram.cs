// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Monad.Runtime;

/// <summary>Standard streams and process boundary for a compiled Give program.
/// The generated subclass owns the computation, its arguments and its locals.
/// Each invocation has its own instance and borrows the caller's streams.</summary>
public abstract class ConsoleProgram
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private Stream output = null!;
    private ConsoleInput? reader;
    private ConsoleStyle capabilities;
    private string textArgument = "";
    protected string TextArgument() => textArgument;
    protected bool SupportsStyle() => capabilities.Styled;
    protected bool SupportsColor() => capabilities.Color;
    protected bool IsInteractive() => capabilities.Interactive;
    protected int WriteStyled(string message, string style, bool newline) =>
        Write(capabilities.Render(message, style), newline);
    protected int GraphemeCount(string text) => ConsoleUnicode.GraphemeCount(text);
    protected int DisplayWidth(string text) => ConsoleUnicode.DisplayWidth(text);
    protected string GraphemeAt(string text, int index) => ConsoleUnicode.GraphemeAt(text, index);

    private int argument;
    private int exit;
    private bool started;

    // Give failures 1..5 can be observed by the program. A device error
    // survives recovery even when a different operand failed first.
    public const int ReadError = 6, WriteError = 7;
    protected abstract int Evaluate();
    protected static int Remainder(int x, int y) => (int)((long)x % y);
    protected static int Join(int left, int right) =>
        ((left & 255) != 0 ? left & 255 : right & 255) | ((left >> 8) != 0 ? left & ~255 : right & ~255);
    protected int Argument() => argument;
    protected void Exit(int value) => exit = value;
    protected string ReadLine() => reader!.ReadLine();
    protected bool HasLine() => reader!.HasLine;
    protected int Read() => reader!.Read();

    protected int Write(string value, bool newline)
    {
        output.Write(Utf8.GetBytes(value));
        if (newline) output.WriteByte(10);
        output.Flush();
        return 0;
    }

    public int Run(Stream? input, Stream destination, int value, out int result)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (Interlocked.Exchange(ref started, true))
            throw new InvalidOperationException("Use a fresh program instance for each run.");
        argument = value;
        output = destination;
        reader = input == null ? null : new ConsoleInput(input);
        try
        {
            int status = Evaluate();
            result = status == 0 ? exit : 0;
            return status & 255;
        }
        finally
        {
            reader = null;
            output = null!;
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

    protected int LaunchText(string[] args)
    {
        if (args.Length == 1) textArgument = args[0];
        else
        {
            Console.Error.WriteLine("Supply one text argument.");
            return 1;
        }
        return Launch([], false, false);
    }

    protected int Launch(string[] args, bool takesArgument, bool reads)
    {
        using Stream error = Output(2);
        try
        {
            if (args.Length != (takesArgument ? 1 : 0))
                throw new InvalidDataException(takesArgument ? "Supply one integer argument, or - to read it from stdin."
                    : "This program takes no arguments.");
            using Stream? input = reads || (takesArgument && args[0] == "-") ? Input() : null;
            int value = 0;
            if (takesArgument)
            {
                string text = args[0];
                if (text == "-")
                {
                    byte[] bytes = new byte[257];
                    int n = input!.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                    if (n == bytes.Length) throw new InvalidDataException("Expected at most 256 bytes of integer input.");
                    text = Encoding.UTF8.GetString(bytes, 0, n).Trim(' ', '\t', '\n', '\r');
                }
                if (text.Contains('\0') || !int.TryParse(text, NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out value))
                    throw new InvalidDataException("Expected a decimal int in range.");
            }
            using Stream stdout = Output(1);
            capabilities = ConsoleStyle.Terminal(!Console.IsOutputRedirected,
                reads && !Console.IsInputRedirected, Environment.GetEnvironmentVariable("TERM"),
                Environment.GetEnvironmentVariable("NO_COLOR"));
            int status = Run(input, stdout, value, out int result);
            if (status != 0)
                throw new InvalidDataException(status switch
                {
                    1 => "Overflow", 2 => "DivisionByZero", 3 => "Bounds", 4 => "Contract",
                    5 => "InvalidValue", ReadError => "Console read failed.", WriteError => "Console write failed.",
                    _ => "Unknown Console failure."
                });
            if (result is < 0 or > 125) throw new InvalidDataException("Expected a Console exit status of 0 through 125.");
            return result;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            try { error.Write(Utf8.GetBytes(e.Message + "\n")); }
            catch (IOException) { }
            return 1;
        }
    }
}
