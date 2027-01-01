// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Monad.Computation;

public enum Effect { Pure, Read, Ordered }
public enum Form { Argument, Constant, Select, Apply }

/// <summary>One occurrence, in topological order. Type and operation names are
/// defined by the producer and host. Signed guards are tested outermost first.</summary>
public sealed record Activity(int Id, Form Form, string Name, string Type, ImmutableArray<int> Inputs,
    ImmutableArray<int> Guards, ImmutableArray<int> After, Effect Effect = Effect.Pure,
    string? Resource = null, int? Literal = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<string> Groups { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(TextConstants.Payload))]
    public string? Text { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ByteConstant? Bytes { get; init; }
}

/// <summary>Previous is the preceding occurrence on the same resource, even
/// across a skipped branch. It must settle successfully before testing Guards.</summary>
public sealed record Step(Activity Activity, int? Previous)
{
    // Grouped operations may need to join multiple independently ready predecessors.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<int> Predecessors { get; init; }
}

/// <summary>A finite invocation. Roots must all settle before returning Result.
/// Hosts bind operations separately and decide how to schedule independent work.</summary>
public sealed class Plan
{
    public const int MaxActivities = 256;
    public ImmutableArray<Step> Steps { get; }
    public int Result { get; }
    public ImmutableArray<int> Roots { get; }

    [JsonIgnore] public int TextBytes { get; }
    [JsonIgnore] public bool HasTextConstants { get; }

    [JsonIgnore] public int ConstantBytes { get; }
    [JsonIgnore] public bool HasByteConstants { get; }
    [JsonIgnore] public bool HasLineConstants { get; }
    [JsonIgnore] public bool UsesArrayLengths { get; }
    [JsonIgnore] public bool UsesTextRanges { get; }
    [JsonIgnore] public bool UsesColumns { get; }
    internal bool UninterpretedOperations { get; }

    // A legacy capability may have exactly the signature of a new intrinsic.
    // Preserve that distinction when the caller explicitly chose generic data.
    internal Plan AsGeneric() => UsesArrayLengths || UsesColumns || UsesTextRanges ? new Plan(this) : this;
    private Plan(Plan generic)
    {
        (Steps, Result, Roots) = (generic.Steps, generic.Result, generic.Roots);
        (TextBytes, HasTextConstants) = (generic.TextBytes, generic.HasTextConstants);
        (ConstantBytes, HasByteConstants, HasLineConstants) =
            (generic.ConstantBytes, generic.HasByteConstants, generic.HasLineConstants);
        UninterpretedOperations = true;
    }

    private Plan(ImmutableArray<Step> steps, int result, ImmutableArray<int> roots,
        int textBytes, bool hasText, int byteCount, bool hasBytes, bool hasLines)
    {
        UsesArrayLengths = steps.Any(s => s.Activity is { Form: Form.Apply, Effect: Effect.Pure, Type: "int" } a &&
            a.Name switch
            {
                "CountAppend" or "CountReplace" => a.Inputs is [var size, var arg] &&
                    steps[size - 1].Activity.Type == "int" && steps[arg - 1].Activity.Type == "int",
                "RecordReady" => a.Inputs is [var row] && steps[row - 1].Activity.Type.StartsWith("record.", StringComparison.Ordinal),
                _ => false
            });
        UsesTextRanges = steps.Any(s => s.Activity is
            { Form: Form.Apply, Effect: Effect.Pure, Name: "CodePointRange", Type: "text", Inputs: [var text, var first, var limit] } &&
            steps[text - 1].Activity.Type == "text" && steps[first - 1].Activity.Type == "int" &&
            steps[limit - 1].Activity.Type == "int");
        UsesColumns = steps.Any(s => s.Activity is { Form: Form.Apply, Effect: Effect.Pure } a &&
            a.Name.StartsWith("Column", StringComparison.Ordinal) &&
            ColumnOperation.Valid(a.Name, a.Type, [.. a.Inputs.Select(id => steps[id - 1].Activity.Type)]));
        (Steps, Result, Roots, TextBytes, HasTextConstants) = (steps, result, roots, textBytes, hasText);
        (ConstantBytes, HasByteConstants, HasLineConstants) = (textBytes + byteCount, hasBytes, hasLines);
    }

    /// <summary>Conservative dependencies of every completion root in slot order.
    /// Both alternatives of a selection are possible. Use a trace for actual demand.
    /// Slots omitted here still participate in verification and the host contract.</summary>
    public ImmutableArray<int> ReachableSlots() => ReachableSlots(null);

    // Validated call summaries may narrow value inputs only. Permissions,
    // guards, ordering and all completion roots always participate.
    internal ImmutableArray<int> ReachableSlots(Func<Activity, ImmutableArray<int>>? valueInputs)
    {
        Span<bool> needed = Steps.Length <= MaxActivities ? stackalloc bool[Steps.Length + 1] : new bool[Steps.Length + 1];
        needed.Clear();
        foreach (int id in Roots) needed[id] = true;
        for (int i = Steps.Length; i > 0; i--)
        {
            if (!needed[i]) continue;
            var step = Steps[i - 1];
            var a = step.Activity;
            if (step.Previous is int prior) needed[prior] = true;
            foreach (int id in step.Predecessors.AsSpan()) needed[id] = true;
            foreach (int id in a.Guards) needed[Math.Abs(id)] = true;
            foreach (int id in a.After) needed[id] = true;
            foreach (int id in valueInputs == null ? a.Inputs : valueInputs(a)) needed[id] = true;
        }
        var result = ImmutableArray.CreateBuilder<int>();
        for (int id = 1; id <= Steps.Length; id++)
            if (needed[id]) result.Add(id);
        return result.DrainToImmutable();
    }

    // Standalone evaluators size recursive scratch storage for this profile.
    // A caller may pass a body obtained from a package directly, without JSON.
    internal void RequireStandalone()
    {
        if (Steps.Length > MaxActivities || Steps.Any(s => s.Activity.Inputs.Length > MaxActivities ||
            s.Activity.After.Length > MaxActivities || s.Activity.Guards.Length > MaxActivities))
            throw new InvalidDataException("Wide bodies require an entry package.");
    }

    // Check structural visibility here. The producer and host independently
    // validate operation signatures, predicate types and available capabilities.
    public static Plan Create(ImmutableArray<Activity> activities, int result)
    {
        if (activities.IsDefaultOrEmpty || result < 1 || result > activities.Length)
            throw new InvalidDataException("Expected at least one activity and an existing result.");
        static bool Identifier(string? value) => value is { Length: > 0 and <= 200 } &&
            (value[0] == '_' || char.IsAsciiLetter(value[0])) &&
            value.All(c => c == '_' || char.IsAsciiLetterOrDigit(c));

        var last = new Dictionary<(string Resource, string? Group), int>();
        var grouped = new Dictionary<string, bool>(StringComparer.Ordinal);
        var steps = ImmutableArray.CreateBuilder<Step>(activities.Length);
        int arguments = 0, textBytes = 0;
        int byteCount = 0;
        bool hasText = false, hasBytes = false, hasLines = false;
        foreach (var a in activities)
        {
            if (a == null || a.Id != steps.Count + 1 || string.IsNullOrWhiteSpace(a.Name) ||
                string.IsNullOrWhiteSpace(a.Type) || !Enum.IsDefined(a.Effect) || !Enum.IsDefined(a.Form) ||
                a.Inputs.IsDefault || a.After.IsDefault || a.Guards.IsDefault)
                throw new InvalidDataException($"Malformed activity at slot {steps.Count + 1}.");
            // Independent producers can bind a plan without ever writing it.
            // No identifier may change identity when encoded later.
            PlanDocument.CheckIdentifier(a.Name);
            PlanDocument.CheckIdentifier(a.Type);

            void Check(bool ok)
            {
                if (!ok) throw new InvalidDataException($"Invalid {a.Form} or dependency at slot {a.Id}.");
            }

            Check((a.Effect == Effect.Ordered) == (a.Resource != null));
            Check(a.Form == Form.Apply || a.Effect == Effect.Pure);
            if (a.Bytes is { } octets)
            {
                Check(a is { Form: Form.Constant, Literal: null, Text: null });
                byteCount += octets.Length;
                if (a.Name == "Lines")
                {
                    Check(a.Type == "lines");
                    LineConstants.Validate(octets);
                    hasLines = true;
                }
                else
                {
                    Check(a is { Name: "Bytes", Type: "bytes" });
                    hasBytes = true;
                }
            }
            else if (a.Text is { } payload)
            {
                Check(a is { Form: Form.Constant, Name: "Text", Type: "text", Literal: null });
                textBytes = TextConstants.Add(textBytes, payload, a.Id);
                hasText = true;
            }
            else Check(a.Literal.HasValue == (a.Form is Form.Constant or Form.Argument));
            if (byteCount + textBytes > TextConstants.MaxBodyBytes)
                throw new InvalidDataException($"Slot {a.Id} brings combined byte and text constants to {byteCount + textBytes} bytes, exceeding {TextConstants.MaxBodyBytes} allowed bytes.");
            if (a.Form is Form.Argument or Form.Constant) Check(a.Inputs.IsEmpty);
            if (a.Form == Form.Argument)
            {
                Check(a.Id == arguments + 1 && a.Literal == arguments && a.After.IsEmpty && a.Guards.IsEmpty);
                arguments++;
            }
            if (a.Form == Form.Select) Check(a.Inputs.Length == 3);
            Check(a.After.All(id => id > 0 && id < a.Id) && a.After.Distinct().Count() == a.After.Length);
            for (int i = 0; i < a.Guards.Length; i++)
            {
                int guard = a.Guards[i];
                Check(guard != 0 && guard > -a.Id && guard < a.Id);
                Check(a.Guards.AsSpan(0, i).StartsWith(activities[Math.Abs(guard) - 1].Guards.AsSpan()));
            }
            for (int i = 0; i < a.Inputs.Length; i++)
            {
                int id = a.Inputs[i];
                Check(id > 0 && id < a.Id);
                var producer = activities[id - 1];
                var required = producer.Guards.AsSpan();
                var scope = a.Guards.AsSpan();
                Check(scope.StartsWith(required) ||
                    (a.Form == Form.Select && i > 0 && required.Length == scope.Length + 1 &&
                     required.StartsWith(scope) && required[^1] == (i == 1 ? a.Inputs[0] : -a.Inputs[0])));
                if (a.Form == Form.Select && i > 0) Check(producer.Type == a.Type);
            }

            int? previous = null;
            ImmutableArray<int> predecessors = default;
            Check(a.Groups.IsDefault || a.Effect == Effect.Ordered);
            if (a.Resource is { } key)
            {
                Check(!string.IsNullOrWhiteSpace(key));
                PlanDocument.CheckIdentifier(key);
                bool shared = !a.Groups.IsDefault;
                Check(!grouped.TryGetValue(key, out bool prior) || prior == shared);
                grouped[key] = shared;
                if (shared)
                {
                    Check(Identifier(key) && a.Groups.Length is >= 1 and <= 16 &&
                        a.Groups.All(Identifier) &&
                        a.Groups.Distinct(StringComparer.Ordinal).Count() == a.Groups.Length);
                    predecessors = [.. a.Groups.Select(g => last.GetValueOrDefault((key, g)))
                        .Where(id => id != 0).Distinct().Order()];
                    foreach (var group in a.Groups) last[(key, group)] = a.Id;
                }
                else
                {
                    if (last.TryGetValue((key, null), out int predecessor)) previous = predecessor;
                    last[(key, null)] = a.Id;
                }
            }
            steps.Add(new(a, previous) { Predecessors = predecessors });
        }
        if (!activities[result - 1].Guards.IsEmpty) throw new InvalidDataException("A result cannot be guarded.");
        return new(steps.MoveToImmutable(), result, [result, .. last.Values.Where(id => id != result).Distinct().Order()],
            textBytes, hasText, byteCount, hasBytes, hasLines);
    }
}
