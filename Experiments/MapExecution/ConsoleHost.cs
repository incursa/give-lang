// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

/// <summary>Explicit console authority for one application. Linking checks the
/// complete contract before the caller needs to open either stream.</summary>
public sealed class ConsoleHost
{
    public LinkedEntry Linked { get; }
    public bool ReadsInput { get; }

    private ConsoleHost(LinkedEntry linked, bool readsInput)
    {
        Linked = linked;
        ReadsInput = readsInput;
    }

    public static ConsoleHost Link(EntryPackage package)
    {
        if (package.RecordResults.Count != 0)
            throw new InvalidDataException("Record-result packages require give serve and an explicit route.");
        if (package.Exports is not [var main] || !main.EndsWith(".main", StringComparison.Ordinal))
            throw new InvalidDataException("Expected a single console main.");
        string owner = main[..^5];
        // Linking checks the complete contract before any stream is opened.
        var linked = package.Link([main], [.. ConsoleOperations.All.Select(op =>
            new HostBinding(new("host." + owner + "." + op.Member, op.Inputs, op.Result, op.Effect, op.Resource),
                op.Resource))])[main];
        var signature = linked.Entry;
        if (signature.Output != "int" || signature.Inputs is not ([] or ["text" or "int" or "long" or "bool"]) &&
            !(signature.Inputs is [var inputKind] && Integral.Extended(inputKind)))
            throw new InvalidDataException("Invalid console entry signature.");
        bool reads = ConsoleOperations.ReadsInput(owner, linked.Bindings.Keys);
        if (reads && !signature.Inputs.IsEmpty)
            throw new InvalidDataException("Console input requires main() without a whole-input parameter.");
        return new(linked, reads);
    }

    /// <summary>Start a session with caller-owned streams. Keep the runner for
    /// the lifetime of the input, including a scalar buffered by HasLine.</summary>
    public EntryRunner CreateRunner(Stream? input, Stream output) => CreateRunner(input, output, default);

    public EntryRunner CreateRunner(Stream? input, Stream output, ConsoleCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (ReadsInput) ArgumentNullException.ThrowIfNull(input);
        return new EntryRunner(Linked, new Session(input, output, capabilities).Invoke);
    }

    private sealed class Session(Stream? input, Stream output, ConsoleCapabilities capabilities)
    {
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private readonly ConsoleInput? reader = input == null ? null : new(input);

        public object Invoke(HostBinding binding, object[] values)
        {
            // Only the exact contracts linked above can reach this callback.
            string name = binding.Contract.Name;
            var operation = name.AsSpan(name.LastIndexOf('.') + 1);
            switch (operation)
            {
                case "SupportsStyle": return capabilities.Styled;
                case "SupportsColor": return capabilities.Styled && capabilities.Color;
                case "IsInteractive": return capabilities.Interactive;
                case "GraphemeCount": return ConsoleText.GraphemeCount((string)values[0]);
                case "GraphemeAt": return ConsoleText.GraphemeAt((string)values[0], (int)values[1]);
                case "DisplayWidth": return ConsoleText.DisplayWidth((string)values[0]);
                case "HasLine": return reader!.HasLine;
                case "Read": return reader!.Read();
                case "ReadLine": return reader!.ReadLine();
                case "Write":
                case "WriteLine":
                case "WriteStyled":
                case "WriteLineStyled":
                    var message = (string)values[0];
                    if (values.Length == 2) message = capabilities.Render(message, (string)values[1]);
                    output.Write(Utf8.GetBytes(message));
                    if (operation is "WriteLine" or "WriteLineStyled") output.WriteByte(10);
                    output.Flush();
                    return 0;
                default: throw new InvalidDataException("Unknown console operation.");
            }
        }
    }
}
