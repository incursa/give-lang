// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using static Give.Http.HttpHost;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Give.Http;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool condition, string why)
{
    if (!condition) throw new Exception(why);
    checks++;
}

void Reject<T>(Action action, string why, Func<T, bool>? when = null) where T : Exception
{
    try { action(); }
    catch (T e) when (when == null || when(e)) { checks++; return; }
    throw new Exception("Expected " + typeof(T).Name + " for " + why);
}

var deadline = TimeSpan.FromSeconds(30);
var target = new Uri("https://unit.invalid/api/v1");
Grant[] grants = [new(Verb.Get, "source", target), new(Verb.Get, "greeting", new Uri("https://unit.invalid/welcome")),
    new(Verb.Post, "inbox", new Uri("https://unit.invalid/dest?version=1")),
    new(HttpMethod.Patch, "settings", target), new(new HttpMethod("PROPFIND"), "directory", target),
    new(HttpMethod.Head, "source", target), new(HttpMethod.Put, "inbox", target),
    new(HttpMethod.Delete, "inbox", target), new(HttpMethod.Options, "source", target),
    new(HttpMethod.Trace, "source", target), new(HttpMethod.Connect, "source", target),
    new(new HttpMethod("X_SAMPLE"), "source", target)];
using var fake = new Fake();
var host = new HttpHost(fake, grants, deadline);
Reject<ArgumentException>(() => new HttpHost(fake, [grants[0], grants[0]], deadline), "duplicate");
Reject<ArgumentOutOfRangeException>(() => new HttpHost(fake, grants, TimeSpan.Zero), "no deadline");
foreach (var uri in new[] { "http://unit.invalid", "file:///tmp/sample", "https://user@unit.invalid", "https://unit.invalid/#fragment" })
    Reject<ArgumentException>(() => new HttpHost(fake, [new(Verb.Get, "id", new(uri))], deadline), uri);
var protocol = GiveModule.Create("Give.Http", [Source("Protocol"), Source("Request"), Source("Headers")]).Write();
var pin = Convert.ToHexStringLower(SHA256.HashData(protocol));
var pinned = GiveModule.Read(protocol, pin);
var inspect = new GivePackage([Source("Inspect")], modules: [pinned], entries: ["Inspect.Greeting", "Inspect.Method", "Inspect.Pair", "Inspect.FieldName"], recordEntries: ["Inspect.Lookup"]).Model;
var plain = new GivePackage([Source("Protocol"), Source("Request"), Source("Headers"), Source("Inspect")], entries: ["Inspect.Greeting", "Inspect.Method", "Inspect.Pair", "Inspect.FieldName"], recordEntries: ["Inspect.Lookup"]).Model;
Check(plain.Write().SequenceEqual(inspect.Write()), "identical pinned response parser");
Reject<InvalidDataException>(() => GiveModule.Read(protocol, new string('0', 64)), "wrong protocol pin");
var none = new HttpHost(fake, [], deadline);
var readOnly = new HttpHost(fake, [grants[0]], deadline);
foreach (bool strict in new[] { false, true })
{
    object Validate(string method, string media = "") =>
        none.Run(inspect, "Inspect.Method", [method, media, Array.Empty<byte>()], strict);
    for (int i = 0; i < 128; i++)
    {
        var method = "X" + (char)i;
        try { _ = new HttpMethod(method); }
        catch (FormatException)
        {
            Reject<Exception>(() => Validate(method), "invalid token " + i,
                error => ScalarRunner.Classify(error) == ScalarFailure.Contract);
            continue;
        }
        Check((string)Validate(method) == method, "preserve method " + i);
    }
    Check((string)Validate(new string('x', 128)) == new string('x', 128), "maximum method");
    Check((string)Validate("PATCH", "application/vnd.api+json") == "PATCH", "structured media type");
    foreach (var media in new[] { "a/b/c", "a/ ", "a/é", "*/plain", "a/b\n", "a/" + new string('b', 127) })
        Reject<Exception>(() => Validate("PATCH", media), "invalid media",
            error => ScalarRunner.Classify(error) == ScalarFailure.Contract);
    Check(fake.Sent.Count == 0, "pure request import");
}
foreach (string operation in new[] {
    "ordered other bytes FetchV1(string name, int n)",
    "ordered http(g) bytes FetchV1(string name, int n)",
    "read bytes FetchV1(string name, int n)",
    "ordered http bytes FetchV1(string name, long n)",
    "ordered http bytes FetchV2(string name, int n)",
    "ordered http bytes SendV2(string name, int n)"
})
{
    var name = operation.Contains("SendV2") ? "SendV2" : operation.Contains("V2") ? "FetchV2" : "FetchV1";
    var src = $"namespace Give.Http; {operation}; public bytes Run() {{return {name}(\"source\", 1);}}";
    var forged = new GivePackage([new(src, "Wrong.gv")], entries: ["Give.Http.Run"]).Model;
    Reject<InvalidDataException>(() => host.Bind(forged, "Give.Http.Run"), operation,
        e => e.Message.Contains("Missing or incompatible", StringComparison.Ordinal));
}
foreach (var receiver in new[] { "ordered other", "ordered http(group)", "read" })
{
    var forged = new GivePackage([new($$"""
        namespace Give.Http;
        {{receiver}} bytes SendV2(string method, string name, string mediaType, bytes data, int n);
        public bytes Run() { return SendV2("GET", "source", "", Utf8(""), 0); }
        """, "Other.gv")], entries: ["Give.Http.Run"]).Model;
    Reject<InvalidDataException>(() => host.Bind(forged, "Give.Http.Run"), receiver,
        e => e.Message.Contains("Missing or incompatible", StringComparison.Ordinal));
}
var extra = new GivePackage([Source("Protocol"), Source("Request"), Source("Headers"), new("""
    namespace Give.Http;
    ordered http bytes FetchV1(string name, int n);
    ordered http bytes SubmitV1(string name, bytes data, int n);
    ordered http bytes SendV2(string method, string name, string mediaType, bytes data, int n);
    public bytes Legacy() { return SubmitV1("inbox", ReadResponse(FetchV1("source", 4), 4).body, 4); }
    public bytes RawSend(string method, string name, string type, bytes data, int maximum) {
        return SendV2(method, name, type, data, maximum);
    }
    public int Three() {
        var first = FetchV1("source", 1);
        var second = FetchV1("source", 1);
        return ByteCount(FetchV1("source", 1));
    }
    public int Raw() { return ByteCount(FetchV1("source", -1)); }
    public int Inspect(bytes packet) { return ReadResponse(packet, 1).status; }
    """, "Extra.gv")], entries: ["Give.Http.RawSend", "Give.Http.Legacy", "Give.Http.Three", "Give.Http.Raw", "Give.Http.Inspect"]).Model;

Reject<InvalidDataException>(() => readOnly.Bind(extra, "Give.Http.Legacy"), "legacy POST grant at link");
foreach (var strict in new[] { false, true })
{
    fake.Sent.Clear();
    object Raw(string method, string type, byte[] body) =>
        host.Run(extra, "Give.Http.RawSend", [method, "source", type, body, 4], strict);
    Reject<InvalidDataException>(() => Raw("GET", "text/plain", []), "GET entity");
    Reject<InvalidDataException>(() => Raw("GET", "", [42]), "undeclared bytes");
    Reject<InvalidDataException>(() => Raw("PUT", "text/plain\r\n", []), "header newline");
    Reject<InvalidDataException>(() => Raw("PUT ", "", []), "method space");
    Reject<UnauthorizedAccessException>(() => Raw("get", "", []), "case-sensitive grant");
    Reject<UnauthorizedAccessException>(() => Raw("PATCH", "", []), "wrong endpoint");
    Check(fake.Sent.Count == 0, "raw refusals issued no sends");
    fake.Queue(200, []);
    Check(((byte[])Raw("X_SAMPLE", "application/x_custom", [])).Length == 2 &&
        fake.Sent.Last().Method.Method == "X_SAMPLE", "custom method and media type");
    fake.Sent.Clear();
    fake.Queue(200, [4]);
    fake.Queue(201, [7]);
    var packet = (byte[])host.Run(extra, "Give.Http.Legacy", [], strict);
    Check(packet.SequenceEqual(new byte[] {0, 201, 7}) && fake.Sent.Count == 2 &&
        fake.Sent[1].Body!.SequenceEqual(new byte[] {4}), "legacy v1 operation names and bytes");
}

Console.WriteLine($"PASS {checks} HTTP protocol and transport checks");
var package = new GivePackage([Source("Protocol"), Source("Request"), Source("Headers"), Source("Http"), Source("Example")],
    entries: ["Example.Copy", "Example.Greeting", "Example.Update", "Example.ReadTwice", "Example.UploadSize",
        "Example.InspectOnce", "Example.Discover", "Example.Tag"],
    recordEntries: ["Give.Http.Get", "Give.Http.Post", "Give.Http.GetText", "Give.Http.SendRequest", "Give.Http.SendFields"]);
var app = EntryPackage.Read(package.Model.Write());
Reject<InvalidDataException>(() => none.Bind(app, "Give.Http.Get"), "no authority");
Reject<InvalidDataException>(() => none.Bind(app, "Example.Copy"), "an import cannot grant authority");

fake.Queue(200, [255]);
Check(((byte[])host.Get("source", 1).Fields["body"])[0] == 255, "client Get");
fake.Queue(200, [65]);
Check((string)host.GetText("greeting", 1).Fields["body"] == "A", "client GetText");
fake.Queue(204, []);
Check((int)host.Post("inbox", [1], 0).Fields["status"] == 204, "client Post");

fake.Queue(200, []);
Check((bool)host.Send(HttpMethod.Delete, "inbox", 0).Fields["success"] &&
    fake.Sent.Last().Method == HttpMethod.Delete && fake.Sent.Last().Body == null, "client Send");

foreach (var strict in new[] { false, true })
{
    object Run(string name, object[] args, CancellationToken token = default) =>
        host.Run(app, name is "Get" or "GetText" or "Post" or "SendRequest"
            ? "Give.Http." + name : "Example." + name, args, strict, token);
    PublishedRecord Get(int cap) => (PublishedRecord)Run("Get", ["source", cap]);
    static bool Contract(Exception error) => ScalarRunner.Classify(error) == ScalarFailure.Contract;
    fake.Sent.Clear();
    Check((int)none.Run(app, "Example.UploadSize", ["🎸"], strict) == 4, "pure caller with no grant");
    Check((string)none.Run(inspect, "Inspect.Greeting", [new byte[] {0, 200, 72, 105}], strict) == "Hi",
        "no network grant for pure pinned response");
    foreach (var args0 in new object[][] { ["", 1], [new string('a', 129), 1],
        ["source", -1], ["source", HttpHost.MaxBody + 1], ["source", int.MaxValue] })
        Reject<Exception>(() => Run("Get", args0), "bad request", Contract);
    Reject<UnauthorizedAccessException>(() => Run("Get", ["Source", 0]), "ordinal name");
    Reject<UnauthorizedAccessException>(() => Run("Get", ["https://unit.invalid", 0]), "URL injection");
    Reject<UnauthorizedAccessException>(() => Run("Post", ["source", new byte[0], 0]), "method");
    Reject<InvalidDataException>(() => host.Run(extra, "Give.Http.Raw", [], strict), "raw invalid maximum");
    foreach (var packet in new byte[][] { [], [0], [0, 199], [2, 88], [0, 200, 1, 2],
        [128, 200], [128, 200, 0], [128, 200, 0, 0], [128, 200, 0, 5, 88, 58, 10],
        [128, 200, 0, 3, 65, 66, 67], [128, 200, 0, 4, 88, 58, 13, 10] })
        Reject<Exception>(() => host.Run(extra, "Give.Http.Inspect", [packet], strict), "malformed reply " + Convert.ToHexString(packet), Contract);
    Reject<OperationCanceledException>(() => Run("Copy", [true], new(true)), "pre-cancel");
    Check((int)Run("Copy", [false]) == 0 && fake.Sent.Count == 0, "no transport on rejection or disabled path");

    foreach (var method in new[] { "", "G ET", "GET\r", "Ä", "GET/", new string('a', 129) })
        Reject<Exception>(() => Run("SendRequest", [method, "source", "", Array.Empty<byte>(), 0]),
            "invalid token", Contract);
    foreach (var media in new[] { "", "text", "/x", "a/", "a//b", "a/*", "text/plain; charset=utf-8", "a/b\n" })
        Reject<Exception>(() => Run("SendRequest", ["PUT", "inbox", media, new byte[] {1}, 0]),
            "invalid content", Contract);
    Reject<Exception>(() => Run("SendRequest", ["HEAD", "source", "text/plain", new byte[0], 0]),
        "HEAD content", Contract);
    Reject<UnauthorizedAccessException>(() => Run("SendRequest", ["PATCH", "other", "", new byte[0], 0]),
        "no grant");
    Reject<UnauthorizedAccessException>(() => readOnly.Run(app, "Example.Update", ["{}"], strict), "no PATCH");
    Check(fake.Sent.Count == 0, "all invalid requests refused before transport");
    fake.Queue(200, [1, 2, 3]);
    Check((int)Run("InspectOnce", []) == 203 && fake.Sent.Count == 1, "one send for multiple projections");
    fake.Sent.Clear();
    fake.Queue(201, []);
    fake.Queue(202, []);
    Check((int)Run("ReadTwice", []) == 201202 && fake.Sent.Count == 2 &&
        fake.Sent[0].Uri == target && fake.Sent[1].Uri == grants[1].Destination, "independent call order");
    fake.Queue(204, []);
    const string json = "{\"song\":\"🎸\"}";
    Check((int)Run("Update", [json]) == 204 && fake.Sent.Last().Kind == "application/json" &&
        fake.Sent.Last().Method == HttpMethod.Patch &&
        fake.Sent.Last().Body!.SequenceEqual(Encoding.UTF8.GetBytes(json)), "PATCH JSON");
    fake.Queue(207, []);
    Check((int)Run("Discover", []) == 207 && fake.Sent.Last().Method.Method == "PROPFIND" &&
        fake.Sent.Last().Body == null, "extension method");
    foreach (string verb in new[] { "DELETE", "OPTIONS", "PUT", "TRACE", "CONNECT" })
    {
        var endpoint = verb is "DELETE" or "PUT" ? "inbox" : "source";
        var type = verb == "PUT" ? "image/png" : "";
        fake.Queue(403, []);
        var reply = (PublishedRecord)Run("SendRequest", [verb, endpoint, type, new byte[0], 0]);
        Check((int)reply.Fields["status"] == 403 && fake.Sent.Last().Method.Method == verb &&
            fake.Sent.Last().Kind == (verb == "PUT" ? type : null), verb);
    }
    fake.Queue(200, []);
    Reject<NotSupportedException>(() => Run("SendRequest", ["CONNECT", "source", "", new byte[0], 0]), "tunnel");
    foreach (var (verb, status) in new[] { ("HEAD", 200), ("GET", 304) })
    {
        var metadata = fake.Fragment([], 1024, status: status);
        var reply = (PublishedRecord)Run("SendRequest", [verb, "source", "", new byte[0], 0]);
        Check(metadata.Calls == 0 && metadata.Closed && ((byte[])reply.Fields["body"]).Length == 0,
            "metadata only " + verb);
    }

    foreach (int status in new[] { 200, 201, 204, 255, 256, 299, 300, 302, 404, 500, 599 })
    {
        fake.Queue(status, []);
        var reply = Get(0).Fields;
        Check((int)reply["status"] == status && (bool)reply["success"] == (status < 300) &&
            ((byte[])reply["body"]).Length == 0, "HTTP status " + status);
    }
    fake.Queue(200, Encoding.UTF8.GetBytes("Hi 🎸"));
    Check((string)Run("Greeting", []) == "Hi 🎸", "strict UTF-8");
    fake.Queue(404, Encoding.UTF8.GetBytes("no"));
    Check((string)Run("Greeting", []) == "Unavailable", "non-success");
    fake.Queue(200, [0xC0, 0xAF]);
    Reject<InvalidDataException>(() => Run("GetText", ["greeting", 2]), "invalid UTF-8");
    fake.Queue(200, [0xEF, 0xBB, 0xBF, 0]);
    Check((string)((PublishedRecord)Run("GetText", ["greeting", 4])).Fields["body"] == "\uFEFF\0", "BOM as data");

    fake.Sent.Clear();
    byte[] binary = [0, 255, 0xC0, 3];
    fake.Queue(200, binary);
    fake.Queue(201, []);
    Check((int)Run("Copy", [true]) == 201 && fake.Sent.Count == 2, "ordered copy");
    Check(fake.Sent[0] == (HttpMethod.Get, target, null, null), "GET has no content");
    var post = fake.Sent[1];
    Check(post.Method == HttpMethod.Post && post.Uri == grants[2].Destination &&
        post.Kind == "application/octet-stream" && post.Body!.SequenceEqual(binary), "binary POST");
    fake.Queue(409, [42]);
    var conflict = ((PublishedRecord)Run("Post", ["inbox", Array.Empty<byte>(), 1])).Fields;
    Check((int)conflict["status"] == 409 && ((byte[])conflict["body"])[0] == 42 &&
        fake.Sent.Last().Body!.Length == 0, "empty POST, HTTP failure keeps body");

    fake.Sent.Clear();
    fake.Queue(404, []);
    Check((int)Run("Copy", [true]) == 404 && fake.Sent.Count == 1, "no POST after failed GET");
    fake.Replies.Enqueue(_ => throw new HttpRequestException("transport"));
    Reject<HttpRequestException>(() => Run("Copy", [true]), "transport error");
    Check(fake.Sent.Count == 2, "no retry or POST");
    fake.Queue(200, []);
    fake.Queue(200, []);
    Reject<InvalidOperationException>(() => host.Run(extra, "Give.Http.Three", [], strict), "request quota",
        e => e.Message.Contains("budget", StringComparison.Ordinal));
    Check(fake.Sent.Count == 4, "only two sends");

    var shortReads = fake.Fragment([1, 2, 3, 4]);
    Check(((byte[])Get(4).Fields["body"]).SequenceEqual(new byte[] {1, 2, 3, 4}) &&
        shortReads.Calls == 5 && shortReads.Closed, "fragmented exact response");
    var tooBig = fake.Fragment([1, 2, 3, 4]);
    Reject<InvalidDataException>(() => Get(2), "unknown length over limit");
    Check(tooBig.Calls == 3 && tooBig.Closed, "only one extra byte read");
    var early = fake.Fragment([1, 2, 3], 3);
    Reject<InvalidDataException>(() => Get(1), "declared too long");
    Check(early.Calls == 0 && early.Closed, "oversize before body");
    var truncated = fake.Fragment([1], 2);
    Reject<InvalidDataException>(() => Get(2), "truncated");
    Check(truncated.Closed, "truncated closed");
    var encoded = fake.Fragment([1], encoding: "gzip");
    Reject<InvalidDataException>(() => Get(2), "content coding");
    Check(encoded.Calls == 0 && encoded.Closed, "encoded closed");
    using var stop = new CancellationTokenSource();
    var interrupted = fake.Fragment([1, 2], after: stop.Cancel);
    Reject<OperationCanceledException>(() => Run("Copy", [true], stop.Token), "cancel in body",
        e => e.CancellationToken == stop.Token);
    Check(interrupted.Calls == 1 && interrupted.Closed, "stop during read");
    using var canceled = new CancellationTokenSource();
    fake.Sent.Clear();
    fake.Replies.Enqueue(_ => {
        canceled.Cancel();
        return new HttpResponseMessage(HttpStatusCode.OK);
    });
    Reject<OperationCanceledException>(() => Run("Copy", [true], canceled.Token), "cancel at headers",
        e => e.CancellationToken == canceled.Token);
    Check(fake.Sent.Count == 1, "cancel before next send");
    fake.Queue(200, []);
    Run("Post", ["inbox", new byte[1 << 20], 0]);
    Check(fake.Sent.Last().Body!.Length == 1 << 20, "request ceiling inclusive");
    int calls = fake.Sent.Count;
    Reject<InvalidDataException>(() => Run("Post", ["inbox", new byte[(1 << 20) + 1], 0]),
        "oversize request");
    Check(fake.Sent.Count == calls, "oversize request stopped before send");
    fake.Queue(200, new byte[HttpHost.MaxBody]);
    Check(((byte[])Get(HttpHost.MaxBody).Fields["body"]).Length == HttpHost.MaxBody, "maximum size");
    Check(!fake.Closed && fake.Replies.Count == 0, "transport owned by caller");
}
var address = "https://api.example.invalid/v1/items/42?view=full&tag=a%20b";
var origin = new Uri("https://api.example.invalid/");
var web = new HttpHost(fake, [], deadline, [
    new(HttpMethod.Get, origin), new(HttpMethod.Post, new Uri("https://api.example.invalid:8443"))
]);
foreach (var url in new[] { "http://api.example.invalid", "https://api.example.invalid/v1",
    "https://api.example.invalid?q=1", "https://api.example.invalid/#x", "https://a@api.example.invalid" })
    Reject<ArgumentException>(() => new HttpHost(fake, [], deadline, [new(HttpMethod.Get, new Uri(url))]), url);
Reject<InvalidDataException>(() => web.Bind(extra, "Give.Http.RawSend"), "v2 cannot inherit a v3 URL grant");

var rawHeaders = new GivePackage([new("""
    namespace Give.Http;
    ordered http bytes SendV3(string method, string address, string type, bytes body, bytes fields, int cap);
    public bytes Raw(string url, bytes fields) {
        return SendV3("GET", url, "", Utf8(""), fields, 1);
    }
    """, "Raw.gv")], entries: ["Give.Http.Raw"]).Model;

foreach (var strict in new[] { false, true })
{
    fake.Sent.Clear();
    object Load(string url) => web.Run(app, "Give.Http.Get", [url, 100], strict);
    foreach (string url in new[] {
        "http://api.example.invalid/a", "https://api.example.invalid.evil.invalid/",
        "https://api.example.invalid:8443/a", "https://api.example.invalid@other.invalid/",
        "https://user@api.example.invalid/", "https://@api.example.invalid/", "https://api.example.invalid/#frag",
        "https://api.example.invalid/\r\n", "https://api.example.invalid\\@other.invalid/",
        "//api.example.invalid", "https://api.example.invalid/%ZZ", "source", "/v1",
        "https://sub.api.example.invalid/", "https://api.example.invalid./"
    }) Reject<UnauthorizedAccessException>(() => Load(url), url);
    Reject<UnauthorizedAccessException>(() => web.Run(app, "Give.Http.Post", [address, new byte[0], 1], strict),
        "wrong method on approved origin");
    Reject<UnauthorizedAccessException>(() => host.Run(app, "Give.Http.Get", [address, 1], strict),
        "named destination is not a URL grant");
    Reject<UnauthorizedAccessException>(() => host.Run(app, "Give.Http.Get", [target.AbsoluteUri, 1], strict),
        "no URL grant even for identical named address");

    foreach (string field in new[] { "Host:evil.invalid\n", "content-Length:1\n", "Connection:close\n",
        "Transfer-Encoding:chunked\n", "Proxy-Authorization:test\n", "Content-Type:text/plain\n",
        "X:one\r\nY:two\n", "NoColon\n", "X:\0\n", "Bad name:x\n", ":empty\n", "X:x",
        string.Concat(Enumerable.Repeat("X:x\n", 65)), "X:" + new string('a', 16382) + "\n" })
        Reject<InvalidDataException>(() => web.Run(rawHeaders, "Give.Http.Raw",
            [address, Encoding.ASCII.GetBytes(field)], strict), "raw header refused");
    foreach (var (name, value) in new[] { ("X", "first\nX:second"), ("X", "\r"), ("X", "🎸"),
        ("Bad:Name", "abc"), ("", ""), ("X", new string('a', 16382)) })
        Reject<Exception>(() => none.Run(inspect, "Inspect.Pair", [name, value], strict), "invalid pair",
            e => ScalarRunner.Classify(e) == ScalarFailure.Contract);
    Check(fake.Sent.Count == 0, "URL and header rejection before transport");

    fake.Replies.Enqueue(_ => {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("🎸") };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v3\"");
        return response;
    });
    Check((string)web.Run(app, "Example.Tag", [address], strict) == "\"v3\"" && fake.Sent.Count == 1 &&
        fake.Sent[0].Uri.AbsoluteUri == address && fake.LastHeaders["Accept"].Single() == "application/json" &&
        fake.LastHeaders["X-Client"].Single() == "Give", "full URL and both request and response fields");

    var longUrl = "https://API.EXAMPLE.invalid:443/items/" + new string('b', 280) + "?page=2";
    fake.Replies.Enqueue(_ => {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect) { Content = new StringContent("moved") };
        response.Headers.Location = new Uri("https://other.invalid/next");
        response.Headers.TryAddWithoutValidation("Set-Cookie", new[] { "first=a,b", "second=2" });
        response.Headers.TryAddWithoutValidation("X-Empty", "");
        response.Headers.TryAddWithoutValidation("X-Meta", "hello:there");
        return response;
    });
    var redirected = (PublishedRecord)web.Run(app, "Give.Http.GetText", [longUrl, 10], strict);
    Check(fake.Sent.Count == 2 && fake.Sent.Last().Uri.Query == "?page=2" &&
        (int)redirected.Fields["status"] == 302 && (string)redirected.Fields["body"] == "moved", "no redirect");
    var fields = (byte[])((PublishedRecord)redirected.Fields["headers"]).Fields["data"];
    void Lookup(string name, int index, string? expected)
    {
        var pair = ((PublishedRecord)none.Run(inspect, "Inspect.Lookup", [fields, name, index], strict)).Fields;
        Check((bool)pair["found"] == (expected != null) && (string)pair["value"] == (expected ?? ""),
            "response field " + name);
    }
    Lookup("SET-cookie", 0, "first=a,b");
    Lookup("Set-Cookie", 1, "second=2");
    Lookup("Set-Cookie", 2, null);
    Lookup("x-empty", 0, "");
    Lookup("x", 0, null);
    Lookup("X-MeTA", 0, "hello:there");
    Lookup("LoCaTiOn", 0, "https://other.invalid/next");
    Lookup("Content-Type", 0, "text/plain; charset=utf-8");
    var all = HttpHost.ResponseHeaders(redirected);
    Check(all.Count(f => f.Key == "Set-Cookie") == 2, "host preserves duplicates");
    for (int i = 0; i <= all.Count; i++)
        Check((string)none.Run(inspect, "Inspect.FieldName", [fields, i], strict) ==
            (i < all.Count ? all[i].Key : ""), "enumeration " + i);
    Reject<Exception>(() => none.Run(inspect, "Inspect.FieldName", [fields, -1], strict), "negative field index",
        e => ScalarRunner.Classify(e) == ScalarFailure.Contract);
    var maxField = (byte[])none.Run(inspect, "Inspect.Pair", ["X", new string('a', 16381)], strict);
    Check(maxField.Length == 16384, "exact field limit");
    fields = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Y:1\n", 64)));
    Lookup("Y", 63, "1");
    Lookup("Y", 64, null);
    Reject<Exception>(() => none.Run(inspect, "Inspect.FieldName", [fields.Concat(fields).ToArray(), 0], strict),
        "too many headers", e => ScalarRunner.Classify(e) == ScalarFailure.Contract);

    fake.Queue(201, []);
    web.SendWithHeaders(HttpMethod.Post, "https://api.example.invalid:8443/write",
        [new("X-Tag", "A"), new("x-tag", "B")], 0, [65], "text/plain");
    Check(fake.LastHeaders["X-Tag"].SequenceEqual(new[] { "A", "B" }) &&
        fake.Sent.Last().Body!.SequenceEqual(new byte[] {65}), "repeated request values on explicit port");
    foreach (var data in new[] { "a\r\nb", new string('z', 16382) })
    {
        fake.Replies.Enqueue(_ => {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.TryAddWithoutValidation("X", data);
            return response;
        });
        Reject<InvalidDataException>(() => Load(address), "malformed or oversized response headers");
    }
    fake.Queue(200, []);
    web.SendWithHeaders(HttpMethod.Get, address, [new("X", new string('a', 16381))], 0);
    Check(fake.LastHeaders["X"].Single().Length == 16381, "maximum header bytes");
    fake.Replies.Enqueue(_ => {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[MaxBody]) };
        response.Headers.TryAddWithoutValidation("X", "tiny");
        return response;
    });
    Reject<InvalidDataException>(() => web.Run(app, "Give.Http.Get", [address, MaxBody], strict),
        "combined response limit");
    Check(fake.Replies.Count == 0, "all response fixtures consumed");
}

await AsyncExchangeChecks.Run(app, extra, grants);
await DepotChecks.Run();
Console.WriteLine("PASS Depot synchronous and suspended requests, receiver order, withdrawal and lost acknowledgement");
Console.WriteLine($"HTTP passed {checks} checks, no sockets or external hosts.");

sealed class Fake : HttpMessageHandler
{
    public readonly Queue<Func<CancellationToken, HttpResponseMessage>> Replies = new();
    public readonly List<(HttpMethod Method, Uri Uri, string? Kind, byte[]? Body)> Sent = new();
    public bool Closed { get; private set; }
    public Dictionary<string, string[]> LastHeaders { get; private set; } = new();
    public void Queue(int status, byte[] data) =>
        Replies.Enqueue(_ => new((HttpStatusCode)status) {Content = new ByteArrayContent(data)});
    public Fragmented Fragment(byte[] bytes, long? length = null, string? encoding = null, Action? after = null, int status = 200)
    {
        var stream = new Fragmented(bytes, after);
        Replies.Enqueue(_ => {
            var content = new StreamContent(stream);
            content.Headers.ContentLength = length;
            if (encoding != null) content.Headers.ContentEncoding.Add(encoding);
            return new((HttpStatusCode)status) {Content = content};
        });
        return stream;
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[]? body = request.Content == null ? null : await request.Content.ReadAsByteArrayAsync(token);
        LastHeaders = request.Headers.NonValidated.ToDictionary(h => h.Key, h => h.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
        Sent.Add((request.Method, request.RequestUri!, request.Content?.Headers.ContentType?.MediaType, body));
        return Replies.Dequeue()(token);
    }
    protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
}

sealed class Fragmented(byte[] bytes, Action? after) : MemoryStream(bytes, writable: false)
{
    public int Calls { get; private set; }
    public bool Closed { get; private set; }
    public override bool CanSeek => false;
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        Calls++;
        var result = base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], token);
        after?.Invoke();
        return result;
    }
    protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
}
