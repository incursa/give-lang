// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Monad.MapExecution;

namespace Give.Http;

/// <summary>Explicit access to one method on an entire HTTPS origin.</summary>
public sealed record OriginGrant(HttpMethod Method, Uri Origin);

public sealed partial class HttpHost
{
    private readonly HashSet<(string Method, string Host, int Port)> origins = new();
    private const string DispatchWithHeaders = "host.Give.Http.SendV3";
    private const int HeaderLimit = 16384;

    private static bool ParseUrl(string text, out Uri uri)
    {
        uri = null!;
        if (!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.EnumerateRunes().Count() > 4096 || text.Any(c => char.IsWhiteSpace(c) ||
                char.IsControl(c) || c is '#' or '\\')) return false;
        var authority = text.AsSpan(8);
        int end = authority.IndexOfAny('/', '?');
        if (end >= 0) authority = authority[..end];
        if (authority.IsEmpty || authority.ContainsAny('@', '%') || authority[^1] == ':' ||
            !Uri.TryCreate(text, UriKind.Absolute, out var parsed) ||
            !parsed.IsWellFormedOriginalString() || parsed.Scheme != Uri.UriSchemeHttps ||
            parsed.UserInfo != "" || parsed.Fragment != "" || parsed.Host == "") return false;
        uri = parsed;
        return true;
    }

    private void AllowOrigin(OriginGrant grant)
    {
        if (grant?.Method == null || !ValidToken(grant.Method.Method) || grant.Origin == null ||
            !ParseUrl(grant.Origin.OriginalString, out var uri) ||
            grant.Origin.OriginalString.AsSpan(8).TrimEnd('/').ContainsAny('/', '?') ||
            uri.AbsolutePath != "/" || uri.Query != "" ||
            !origins.Add((grant.Method.Method, uri.IdnHost.ToLowerInvariant(), uri.Port)))
            throw new ArgumentException("Expected a distinct method and HTTPS origin without a path or query.");
    }

    private Uri Resolve(string method, string destination, bool v3)
    {
        if (v3 && destination.Contains("://", StringComparison.Ordinal))
        {
            if (ParseUrl(destination, out var url) &&
                origins.Contains((method, url.IdnHost.ToLowerInvariant(), url.Port))) return url;
        }
        else if (ValidName(destination) && grants.TryGetValue((method, destination), out var uri)) return uri;
        throw new UnauthorizedAccessException("No grant for this HTTP method and destination.");
    }

    private static readonly HashSet<string> Managed = new(StringComparer.OrdinalIgnoreCase) {
        "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection", "Keep-Alive",
        "Upgrade", "TE", "Trailer", "Expect", "Accept-Encoding", "Content-Encoding",
        "X-HTTP-Method-Override", "X-HTTP-Method", "X-Method-Override"
    };

    private static void CheckField(string name, string value)
    {
        if (!ValidToken(name) || value.Length > HeaderLimit ||
            value.Any(c => c != '\t' && (c < ' ' || c > '~')))
            throw new InvalidDataException("Invalid HTTP header name or value.");
    }

    private static byte[] EncodeFields(IEnumerable<KeyValuePair<string, string>> fields)
    {
        var text = new StringBuilder();
        int count = 0;
        foreach (var (name, value) in fields)
        {
            if (name == null || value == null || ++count > 64 || name.Length > 128 ||
                value.Length > HeaderLimit - text.Length - name.Length - 2)
                throw new InvalidDataException("Invalid or oversized HTTP header block.");
            CheckField(name, value);
            text.Append(name).Append(':').Append(value).Append('\n');
        }
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static List<KeyValuePair<string, string>> DecodeFields(byte[] data)
    {
        if (data.Length > HeaderLimit || data.Any(b => b > 127))
            throw new InvalidDataException("Expected a bounded ASCII header block.");
        var result = new List<KeyValuePair<string, string>>();
        string block = Encoding.ASCII.GetString(data);
        for (int start = 0; start < block.Length;)
        {
            int end = block.IndexOf('\n', start);
            int colon = end < 0 ? -1 : block.IndexOf(':', start, end - start);
            if (colon <= start || result.Count >= 64) throw new InvalidDataException("Malformed HTTP header block.");
            var key = block[start..colon];
            var value = block[(colon + 1)..end];
            CheckField(key, value);
            result.Add(new(key, value));
            start = end + 1;
        }
        return result;
    }

    private static void ApplyFields(HttpRequestMessage request, byte[] data)
    {
        foreach (var (name, value) in DecodeFields(data))
        {
            if (Managed.Contains(name) || name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Transport-managed HTTP request header.");
            if (!request.Headers.TryAddWithoutValidation(name, value) &&
                request.Content?.Headers.TryAddWithoutValidation(name, value) != true)
                throw new InvalidDataException("Header does not apply to this request.");
        }
    }

    private static byte[] ResponsePrefix(HttpResponseMessage reply, bool v3)
    {
        int status = (int)reply.StatusCode;
        var high = (byte)(status >> 8);
        var low = (byte)(status & 255);
        if (!v3) return [high, low];
        static IEnumerable<KeyValuePair<string, string>> Fields(System.Net.Http.Headers.HttpHeaders headers)
        {
            foreach (var field in headers.NonValidated)
                foreach (string value in field.Value) yield return new(field.Key, value);
        }
        var block = EncodeFields(Fields(reply.Headers).Concat(Fields(reply.Content.Headers)));
        if (block.Length == 0) return [high, low];
        return [(byte)(high | 128), low, (byte)(block.Length >> 8), (byte)(block.Length & 255), .. block];
    }

    public static IReadOnlyList<KeyValuePair<string, string>> ResponseHeaders(PublishedRecord reply)
    {
        var fields = (PublishedRecord)reply.Fields["headers"];
        return DecodeFields((byte[])fields.Fields["data"]);
    }

    public PublishedRecord SendWithHeaders(HttpMethod method, string destination,
        IEnumerable<KeyValuePair<string, string>> headers, int maximum, byte[]? body = null,
        string? mediaType = null, CancellationToken token = default)
    {
        var (entry, args) = PrepareFields(method, destination, headers, maximum, body, mediaType, token);
        return (PublishedRecord)Run(Client.Value, entry, args, token: token);
    }

    /// <summary>Send with explicit headers. The header sequence is enumerated once before any wait.</summary>
    public async Task<PublishedRecord> SendWithHeadersAsync(HttpMethod method, string destination,
        IEnumerable<KeyValuePair<string, string>> headers, int maximum, byte[]? body = null,
        string? mediaType = null, CancellationToken token = default, EffectDomain? effects = null,
        bool fullyChecked = false, AsyncEntryLog? log = null)
    {
        var (entry, args) = PrepareFields(method, destination, headers, maximum, body, mediaType, token);
        return await RunClientAsync(entry, args, token, effects, fullyChecked, log).ConfigureAwait(false);
    }

    private static (string Entry, object[] Args) PrepareFields(HttpMethod method, string destination,
        IEnumerable<KeyValuePair<string, string>> headers, int maximum, byte[]? body, string? mediaType,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(headers);
        token.ThrowIfCancellationRequested();
        return PrepareSend(method, destination, maximum, body, mediaType, EncodeFields(headers));
    }
}
