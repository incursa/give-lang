// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Streams;

/// <summary>A synchronous, bounded transfer over two exclusively borrowed streams.
/// No paths, ambient console, user-supplied packages or arbitrary host callbacks.</summary>
public static class FramePump
{
    public const int MaxPayload = (1 << 20) - 3; // Allow for the longest supported size prefix.
    public const int MaxFrames = 65536;
    private const int Block = 16384;
    public readonly record struct Result(int Frames, long PayloadBytes, bool EndOfInput);
    private static readonly Lazy<EntryPackage> Application = new(Build);

    private static EntryPackage Build()
    {
        static SourceText Source(string name)
        {
            using var data = typeof(FramePump).Assembly.GetManifestResourceStream("Streams." + name + ".gv")
                ?? throw new InvalidDataException("Missing embedded Give source " + name);
            using var reader = new StreamReader(data);
            return new(reader.ReadToEnd(), name + ".gv");
        }
        var app = new GivePackage([Source("VarInt"), Source("Chunked"), Source("Frames"), Source("Transfer")],
            entries: ["Transfer.CopyFrame", "Transfer.Flush"], recordEntries: ["Transfer.Next"]);
        return EntryPackage.Read(app.Model.Write());
    }

    // Declare capabilities independently of the artifact. Link validates even
    // dormant calls, exact types, effects, receiver and absence of groups.
    internal static ImmutableDictionary<string, LinkedEntry> Bind(EntryPackage app)
    {
        static HostBinding Allow(string name, string output, params string[] inputs) =>
            new(new("host.Transfer." + name, [.. inputs], output, Effect.Ordered, "channel"), "channel");
        return app.Link(["Transfer.Next", "Transfer.CopyFrame", "Transfer.Flush"], [
            Allow("PrefixByte", "bytes"), Allow("ReadExact", "bytes", "int"),
            Allow("WriteExact", "int", "bytes"), Allow("FlushOutput", "int")
        ]);
    }

    public static Result Copy(Stream input, Stream output, int frameLimit, int maximum,
        bool flush = false, bool fullyChecked = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (frameLimit is < 0 or > MaxFrames) throw new ArgumentOutOfRangeException(nameof(frameLimit));
        if (maximum is < 0 or > MaxPayload) throw new ArgumentOutOfRangeException(nameof(maximum));
        if (ReferenceEquals(input, output)) throw new ArgumentException("Use distinct streams.");
        token.ThrowIfCancellationRequested();
        if (!input.CanRead || !output.CanWrite) throw new ArgumentException("Expected readable input and writable output.");
        var linked = Bind(Application.Value);
        var next = new EntryRunner(linked["Transfer.Next"], Invoke);
        var copy = new EntryRunner(linked["Transfer.CopyFrame"], Invoke);
        var finish = new EntryRunner(linked["Transfer.Flush"], Invoke);
        object Run(EntryRunner entry, params object[] args) =>
            fullyChecked ? entry.RunChecked(args, token) : entry.Run(args, token);

        int frames = 0;
        long payloadBytes = 0;
        bool eof = false;
        byte[] pending = [];
        while (frames < frameLimit)
        {
            var header = ((PublishedRecord)Run(next, pending, maximum)).Fields;
            if ((bool)header["end"]) { eof = true; break; }
            pending = (byte[])header["pending"];
            if (!(bool)header["complete"]) continue;
            int length = (int)header["length"];
            Run(copy, length, maximum);
            frames++;
            payloadBytes += length;
        }
        if (flush) Run(finish);
        token.ThrowIfCancellationRequested();
        return new(frames, payloadBytes, eof);

        object Invoke(HostBinding binding, object[] values)
        {
            token.ThrowIfCancellationRequested();
            switch (binding.Contract.Name)
            {
                case "host.Transfer.PrefixByte":
                    byte[] one = new byte[1];
                    return Read(one, 0, 1) == 0 ? Array.Empty<byte>() : one;
                case "host.Transfer.ReadExact":
                    int count = (int)values[0];
                    if (count < 0 || count > maximum) throw new InvalidDataException("Read exceeds payload limit.");
                    var result = new byte[count];
                    for (int offset = 0; offset < count;)
                    {
                        int n = Read(result, offset, Math.Min(Block, count - offset));
                        if (n == 0) throw new EndOfStreamException("Truncated frame payload.");
                        offset += n;
                    }
                    return result;
                case "host.Transfer.WriteExact":
                    var data = (byte[])values[0];
                    if (data.Length > maximum + 3) throw new InvalidDataException("Write exceeds wire limit.");
                    for (int offset = 0; offset < data.Length; offset += Block)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(data, offset, Math.Min(Block, data.Length - offset));
                        token.ThrowIfCancellationRequested();
                    }
                    return data.Length;
                case "host.Transfer.FlushOutput":
                    output.Flush();
                    return 0;
                default: throw new InvalidDataException("Unexpected stream invocation.");
            }
        }

        int Read(byte[] data, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            int n = input.Read(data, offset, count);
            token.ThrowIfCancellationRequested();
            if (n < 0 || n > count) throw new IOException("Invalid stream read count.");
            return n;
        }
    }
}
