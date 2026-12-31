# Give.Http preview

A Give caller imports Give.Http and uses ordinary functions. This complete
example copies a successful GET result and sends a separate PATCH request.

```gv
namespace Client;
import Give.Http;

public int Copy(bool enabled) {
    if (!enabled) { return 0; }
    var source = Get("source", 65536);
    if (!source.success) { return source.status; }
    return Post("inbox", source.body, 1024).status;
}

public int Update(string json) {
    var request = HttpRequestMessage(PatchMethod, "settings", JsonContent(json), 4096);
    return Send(request).status;
}
```

[Example.gv](Example.gv) also shows a custom method, text decoding, independent
calls in source order and multiple projections of one response. The caller
declares no host operations. The preview expands ordered calls into each
entry plan, which allows at most 256 activities per ordered body. [Http.gv](Http.gv) contains the only ordered
operation and the complete Send, Get, GetText and Post functions.
[Request.gv](Request.gv) defines request values and their constraints.
[Protocol.gv](Protocol.gv) defines the response and decoding rules.

## Full URLs and headers

Pass an absolute HTTPS URL directly to Get, GetText, Post or
HttpRequestMessage. The application can compute paths and queries.

```gv
namespace Example;
import Give.Http;

public string Tag(string url) {
    var request = HttpRequestMessage(GetMethod, url, NoContent(), 65536);
    var headers = Header("Accept", "application/json");
    var reply = SendWithHeaders(request, AddHeader(headers, "X-Client", "Give"));
    var tag = FindHeader(reply.headers, "ETag");
    if (!tag.found) { return ""; }
    return tag.value;
}
```

The host grants GET access to an origin once. This .NET 10 caller references
[Http.csproj](Http.csproj) and uses two URLs on that origin. The application
supplies a configured handler and an ordering domain for the receiver.

```csharp
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Give.Http;
using Monad.MapExecution;

public static class Items
{
    public static async Task LoadAsync(HttpMessageHandler transport, EffectDomain receiver,
        CancellationToken token)
    {
        var host = new HttpHost(transport, [], TimeSpan.FromSeconds(10),
            origins: [new OriginGrant(HttpMethod.Get, new Uri("https://api.example.com"))]);
        var item = await host.GetTextAsync("https://api.example.com/v1/items/42?view=full",
            maximum: 65536, token: token, effects: receiver);
        Console.WriteLine(item.Fields["status"]);
        var list = await host.SendWithHeadersAsync(HttpMethod.Get, "https://api.example.com/v1/items",
            [new("Accept", "application/json")], maximum: 65536, token: token, effects: receiver);
        foreach (var field in HttpHost.ResponseHeaders(list)) Console.WriteLine(field.Key);
    }
}
```

An OriginGrant covers **all paths and queries** on one HTTPS hostname
and effective port for one exact method. The adapter compares the parsed
IDN host and numeric port, with 443 as the default. Subdomains and alternate
ports need separate grants. User information, fragments, relative URLs and
malformed addresses are rejected. The transport receives the parsed URI.
Keep named grants when only one exact route should be available.
A named grant alone never authorizes URL access. Redirects are returned
to the caller, who can inspect the Location header.

[Headers.gv](Headers.gv) defines immutable HttpHeaders. Header creates a
field. AddHeader returns a new collection, preserving duplicates. Send
uses NoHeaders() and calls SendWithHeaders. Response and TextResponse
both expose headers. Lookup is ASCII case-insensitive.

| Operation | Result |
| --- | --- |
| FindHeader(headers, name) | First match |
| HeaderAt(headers, name, occurrence) | Zero-based match for one name |
| FieldAt(headers, index) | Zero-based field in adapter order |

All three return a HeaderValue with found, name and value. Missing fields
have found false. Present empty fields have found true. The adapter exposes
response headers then content headers as supplied by the transport. It
does not split comma-separated values or join repeated Set-Cookie values.
Transport normalization may change wire casing or order. Trailers are
outside this preview.

Each direction permits up to 64 fields and 16,384 bytes total in the
internal ASCII representation, one name, colon, value and LF per field.
Names are 1 to 128 token characters. Values allow visible ASCII, spaces
and horizontal tabs. CR and LF inside a value fail. The transport controls
Host, Content-Length, connection and transfer settings, encodings, proxy
headers and method overrides. Set Content-Type through HttpContent.
[HttpFields.cs](HttpFields.cs) contains the exact exclusion list.

## Building requests

`HttpRequestMessage(method, endpoint, content, maximum)` is an immutable
record. The maximum limits **response bytes**, including on errors.

* Standard values are GetMethod, PostMethod, PutMethod, PatchMethod,
  DeleteMethod, HeadMethod, OptionsMethod, TraceMethod and ConnectMethod.
  Use `HttpMethod("PROPFIND")` for extensions. Methods are case-sensitive
  ASCII tokens of 1 through 128 characters.
* Destination is a named grant of 1 through 128 scalars or a full HTTPS URL
  of up to 4,096 scalars. The sequence `://` selects URL handling in V3.
* NoContent() means there is no entity. BinaryContent(bytes) supplies
  application/octet-stream, even for an empty array. TextContent(text) and
  JsonContent(text) encode UTF-8 with text/plain and application/json.
  JsonContent does not parse or validate JSON. Use HttpContent(mediaType,
  bytes) for other concrete type/subtype pairs up to 128 ASCII characters.
  Media type wildcards and parameters are outside this preview. Empty media type is reserved for absent content with zero bytes.
  GET, HEAD, TRACE and CONNECT take no content in this profile.
* Send returns Response with int status, bool success and owned bytes body.
  Get and Post construct messages and call Send. GetText calls Get and
  strictly decodes UTF-8, preserving a leading BOM even for error bodies.
  AsText applies the same conversion to any response. Success means 200
  through 299. Other final HTTP statuses through 599 are ordinary data.

## Hosting

[HttpHost.cs](HttpHost.cs) borrows a trusted .NET HttpMessageHandler.
Give programs receive only the method and destination pairs explicitly
granted by the host. The application owns the transport. Disable redirects,
cookies and decompression for standard handlers. Custom handlers must
enforce the same restrictions, avoid hidden retries or buffering, and honor
cancellation. Use one transport configuration throughout its lifetime.

This complete .NET caller references Http.csproj and accepts an approved
HTTPS destination from the application. It reaches the same Give Send
function via the scalar entry Give.Http.SendRequest.

```csharp
using System;
using System.Net.Http;
using System.Text;
using Give.Http;

public static class Settings
{
    public static int Update(HttpMessageHandler transport, Uri address, string json)
    {
        var grants = new Grant[] { new(HttpMethod.Patch, "settings", address) };
        var host = new HttpHost(transport, grants, TimeSpan.FromSeconds(10));
        var reply = host.Send(HttpMethod.Patch, "settings", 4096,
            Encoding.UTF8.GetBytes(json), "application/json");
        return (int)reply.Fields["status"];
    }
}
```

The host links the exact ungrouped ordered operation
`host.Give.Http.SendV3(text,text,text,bytes,bytes,int) -> bytes` on receiver
`http`. Arguments are method, destination, media type, body, encoded headers
and response maximum. The host independently validates each argument and
checks the grant before each send. Previously compiled SendV2, FetchV1
and SubmitV1 plans retain their named endpoint and header-free contracts.

The result starts with an unsigned big-endian two-byte status. If the high
bit is set, clear it to obtain the status, then read a two-byte big-endian
length and that many header bytes. The remaining bytes are the body.
The complete response must fit Give's 1 MiB owned byte limit. Responses
without fields keep the earlier two-byte overhead. With fields the maximum
body is the lesser of the requested cap and 1 MiB minus four bytes and
the encoded header length.

An unauthorized later request can fail after an earlier send has completed.

* An import grants no network access. The caller supplies exact HTTPS
  destinations or method-specific origins. The adapter issues one
  SendAsync per admitted operation. No production capability is registered.
* Request data is bounded at 1 MiB. Response limits range from zero to
  1,048,574 bytes. Fragmented reads are supported. A body that exceeds the
  bound, disagrees with its declared length or uses content encoding fails.
  HEAD and 304 return no body even when representation metadata is present.
  The adapter cannot carry protocol upgrades or successful CONNECT tunnels.
* Each `Run` or `RunAsync` admits at most two sends under one cooperative
  deadline of 1 ms through 5 minutes. The deadline includes queue wait,
  transport and body reads. The adapter disposes requests and responses.
  The caller owns the transport. Keep it alive until all admitted work drains.
  Cancellation cannot undo a send.
* [Inspect.gv](Inspect.gv) imports only the pure protocol, header and request files
  as a pinned module. Effectful callers use the source package. Only the
  .NET transport adapter is included.

## Waiting for a response

### Calling the built-in client from C#

Each method below returns `Task<PublishedRecord>` and runs the same embedded
Give entry as its synchronous counterpart. Referencing `Http.csproj` includes
the compiler and runtime. The host assembles the package for you. Each call
has its own deadline and makes at most one send.

| Method | Input and result |
| --- | --- |
| `GetAsync(endpoint, maximum)` | GET with an owned `byte[]` response body |
| `GetTextAsync(endpoint, maximum)` | GET with a strict UTF-8 `string` response body |
| `PostAsync(endpoint, body, maximum)` | POST binary bytes and receive a byte body |
| `SendAsync(method, endpoint, maximum, body, mediaType)` | Choose the granted method and optional content |
| `SendWithHeadersAsync(method, destination, headers, maximum, body, mediaType)` | Supply request fields, including repeated values |

All five use `reply.Fields["status"]` (int), `["success"]` (bool),
`["body"]` and `HttpHost.ResponseHeaders(reply)`. A 404 is a response
with `success` false. Invalid UTF-8 in a text response and an oversized
body raise `InvalidDataException`. The same method and destination grants
apply before dispatch. A named grant still requires the name.

For either send method, omit `body` and `mediaType` for no entity.
An empty byte array sends a zero-length entity with the specified type or
`application/octet-stream`. Supply a finite in-memory header sequence.
The client enumerates it once and snapshots request bytes before returning
the task. You may reuse those inputs after the call returns, even while
the exchange waits in the receiver queue. Keep the handler alive until
the task settles, including after canceling it.

Optional named arguments are `token:` for caller cancellation, `effects:`
for a shared `EffectDomain`, `fullyChecked: true` for the reference evaluator
and `log:` for a fresh `AsyncEntryLog` per call. By default each invocation
uses a separate domain and the prepared evaluator. The first call builds
the cached Give package synchronously. A pending transport or response read
returns control to the caller.

### Running a Give application from C#

[Depot.gv](Depot.gv) checks the stock for a SKU. A full shelf returns 0.
A failed lookup returns its status. Only a successful low-stock reply
requests a replenishment. Both operations use the existing Give.Http
declarations. The caller supplies the handler, exact grants and deadline.

For a compiled `EntryPackage` named `app` and a configured `HttpHost`
named `host`, the .NET caller can keep serving other requests while
the stock lookup is outstanding.

```csharp
var receiver = new Monad.MapExecution.EffectDomain();
var log = new Monad.MapExecution.AsyncEntryLog();
var status = (int)await host.RunAsync(app, "Depot.Refill", [42],
    token: cancellationToken, effects: receiver, log: log);
```

Reuse the same `receiver` for related requests on the same physical
receiver, including requests through different links. The shared `http`
claim covers **one exchange** through response disposal and result
validation. Another request may run between a GET and a subsequent POST.
Independent runs use fresh domains by default. The original `Run` remains
synchronous and independent. A handler must itself return control when it
has outstanding work for `RunAsync` to suspend.

Caller cancellation raises `OperationCanceledException` with the caller's
token. A deadline raises `TimeoutException` after admitted work settles.
A handler that ignores its token can delay either outcome. A request still
waiting in the queue can withdraw before sending. Once a POST has been
dispatched, a lost reply leaves delivery unknown. Keep the operation ID and
the receiver's evidence for reconciliation. This adapter makes no automatic
retry and supplies no durable journal. The test handler records requests and
disposals in memory. The [Fulfillment example](../../Fulfillment/README.md)
demonstrates separate receipt tracking.

## Verification

Use the ordered-helper compiler preview and .NET 10. All tests use a local
in-memory handler. No DNS, sockets, credentials or live services are needed.

```sh
export DOTNET_PROCESSOR_COUNT=2
dotnet build Experiments/TypesBcl/Http -c Release -m:2 -nr:false
dotnet Experiments/TypesBcl/Http/bin/Release/net10.0/Http.dll
```

[Checks.cs](Checks.cs) exercises ordinary and fully checked execution,
source and pinned pure functions, method grammar, headers, origin grants, dormant
and repeated calls, cancellation, ownership and invalid transport replies.
[AsyncExchangeChecks.cs](AsyncExchangeChecks.cs) mutates a queued request's
original bytes and headers and checks the exact exchange and response.
[DepotChecks.cs](DepotChecks.cs) holds a POST open through cancellation,
checks that a queued caller can withdraw and verifies disposal before the
next send.

Inspect the actual ordered plan without sending a request.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
lib=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
h=Experiments/TypesBcl/Http
plan=$(mktemp)
dotnet "$lib" package --entry Example.Copy --entry Example.InspectOnce \
  "$h/Protocol.gv" "$h/Request.gv" "$h/Headers.gv" "$h/Http.gv" "$h/Example.gv" > "$plan"
dotnet "$lib" inspect-route "$plan" Example.Copy
dotnet "$lib" inspect-route "$plan" Example.InspectOnce
rm "$plan"
```

In Copy both sends are guarded, and the second follows the first.
InspectOnce uses one send for three projections of the same response.
