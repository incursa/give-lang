// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Monad.Targets;

public static class Vectors
{
    public static IEnumerable<string> Generate(int seed, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        for (int index = 0; index < count; index++)
            yield return ProgramText(seed, index);
    }

    private static string ProgramText(int seed, int index)
    {
        // Per-case state makes a prefix independent of the requested batch size.
        uint state = unchecked((uint)seed + (uint)index * 0x9e3779b9u);
        int Next()
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return unchecked((int)state);
        }
        int Pick(int size) => (int)(((ulong)unchecked((uint)Next()) * (uint)size) >> 32);
        static string Literal(int n) => n.ToString(CultureInfo.InvariantCulture);

        int input = index switch
        {
            0 => seed,
            1 => int.MaxValue,
            2 => int.MinValue,
            3 => -1,
            4 => 0,
            _ => Next()
        };
        var text = new StringBuilder("type Id(int);\n\nint main()\n{\n    var input = ");
        text.Append(Literal(input)).Append(";\n    var start = Forward(input);\n");
        int next = 0;
        string Bind(string expression)
        {
            string name = "v" + Literal(next++);
            text.Append("    var ").Append(name).Append(" = ").Append(expression).Append(";\n");
            return name;
        }

        string result = "start";
        switch (index)
        {
            case 0: // Forwarding must preserve the runtime input even with only one node.
                break;
            case 1:
            case 2:
                string delta = Bind(index == 1 ? "1" : "-1");
                result = Bind($"add(start, {delta})");
                break;
            case 3:
                string copied = Bind("RoundTrip(start)");
                string twice = Bind($"add({copied}, {copied})");
                result = Bind($"Sum({twice}, {copied})");
                break;
            case 4:
                // Hold fourteen distinct branches live across a shared use of
                // the input, then consume the oldest first. 1 + 14*3 + 2 = 45.
                var branches = new List<string>();
                for (int i = 0; i < 14; i++)
                {
                    string offset = Bind(Literal(Next()));
                    branches.Add(Bind($"Sum(start, {offset})"));
                }
                foreach (string branch in branches)
                    result = Bind($"add({result}, {branch})");
                result = Bind($"RoundTrip({result})");
                break;
            default:
                // Walk all sizes in each 45-case cycle. The live list holds the
                // roots still owed to the final reduction. Each extra root costs
                // one producer and one future add. No binding is dead.
                int remaining = ((index - 5) % 45 * 17 + 8) % 45;
                var live = new List<string> { result };
                var values = new List<string> { result };
                while (remaining > 0)
                {
                    int spare = remaining - (live.Count - 1);
                    int slot = Pick(live.Count);
                    string left = live[slot];
                    int op = Pick(6);
                    if (spare == 0 || (live.Count > 1 && op == 0))
                    {
                        int other = (slot + 1 + Pick(live.Count - 1)) % live.Count;
                        live[slot] = result = Bind($"Sum({left}, {live[other]})");
                        live.RemoveAt(other);
                    }
                    else if (spare >= 2 && op is 1 or 2)
                    {
                        result = Bind(op == 1 ? Literal(Next()) : $"add({left}, {left})");
                        live.Add(result);
                    }
                    else if (spare >= 2 && op == 3)
                    {
                        live[slot] = result = Bind($"RoundTrip({left})");
                        remaining--; // Id and value each lower to a copy.
                    }
                    else
                    {
                        string right = op == 4 ? left : values[Pick(values.Count)];
                        live[slot] = result = Bind($"add({left}, {right})");
                    }
                    remaining--;
                    values.Add(result);
                }
                break;
        }

        text.Append("    return ").Append(result).Append(";\n}\n\n");
        return text.Append("""
            int Forward(int n) { return n; }
            int Sum(int a, int b) { var total = add(a, b); return total; }
            int RoundTrip(int raw) {
                var tag = Id(raw);
                var n = value(tag);
                return n;
            }
            """).Append('\n').ToString();
    }
}
