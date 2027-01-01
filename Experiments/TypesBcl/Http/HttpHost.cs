// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Http;

public enum Verb { Get, Post }
public sealed record Grant(HttpMethod Method, string Name, Uri Destination)
{
    // Previously callers could only grant the two v1 verbs.
    public Grant(Verb method, string name, Uri destination)
        : this(method switch {
            Verb.Get => HttpMethod.Get,
            Verb.Post => HttpMethod.Post,
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        }, name, destination) { }
}

/// <summary>One explicit mapping from Give operations to caller-owned transport.
/// Async calls suspend on incomplete exchanges. The transport must honor cancellation.</summary>
public sealed partial class HttpHost
{
    public const int MaxBody = (1 << 20) - 2;
    private const string GetEntry = "Give.Http.Get";
    private const string TextEntry = "Give.Http.GetText";
    private const string PostEntry = "Give.Http.Post";
    private const string RequestEntry = "Give.Http.SendRequest";
    private const string FieldsEntry = "Give.Http.SendFields";
    private static readonly Lazy<EntryPackage> Client = new(() =>
    {
        var package = new GivePackage([Source("Protocol"), Source("Request"), Source("Headers"), Source("Http")],
            recordEntries: [GetEntry, TextEntry, PostEntry, RequestEntry, FieldsEntry]);
        return EntryPackage.Read(package.Model.Write());
    });

    internal static SourceText Source(string name)
    {
        using var stream = typeof(HttpHost).Assembly.GetManifestResourceStream("Http." + name + ".gv")
            ?? throw new InvalidDataException("Missing Give source " + name);
        using var reader = new StreamReader(stream);
        return new(reader.ReadToEnd(), name + ".gv");
    }

    public PublishedRecord Get(string endpoint, int maximum, CancellationToken token = default) =>
        (PublishedRecord)Run(Client.Value, GetEntry, [endpoint, maximum], token: token);

    public PublishedRecord GetText(string endpoint, int maximum, CancellationToken token = default) =>
        (PublishedRecord)Run(Client.Value, TextEntry, [endpoint, maximum], token: token);

    public PublishedRecord Post(string endpoint, byte[] body, int maximum, CancellationToken token = default) =>
        (PublishedRecord)Run(Client.Value, PostEntry, [endpoint, body, maximum], token: token);

    public PublishedRecord Send(HttpMethod method, string endpoint, int maximum, byte[]? body = null,
        string? mediaType = null, CancellationToken token = default)
    {
        var (entry, args) = PrepareSend(method, endpoint, maximum, body, mediaType, null);
        return (PublishedRecord)Run(Client.Value, entry, args, token: token);
    }

    private static (string Entry, object[] Args) PrepareSend(HttpMethod method, string endpoint, int maximum,
        byte[]? body, string? mediaType, byte[]? fields)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (body == null && mediaType != null)
            throw new ArgumentException("Specify body bytes for typed content.", nameof(body));
        if (mediaType == "") throw new ArgumentException("Empty media type.", nameof(mediaType));
        var type = body == null ? "" : mediaType ?? "application/octet-stream";
        var data = body ?? Array.Empty<byte>();
        if (fields != null) return (FieldsEntry, [method.Method, endpoint, type, data, fields, maximum]);
        return (RequestEntry, [method.Method, endpoint, type, data, maximum]);
    }

    /// <summary>Get a Give Response with an owned byte body. Share effects across related exchanges.</summary>
    public Task<PublishedRecord> GetAsync(string endpoint, int maximum, CancellationToken token = default,
        EffectDomain? effects = null, bool fullyChecked = false, AsyncEntryLog? log = null) =>
        RunClientAsync(GetEntry, [endpoint, maximum], token, effects, fullyChecked, log);

    /// <summary>Get a Give TextResponse. Strict UTF-8 decoding applies to error bodies too.</summary>
    public Task<PublishedRecord> GetTextAsync(string endpoint, int maximum, CancellationToken token = default,
        EffectDomain? effects = null, bool fullyChecked = false, AsyncEntryLog? log = null) =>
        RunClientAsync(TextEntry, [endpoint, maximum], token, effects, fullyChecked, log);

    /// <summary>Post a snapshot of the bytes once. Cancellation cannot undo a dispatch.</summary>
    public Task<PublishedRecord> PostAsync(string endpoint, byte[] body, int maximum,
        CancellationToken token = default, EffectDomain? effects = null, bool fullyChecked = false,
        AsyncEntryLog? log = null) =>
        RunClientAsync(PostEntry, [endpoint, body, maximum], token, effects, fullyChecked, log);

    /// <summary>Send a granted method. A null body omits content. An empty byte array sends typed content.</summary>
    public async Task<PublishedRecord> SendAsync(HttpMethod method, string endpoint, int maximum,
        byte[]? body = null, string? mediaType = null, CancellationToken token = default,
        EffectDomain? effects = null, bool fullyChecked = false, AsyncEntryLog? log = null)
    {
        var (entry, args) = PrepareSend(method, endpoint, maximum, body, mediaType, null);
        return await RunClientAsync(entry, args, token, effects, fullyChecked, log).ConfigureAwait(false);
    }

    private async Task<PublishedRecord> RunClientAsync(string entry, object[] args, CancellationToken token,
        EffectDomain? effects, bool fullyChecked, AsyncEntryLog? log)
    {
        token.ThrowIfCancellationRequested();
        // The entry runner snapshots byte arguments before its first await, including a receiver wait.
        return (PublishedRecord)await RunAsync(Client.Value, entry, args, fullyChecked, token, effects, log)
            .ConfigureAwait(false);
    }

    private const string Dispatch = "host.Give.Http.SendV2";
    private const string Fetch = "host.Give.Http.FetchV1";
    private const string Submit = "host.Give.Http.SubmitV1";
    private readonly HttpMessageHandler transport;
    private readonly Dictionary<(string Method, string Name), Uri> grants = new();
    private readonly TimeSpan deadline;

    public HttpHost(HttpMessageHandler transport, IEnumerable<Grant> endpoints, TimeSpan deadline)
        : this(transport, endpoints, deadline, []) { }

    public HttpHost(HttpMessageHandler transport, IEnumerable<Grant> endpoints, TimeSpan deadline,
        IEnumerable<OriginGrant> origins)
    {
        ArgumentNullException.ThrowIfNull(origins);
        foreach (var origin in origins) AllowOrigin(origin);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(endpoints);
        if (transport is SocketsHttpHandler s && (s.AllowAutoRedirect || s.UseCookies ||
                s.AutomaticDecompression != DecompressionMethods.None) ||
            transport is HttpClientHandler h && (h.AllowAutoRedirect || h.UseCookies ||
                h.AutomaticDecompression != DecompressionMethods.None))
            throw new ArgumentException("Disable redirects, cookies and decompression.", nameof(transport));
        if (deadline < TimeSpan.FromMilliseconds(1) || deadline > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(deadline));
        this.transport = transport;
        this.deadline = deadline;
        foreach (var grant in endpoints)
        {
            if (grant?.Method == null || !ValidToken(grant.Method.Method) || !ValidName(grant.Name) ||
                grant.Destination is not { IsAbsoluteUri: true } uri || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                !grants.TryAdd((grant.Method.Method, grant.Name), uri))
                throw new ArgumentException("Invalid or duplicate endpoint grant.", nameof(endpoints));
        }
    }

    private static bool ValidName(string name) =>
        !string.IsNullOrEmpty(name) && name.EnumerateRunes().Count() <= 128;

    // Recheck at the transport boundary even for a hand-built plan.
    private static bool ValidToken(string token) => token.Length is >= 1 and <= 128 &&
        token.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));

    private static bool ValidEntity(string method, string type, byte[] data)
    {
        if (type == "") return data.Length == 0;
        if (method is "GET" or "HEAD" or "TRACE" or "CONNECT" ||
            type.Length > 128 || type.Contains('*') || data.Length > (1 << 20)) return false;
        var slash = type.IndexOf('/');
        return slash > 0 && ValidToken(type[..slash]) && ValidToken(type[(slash + 1)..]);
    }

    internal LinkedEntry Bind(EntryPackage app, string root)
    {
        var bindings = new List<HostBinding>();
        if (grants.Count > 0 || origins.Count > 0)
            bindings.Add(new(new(DispatchWithHeaders, ["text", "text", "text", "bytes", "bytes", "int"],
                "bytes", Effect.Ordered, "http"), "http"));
        if (grants.Count > 0)
            bindings.Add(new(new(Dispatch, ["text", "text", "text", "bytes", "int"],
                "bytes", Effect.Ordered, "http"), "http"));
        // Previously compiled packages keep their narrower entry contracts.
        if (grants.Keys.Any(k => k.Method == "GET"))
            bindings.Add(new(new(Fetch, ["text", "int"], "bytes", Effect.Ordered, "http"), "http"));
        if (grants.Keys.Any(k => k.Method == "POST"))
            bindings.Add(new(new(Submit, ["text", "bytes", "int"], "bytes", Effect.Ordered, "http"), "http"));
        return app.Link([root], [.. bindings])[root];
    }

    public object Run(EntryPackage app, string root, object[] args,
        bool fullyChecked = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var entry = Bind(app, root);
        using var client = new HttpMessageInvoker(transport, disposeHandler: false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(deadline);
        int remaining = 2;
        var runner = new EntryRunner(entry, Invoke);
        try
        {
            var result = fullyChecked ? runner.RunChecked(args, stop.Token) : runner.Run(args, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (OperationCanceledException error) when (stop.IsCancellationRequested)
        {
            throw new TimeoutException("Give HTTP deadline exceeded.", error);
        }

        object Invoke(HostBinding binding, object[] values) =>
            Send(client, binding, values, stop.Token, ref remaining).GetAwaiter().GetResult();
    }

    /// <summary>Run with a cooperative deadline covering queue wait, transport
    /// and response consumption. Related invocations on one physical receiver
    /// must share an effect domain. The http scope covers each exchange.</summary>
    public async Task<object> RunAsync(EntryPackage app, string root, object[] args,
        bool fullyChecked = false, CancellationToken token = default, EffectDomain? effects = null,
        AsyncEntryLog? log = null)
    {
        token.ThrowIfCancellationRequested();
        var entry = Bind(app, root);
        using var client = new HttpMessageInvoker(transport, disposeHandler: false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(deadline);
        int remaining = 2;
        var runner = new AsyncEntryRunner(entry, InvokeAsync, effects);
        try
        {
            return fullyChecked
                ? await runner.RunCheckedAsync(args, stop.Token, log: log).ConfigureAwait(false)
                : await runner.RunAsync(args, stop.Token, log: log).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (OperationCanceledException error) when (stop.IsCancellationRequested)
        {
            throw new TimeoutException("Give HTTP deadline exceeded.", error);
        }

        async Task<object> InvokeAsync(HostBinding binding, object[] values, CancellationToken active) =>
            await Send(client, binding, values, active, ref remaining).ConfigureAwait(false);
    }

    // Both entry runners acquire the exclusive http claim before reaching
    // this policy. The two-send allowance belongs to this invocation only.
    private Task<byte[]> Send(HttpMessageInvoker client, HostBinding binding, object[] values,
        CancellationToken token, ref int remaining)
    {
        token.ThrowIfCancellationRequested();
        var (method, name, type, body) = binding.Contract.Name switch {
            Dispatch or DispatchWithHeaders => ((string)values[0], (string)values[1], (string)values[2], (byte[])values[3]),
            Fetch => ("GET", (string)values[0], "", Array.Empty<byte>()),
            Submit => ("POST", (string)values[0], "application/octet-stream", (byte[])values[1]),
            _ => throw new InvalidDataException("Unknown HTTP operation.")
        };
        int maximum = (int)values[^1];
        bool v3 = binding.Contract.Name == DispatchWithHeaders;
        if (!ValidToken(method) || !ValidEntity(method, type, body) ||
            maximum is < 0 or > MaxBody)
            throw new InvalidDataException("Invalid HTTP request.");
        var uri = Resolve(method, name, v3);
        if (remaining-- <= 0) throw new InvalidOperationException("HTTP request budget exhausted.");
        return Exchange(client, method, uri, type, body, maximum, v3 ? (byte[])values[4] : null,
            token);
    }

    private static async Task<byte[]> Exchange(HttpMessageInvoker client, string method, Uri uri,
        string type, byte[] body, int maximum, byte[]? fields, CancellationToken token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), uri);
        if (type.Length != 0)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        }
        if (fields != null) ApplyFields(request, fields);
        using var reply = await client.SendAsync(request, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        int status = (int)reply.StatusCode;
        if (status is < 200 or > 599) throw new InvalidDataException("Expected a final HTTP status.");
        if (method == "CONNECT" && status < 300)
            throw new NotSupportedException("The byte response contract cannot carry a tunnel.");
        // HEAD and 304 can carry representation metadata without a body.
        var prefix = ResponsePrefix(reply, fields != null);
        if (method == "HEAD" || status == 304) return prefix;
        maximum = Math.Min(maximum, (1 << 20) - prefix.Length);
        var headers = reply.Content.Headers;
        if (headers.ContentEncoding.Count != 0) throw new InvalidDataException("Expected unencoded content.");
        var declared = headers.ContentLength;
        if (declared > maximum) throw new InvalidDataException("Declared body exceeds the limit.");
        // Disposing the response also closes its content stream.
        var stream = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var packet = new byte[maximum + prefix.Length + 1];
        prefix.CopyTo(packet, 0);
        int size = 0;
        while (size <= maximum)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(16384, maximum + 1 - size);
            int read = await stream.ReadAsync(packet.AsMemory(size + prefix.Length, count), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (read < 0 || read > count) throw new IOException("Invalid response stream read count.");
            if (read == 0) break;
            size += read;
        }
        if (size > maximum) throw new InvalidDataException("Body exceeds the limit.");
        if (declared != null && size != declared) throw new InvalidDataException("Body length mismatch.");
        Array.Resize(ref packet, size + prefix.Length);
        return packet;
    }
}
