// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Monad.Compiler;
using Monad.MapExecution;
using static Monad.Library.ReplayFiles;

namespace Monad.Library;

// Capture a single verified link and one scalar demand history in memory.
// File paths and editable text are not a source of authority for a later run.
internal static class LinkedTraceCommand
{
    private static int Input(string path)
    {
        using var file = path == "-" ? Console.OpenStandardInput() : File.OpenRead(path);
        byte[] buffer = new byte[(1 << 20) + 1];
        int count = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (count == buffer.Length) throw new InvalidDataException("Scalar input exceeds 1 MiB.");
        var digits = Utf8.GetString(buffer, 0, count).AsSpan().Trim(" \r\n\t");
        if (digits.Contains('\0') || !int.TryParse(digits, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out int input))
            throw new InvalidDataException("Expected a signed decimal int.");
        return input;
    }

    internal static int Run(string file, string? pin, string caller, string inputPath)
    {
        string? librarySha256 = null, libraryManifestSha256 = null;
        var module = pin == null
            ? GiveModule.Create(Saved(file, false, out librarySha256, out libraryManifestSha256))
            : GiveModule.Read(ModuleCommands.ReadBytes(file), pin);
        var source = Saved(caller, true, out string sourceSha256, out string? manifestSha256);
        var link = module.LinkForReplay(SyntaxTree.ParseGiveText(source));
        var planSha256 = Hash(Utf8.GetBytes(Program.ScalarDocument(link.Plan)));

        int input = Input(inputPath);
        var capture = ScalarRunner.TraceWithActivations(link.Plan, input);
        var replay = capture.Replay;
        if (replay.Truncated || capture.ActivationTruncated || capture.Activations.Length != 1)
            throw new InvalidDataException("Expected a complete one-body recording.");

        // A result can be an earlier memoized value. Read its own settlement,
        // never the last visited node or a second execution.
        int resultSlot = link.Plan.Body.Result;
        string? output = null;
        if (replay.Failure == null)
        {
            var values = replay.Events.Where(e => e.Slot == resultSlot && e.Phase == "value").ToArray();
            if (values.Length != 1) throw new InvalidDataException("Missing scalar result settlement.");
            output = values[0].Value;
        }
        var trace = new
        {
            schema = pin == null ? "give.linked-trace.v2" : "give.linked-trace.v1",
            link.Entry, sourceSha256, manifestSha256,
            moduleSha256 = pin, planSha256, input = input.ToString(CultureInfo.InvariantCulture), output, resultSlot,
            sources = link.Sources.Select(s => Hash(Utf8.GetBytes(s.Text))),
            origins = link.Origins.Select(path => path.Select(site => Locate(link.Sources, site))),
            replay.Events, replay.Truncated, failure = replay.Failure?.ToString(),
            capture.Activations, capture.EventActivations, capture.ActivationTruncated
        };
        // Preserve the original pinned wire, including its field order.
        // An editable library has a raw source digest and an optional
        // project digest. Neither is a claim about a module on disk.
        if (pin != null) Console.WriteLine(JsonSerializer.Serialize(trace, JsonSerializerOptions.Web));
        else
        {
            var document = JsonSerializer.SerializeToNode(trace, JsonSerializerOptions.Web)!.AsObject();
            document["librarySha256"] = librarySha256;
            document["libraryManifestSha256"] = libraryManifestSha256;
            Console.WriteLine(document.ToJsonString());
        }
        return 0;
    }
}
