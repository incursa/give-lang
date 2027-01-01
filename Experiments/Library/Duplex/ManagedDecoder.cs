// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Computation;

namespace Monad.Library.Duplex;

// Compile the verified, pure bytes-to-int closure from Give.Http. Fold
// closed request fields at build time, including the response byte limit.
// Only the packet-dependent calls and their reachable helpers need IL.
internal static class ManagedDecoder
{
    internal static void Append(StringBuilder code, EntryPackage package)
    {
        var plans = package.Definitions.ToDictionary(d => d.Name, d => d.Plan);
        var names = new Dictionary<string, string>();
        var queue = new Queue<string>();
        string Method(string name)
        {
            if (!names.ContainsKey(name))
            {
                names.Add(name, "D" + names.Count);
                queue.Enqueue(name);
            }
            return names[name];
        }
        string entry = package.Exports.Single();
        Method(entry);
        code.AppendLine("""
                private static int Decode(byte[] packet) {
                    try {
                        if (packet.Length > 18) throw new InvalidDataException();
                        return D0(packet);
                    }
                    catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or IndexOutOfRangeException) {
                        throw new InvalidDataException("Invalid HTTP response", e);
                    }
                }
                private static object[] Iterate(int count, object[] state, byte[] data,
                    Func<object[], int, byte[], (int, object[])> visit) {
                    for (int i = 0; i < count; i++) {
                        var (stop, next) = visit(state, i, data);
                        state = next;
                        if (stop != 0) break;
                    }
                    return state;
                }
            """);
        while (queue.TryDequeue(out string? name))
        {
            var plan = plans[name];
            var cells = plan.Steps.Select(s => s.Activity).ToArray();
            var args = cells.Where(a => a.Form == Form.Argument).Select(a => $"{Type(a)} p{a.Literal}");
            code.AppendLine($"    private static {Type(cells[plan.Result - 1])} {names[name]}({string.Join(", ", args)}) {{");
            var live = plan.Roots.ToHashSet();
            var dynamic = new HashSet<int>();
            var literals = new Dictionary<int, int>();
            IEnumerable<int> Dependencies(Activity a) => a.Inputs.Concat(a.After).Concat(a.Guards.Select(Math.Abs));
            if (name == entry)
                foreach (var a in cells)
                    if (a.Form == Form.Argument || Dependencies(a).Any(dynamic.Contains)) dynamic.Add(a.Id);
            foreach (var a in cells.Reverse())
            {
                if (!live.Contains(a.Id)) continue;
                if (name == entry && !dynamic.Contains(a.Id))
                {
                    var value = new Slices(package, plan).Constant(a.Id, cells[0]);
                    if (value is not int n) throw new InvalidDataException($"Expected an integer request field at {a.Id}.");
                    literals.Add(a.Id, n);
                }
                else live.UnionWith(Dependencies(a));
            }
            foreach (var a in cells.Where(a => live.Contains(a.Id)))
            {
                string value = literals.TryGetValue(a.Id, out int n)
                    ? n.ToString(CultureInfo.InvariantCulture) : Expression(a, Method);
                if (!a.Guards.IsEmpty)
                {
                    string guard = string.Join(" && ", a.Guards.Select(i => $"v{Math.Abs(i)} {(i > 0 ? "!=" : "==")} 0"));
                    value = $"({guard}) ? ({value}) : default";
                }
                code.AppendLine($"        {Type(a)} v{a.Id} = {value};");
            }
            code.AppendLine($"        return v{plan.Result};");
            code.AppendLine("    }");
        }
    }

    private static string Type(Activity a) => a.Type.Split('.')[0] switch
    {
        "int" or "char" or "bool" => "int", "bytes" or "view" => "byte[]",
        "text" => "string", "record" or "locals" => "object[]", "iteration" => "(int, object[])",
        _ => throw new InvalidDataException($"Unsupported HTTP value type {a.Type}.")
    };

    private static string Expression(Activity a, Func<string, string> method)
    {
        string V(int i) => "v" + a.Inputs[i];
        string args = string.Join(", ", a.Inputs.Select(id => "v" + id));
        if (a.Name.StartsWith("call.", StringComparison.Ordinal)) return $"{method(a.Name[5..])}({args})";
        if (a.Name.StartsWith("Iterate.", StringComparison.Ordinal)) return $"Iterate({args}, {method(a.Name[8..])})";
        if (a.Name.StartsWith("Field.", StringComparison.Ordinal) || a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
        {
            int field = int.Parse(a.Name[(a.Name.IndexOf('.') + 1)..], CultureInfo.InvariantCulture);
            return $"({Type(a)}){V(0)}[{field}]";
        }
        string Compare(string op) => $"{V(0)} {op} {V(1)} ? 1 : 0";
        return a.Name switch
        {
            "Parameter" => $"p{a.Literal}",
            "Const" => a.Literal!.Value.ToString(CultureInfo.InvariantCulture),
            "Copy" or "Flag" or "Retain" => V(0),
            "Truth" => $"{V(0)} != 0 ? 1 : 0",
            "Not" => $"{V(0)} == 0 ? 1 : 0",
            "Same" => Compare("=="), "Different" => Compare("!="), "Less" => Compare("<"),
            "Greater" => Compare(">"), "AtLeast" => Compare(">="), "AtMost" => Compare("<="),
            "BitOr" => $"{V(0)} | {V(1)}",
            "Add" => $"checked({V(0)} + {V(1)})", "Sub" => $"checked({V(0)} - {V(1)})",
            "Mul" => $"checked({V(0)} * {V(1)})",
            "CastChecked" when a.Type == "char" => $"new System.Text.Rune({V(0)}).Value",
            "Select" => $"{V(0)} != 0 ? {V(1)} : {V(2)}",
            "Require" => $"{V(0)} != 0 ? {V(1)} : throw new InvalidDataException()",
            "Record" or "BlockState" => $"new object[] {{ {args} }}",
            "BlockResult" => $"({args})",
            "ParseInt" => $"DecimalInt({V(0)})", "DecodeUtf8" => $"Utf8.GetString({V(0)})",
            "ByteCount" => $"{V(0)}.Length", "Byte" => $"new byte[] {{ checked((byte){V(0)}) }}",
            "ByteAt" => $"{V(0)}[{V(1)}]", "Slice" => $"{V(0)}.AsSpan({V(1)}, {V(2)}).ToArray()",
            _ => throw new InvalidDataException($"Unsupported managed HTTP operation {a.Name}.")
        };
    }
}
