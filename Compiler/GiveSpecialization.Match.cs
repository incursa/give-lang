// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Proofs;

namespace Monad.Compiler;

public static partial class GiveSpecialization
{
    private sealed partial class RuleSearch
    {
        // A certificate belongs to one *formula* and one complete immutable
        // input. Never memoize a quantified expression with a free capture.
        private readonly Dictionary<(ProofTerm Formula, Column Input), bool?> quantified = new();

        private Replacement? TryApply(ProofTheorem theorem, Plan plan, Activity site, Fact[] cells)
        {
            var left = theorem.Conclusion.Args[0];
            var right = theorem.Conclusion.Args[1];
            if (left.Op != site.Name || left.Type != site.Type || left.Args.Length != site.Inputs.Length)
                return null;

            // Match immediate operands by type and producer identity. Do not
            // use value equality to conflate two failing computations.
            var slots = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int j = 0; j < site.Inputs.Length; j++)
            {
                Spend();
                var arg = left.Args[j];
                int id = site.Inputs[j];
                string type = plan.Steps[id - 1].Activity.Type;
                if (type != (arg.Type == "int[]" ? "bytes" : arg.Type)) return null;
                if (arg.Type == "int[]" && Inspect(cells[id].Literal) == null) return null;
                if (arg.Op == "Var")
                {
                    if (!slots.TryAdd(arg.Name!, id) && slots[arg.Name!] != id) return null;
                }
                else if (arg is not { Op: "Const", Number: int n } || !cells[id].Inert ||
                         cells[id].Range != new Interval(n, n)) return null;
            }
            if (slots.Count != theorem.Parameters.Length) return null;

            // Require progress: replacing a storage operation by bounded
            // scalar arithmetic or removing a scalar operation altogether.
            if (right.Op is not ("Var" or "Const") && !left.Args.Any(t => t.Type == "int[]")) return null;
            int retained = 0, nodes = 0;
            bool CanEmit(ProofTerm term)
            {
                Spend();
                if (++nodes > 32 || term.Type != "int") return false;
                if (term.Op == "Const") return true;
                if (term.Op == "Var")
                {
                    int id = slots[term.Name!];
                    if (retained != 0 && id != retained) return false;
                    retained = id;
                    return true;
                }
                return term.Op is "Add" or "Sub" or "Mul" && term.Args.All(CanEmit);
            }
            if (!CanEmit(right) || site.Inputs.Any(i => i != retained && !cells[i].Inert)) return null;
            // A checked equation alone does not authorize changing the order
            // of faults. Only one potentially failing producer can survive.
            // Its original cell is shared even when used repeatedly.
            var environment = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (name, id) in slots)
            {
                var f = cells[id];
                if (f.Literal != null && Inspect(f.Literal) is { } input) environment.Add(name, input);
                else if (f.Range.Min == f.Range.Max) environment.Add(name, f.Range.Min);
            }

            foreach (var premise in theorem.Premises)
            {
                Spend();
                if (premise.Op == "InBounds" && premise.Args[1].Op == "Var")
                {
                    if (Evaluate(premise.Args[0], environment) is not Column array ||
                        !Within(array, slots[premise.Args[1].Name!])) return null;
                }
                else if (Evaluate(premise, environment) is not true) return null;
            }
            // Independently check the partial operation being removed. A
            // validated column does not imply a valid demanded address.
            if (site.Name == "ColumnGet.int" &&
                (Inspect(cells[site.Inputs[0]].Literal) is not { } c || !Within(c, site.Inputs[1]))) return null;
            return new(right, slots);

            bool Within(Column array, int id)
            {
                var range = OnDemand(plan, site, cells, id);
                return range.Min >= 0 && range.Min <= range.Max && range.Max < array.Count;
            }
        }

        // A small interpreter for checked proof terms, never application code.
        // Null means inconclusive (including a fault). A finite true result
        // establishes exactly the supplied formula under these bindings.
        private object? Evaluate(ProofTerm term, Dictionary<string, object> env)
        {
            Spend();
            if (term.Op == "Const") return term.Number;
            if (term.Op == "Var") return env.GetValueOrDefault(term.Name!);
            if (term.Args.Length != 2 || Evaluate(term.Args[0], env) is not { } a) return null;
            if (term.Op == "ForAll" && a is Column data)
            {
                var predicate = term.Args[1];
                bool Closed(ProofTerm t)
                {
                    Spend();
                    return t.Op == "Var" ? t.Name == term.Name || t.Name == term.Args[0].Name :
                        t.Op != "ForAll" && t.Args.All(Closed);
                }
                bool cache = Closed(predicate);
                if (cache && quantified.TryGetValue((term, data), out bool? known)) return known;
                // The proof checker requires a fresh binder. Never overwrite
                // another quantifier's binding, including a caller capture.
                if (!env.TryAdd(term.Name!, 0)) return null;
                bool? result = true;
                for (int i = 0; i < data.Count; i++)
                {
                    Spend();
                    env[term.Name!] = i;
                    result = Evaluate(predicate, env) as bool?;
                    if (result == true) continue;
                    break;
                }
                env.Remove(term.Name!);
                if (cache) quantified.Add((term, data), result);
                return result;
            }
            if (Evaluate(term.Args[1], env) is not { } b) return null;
            if (term.Op == "Eq") return a.Equals(b);
            if (b is not int y) return null;
            if (a is Column input)
            {
                bool inside = y >= 0 && y < input.Count;
                if (term.Op == "InBounds") return inside;
                return term.Op == "ColumnGet.int" && inside ? input.Rows[y] : null;
            }
            if (a is not int x) return null;
            long value = term.Op switch
            {
                "Add" => (long)x + y,
                "Sub" => (long)x - y,
                "Mul" => (long)x * y,
                _ => long.MaxValue
            };
            return value is >= int.MinValue and <= int.MaxValue ? (int)value : null;
        }
    }
}
