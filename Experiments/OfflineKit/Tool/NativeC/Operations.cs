// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;

namespace Give.Offline;

internal sealed partial class ConsoleC
{
    private void Operation(Activity a, Value dest, Value[] args, bool call, Loop? loop)
    {
        string v = dest.Data;
        if (a.Form == Form.Constant)
        {
            if (a.Text is { } text)
                Statement($"{v} = (Text){{text_{dest.Id}, sizeof text_{dest.Id} - 1, {text.Length}, NULL, NULL}};");
            else Statement($"{v} = {a.Literal!.Value.ToString(CultureInfo.InvariantCulture)};");
            return;
        }
        if (loop != null)
        {
            CountedLoop(dest, args, loop, Iteration.IsRange(a.Name));
            return;
        }
        if (a.Name is "Record" or "BlockState")
        {
            dest.Fields = args;
            Statement($"{v} = true;");
            return;
        }
        if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
        {
            int index = int.Parse(a.Name.AsSpan(11), CultureInfo.InvariantCulture);
            Need(args[0]);
            Copy(dest, args[0].Fields![index]);
            return;
        }
        if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
        {
            var owner = args[0];
            int offset = int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
            var fields = RecordLayout.Ports(owner.Type).First().Layout.Fields;
            int index = fields.IndexOf(fields.Single(field => field.Offset == offset));
            Need(owner);
            Copy(dest, owner.Fields![index]);
            return;
        }
        if (a.Name == "Require")
        {
            Need(args[0]);
            Statement($"if (!{args[0].Data}) return *saved = failure(CONTRACT);");
            Copy(dest, args[1]);
            return;
        }
        if (call || a.Name == "Copy")
        {
            Copy(dest, args[0]);
            return;
        }
        if (a.Form == Form.Select && !IsState(a.Type))
        {
            Select(dest, args[0], args[1], args[2]);
            return;
        }
        if (IsRecord(a.Type) || IsState(a.Type)) throw Unsupported($"a product-valued {a.Name}");
        if (a.Name is "Recover" or "FailureCode" or "ValueOrDefault" or "OptionalValue")
        {
            Observe(a.Name, dest, args);
            return;
        }

        // C leaves the order of argument evaluation unspecified. Settle each
        // operand in its own statement and join all mandatory failures first.
        if (args.Length > 0)
        {
            foreach (var input in args) Join(input);
            Check();
        }
        if (a.Name.StartsWith("host.", StringComparison.Ordinal))
        {
            // ConsoleHost.Link checked the complete name, signature and effect.
            switch (a.Name[(a.Name.LastIndexOf('.') + 1)..])
            {
                case "Write": case "WriteLine":
                    Statement($"f = write_text({args[0].Data}, {(a.Name.EndsWith(".WriteLine", StringComparison.Ordinal) ? "true" : "false")});");
                    Statement($"{v} = 0;");
                    return;
                case "ReadLine": Statement($"f = read_line(&{v});"); return;
                case "Read": Statement($"f = take_scalar(&{v});"); return;
                case "HasLine":
                    Statement("f = peek_scalar();");
                    Statement($"{v} = pending != END_INPUT;");
                    return;
                default: throw Unsupported(a.Name);
            }
        }

        string x = args.Length > 0 ? args[0].Data : "", y = args.Length > 1 ? args[1].Data : "";
        // A repeated operand (including two parameters aliasing one producer)
        // still has to run. Only simplify the comparison after Join and Check.
        // This also keeps Clang's tautological comparison warnings enabled.
        if (args.Length == 2 && args[0] == args[1] &&
            a.Name is "Same" or "Different" or "Less" or "Greater" or "AtMost" or "AtLeast")
        {
            bool reflexive = a.Name is "Same" or "AtMost" or "AtLeast";
            Statement($"{v} = {(reflexive ? "true" : "false")};");
            return;
        }
        switch (a.Name)
        {
            // A nested loop uses BlockResult even with one scalar state.
            // ExpandLoop has already checked the shape of that state.
            case "BlockResult": case "IterationResult":
                Statement($"stop_{dest.Id} = {x};");
                Statement($"{v} = {args[1].Assign};");
                return;
            case "CodePoint":
                Statement($"if (!valid_scalar((uint64_t){x})) f = failure(BOUNDS);");
                Statement($"else f = format_scalar(&{v}, {x});");
                return;
            case "CodePointAt": Statement($"f = symbol_at(&{v}, &{x}, {y});"); return;
            case "CodePointRange": Statement($"f = symbol_range(&{v}, &{x}, {y}, {args[2].Data});"); return;
            case "CodePointCount":
                Statement($"if (!index_through(&{x}, {x}.units)) f = host_error(NO_MEMORY);");
                Statement($"else {v} = (int32_t)indexed_prefix({x});");
                return;
            case "Concat": Statement($"f = concat(&{v}, {x}, {y});"); return;
            case "ParseInt":
                Statement($"if (!decimal(&{v}, {x}.bytes, {x}.size, true)) f = failure(INVALID);");
                return;
            case "FormatInt": case "FormatLong":
                Statement($"f = format_decimal(&{v}, {x});");
                return;
            case "Length": Statement($"{v} = (int32_t){x}.units;"); return;
            case "Same": case "Different":
                string equal = args[0].Type == "text" ? $"same_text({x}, {y})" : $"({x} == {y})";
                Statement($"{v} = {(a.Name == "Same" ? "" : "!")}{equal};");
                return;
            case "Add": case "Sub": case "Mul":
                string op = a.Name.ToLowerInvariant();
                Statement($"if (__builtin_{op}_overflow({x}, {y}, &{v})) f = failure(OVERFLOW);");
                return;
            case "Mod": case "Div": case "ConstU64": case "CastChecked": case "FormatPrimitive":
            case "BitNot": case "BitAt": case "BitAtEnd": case "WithBit": case "WithBitEnd":
            case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight":
                WordOperation(a, dest, args);
                return;
            case "Narrow":
                Statement($"if ({x} < INT32_MIN || {x} > INT32_MAX) f = failure(OVERFLOW);");
                Statement($"else {v} = (int32_t){x};");
                return;
        }
        var expression = a.Name switch
        {
            "Truth" or "Nonzero" => $"{x} != 0", "Not" => $"!{x}", "Flag" or "Widen" => x,
            "AtMost" => $"{x} <= {y}", "AtLeast" => $"{x} >= {y}",
            "Less" => $"{x} < {y}", "Greater" => $"{x} > {y}",
            "BitAnd" => $"{x} & {y}", "BitOr" => $"{x} | {y}", "BitXor" => $"{x} ^ {y}",
            "RecordReady" => "1",
            "Const64" => $"(int64_t){x} * INT64_C(4294967296) + (uint32_t){y}",
            _ => throw Unsupported($"operation '{a.Name}'")
        };
        Statement($"{v} = {expression};");
    }

    // A record choice selects the producer of each field, independently of
    // whether the record must ever be observed in full. Copying one branch's
    // static field list would give the other branch the wrong producers.
    private Value[] SelectFields(Value test, Value yes, Value no)
    {
        if (yes.Fields is not { } left || no.Fields is not { } right || left.Length != right.Length)
            throw Unsupported("this record selection");
        var fields = new Value[left.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i] = Declare(left[i].Type);
            if (IsRecord(field.Type)) field.Fields = SelectFields(test, left[i], right[i]);
            Line($"static Fault need_{field.Id}(void) {{");
            Statement($"Fault *saved = &error_{field.Id};");
            Statement($"if (ready_{field.Id}) return *saved;");
            Statement($"ready_{field.Id} = true;");
            Statement("Fault f = success;");
            Select(field, test, left[i], right[i]);
            Statement("return *saved = f;");
            Line("}");
        }
        return fields;
    }

    private void Select(Value dest, Value predicate, Value yes, Value no)
    {
        Need(predicate);
        Statement($"if ({predicate.Data}) {{");
        Need(yes);
        Statement($"    {dest.Data} = {yes.Assign};");
        Statement("} else {");
        Need(no);
        Statement($"    {dest.Data} = {no.Assign};");
        Statement("}");
    }

    private void Copy(Value target, Value source)
    {
        Need(source);
        Statement($"{target.Data} = {source.Assign};");
        target.Fields = source.Fields;
    }

    private void Observe(string name, Value dest, Value[] args)
    {
        var first = args[0];
        string v = dest.Data;
        if (dest.Type != "text") Statement($"{v} = 0;");
        if (name == "OptionalValue")
        {
            Need(first);
            Statement($"if ({first.Data}) {{");
            Copy(dest, args[1]);
            Statement("}");
            return;
        }
        Join(first);
        Statement("if (f.required) return *saved = host_error(f.required);");
        if (name == "FailureCode")
        {
            Statement($"{v} = f.first;");
            Statement("f = success;");
            return;
        }
        Statement($"if (!f.first) {v} = {first.Assign};");
        Statement("else {");
        Statement("    f = success;");
        if (name == "Recover") Copy(dest, args[1]);
        Statement("}");
    }
}
