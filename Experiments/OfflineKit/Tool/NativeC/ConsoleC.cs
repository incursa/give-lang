// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Offline;

/// <summary>Lower a closed Console entry to one POSIX C translation unit.
/// Calls expand at compile time, with each parameter aliasing its caller's
/// producer. Dependencies become ordinary, statically named calls. No plan,
/// opcode table, indirect dispatch, or model reader goes into the file.</summary>
internal sealed partial class ConsoleC
{
    // Limit expansion separately from the Give reader. A short acyclic call
    // graph can still double its number of occurrences at each depth.
    private const int MaxValues = 4096, MaxDepth = 64, MaxEdges = 65536, MaxChars = 8 << 20;
    private readonly StringBuilder code = new();
    private readonly List<Value> values = [];
    private int edges, calls;

    // One executable invocation. A counted loop has a separate set of locals
    // for each lexical occurrence, reset together at the start of each visit.
    private sealed class Value(int id, string type, bool argument)
    {
        internal int Id => id;
        internal string Type => type;
        internal string Data { get; init; } = $"v{id}";
        internal string Demand { get; init; } = argument ? "success" : $"need_{id}()";
        internal bool Parameter => argument;
        internal bool Immediate { get; set; }
        internal Value[]? Fields { get; set; }
        internal bool OwnsText => type is "text" or "iteration.text";
        internal string Assign => OwnsText ? $"retain({Data})" : Data;
    }

    public static string Generate(EntryPackage package)
    {
        if (package is not { Library: null, RecordResults.Count: 0 })
            throw Unsupported("an open Console package");
        var entry = ConsoleHost.Link(package).Linked.Entry;
        if (entry.Inputs is not ([] or ["int"])) throw Unsupported("this entry signature");
        return new ConsoleC().Program(entry);
    }

    private static InvalidDataException Unsupported(string what) =>
        new($"Direct Console compilation does not support {what}. Use the offline kit's give build for a checked folder.");

    private void Line(string text)
    {
        if (code.Length + text.Length >= MaxChars) throw Unsupported("more than 8 MiB of generated code");
        code.Append(text).Append('\n');
    }

    private void Statement(string text) => Line("    " + text);

    private string Program(EntrySummary entry)
    {
        using var stream = typeof(ConsoleC).Assembly.GetManifestResourceStream("Give.Console.c")
            ?? throw new InvalidDataException("Missing native Console support.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        Line(reader.ReadToEnd());
        Value[] args = entry.Inputs.IsEmpty ? [] : [Declare("int", true)];
        var body = Expand(entry, args, 0);
        Line("\nint main(int argc, char **argv) {");
        Statement("signal(SIGPIPE, SIG_IGN);");
        if (args.Length == 0)
        {
            Statement("(void)argv;");
            Statement("if (argc != 1) return diagnostic(\"This program takes no arguments.\\n\");");
        }
        else Statement($"if (read_argument(&{args[0].Data}, argc, argv)) return 1;");
        Statement("Fault result = success;");
        // All roots run, including a Console write independent of a failed return.
        foreach (var root in entry.Plan.Roots)
            Statement($"result = join(result, {body[root].Demand});");
        foreach (int id in histories) Statement($"discard_{id}(latest_{id});");
        foreach (int id in recordings) Statement($"free_inputs_{id}();");
        foreach (var value in values.Where(v => v.OwnsText))
            Statement($"drop(&{value.Data});");
        Statement("if (result.first) return report(result);");
        string exit = body[entry.Plan.Result].Data;
        Statement($"if ({exit} < 0 || {exit} > 125)");
        Statement("    return diagnostic(\"Expected a Console exit status of 0 through 125.\\n\");");
        Statement($"return {exit};");
        Line("}");
        return code.ToString();
    }

    private static string Storage(string type)
    {
        string element = type.StartsWith("iteration.", StringComparison.Ordinal) ? type[10..] : type;
        return element switch
        {
            "bool" => "bool", "text" => "Text",
            _ when NativeInteger(element) => CInteger(element),
            _ when IsRecord(type) || IsState(element) => "bool", // true only for a constructed product
            _ => throw Unsupported($"type '{type}'")
        };
    }

    private Value Declare(string type, bool argument = false)
    {
        if (values.Count >= MaxValues) throw Unsupported($"more than {MaxValues} expanded values");
        var slot = new Value(values.Count + 1, type, argument) { Immediate = argument };
        values.Add(slot);
        Line($"static {Storage(type)} {slot.Data};");
        if (!argument)
        {
            Line($"static bool ready_{slot.Id};");
            Line($"static Fault error_{slot.Id};");
        }
        if (type.StartsWith("iteration.", StringComparison.Ordinal))
            Line($"static bool stop_{slot.Id};");
        return slot;
    }

    private static bool IsRecord(string type) => type.StartsWith("record.", StringComparison.Ordinal);

    private static string Label(string name) =>
        new(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' ? c : '_').ToArray());

    private Value[] Expand(EntrySummary entry, Value[] args, int depth, Slice? delayed = null)
    {
        if (depth > MaxDepth || ++calls > MaxValues) throw Unsupported("this expanded call graph");
        var plan = entry.Plan;
        var slots = new Value[plan.Steps.Length + 1];
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (a.Form == Form.Argument)
            {
                slots[a.Id] = args[a.Id - 1];
                continue;
            }
            if (delayed != null && !delayed.Needed.Contains(a.Id)) continue;
            if (delayed != null && delayed.Captured.TryGetValue(a.Id, out var cached))
            {
                slots[a.Id] = cached;
                continue;
            }
            edges += a.Inputs.Length + a.Guards.Length + a.After.Length +
                     step.Predecessors.AsSpan().Length + (step.Previous.HasValue ? 1 : 0);
            if (edges > MaxEdges) throw Unsupported($"more than {MaxEdges} expanded dependencies");
            var inputs = a.Inputs.Select(i => slots[i]).ToArray();
            Loop? loop = null;
            ulong? bitMask = null;
            bool call = a.Name.StartsWith("call.", StringComparison.Ordinal);
            if (call)
            {
                // Only the callee result is demanded, after the call's own
                // guards and serial dependencies. Its inputs stay lazy.
                var callee = entry.Dependencies.Single(d => d.Name == a.Name[5..]);
                inputs = [Expand(callee, inputs, depth + 1)[callee.Plan.Result]];
            }
            else if (Iteration.StepName(a.Name) is { } target)
            {
                if (pending != null) throw Unsupported("a nested loop in a delayed state update");
                var body = entry.Dependencies.Single(d => d.Name == target);
                Activity At(int slot) => plan.Steps[slot - 1].Activity;
                if (a.Inputs is [var bound, var seed, var word] && a.Effect == Effect.Pure &&
                    Monad.Library.PopCountLowering.TryMask(a, At(bound), At(seed), At(word), body.Plan, out ulong mask))
                    bitMask = mask;
                else loop = ExpandLoop(body, inputs, depth, Iteration.IsRange(a.Name));
            }
            Line($"\n/* {Label(entry.Name)} #{a.Id} {Label(a.Name)} */");
            var value = slots[a.Id] = Declare(a.Type);
            value.Immediate = a.Form == Form.Constant && a.After.IsEmpty && a.Guards.IsEmpty &&
                step.Previous == null && step.Predecessors.IsDefaultOrEmpty;
            if (a.Text is { } text) Literal(value.Id, text);
            if (a.Form == Form.Select && IsRecord(a.Type))
                value.Fields = SelectFields(inputs[0], inputs[1], inputs[2]);
            Line($"static Fault need_{value.Id}(void) {{");
            Statement($"Fault *saved = &error_{value.Id};");
            Statement($"if (ready_{value.Id}) return *saved;");
            Statement($"ready_{value.Id} = true;");
            Statement("Fault f = success;");
            if (step.Previous.HasValue || !step.Predecessors.IsDefaultOrEmpty)
            {
                if (step.Previous is int previous) Join(slots[previous]);
                foreach (int prior in step.Predecessors.AsSpan()) Join(slots[prior]);
                Check();
            }
            foreach (int guard in a.Guards)
            {
                var predicate = slots[Math.Abs(guard)];
                Join(predicate);
                Statement($"if (f.first || {predicate.Data} {(guard > 0 ? "==" : "!=")} 0) return *saved = f;");
            }
            if (!a.After.IsEmpty)
            {
                foreach (int prior in a.After) JoinWhole(slots[prior]);
                Check();
            }
            if (bitMask is ulong maskBits)
            {
                // Positive literal trip count, no stop or repeated position.
                // Preserve demand order. The accumulator only increases, so
                // a checked final addition catches every possible overflow.
                foreach (var input in inputs) Need(input);
                Statement($"int count = __builtin_popcountll((uint64_t){inputs[2].Data} & UINT64_C(0x{maskBits:X16}));");
                Statement($"if (__builtin_add_overflow({inputs[1].Data}, count, &{value.Data})) f = failure(OVERFLOW);");
            }
            else Operation(a, value, inputs, call, loop);
            Statement("return *saved = f;");
            Line("}");
        }
        return slots;
    }

    private void Join(Value input)
    {
        Statement($"f = join(f, {input.Demand});");
        if (pending != null) Statement($"if ({pending}) return success;");
    }
    private void Check() => Statement("if (f.first) return *saved = f;");
    private void Need(Value input) { Join(input); Check(); }

    // A success dependency on a product requires every field, in declaration
    // order. A projection requires only the selected producer. A skipped
    // guarded record has no children to demand.
    private void JoinWhole(Value input)
    {
        Join(input);
        if (input.Fields == null) return;
        Statement($"if ({input.Data}) {{");
        foreach (var child in input.Fields) JoinWhole(child);
        Statement("}");
    }

    private void Literal(int id, string text)
    {
        // Source text never becomes C syntax. Include a trailing sentinel for
        // empty literals, and use an explicit size even for embedded NUL.
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Line($"static const unsigned char text_{id}[] = {{");
        for (int i = 0; i < bytes.Length; i += 24)
            Statement(string.Join(',', bytes.AsSpan(i, Math.Min(24, bytes.Length - i)).ToArray()) + ",");
        Statement("0");
        Line("};");
    }

    private sealed record Loop(Value State, Value Index, Value Result, Value[] Roots, Value[] Locals);

    private Loop ExpandLoop(EntrySummary step, Value[] inputs, int depth, bool range)
    {
        if (IsState(inputs[1].Type)) return ExpandState(step, inputs, depth, range);
        if (inputs[0].Type is not ("int" or "text") ||
            (inputs[1].Type is not ("bool" or "text") && !NativeInteger(inputs[1].Type)))
            throw Unsupported("this iteration source or state");
        var state = Declare(inputs[1].Type, true);
        var index = Declare(inputs[0].Type == "text" ? "char" : "int", true);
        int start = values.Count;
        var slots = Expand(step, [state, index, ..inputs.Skip(2)], depth + 1);
        return new(state, index, slots[step.Plan.Result],
            [..step.Plan.Roots.Select(i => slots[i])], [..values.Skip(start)]);
    }

    private void CountedLoop(Value value, Value[] inputs, Loop loop, bool range)
    {
        // Match the checked runner's demand order. In a range the first
        // input is the start. The exclusive end is also a step capture.
        Need(inputs[0]);
        if (range) Need(inputs[2]);
        Need(inputs[1]);
        string state = loop.State.Data, index = loop.Index.Data;
        if (loop.State.Fields is { } fields)
        {
            value.Fields = fields;
            Statement($"{state} = true;");
            Statement($"visits_{loop.State.Id} = 0;");
            if (recordings.Contains(loop.State.Id)) Statement($"free_inputs_{loop.State.Id}();");
            if (histories.Contains(loop.State.Id))
            {
                Statement($"discard_{loop.State.Id}(latest_{loop.State.Id});");
                Statement($"latest_{loop.State.Id} = NULL;");
            }
            else foreach (var field in fields) Statement($"reached_{field.Id} = -1;");
        }
        else
        {
            if (loop.State.OwnsText) Statement($"drop(&{state});");
            Statement($"{state} = {inputs[1].Assign};");
        }
        if (inputs[0].Type == "text")
        {
            string text = inputs[0].Data;
            Statement($"for (size_t position = 0; position < {text}.size;) {{");
            Statement($"    {index} = next_symbol({text}.bytes, &position);");
        }
        else
        {
            string first = range ? inputs[0].Data : "0", end = inputs[range ? 2 : 0].Data;
            // Comparing endpoints directly also covers spans wider than int.
            // The last possible increment is INT32_MAX - 1 to INT32_MAX.
            Statement($"for ({index} = {first}; {index} < {end}; ++{index}) {{");
        }
        // Captures (including reads or lazy faults) belong to the enclosing
        // invocation. Only visit-local expressions lose their cached outcome.
        Reset(loop.Locals);
        foreach (var root in loop.Roots)
            Statement($"    f = join(f, {root.Demand});");
        Statement("    if (f.first) return *saved = f;");
        if (loop.State.Fields != null)
        {
            if (recordings.Contains(loop.State.Id))
                Statement($"    if (!save_inputs_{loop.State.Id}()) return *saved = host_error(NO_MEMORY);");
            Statement($"    ++visits_{loop.State.Id};");
        }
        else
        {
            if (loop.State.OwnsText) Statement($"    drop(&{state});");
            Statement($"    {state} = {loop.Result.Assign};");
        }
        Statement($"    if (stop_{loop.Result.Id}) break;");
        Statement("}");
        Statement($"{value.Data} = {loop.State.Assign};");
        if (loop.State.OwnsText) Statement($"drop(&{state});");
    }

    private void Reset(Value[] locals)
    {
        foreach (var local in locals.Where(v => !v.Parameter))
        {
            if (local.OwnsText) Statement($"    drop(&{local.Data});");
            if (local.Fields != null) Statement($"    {local.Data} = false;");
            Statement($"    ready_{local.Id} = false;");
        }
    }
}
