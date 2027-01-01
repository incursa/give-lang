// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.MapExecution;

// Compare a saved compiler with the source examples and images from one
// browser build. Never load a script, a reference compiler or a Wasm module.
internal static class CompilerSamples
{
    internal static void Compare(string directory, EntryRunner emit, EntryRunner locate)
    {
        using var samples = File.OpenRead(Path.Combine(directory, "sources.json"));
        using var document = JsonDocument.Parse(samples, new() { AllowDuplicateProperties = false });
        var (images, errors) = Check(document.RootElement, emit, locate, name =>
        {
            var file = Path.Combine(directory, name);
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Expected a local program image: {name}.");
            return File.OpenRead(file);
        });
        Console.WriteLine($"PASS {images} saved program images and {errors} refusal offsets in both modes");
    }

    private static string? Decode(JsonElement value, int index)
    {
        // The reader can defer decoding escaped surrogates until GetString.
        try { return value.GetString(); }
        catch (InvalidOperationException error)
        {
            throw new InvalidDataException($"Invalid Unicode at compiler sample {index}.", error);
        }
    }

    private static (int Offset, byte[] Image) Compile(string text, int index, EntryRunner emit, EntryRunner locate)
    {
        var image = (byte[])emit.RunChecked([text]);
        int offset = (int)locate.RunChecked([text]);
        if ((int)locate.Run([text]) != offset || !image.AsSpan().SequenceEqual((byte[])emit.Run([text])))
            throw new InvalidDataException($"Compiler modes differ at sample {index}.");
        if (offset == -1)
        {
            if (image is not [0, 97, 115, 109, 1, 0, 0, 0, ..])
                throw new InvalidDataException($"Expected a program image at sample {index}.");
        }
        else if (offset < 0 || offset > text.Length || image.Length != 0)
            throw new InvalidDataException($"Invalid compiler refusal at sample {index}.");
        return (offset, image);
    }

    // The Node check supplies its own examples and executes only the returned
    // images. Stage the batch so a later bad request cannot publish a prefix.
    internal static void CompileProbes(Stream input, Stream output, EntryRunner emit, EntryRunner locate)
    {
        using var document = JsonDocument.Parse(input);
        var samples = document.RootElement;
        if (samples.ValueKind != JsonValueKind.Array || samples.GetArrayLength() == 0)
            throw new InvalidDataException("Expected a nonempty list of source strings.");
        using var batch = new MemoryStream();
        using (var writer = new Utf8JsonWriter(batch))
        {
            writer.WriteStartArray();
            int index = 0;
            foreach (var source in samples.EnumerateArray())
            {
                if (source.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException($"Expected source text at sample {index}.");
                var (offset, image) = Compile(Decode(source, index)!, index, emit, locate);
                writer.WriteStartObject();
                writer.WriteNumber("offset", offset);
                writer.WriteBase64String("image", image);
                writer.WriteEndObject();
                index++;
            }
            writer.WriteEndArray();
        }
        batch.Position = 0;
        batch.CopyTo(output);
    }

    private static (int Images, int Errors) Check(JsonElement samples, EntryRunner emit,
        EntryRunner locate, Func<string, Stream> open)
    {
        if (samples.ValueKind != JsonValueKind.Array || samples.GetArrayLength() == 0)
            throw new InvalidDataException("Expected a nonempty compiler sample list.");
        // Check the whole manifest before opening an image. A later case
        // may have overwritten the first file on a case-insensitive volume.
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inputs = new List<(string Text, string? Name, int Offset)>();
        foreach (var item in samples.EnumerateArray())
        {
            int index = inputs.Count;
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("file", out var file) || file.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
                !item.TryGetProperty("offset", out var at) || at.ValueKind != JsonValueKind.Number ||
                !at.TryGetInt32(out var expected))
                throw new InvalidDataException($"Malformed compiler sample {index}.");

            string text = Decode(source, index)!;
            string? name = Decode(file, index);
            if (name == null ? expected < 0 || expected > text.Length :
                expected != -1 || name.Length <= 5 || !name.EndsWith(".wasm", StringComparison.Ordinal) ||
                name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                throw new InvalidDataException($"Invalid image or UTF-16 offset at sample {index}.");

            if (name != null && !files.Add(name))
                throw new InvalidDataException($"Duplicate program image at sample {index}: {name}.");
            inputs.Add((text, name, expected));
        }

        int images = 0, errors = 0;
        for (int index = 0; index < inputs.Count; index++)
        {
            var (text, name, expected) = inputs[index];
            var (offset, image) = Compile(text, index, emit, locate);
            if (offset != expected)
                throw new InvalidDataException($"Compiler mode or offset mismatch at sample {index}.");

            if (name == null)
            {
                errors++;
                continue;
            }
            using var saved = open(name);
            if (saved.Length != image.Length)
                throw new InvalidDataException($"Invalid or mismatched image size for {name}.");
            byte[] bytes = new byte[image.Length];
            saved.ReadExactly(bytes);
            if (!image.AsSpan().SequenceEqual(bytes) || saved.ReadByte() != -1)
                throw new InvalidDataException($"Image bytes differ for {name}.");
            images++;
        }
        return (images, errors);
    }

    internal static void Test(EntryRunner echo, EntryRunner offset)
    {
        // The independent UTF-8 fixture can return a minimal module verbatim.
        const string input = """
            [{"source":"\u0000asm\u0001\u0000\u0000\u0000","file":"empty.wasm","offset":-1},
             {"source":"","file":null,"offset":0}]
            """;
        byte[] module = [0, 97, 115, 109, 1, 0, 0, 0];
        (int, int) Compare(string json, byte[] image) =>
            Check(JsonElement.Parse(json), echo, offset, name => name == "empty.wasm"
                ? new MemoryStream(image) : throw new Exception("Unexpected image name."));
        if (Compare(input, module) != (1, 1)) throw new Exception("Lost a compiler sample.");

        void Reject(string json, byte[] image)
        {
            try { Compare(json, image); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted inconsistent browser samples.");
        }
        using var batch = new MemoryStream();
        const string probes = """["\u0000asm\u0001\u0000\u0000\u0000",""]""";
        using var valid = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(probes));
        CompileProbes(valid, batch, echo, offset);
        var response = JsonElement.Parse(batch.ToArray());
        if (response.GetArrayLength() != 2 || response[0].GetProperty("offset").GetInt32() != -1 ||
            !response[0].GetProperty("image").GetBytesFromBase64().SequenceEqual(module) ||
            response[1].GetProperty("offset").GetInt32() != 0 ||
            response[1].GetProperty("image").GetBytesFromBase64().Length != 0)
            throw new Exception("Changed probe order, program bytes or refusal.");
        foreach (string malformed in new[] { "[]", "{}", """["",null]""", """["","\uD800"]""", """["","x"]""" })
        {
            using var output = new MemoryStream();
            using var request = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(malformed));
            try { CompileProbes(request, output, echo, offset); }
            catch (InvalidDataException) when (output.Length == 0) { continue; }
            throw new Exception("Accepted or partially published a bad compiler probe.");
        }

        foreach (string alias in new[] { "empty.wasm", "Empty.wasm" })
        {
            string collision = input[..^1] + "," + input[1..].Replace("empty.wasm", alias);
            try
            {
                Check(JsonElement.Parse(collision), echo, offset,
                    _ => throw new Exception("Opened an image before checking for duplicate names."));
            }
            catch (InvalidDataException error) when (error.Message.StartsWith("Duplicate program image",
                StringComparison.Ordinal)) { continue; }
            throw new Exception("Accepted aliased compiler images.");
        }

        Reject("[]", module);
        Reject(input, module[..^1]);
        Reject(input, [.. module[..^1], 1]);
        Reject(input.Replace("empty.wasm", "../empty.wasm"), module);
        Reject(input.Replace("empty.wasm", @"\uDFFF.wasm"), module);
        Reject(input.Replace(@"\u0000asm", @"\uD800asm"), module);
        Reject(input.Replace("\"offset\":0", "\"offset\":1"), module);
        Reject(input.Replace("\"source\":\"\"", "\"source\":\"x\""), module);
    }
}
