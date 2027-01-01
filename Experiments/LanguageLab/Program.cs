// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using LanguageLab;
using Monad.Compiler;
using Monad.Computation;

bool editor = args is ["buffers"];
if (!editor && (args is not ["check" or "v3" or "plan" or "explain", _, _, ..] || args.Length > 34))
{
    Console.Error.WriteLine("Usage: lab check|v3|plan|explain APP_NAMESPACE FILE.gvx [FILE.gvx ...]");
    return 2;
}

try
{
    var (files, cursor) = editor ? Buffers.Read() : (args[2..].Select(Read).ToArray(), null);
    string app = editor ? files[0].Owner : args[1];
    var declarations = new Declarations(files) { Cursor = cursor };
    if (!declarations.Scopes.ContainsKey(app)) throw new InvalidDataException($"LAB202 Unknown application namespace '{app}'.");
    if (editor) declarations.Editor = new(declarations);
    try { Body.Bind(declarations, app); }
    catch (SourceIssue) when (cursor != null && declarations.Suggestions != null) { }
    if (cursor != null)
    {
        var suggestions = declarations.Suggestions ?? [];
        Console.WriteLine(declarations.Editor?.Completions is { } constants
            ? JsonSerializer.Serialize(new { suggestions, constants })
            : JsonSerializer.Serialize(new { suggestions }));
        return 0;
    }
    var output = new Output(declarations, app);
    var source = new SourceText(output.Source(), "generated.gv");
    EntryPackage package;
    if (output.ConsoleApp)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
        if (!analysis.Diagnostics.IsEmpty)
        {
            var issue = analysis.Diagnostics[0];
            if (editor && EditorBindings.AtConstant(output, source, issue) is { } mapped) throw mapped;
            throw new InvalidDataException(source.Format(issue));
        }
        package = analysis.Entries ?? throw new InvalidDataException("Expected a console entry package.");
    }
    else
    {
        try { package = new GivePackage([source]).Model; }
        catch (InvalidDataException error) when (editor && error.InnerException is GiveSourceError failure)
        {
            if (EditorBindings.AtConstant(output, source, failure.Issue) is { } mapped) throw mapped;
            throw;
        }
    }
    var bytes = package.Write();
    var verified = EntryPackage.Read(bytes);
    if (!verified.Write().SequenceEqual(bytes)) throw new InvalidDataException("Unstable verified entry package.");
    switch (args[0])
    {
        case "check": Console.WriteLine($"PASS {verified.Version} · {string.Join(", ", verified.Exports)}"); break;
        case "v3": Console.Write(source.Text); break;
        case "plan": Console.OpenStandardOutput().Write(bytes); break;
        case "buffers":
            Console.WriteLine(JsonSerializer.Serialize(new { app, schema = verified.Version, entries = verified.Exports,
                bindings = output.Evidence, sourceBindings = declarations.Editor!.Bindings() }));
            break;
        case "explain":
            Console.WriteLine(JsonSerializer.Serialize(new { app, schema = verified.Version, entries = verified.Exports,
                bindings = output.Evidence }, new JsonSerializerOptions { WriteIndented = true }));
            break;
    }
    return 0;
}
catch (SourceIssue e) when (editor)
{
    Console.WriteLine(JsonSerializer.Serialize(new { diagnostic = e.Diagnostic }));
    return 0;
}
catch (Exception e) when (e is SourceIssue or InvalidDataException or IOException or UnauthorizedAccessException
                          or DecoderFallbackException or JsonException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static FileUnit Read(string path)
{
    using var stream = File.OpenRead(path);
    if (stream.Length > 256 * 1024) throw new InvalidDataException("Trial file exceeds 256 KiB.");
    byte[] bytes = new byte[stream.Length];
    stream.ReadExactly(bytes);
    string text = new UTF8Encoding(false, true).GetString(bytes);
    return new TrialParser(new(text, path)).Parse();
}

// A single invocation handles an immutable set of open documents. Paths are
// opaque labels supplied by the editor. They never trigger reads from disk.
internal static class Buffers
{
    private sealed record Document(string File, string Text);
    private sealed record Cursor(string File, int Offset);
    private sealed record Request(Document[] Documents, Cursor? Cursor);

    internal static (FileUnit[], (string File, int Offset)?) Read()
    {
        const int limit = 4 * 1024 * 1024;
        using var input = Console.OpenStandardInput();
        using var body = new MemoryStream();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = input.Read(chunk)) != 0)
        {
            if (body.Length + read > limit) throw new InvalidDataException("Trial snapshot exceeds 4 MiB.");
            body.Write(chunk, 0, read);
        }
        var request = JsonSerializer.Deserialize<Request>(body.ToArray(), JsonSerializerOptions.Web);
        if (request?.Documents is not { Length: >= 1 and <= 32 } docs ||
            docs.Any(d => d is null || d.Text == null || string.IsNullOrEmpty(d.File) || d.File.Length > 4096) ||
            docs.Select(d => d.File).Distinct().Count() != docs.Length)
            throw new InvalidDataException("Expected 1–32 unique source buffers.");
        var cursor = request.Cursor;
        if (cursor != null && !docs.Any(d => d.File == cursor.File && cursor.Offset >= 0 && cursor.Offset <= d.Text.Length))
            throw new InvalidDataException("Invalid cursor location.");
        var files = docs.Select(d => new TrialParser(new(d.Text, d.File)).Parse()).ToArray();
        return (files, cursor == null ? null : (cursor.File, cursor.Offset));
    }
}
