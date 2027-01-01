// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Computation;
using Monad.MapExecution;

/// <summary>Bounded JSON-lines application host. No domain types or business
/// calculations are needed to run an entry package. Optional calendar hooks
/// demonstrate admission and a single, staged in-memory publication.</summary>
internal sealed class EntryService : IDisposable
{
    private const string Prefix = "host.Calendar.Api.";
    private int maxLine = 1 << 20;
    private IterationOptions? iterations;
    private sealed record Route(ImmutableArray<string> Inputs,
        Func<object[], CancellationToken, IterationOptions?, object> Run, RecordLayout? InputLayout = null);

    private readonly Dictionary<string, Lazy<Route>> routes = new(StringComparer.Ordinal);
    private readonly JsonSerializerOptions json = Json;
    private int? resultBytes;
    private readonly ThreadLocal<Invocation?> current = new();
    private long published;

    private sealed record Request(string Id, string Entry, JsonElement[] Args, string Policy = "deny", string? Header = null);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8
    };

    private sealed class Invocation : IDisposable
    {
        public Request? Request;
        public readonly CancellationTokenSource Cancellation = new();
        public readonly List<string> Calls = [];
        public bool Approved;
        public long? Pending;
        public void Dispose() => Cancellation.Dispose();
    }

    internal EntryService(EntryPackage package, bool strict, bool calendar, int proofSlots = 65536, int? callLimit = null,
        ImmutableArray<EntryEffectContract> reviews = default)
    {
        if (package.RecordResults.Count != 0) json = new(Json) { MaxDepth = ScalarJson.MaxDepth + 1 };
        ImmutableArray<HostBinding> bindings = calendar ? [
            new(new(Prefix + "Admit", [], "bool", Effect.Ordered, "calendar"), "calendar"),
            new(new(Prefix + "Header", [], "long", Effect.Read)),
            new(new(Prefix + "Publish", ["long"], "long", Effect.Ordered, "calendar"), "calendar")
        ] : [];
        var linked = reviews.IsDefault
            ? package.Link(package.Exports, bindings)
            : EntryEffectContract.Link(package, reviews, bindings);
        foreach (var (name, entry) in linked)
            routes.Add(name, new(() => Retained(entry, strict, proofSlots, callLimit)));
    }

    private EntryService(EntryCatalog catalog, bool strict, int proofSlots, int? callLimit)
    {
        foreach (string name in catalog.Entries)
            routes.Add(name, new(() =>
            {
                var linked = catalog.Load(name).Link([name], [])[name];
                return Retained(linked, strict, proofSlots, callLimit);
            }));
    }

    private Route Retained(LinkedEntry linked, bool strict, int proofSlots, int? callLimit)
    {
        var runner = new EntryRunner(linked, Invoke, null, proofSlots, callLimit);
        return new(linked.Entry.Inputs, strict ? runner.RunChecked : runner.Run);
    }

    private EntryService(ScalarPlan plan, string name, bool strict)
    {
        // The launch argument names this one plan. No source-level or host
        // declaration becomes an additional route.
        json = new(Json) { MaxDepth = ScalarJson.MaxDepth + 1 };
        routes.Add(name, new(() => new Route(plan.Input == null ? [] : [plan.Input], Run, plan.InputLayout)));

        object Run(object[] args, CancellationToken token, IterationOptions? visits) => strict
            ? ScalarRunner.RunChecked(plan, args.SingleOrDefault(), token, visits)
            : ScalarRunner.Run(plan, args.SingleOrDefault(), token, visits);
    }

    public void Dispose() => current.Dispose();

    private object Invoke(HostBinding binding, object[] values)
    {
        var state = current.Value ?? throw new InvalidOperationException("No active request.");
        string name = binding.Contract.Name[Prefix.Length..];
        state.Calls.Add(name);
        if (name == "Admit")
        {
            if (state.Request!.Policy == "cancel") state.Cancellation.Cancel();
            return state.Approved = state.Request.Policy == "allow";
        }
        if (!state.Approved) throw new InvalidDataException("Admission is required.");
        if (name == "Header")
            return Number(state.Request!.Header ?? throw new InvalidDataException("Header unavailable."));
        if (name != "Publish" || state.Pending != null)
            throw new InvalidDataException("Expected a single publication.");
        state.Pending = (long)values[0];
        return 0L; // Staged acknowledgement is independent of the returned value.
    }

    private static long Number(string text) =>
        !text.Contains('\0') && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n)
            ? n : throw new InvalidDataException("Expected a canonical-width signed integer string.");

    // Enforce the optional JSON value budget while encoding, before
    // committing any stage or exposing even the first byte of the result.
    private sealed class ResultLimitException : Exception;
    private sealed class ResultBuffer(int limit) : MemoryStream
    {
        private void Check(int count)
        {
            if (count > limit - Position) throw new ResultLimitException();
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }
        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }
    }

    private object? Value(object result)
    {
        var value = ScalarJson.Publish(result);
        if (resultBytes is not int limit) return value;
        using var buffer = new ResultBuffer(limit);
        JsonSerializer.Serialize(buffer, value, json);
        return JsonElement.Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length),
            new JsonDocumentOptions { MaxDepth = ScalarJson.MaxDepth });
    }

    internal string Handle(byte[]? line)
    {
        using var state = new Invocation();
        object? value = null, publication = null;
        string? failure = null;
        try
        {
            if (line == null) throw new InvalidDataException($"Request exceeds {maxLine} frame bytes.");
            var request = state.Request = JsonSerializer.Deserialize<Request>(line, json)
                ?? throw new InvalidDataException("Missing request.");
            if (request.Id.Length is 0 or > 128 || request.Policy is not ("allow" or "deny" or "cancel") ||
                !routes.TryGetValue(request.Entry, out var selected) || request.Args.Length != selected.Value.Inputs.Length)
                throw new InvalidDataException("Invalid request or route.");
            var route = selected.Value;
            object[] args = new object[request.Args.Length];
            for (int i = 0; i < args.Length; i++)
                args[i] = route.InputLayout == null
                    ? ScalarJson.ReadValue(request.Args[i], route.Inputs[i])
                    : ScalarJson.ReadRecord(request.Args[i], route.InputLayout);
            current.Value = state;
            try
            {
                var token = state.Cancellation.Token;
                value = Value(route.Run(args, token, iterations));
                token.ThrowIfCancellationRequested();
                if (state.Pending is long ticks)
                    publication = new { sequence = Interlocked.Increment(ref published), value = ScalarJson.Publish(ticks) };
            }
            catch (Exception error) when (error is EntryCallLimitException or IterationLimitException)
            {
                return JsonSerializer.Serialize(new { id = request.Id, value = (object?)null, failure = error is IterationLimitException ? "IterationLimit" : "CallLimit",
                    calls = state.Calls, publication = (object?)null, detail = error.Message }, Json);
            }
            catch (ResultLimitException) { value = null; failure = "ResultLimit"; }
            catch (OperationCanceledException) { value = null; failure = "Cancelled"; }
            catch (Exception e) when (ScalarRunner.Classify(e is CompositionException { InnerException: { } cause } ? cause : e) is { } kind)
            {
                value = null;
                failure = kind.ToString();
            }
            finally { current.Value = null; }
        }
        catch (Exception e) when (current.Value == null && (e is InvalidDataException or JsonException or
            FormatException or InvalidOperationException or OverflowException or ArgumentException))
        {
            value = null;
            failure = "InvalidRequest";
        }
        return JsonSerializer.Serialize(new { id = state.Request?.Id, value, failure, calls = state.Calls, publication }, json);
    }

    // A service always publishes the full export set. A review is optional,
    // but a partial set of reviews must never turn into implicit route selection.
    private static ImmutableArray<EntryEffectContract> Reviews(EntryPackage? package, List<string> paths)
    {
        if (paths.Count == 0) return default;
        if (package == null)
            throw new InvalidDataException("--ceiling requires an entry package.");
        if (package.Exports.Length != paths.Count)
            throw new InvalidDataException("Supply one --ceiling FILE for each public entry.");
        var result = ImmutableArray.CreateBuilder<EntryEffectContract>(paths.Count);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Missing effect ceiling file.");
            using var file = File.OpenRead(path);
            long length = file.Length;
            if (length > EntryEffectContract.MaxBytes)
                throw new InvalidDataException("Effect ceiling exceeds host byte storage.");
            var bytes = new byte[length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new InvalidDataException("Effect ceiling changed while reading.");
            result.Add(EntryEffectContract.Read(bytes));
        }
        return result.MoveToImmutable();
    }

    public static int Run(EntryPackage? package, string[] args, EntryCatalog? catalog = null,
        ScalarPlan? scalar = null, string? route = null)
    {
        int workers = 1, frameBytes = 1 << 20, proofSlots = 65536;
        int? callLimit = null, resultLimit = null;
        var ceilings = new List<string>();
        bool explicitProof = false;
        long? iterationLimit = null;
        bool strict = false, calendar = false;
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "--ceiling" when i + 1 < args.Length:
                    ceilings.Add(args[++i]);
                    break;
                case "--workers" when i + 1 < args.Length && int.TryParse(args[++i], out workers) && workers is >= 1 and <= 64:
                    break;
                case "--iteration-limit" when i + 1 < args.Length && long.TryParse(args[++i], out long visits)
                    && visits >= 0: iterationLimit = visits; break;
                case "--call-limit" when i + 1 < args.Length && int.TryParse(args[++i], out int limit)
                    && limit >= 0: callLimit = limit; break;
                case "--proof-slots" when i + 1 < args.Length && int.TryParse(args[++i], out proofSlots)
                    && proofSlots is >= 0 and <= 1048576: explicitProof = true; break;
                case "--result-bytes" when i + 1 < args.Length && int.TryParse(args[++i], out int bytes)
                    && bytes > 0: resultLimit = bytes; break;
                case "--frame-bytes" when i + 1 < args.Length && int.TryParse(args[++i], out frameBytes)
                    && frameBytes is >= 1 and <= 4 << 20: break;
                case "--checked": strict = true; break;
                case "--calendar": calendar = true; break;
                default: throw new InvalidDataException("Expected [--iteration-limit 0..9223372036854775807] [--call-limit 0..2147483647] [--proof-slots 0..1048576] [--frame-bytes 1..4194304] [--result-bytes N for scalar plans or record-result packages] [--workers 1..64] [--checked] [--calendar] [--ceiling FILE per package export].");
            }
        if (calendar && catalog != null) throw new InvalidDataException("Catalogs cannot bind calendar effects.");
        if (scalar != null && (calendar || explicitProof || callLimit != null))
            throw new InvalidDataException("Scalar plans do not bind providers, named call limits or entry proof budgets.");
        bool boundedResults = scalar != null || package?.RecordResults.Count > 0;
        if (!boundedResults && resultLimit != null)
            throw new InvalidDataException("--result-bytes requires --scalar or a record-result package.");
        var reviews = Reviews(package, ceilings);
        using var service = scalar != null ? new EntryService(scalar, route!, strict)
            : catalog != null ? new EntryService(catalog, strict, proofSlots, callLimit)
            : new EntryService(package!, strict, calendar, proofSlots, callLimit, reviews);
        if (boundedResults) service.resultBytes = resultLimit ?? 16 << 20;
        service.maxLine = frameBytes;
        if (iterationLimit != null) service.iterations = new(iterationLimit);
        using var queue = new BlockingCollection<byte[]?>(workers * 2);
        using var abort = new CancellationTokenSource();
        var output = new object();
        var consumers = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
        {
            try
            {
                foreach (var line in queue.GetConsumingEnumerable(abort.Token))
                {
                    var response = service.Handle(line);
                    lock (output) Console.WriteLine(response);
                }
            }
            catch { abort.Cancel(); throw; }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try
        {
            using var input = Console.OpenStandardInput();
            foreach (var frame in service.Read(input)) queue.Add(frame, abort.Token);
        }
        finally
        {
            queue.CompleteAdding();
            Task.WhenAll(consumers).GetAwaiter().GetResult();
        }
        return 0;
    }

    // Drain a rejected line before admitting the next request. LF terminates
    // a frame. An unterminated final frame is also eligible at EOF.
    private IEnumerable<byte[]?> Read(Stream input)
    {
        var buffer = new byte[16384];
        using var frame = new MemoryStream();
        bool oversized = false;
        for (int n; (n = input.Read(buffer)) != 0;)
        {
            int start = 0;
            while (start < n)
            {
                int cut = Array.IndexOf(buffer, (byte)'\n', start, n - start);
                int size = (cut < 0 ? n : cut) - start;
                if (frame.Length + size > maxLine) oversized = true;
                if (!oversized) frame.Write(buffer, start, size);
                if (cut < 0) break;
                yield return oversized ? null : frame.ToArray();
                frame.SetLength(0);
                oversized = false;
                start = cut + 1;
            }
        }
        if (oversized || frame.Length != 0) yield return oversized ? null : frame.ToArray();
    }
}
