// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.Text.Json;
using Give.Bcl;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

// Used only by the project test tool. Keep real console writes on stdout.
// Validate the package and caller framing outside the observed execution.
string? expectedFailure = args is ["--expect-console-failure", _, _, _] ? args[1] : null;
if (expectedFailure != null) args = args[2..];
bool outcome = args is ["--transform-outcome", _, _];
if (outcome) args = args[1..];
bool inspect = args is ["--inspect-entry", _, _];
string? entry = args is ["--run-entry", _, _, _] || inspect ? args[2] : null;
if (entry != null) args = [args[1], inspect ? "-" : args[3]];
bool retained = args is ["--observe-activations", _, _];
bool observing = retained || args is ["--observe", _, _];
if (observing) args = args[1..];
bool activations = args is ["--trace-activations", _, _];
bool tracing = activations || args is ["--trace", _, _];
if (tracing) args = args[1..];
bool streaming = args is ["--stream", _, _];
if (streaming) args = args[1..];

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("RecordRunner PLAN INPUT|- [WORKERS] or RecordRunner --stream PLAN INPUT|-");
    return 2;
}

bool consoleSession = false;
try
{
    int workers = Math.Min(Environment.ProcessorCount, 4);
    if (args.Length == 3 && (!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture,
        out workers) || workers is < 1 or > 64))
        throw new ArgumentException("Expected 1..64 workers.");
    using var file = File.OpenRead(args[0]);
    // Source trace envelopes carry the plan plus at most 17 × 256 locations.
    if (file.Length > (tracing ? ScalarPlan.MaxBytes + (1 << 20) : EntryPackage.MaxBytes))
        throw new InvalidDataException("Oversize plan.");
    var bytes = new byte[file.Length];
    file.ReadExactly(bytes);
    if (tracing)
    {
        var bundle = JsonElement.Parse(bytes);
        var traced = ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(bundle.GetProperty("plan").GetRawText()));
        var locations = bundle.GetProperty("locations");
        var traceInput = RecordInput.Read(traced.Input, args[1]);
        var capture = activations ? ScalarRunner.TraceWithActivations(traced, traceInput) : null;
        var replay = capture?.Replay ?? ScalarRunner.Trace(traced, traceInput);
        var events = replay.Events.Select(e =>
        {
            var at = locations.GetProperty(e.Function)[e.Slot - 1];
            return new { function = e.Function, slot = e.Slot, operation = e.Operation,
                phase = e.Phase, value = e.Value, iteration = e.Iteration, proven = e.Proven,
                fields = e.Fields, handledBy = e.HandledBy, caught = e.Caught,
                line = at.GetProperty("line").GetInt32(), column = at.GetProperty("column").GetInt32() };
        });
        var failure = replay.Failure?.ToString();
        Console.WriteLine(capture == null
            ? JsonSerializer.Serialize(new { events, truncated = replay.Truncated, failure })
            : JsonSerializer.Serialize(new { events, truncated = replay.Truncated, failure, capture.Activations,
                capture.EventActivations, capture.ActivationTruncated }, JsonSerializerOptions.Web));
        return 0;
    }
    var kind = JsonElement.Parse(bytes).TryGetProperty("schema", out var schema) &&
        schema.ValueKind == JsonValueKind.String ? schema.GetString() : null;
    bool isTransform = kind is TransformPlan.Schema or TransformPlan.RecordSchema;
    if (kind?.StartsWith("give.transform.", StringComparison.Ordinal) == true && !isTransform)
        throw new InvalidDataException("Unsupported transform version.");
    if (outcome && !isTransform) throw new InvalidDataException("Expected a transform.");
    if (kind == EntryPackage.RecordSchema)
        throw new InvalidDataException("Record-result packages require give serve and an explicit route.");
    bool console = kind != "give.entries.v2" && EntryPackage.IsSupportedSchema(kind);
    if (expectedFailure != null && (!console ||
        !Enum.IsDefined(typeof(ScalarFailure), expectedFailure)))
        throw new InvalidDataException("Expected a console entry and a known failure kind.");
    if (entry == null && console)
    {
        consoleSession = true;
        if (streaming || args.Length != 2) throw new InvalidDataException("Console runs take one input path.");
        var host = ConsoleHost.Link(EntryPackage.Read(bytes));
        var signature = host.Linked.Entry;
        // On a Unix terminal ConsoleStream.ReadByte can re-encode a
        // scalar into a one-byte buffer. Borrow the raw tty instead.
        // Keep redirected input unbuffered so the next command sees
        // exactly the bytes beyond our last read.
        using Stream? inputStream = !host.ReadsInput && signature.Inputs.IsEmpty ? null :
            args[1] != "-" ? File.OpenRead(args[1]) :
            OperatingSystem.IsWindows() ? new BufferedStream(Console.OpenStandardInput()) :
            Console.IsInputRedirected ? Console.OpenStandardInput() :
            new FileStream(new SafeFileHandle(0, ownsHandle: false), FileAccess.Read, bufferSize: 1);
        using Stream stdout = OperatingSystem.IsWindows() ? Console.OpenStandardOutput() : new UnixOutput(1);
        var capabilities = ConsoleCapabilities.Terminal(!Console.IsOutputRedirected,
            args[1] == "-" && !Console.IsInputRedirected, Environment.GetEnvironmentVariable("TERM"),
            Environment.GetEnvironmentVariable("NO_COLOR"));
        var runner = host.CreateRunner(host.ReadsInput ? inputStream : null, stdout, capabilities);
        object[] parameters = signature.Inputs.IsEmpty ? [] : [RecordInput.Read(signature.Inputs[0], inputStream!)];
        int status;
        try { status = (int)Execute(runner, parameters, bytes, observing, retained); }
        catch (Exception error) when (expectedFailure != null && ScalarRunner.Classify(error) is { } actual)
        {
            if (actual.ToString() == expectedFailure) return 0;
            throw new InvalidDataException($"Expected {expectedFailure}, got {actual}.");
        }
        if (status is < 0 or > 125) throw new InvalidDataException("Expected a console exit status from 0 to 125.");
        if (expectedFailure != null)
            throw new InvalidDataException($"Expected {expectedFailure}, got exit {status}.");
        return status;
    }
    if (inspect)
    {
        var app = ScalarComposition.Read(bytes);
        var route = app.Entry(entry!);
        var summary = route.Calls.Distinct(StringComparer.Ordinal).ToDictionary(name => name, app.Summary);
        Console.WriteLine(JsonSerializer.Serialize(new { entry, input = app.Input(entry!), output = app.Output(entry!),
            calls = route.Calls, parts = summary,
            occurrences = app.Analyze(entry!).Stages.Select((stage, index) => new { index,
                part = route.Calls[index], analyzed = stage != null,
                proven = stage?.Checks.Count(c => c.Proven), checks = stage?.Checks.Length })
        }, JsonSerializerOptions.Web));
        return 0;
    }
    if (kind?.StartsWith("give.entries.", StringComparison.Ordinal) == true)
        throw new InvalidDataException(kind == "give.entries.v2" ? "Linked entry packages require give serve." :
            $"Unsupported entry package version. Expected {EntryPackage.SupportedSchemas}.");
    if (isTransform || entry != null || kind?.StartsWith("give.scalar.", StringComparison.Ordinal) == true)
    {
        if (streaming) throw new InvalidDataException("Scalar values require buffered publication.");
        object result;
        if (isTransform)
        {
            if (entry != null) throw new InvalidDataException("Expected a standalone transform.");
            var transform = TransformPlan.Read(bytes);
            var linked = transform.Package.Link([transform.Name], [])[transform.Name];
            var runner = new EntryRunner(linked, (_, _) => throw new InvalidDataException("Unexpected host call."));
            // Validate the one public input before observing execution or
            // classifying value failures. A record may bind several entry ports.
            var inputValues = TransformArguments.Bind(transform, RecordInput.Read(transform.Input, args[1]));
            try { result = Execute(runner, inputValues, bytes, observing, retained); }
            catch (Exception error) when (outcome && ScalarRunner.Classify(error) is { } failure)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { failure = failure.ToString() }));
                return 0;
            }
            if (outcome)
            {
                Console.WriteLine("{\"failure\":null}");
                return 0;
            }
        }
        else if (entry != null)
        {
            var app = ScalarComposition.Read(bytes);
            result = CompositionRunner.Run(app, entry, RecordInput.Read(app.Input(entry), args[1]));
        }
        else
        {
            var scalar = ScalarPlan.Read(bytes);
            result = ScalarRunner.Run(scalar, RecordInput.Read(scalar.Input, args[1]));
        }
        Console.WriteLine(JsonSerializer.Serialize(ScalarJson.Publish(result),
            new JsonSerializerOptions { MaxDepth = ScalarJson.MaxDepth }));
        return 0;
    }
    if (kind is SegmentPlan.Schema or SegmentPlan.SchemaV2)
    {
        var segments = SegmentPlan.Read(bytes);
        using var stream = args[1] == "-" ? Console.OpenStandardInput() : File.OpenRead(args[1]);
        var binding = new SegmentSource(segments.Framing, (width, visit, token) =>
        {
            if (segments.Framing == Packets.Contract) Packets.Visit(stream, width, visit, token);
            else Segments.Visit(stream, width, visit, token);
        });
        if (streaming)
        {
            SegmentRunner.Visit(segments, binding, (index, value) =>
                Console.WriteLine(FormattableString.Invariant($"[\"{index}\",\"{value}\"]")));
            return 0;
        }
        var pairs = SegmentRunner.Run(segments, binding);
        Console.WriteLine(JsonSerializer.Serialize(pairs.Select(pair =>
            pair.Select(n => n.ToString(CultureInfo.InvariantCulture)))));
        return 0;
    }
    if (streaming) throw new InvalidDataException("Streaming publication requires indexed segment output.");
    var plan = PipelinePlan.Read(bytes);

    // Partition permission belongs to this exact set of bindings. A generic
    // prefix operation might change cuts or decoder state at a block boundary.
    if (plan.Range is not { Reset: "Lines.NextBlock", Cut: "Lines.NextLine", Minimum: 1 })
        throw new InvalidDataException("Expected LF records.");
    DecodeRecord decode = plan.Decode.Name switch
    {
        "Numbers.Int32" => Records.Int32,
        "Http.Status" => Records.Status,
        _ => throw new InvalidDataException("Unsupported decoder.")
    };
    var source = new RecordSource(plan.Range.Reset, plan.Range.Cut, 1, plan.Decode.Name,
        Records.NextBlock, Records.NextLine, decode);
    using var input = args[1] == "-" ? Console.OpenStandardInput() : File.OpenRead(args[1]);
    var output = PipelineRunner.RunLines(plan, input, source, workers);
    Console.WriteLine(JsonSerializer.Serialize(output.Select(n => n.ToString(CultureInfo.InvariantCulture))));
    return 0;
}
catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException
    or KeyNotFoundException or IndexOutOfRangeException or FormatException
    or UnauthorizedAccessException or ArithmeticException or JsonException or InvalidOperationException)
{
    if (consoleSession && !OperatingSystem.IsWindows())
    {
        using var error = new UnixOutput(2);
        try { error.Write(System.Text.Encoding.UTF8.GetBytes(e.Message + "\n")); }
        catch (IOException) { } // A closed diagnostic pipe must not mask the original failure.
    }
    else Console.Error.WriteLine(e.Message);
    return 1;
}

static object Execute(EntryRunner runner, object[] args, byte[] bytes, bool observe, bool retained)
{
    if (!observe) return runner.Run(args);
    var log = retained ? new ApplicationLog(trackInvocations: true) : new ApplicationLog();
    bool success = false;
    try
    {
        var result = runner.RunObserved(args,log);
        success = true;
        return result;
    }
    finally
    {
        string plan = ApplicationChannel.Digest(bytes.AsSpan().TrimEnd((byte)10));
        if (!retained)
            ApplicationChannel.Send(new {schema = "give.editor.run.v1", plan, success, log.Truncated, log.Events});
        else
        {
            // Caller navigation requires a complete join with settled call sites.
            // Keep only the ordinary status prefix if either cap was reached.
            bool capped = log.Truncated || log.ActivationTruncated;
            ApplicationChannel.Send(new {schema = "give.editor.run.v2", plan, success, truncated = capped,
                log.Events, activations = capped ? null : log.Activations,
                eventActivations = capped ? null : log.EventActivations});
        }
    }
}
