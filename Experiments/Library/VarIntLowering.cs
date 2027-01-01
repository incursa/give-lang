// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

// A structural proof for canonical unsigned base-128 loops. Only the lowered
// operations count. The library, helper, loop, record and member names are free.
internal static class VarIntLowering
{
    internal sealed record Decoder(bool Tag, bool[] Narrow);
    internal enum Kind { Byte, Word, Payload }
    internal readonly record struct Piece(Kind Kind, int Input);

    private static bool Single(Plan p) => p.Roots is [var root] && root == p.Result &&
        p.Result == p.Steps.Length && p.Steps.All(s => s.Activity.Effect == Effect.Pure);

    // Match the complete control graph, including completion dependencies.
    // A missing row poisons the match without indexing beyond the plan.
    private sealed class Pattern(Plan body)
    {
        private int index;
        public bool Valid { get; private set; } = Single(body);
        public bool Complete => Valid && index == body.Steps.Length;
        public int[] Guards = [];
        public int After;
        public Activity? Next => index < body.Steps.Length ? body.Steps[index].Activity : null;

        public int Take(string name, string type, ReadOnlySpan<int> args, int? literal = null)
        {
            var a = Next;
            Valid &= a != null && a.Name == name && a.Type == type && a.Literal == literal &&
                a.Inputs.AsSpan().SequenceEqual(args) && a.Guards.AsSpan().SequenceEqual(Guards) &&
                (After == 0 ? a.After.IsEmpty : a.After is [var id] && id == After);
            return ++index;
        }
        public int Int(int n) => Take("Const", "int", [], n);
        public int Flag(int condition) => Take("Flag", "int", [condition]);
        public int BreakIf(int flag) => Take("Select", "int", [flag, Int(2), Int(0)]);
        public int Arg(string type, int n) => Take("Parameter", type, [], n);
    }

    private const string EncodeState = "locals.ulong.bytes", DecodeState = "locals.ulong.int.bool";

    internal static bool EncodeLoop(Plan body)
    {
        var p = new Pattern(body);
        var state = p.Arg(EncodeState, 0);
        p.Arg("int", 1);
        var word = p.Take("BlockField.0", "ulong", [state]);
        var output = p.Take("BlockField.1", "bytes", [state]);
        var low = p.Take("BitAnd", "ulong", [word, p.Take("Const", "ulong", [], 127)]);
        var bits = p.Take("CastChecked", "int", [low]);
        var rest = p.Take("Ushr", "ulong", [word, p.Int(7)]);
        int Done() => p.Flag(p.Take("Same", "bool", [rest, p.Take("CastChecked", "ulong", [p.Int(0)])]));
        var done = Done();
        p.Guards = [-done];
        var more = p.Take("BitOr", "int", [bits, p.Int(128)]);
        p.Guards = [];
        var octet = p.Take("Select", "int", [done, bits, more]);
        var bytes = p.Take("ConcatBytes", "bytes", [output, p.Take("Byte", "bytes", [octet])]);
        var stop = p.Take("AtLeast", "bool", [p.BreakIf(Done()), p.Int(2)]);
        var next = p.Take("BlockState", EncodeState, [rest, bytes]);
        p.Take("BlockResult", "iteration." + EncodeState, [stop, next]);
        return p.Complete;
    }

    internal static bool DecodeLoop(Plan body)
    {
        var p = new Pattern(body);
        var state = p.Arg(DecodeState, 0);
        var i = p.Arg("int", 1);
        var data = p.Arg("bytes", 2);
        var limit = p.Arg("int", 3);
        var high = p.Arg("int", 4);
        var word = p.Take("BlockField.0", "ulong", [state]);
        var offset = p.Take("BlockField.1", "int", [state]);
        var done = p.Take("BlockField.2", "bool", [state]);
        var size = p.Take("ByteCount", "int", [data]);
        var end = p.BreakIf(p.Flag(p.Take("Same", "bool", [offset, size])));
        p.Guards = [-end];
        var zero = p.Int(0);
        var view = p.Take("Slice", "view", [data, offset, p.Int(1)]);
        var b = p.Take("ByteAt", "int", [view, zero]);
        var last = p.Take("Same", "bool", [i, p.Take("Sub", "int", [limit, p.Int(1)])]);
        var check = p.Flag(last);
        p.Guards = [-end, check];
        var large = p.Take("Greater", "bool", [b, high]);
        p.Guards = [-end];
        var invalid = p.BreakIf(p.Flag(p.Take("Select", "bool", [check, large, last])));
        p.Guards = [-end, -invalid];
        var bits = p.Take("CastChecked", "ulong", [p.Take("BitAnd", "int", [b, p.Int(127)])]);
        var shift = p.Take("Mul", "int", [p.Int(7), i]);
        var result = p.Take("BitOr", "ulong", [word, p.Take("Shl", "ulong", [bits, shift])]);
        var next = p.Take("Add", "int", [offset, p.Int(1)]);
        var terminal = p.Take("Less", "int", [b, p.Int(128)]);
        p.Guards = [-end, -invalid, terminal];
        var first = p.Take("Same", "bool", [i, p.Int(0)]);
        var skip = p.Flag(first);
        p.Guards = [-end, -invalid, terminal, -skip];
        var nonzero = p.Take("Different", "bool", [b, p.Int(0)]);
        p.Guards = [-end, -invalid, terminal];
        var canonical = p.Take("Select", "bool", [skip, first, nonzero]);
        p.Guards = [-end, -invalid];
        var valid = p.Take("Select", "bool", [terminal, canonical, done]);
        var action = p.BreakIf(terminal);
        // Both early breaks return the old state without consuming a byte.
        foreach (int stop in new[] { invalid, end })
        {
            p.Guards = stop == invalid ? [-end] : [];
            result = p.Take("Select", "ulong", [stop, word, result]);
            next = p.Take("Select", "int", [stop, offset, next]);
            valid = p.Take("Select", "bool", [stop, done, valid]);
            action = p.Take("Select", "int", [stop, stop, action]);
        }
        var exit = p.Take("AtLeast", "bool", [action, p.Int(2)]);
        var updated = p.Take("BlockState", DecodeState, [result, next, valid]);
        p.Take("BlockResult", "iteration." + DecodeState, [exit, updated]);
        return p.Complete;
    }

    internal static Decoder? Reader(ScalarPlan plan)
    {
        if (plan.Input != "bytes" || plan.OutputLayout is not { Nested: false } layout ||
            layout.Leaves.Length > 64 || plan.Functions.Count != 1 || plan.UsesColumns ||
            plan.HasByteConstants || !DecodeLoop(plan.Functions.Values.Single())) return null;
        string loop = "Iterate." + plan.Functions.Keys.Single();
        var p = new Pattern(plan.Body);
        var data = p.Arg("bytes", 0);
        var fields = new List<int>();
        var widths = new List<bool>();
        bool tag = plan.Body.Steps.Length > 4 && plan.Body.Steps[4].Activity.Name == "Slice";
        if (tag)
        {
            var start = p.Int(0);
            var zero = p.Int(0);
            var view = p.Take("Slice", "view", [data, start, p.Int(1)]);
            fields.Add(p.Take("ByteAt", "int", [view, zero]));
        }
        int offset = p.Int(tag ? 1 : 0);
        while (p.Valid && p.Next is { Name: "Const" } bound && widths.Count < 63)
        {
            bool narrow = bound.Literal == 5;
            widths.Add(narrow);
            int limit = p.Int(narrow ? 5 : 10);
            int max = p.Int(narrow ? 15 : 1);
            int positive = p.Take("AtLeast", "bool", [offset, p.Int(0)]);
            int guard = p.Flag(positive);
            p.Guards = [guard];
            int size = p.Take("ByteCount", "int", [data]);
            int inside = p.Take("Truth", "bool", [p.Take("Less", "int", [offset, size])]);
            p.Guards = [];
            int valid = p.Flag(p.Take("Select", "bool", [guard, inside, positive]));
            p.After = p.Take("Require", "int", [valid, valid]);
            int zero = p.Take("Const", "ulong", [], 0);
            int done = p.Take("Truth", "bool", [p.Int(0)]);
            int state = p.Take("BlockState", DecodeState, [zero, offset, done]);
            int read = p.Take(loop, DecodeState, [limit, state, data, limit, max]);
            int value = p.Take("BlockField.0", "ulong", [read]);
            int next = p.Take("BlockField.1", "int", [read]);
            done = p.Take("BlockField.2", "bool", [read]);
            value = p.Take("Require", "ulong", [p.Flag(done), value]);
            offset = p.Take("Require", "int", [p.Flag(done), next]);
            p.After = 0;
            fields.Add(narrow ? p.Take("CastChecked", "uint", [value]) : value);
        }
        fields.Add(offset);
        p.Take("PublishRecord", plan.Output, fields.ToArray());
        return p.Complete && widths.Count > 0 && fields.Count == layout.Leaves.Length
            ? new Decoder(tag, widths.ToArray()) : null;
    }

    internal static Piece[]? Writer(ScalarPlan plan)
    {
        var b = plan.Body;
        if (plan.Functions.Count != 1 || !Single(b) || plan.InputLayout?.Nested == true ||
            !EncodeLoop(plan.Functions.Values.Single()) ||
            b.Steps.Any(s => !s.Activity.After.IsEmpty || !s.Activity.Guards.IsEmpty)) return null;
        var loop = "Iterate." + plan.Functions.Keys.Single();
        var pieces = new List<Piece>();
        var inputs = NumericTarget.Inputs(plan);
        if (inputs.Any(t => t is not ("bytes" or "int" or "uint" or "ulong"))) return null;
        int budget = NumericTarget.MaxWriterBytes;
        bool payload = false;
        bool word = false;
        Activity At(int id) => b.Steps[id - 1].Activity;
        int Input(Activity a)
        {
            if (a.Form == Form.Argument && plan.InputLayout == null) return 0;
            if (a.Inputs is [var id] && At(id).Form == Form.Argument)
                for (int i = 0; i < inputs.Length; i++)
                    if (a.Name == $"Field.{i}" && a.Type == inputs[i]) return i;
            return -1;
        }
        bool Add(Kind kind, Activity a)
        {
            int i = Input(a);
            if (i < 0) return false;
            pieces.Add(new(kind, i));
            budget -= kind == Kind.Word ? 10 : 1;
            word |= kind == Kind.Word;
            payload = kind == Kind.Payload;
            return budget >= 0;
        }
        bool Visit(int id, int depth)
        {
            // Restrict the borrow to a single final copy. All byte range
            // faults then precede the only possible aggregate size failure.
            if (depth > 64 || payload) return false;
            var a = At(id);
            if (a.Name == "ConcatBytes")
                return Visit(a.Inputs[0], depth + 1) && Visit(a.Inputs[1], depth + 1);
            if (a.Name == "Byte" && At(a.Inputs[0]) is { Type: "int" } tag)
                return Add(Kind.Byte, tag);
            if (a.Name != "BlockField.1") return a.Type == "bytes" && Add(Kind.Payload, a);
            var run = At(a.Inputs[0]);
            if (run.Name != loop || run.Inputs is not [var limit, var initial] ||
                At(limit) is not { Name: "Const", Literal: 10 } ||
                At(initial) is not { Name: "BlockState", Inputs: [var value, var empty] } ||
                At(empty) is not { Name: "Utf8", Inputs: [var text] } || At(text).Text != "") return false;
            var n = At(value);
            if (n.Name == "CastChecked" && n.Type == "ulong")
            {
                var source = At(n.Inputs[0]);
                if (source.Name == "ByteCount") return Add(Kind.Word, At(source.Inputs[0]));
                if (source.Type == "uint") return Add(Kind.Word, source);
                return false;
            }
            return n.Type == "ulong" && Add(Kind.Word, n);
        }
        return Visit(b.Result, 0) && word && payload == (NumericTarget.Payload(plan) != null)
            ? pieces.ToArray() : null;
    }
}
