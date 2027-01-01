// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Editor;

// A sequential stdio server. Only one snapshot per open URI is retained.
// Full sync is the default. A batch of ranged changes publishes one snapshot.
internal sealed partial class Program
{
    private readonly Dictionary<string, Document> documents = new(StringComparer.Ordinal);
    private readonly Stream input = new BufferedStream(Console.OpenStandardInput());
    private readonly Stream output = Console.OpenStandardOutput();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private bool initialized, shutdown, hierarchicalSymbols;

    public static int Main() => new Program().Loop();

    private int Loop()
    {
        while (ReadBody() is { } body)
        {
            JsonElement id = default;
            try
            {
                using var json = JsonDocument.Parse(body);
                var message = json.RootElement;
                bool request = message.TryGetProperty("id", out id);
                if (request) id = id.Clone();
                if (request && !message.TryGetProperty("method", out _))
                {
                    // Responses to server requests never receive another response.
                    if (tokenRequest != null && id.ValueKind == JsonValueKind.String && id.GetString() == tokenRequest &&
                        (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _)))
                    {
                        tokenRequest = null;
                        FlushTokenRefresh();
                    }
                    continue;
                }
                string method = message.GetProperty("method").GetString()!;
                message.TryGetProperty("params", out var args);
                if (method == "exit") return shutdown ? 0 : 1;
                if (!initialized && method != "initialize")
                {
                    if (request) Error(id, -32002, "Initialize the server first.");
                    continue;
                }
                if (shutdown || (initialized && method == "initialize"))
                {
                    if (request) Error(id, -32600, "Invalid server state.");
                    continue;
                }
                if (!request) Notify(method, args);
                else Send(new { jsonrpc = "2.0", id, result = Request(method, args) });
                FlushTokenRefresh();
            }
            catch (JsonException)
            {
                Error(null, -32700, "Invalid JSON.");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (id.ValueKind == JsonValueKind.Undefined) Console.Error.WriteLine(e.Message);
                else Error(id, e is RpcError error ? error.Code : -32602, e.Message);
            }
        }
        return shutdown ? 0 : 1;
    }

    private void Notify(string method, JsonElement args)
    {
        if (method == "workspace/didChangeConfiguration")
        {
            if (args.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object &&
                settings.TryGetProperty("monadsharp", out var section) && section.ValueKind == JsonValueKind.Object &&
                section.TryGetProperty("embeddedLanguages", out var languages) && languages.ValueKind == JsonValueKind.Object &&
                languages.TryGetProperty("enabled", out var option) && option.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                option.GetBoolean() != embeddedEnabled)
            {
                embeddedEnabled = option.GetBoolean();
                foreach (string open in documents.Keys) PublishFile(open, onlyIfChanged: true);
            }
            return;
        }
        if (method is not ("textDocument/didOpen" or "textDocument/didChange" or "textDocument/didClose")) return;
        var doc = args.GetProperty("textDocument");
        string uri = doc.GetProperty("uri").GetString()!;
        if (method == "textDocument/didClose")
        {
            if (package?.Members.Contains(uri) == true) Detach();
            documents.Remove(uri);
            Publish(new { uri, diagnostics = Array.Empty<object>() });
            return;
        }
        int version = doc.GetProperty("version").GetInt32();
        string text;
        string selection = "auto";
        string? manifest = null;
        if (method == "textDocument/didChange")
        {
            if (!documents.TryGetValue(uri, out var old) || version <= old.Version) return;
            selection = old.Selection;
            manifest = old.Manifest;
            text = ChangedText(old.Source, args.GetProperty("contentChanges"));
        }
        else text = doc.GetProperty("text").GetString()!;
        var session = package?.Members.Contains(uri) == true ? package : null;
        documents[uri] = new Document(uri, version, text, selection, manifest, session);
        if (session != null) PackageChange(uri);
        else PublishFile(uri);
    }

    private static string ChangedText(SourceText source, JsonElement changes)
    {
        // LSP ranges use the result of the preceding change. SourceText batches
        // instead use a single coordinate space. Bind only the final text.
        int count = changes.GetArrayLength();
        if (count == 0) throw new InvalidDataException("Expected a document change.");
        for (int i = 0; i < count; i++)
        {
            var change = changes[i];
            string text = change.GetProperty("text").GetString() ?? throw new InvalidDataException("Missing edit text.");
            if (!change.TryGetProperty("range", out var range))
            {
                if (i == count - 1) return text;
                source = new(text, source.Path);
                continue;
            }
            int Offset(JsonElement position) => source.GetOffset(
                position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32());
            var span = TextSpan.FromBounds(Offset(range.GetProperty("start")), Offset(range.GetProperty("end")));
            if (change.TryGetProperty("rangeLength", out var length) && length.GetInt32() != span.Length)
                throw new InvalidDataException("The change length does not match the document range.");
            source = source.WithChanges([new(span, text)]);
        }
        return source.Text;
    }

    private object? Request(string method, JsonElement args)
    {
        if (method == "initialize")
        {
            hierarchicalSymbols = args.ValueKind == JsonValueKind.Object &&
                args.TryGetProperty("capabilities", out var capabilities) &&
                capabilities.TryGetProperty("textDocument", out var textDocument) &&
                textDocument.TryGetProperty("documentSymbol", out var symbols) &&
                symbols.TryGetProperty("hierarchicalDocumentSymbolSupport", out var support) &&
                support.ValueKind == JsonValueKind.True;
            if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("initializationOptions", out var options) &&
                options.ValueKind == JsonValueKind.Object && options.TryGetProperty("embeddedLanguages", out var option) &&
                option.ValueKind == JsonValueKind.False) embeddedEnabled = false;
            supportsTokenRefresh = args.ValueKind == JsonValueKind.Object &&
                args.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object &&
                caps.TryGetProperty("workspace", out var workspace) && workspace.ValueKind == JsonValueKind.Object &&
                workspace.TryGetProperty("semanticTokens", out var semantic) && semantic.ValueKind == JsonValueKind.Object &&
                semantic.TryGetProperty("refreshSupport", out var refresh) && refresh.ValueKind == JsonValueKind.True;
            initialized = true;
            return new { capabilities = new
            {
                textDocumentSync = 1, hoverProvider = true, definitionProvider = true,
                completionProvider = new { triggerCharacters = new[] { "." } },
                signatureHelpProvider = new { triggerCharacters = new[] { "(", "," } },
                semanticTokensProvider = new
                {
                    legend = new { tokenTypes = Document.TokenTypes, tokenModifiers = Document.TokenModifiers },
                    full = true
                },
                renameProvider = new { prepareProvider = true }, documentFormattingProvider = true,
                documentHighlightProvider = true, referencesProvider = true, documentSymbolProvider = true, codeActionProvider = true
            } };
        }
        if (method == "shutdown") { shutdown = true; return null; }
        if (method == "monadsharp/givePackage") return BindPackage(args);
        if (method == "monadsharp/givePackagePlan") return PackagePlan(args, false);
        if (method == "monadsharp/giveConsolePlan") return PackagePlan(args, true);
        if (method == "monadsharp/explainEntrySafety") return ExplainEntrySafety(args);
        if (method is not ("textDocument/hover" or "textDocument/definition" or
            "textDocument/completion" or "textDocument/signatureHelp" or "textDocument/codeAction" or
            "textDocument/prepareRename" or "textDocument/rename" or "textDocument/formatting" or "textDocument/documentHighlight" or
            "textDocument/references" or "textDocument/documentSymbol" or "textDocument/semanticTokens/full" or
            "monadsharp/flow" or "monadsharp/run" or "monadsharp/trace" or
            "monadsharp/explainData" or "monadsharp/explainLibrary" or "monadsharp/explainDivisionSafety" or
            "monadsharp/checkFrozen" or "monadsharp/giveProject" or "monadsharp/profile" or "monadsharp/selectProfile" or "monadsharp/hostArgument"))
            throw new RpcError(-32601, "Unknown method.");
        var doc = args.GetProperty("textDocument");
        string uri = doc.GetProperty("uri").GetString()!;
        if (!documents.TryGetValue(uri, out var snapshot)) throw new RpcError(-32602, "Document closed.");
        if (method.StartsWith("monadsharp/", StringComparison.Ordinal)
            ? doc.GetProperty("version").GetInt32() != snapshot.Version
            : doc.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.GetInt32() != snapshot.Version)
            throw new RpcError(-32801, "Document changed. Retry on the current version.");
        if (doc.TryGetProperty("selection", out var expected) && expected.GetString() != snapshot.Selection)
            throw new RpcError(-32801, "Profile changed. Retry with the current selection.");
        if (package?.Members.Contains(uri) == true)
        {
            if (method is "monadsharp/giveProject" or "monadsharp/selectProfile")
            {
                Detach();
                snapshot = documents[uri];
            }
            else if (method.StartsWith("monadsharp/", StringComparison.Ordinal) && method != "monadsharp/profile")
                throw new RpcError(-32803, "Use give package and give serve for the active source package.");
        }
        if (method == "monadsharp/checkFrozen")
        {
            if (!snapshot.IsFrozen)
                throw new RpcError(-32803, "Open a standalone frozen table source in Auto.");
            if (args.GetProperty("expectedManifest").GetString() != snapshot.Manifest)
                throw new RpcError(-32801, "Project changed. Check the current manifest.");
            var next = snapshot.CheckFrozen();
            documents[uri] = next;
            PublishFile(uri);
            return new { uri, version = next.Version, valid = !next.Diagnostics().Any(), tables = next.FrozenCount };
        }
        if (method == "monadsharp/profile" && args.TryGetProperty("expectedManifest", out var manifest))
        {
            if (snapshot.IsFrozen) throw new RpcError(-32803, Document.FrozenRunMessage);
            if (snapshot.Profile == "give-draft" && manifest.ValueKind == JsonValueKind.Null)
                throw new RpcError(-32803, Document.DraftRunMessage);
            if (snapshot.Profile != "give" || manifest.GetString() != snapshot.Manifest)
                throw new RpcError(-32801, "Project changed. Retry with the current manifest.");
            if (snapshot.Diagnostics().Any())
                throw new RpcError(-32803, "Resolve Give diagnostics before running.");
            if (args.TryGetProperty("describeEntry", out var detail) && detail.ValueKind == JsonValueKind.True)
                return snapshot.DescribeGiveEntry();
        }
        if (method == "monadsharp/giveProject")
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var file) || !file.IsFile || file.IsUnc ||
                Path.GetExtension(file.LocalPath) is not (".gv" or ".give"))
                throw new RpcError(-32602, "Expected a local .gv or .give URI.");
            var next = snapshot.WithManifest(args.GetProperty("manifest").GetString());
            documents[uri] = next;
            PublishFile(uri);
            return new { uri, version = next.Version, profile = next.Profile, valid = !next.Diagnostics().Any() };
        }
        if (method == "monadsharp/selectProfile")
        {
            var selection = args.GetProperty("profile").GetString();
            if (selection is not ("auto" or "integer" or "text" or "data"))
                throw new RpcError(-32602, "Choose auto, integer, text or data.");
            var next = snapshot.Select(selection);
            documents[uri] = next;
            PublishFile(uri);
            return new { uri, version = next.Version, selection, profile = next.Profile };
        }
        return method switch
        {
            "monadsharp/explainDivisionSafety" => snapshot.ExplainDivisionSafety(args.GetProperty("expectedManifest").GetString()),
            "monadsharp/explainData" => snapshot.ExplainData(args.TryGetProperty("position", out var position) ? position : null),
            "monadsharp/explainLibrary" => snapshot.ExplainLibrary(args.GetProperty("manifest").GetString()
                ?? throw new RpcError(-32602, "Expected manifest JSON as a string."),
                args.TryGetProperty("sources", out var sources) ? sources : null),
            "monadsharp/profile" => snapshot.Profile,
            "monadsharp/hostArgument" => snapshot.HostArgument(args.GetProperty("position")),
            "monadsharp/flow" => snapshot.Inspect(),
            "monadsharp/trace" => snapshot.Trace(args.GetProperty("id").GetString()!),
            "monadsharp/run" => snapshot.Run(args.TryGetProperty("fault", out var fault) ? fault.GetString() : null,
                args.TryGetProperty("hold", out var hold) ? hold.GetString() : null),
            "textDocument/codeAction" => snapshot.Fixes(args),
            "textDocument/semanticTokens/full" => snapshot.GiveTokens(),
            "textDocument/prepareRename" => snapshot.PrepareRename(args.GetProperty("position")),
            "textDocument/rename" => snapshot.Rename(args.GetProperty("position"), args.GetProperty("newName").GetString()!),
            "textDocument/formatting" => snapshot.FormatGive(args.GetProperty("options")),
            "textDocument/documentHighlight" => snapshot.Highlights(args.GetProperty("position")),
            "textDocument/completion" => snapshot.Completions(args.GetProperty("position"), documents),
            "textDocument/signatureHelp" => snapshot.SignatureHelp(args.GetProperty("position")),
            "textDocument/references" => snapshot.References(args.GetProperty("position"),
                args.GetProperty("context").GetProperty("includeDeclaration").GetBoolean(), documents),
            "textDocument/documentSymbol" => snapshot.Symbols(hierarchicalSymbols),
            _ => snapshot.Lookup(args.GetProperty("position"), method == "textDocument/definition")
        };
    }

    private void Error(object? id, int code, string message) =>
        Send(new { jsonrpc = "2.0", id, error = new { code, message } });

    private void Publish(object parameters) =>
        Send(new { jsonrpc = "2.0", method = "textDocument/publishDiagnostics", @params = parameters });

    private void Send(object message)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        output.Write(Encoding.ASCII.GetBytes($"Content-Length: {data.Length}\r\n\r\n"));
        output.Write(data);
        output.Flush();
    }

    private byte[]? ReadBody()
    {
        var header = new StringBuilder();
        while (header.Length < 8192)
        {
            int b = input.ReadByte();
            if (b < 0) return null;
            header.Append((char)b);
            if (b != '\n' || header.Length < 4 || header.ToString(header.Length - 4, 4) != "\r\n\r\n") continue;
            foreach (string line in header.ToString().Split("\r\n"))
            {
                const string prefix = "Content-Length:";
                if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!int.TryParse(line.AsSpan(prefix.Length), out int length) || length is < 0 or > 16 * 1024 * 1024)
                    throw new InvalidDataException("Invalid LSP message size.");
                byte[] body = new byte[length];
                input.ReadExactly(body);
                return body;
            }
            break;
        }
        throw new InvalidDataException("Invalid LSP header.");
    }
}

internal sealed class RpcError(int code, string message) : Exception(message)
{
    public int Code => code;
}
