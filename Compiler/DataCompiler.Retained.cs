// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private GiveAnalysis RetainedTransform(Definition main, ImmutableArray<Diagnostic> original)
        {
            if (main.Parameters.Length > 1) return new(null, original);
            try
            {
                if (main.Parameters is [TextKind.Record] || main.Result == TextKind.Record)
                    return RetainRecordTransform(main);
                // Already resolved symbols, including renamed module-private
                // helpers. Never reparse or substitute source names at link time.
                string Port(string t) => records.ContainsKey(t) ? RetainedDescriptor(t) + "@unit.Program" : t;
                var definitions = Defer(Closure([main]), "Program", Port, records.ContainsKey, [],
                    d => new InvalidDataException(d.Message), sites: Build.Sites);
                var package = GivePackage.Emit(definitions, ["Program.main"]);
                return new(null, []) { Transform = new(package) };
            }
            catch (InvalidDataException e)
            {
                var issue = original[0];
                return new(null, [issue with { Message = $"{issue.Message} Retained target: {e.Message}" }]);
            }
        }

        // The entry model accepts scalar argument slots. Rebuild an owned
        // input from those slots in a private adapter. The only published
        // record is the checked result of the single transform.
        private GiveAnalysis RetainRecordTransform(Definition main)
        {
            const string owner = "Program";
            string Port(string t) => records.ContainsKey(t)
                ? RetainedDescriptor(t) + "@unit.Program" : GiveTypeNames.Spelling(t);
            string Boundary(string t)
            {
                if (records[t].Kind != DeclarationKind.Record || records[t].Fields.IsEmpty ||
                    IsOption(t) || IsResult(t) || ContainsArray(t))
                    throw new InvalidDataException("A retained process boundary needs a concrete record of owned scalar fields.");
                return DescribeRecord(t);
            }

            string? input = main.Parameters.Length == 1 && main.ParameterProduct(0) is { } receive ? Boundary(receive) : null;
            string result = main.ResultProduct is { } publish
                ? Boundary(publish) + "@unit.Program" : Name(main.Result!.Value);
            var bodies = Defer(EntryClosure(main), owner, Port, records.ContainsKey, [],
                d => new InvalidDataException(d.Message), sites: Build.Sites);
            string root = owner + "." + main.Syntax.BodyName;
            ImmutableArray<string> arguments;
            if (input == null)
                arguments = main.Parameters.Length == 0 ? [] : [Name(main.Parameters[0]!.Value)];
            else
            {
                var layout = RecordLayout.Parse(input);
                arguments = layout.Leaves;
                string adapter = bodies.Any(b => b.Name == "Program.RecordEntry")
                    ? PublicationName(owner, bodies) : "Program.RecordEntry";
                var plans = RecordAdapter(adapter, layout, root, result, main.Syntax.Parameters[0].Span);
                bodies = bodies.Add(new(adapter, new(() => plans), [root]));
                root = adapter;
            }
            ImmutableArray<EntryRecordResult> publication = main.Result == TextKind.Record
                ? [new(root, arguments, result)] : [];
            var package = GivePackage.Emit(bodies, [root], recordResults: publication);
            return new(null, []) { Transform = new(package, input) };
        }

        // Match ExpandRecordEntry. Incoming storage proves representation
        // only. Check children in field order, then each inherited predicate
        // on its declared prefix. The final gate precedes the call itself,
        // including when the body ignores, recovers or overwrites the input.
        private ImmutableArray<NamedPlan> RecordAdapter(string name, RecordLayout input,
            string target, string output, TextSpan span)
        {
            var body = ImmutableArray.CreateBuilder<Activity>();
            foreach (string kind in input.Leaves)
                body.Add(new(body.Count + 1, Form.Argument, "Parameter", kind, [], [], [], Literal: body.Count));

            ImmutableArray<int> gate = [];
            int Apply(string op, string type, ImmutableArray<int> args)
            {
                body.Add(new(body.Count + 1, Form.Apply, op, type, args, [], gate));
                return body.Count;
            }
            int Construct(RecordLayout layout, int start)
            {
                var fields = ImmutableArray.CreateBuilder<int>(layout.Fields.Length);
                foreach (var field in layout.Fields)
                {
                    int offset = start + field.Offset;
                    fields.Add(field.Child == null ? offset + 1 : Construct(field.Child, offset));
                }
                var ids = fields.MoveToImmutable();
                foreach (var check in validators[layout.Name])
                {
                    int test = Apply("call.Program." + check.Syntax.BodyName, Name(check.Result!.Value),
                        ids[..check.Parameters.Length]);
                    if (check.Result == TextKind.Bool) test = Apply("Flag", "int", [test]);
                    gate = [Apply("Require", "int", [test, test])];
                }
                return Apply("Record", layout.Descriptor + "@unit.Program", ids);
            }

            int argument = Construct(input, 0);
            int result = Apply("call." + target, output, [argument]);
            var parts = TrySplit(name, body.ToImmutable(), result);
            if (parts.IsEmpty) parts = [new(name, Plan.Create(body.ToImmutable(), result))];
            Build.Sites?.Remember(parts, Enumerable.Repeat(span, body.Count - input.Leaves.Length));
            return parts;
        }

        // Extract pure suffixes as single-use private continuations. Arguments
        // are lazy references to the original cells, even if a value crosses
        // several cuts. Keep complete guard and completion regions in one plan.
        private static ImmutableArray<NamedPlan> TrySplit(string name, ImmutableArray<Activity> body, int result)
        {
            // Splitting is optional. Keep effects and borrowed values in
            // their original frame, including calls with a wide signature.
            if (body.Length <= MaxSteps || body[MaxSteps - 1].Form == Form.Argument ||
                body[^1].Name is "IterationResult" or "BlockResult" ||
                body.Any(a => a.Effect != Effect.Pure || a.Type == "view"))
                return [new(name, Plan.Create(body, result))];

            // A continuation has no guards and cannot accept private block state.
            // Check the type to cover both the seed and the iteration result.
            static bool CanPass(Activity value) => value.Guards.IsEmpty &&
                !value.Type.StartsWith("locals.", StringComparison.Ordinal);

            int parameters = body.TakeWhile(a => a.Form == Form.Argument).Count();
            var parts = ImmutableArray.CreateBuilder<NamedPlan>();
            int end = body.Length;
            Activity? tail = null;
            while (end + (tail == null ? 0 : 1) > MaxSteps)
            {
                var frontier = tail == null ? new HashSet<int> { result } : [.. tail.Inputs];
                int cut = end;
                int earliest = end + 1;
                int[]? args = null;
                for (int i = end; i > parameters && end - i < MaxSteps; --i)
                {
                    var a = body[i - 1];
                    frontier.Remove(i);
                    frontier.UnionWith(a.Inputs);
                    foreach (int g in a.Guards) earliest = Math.Min(earliest, Math.Abs(g));
                    foreach (int j in a.After) earliest = Math.Min(earliest, j);
                    int size = end - i + 1 + frontier.Count + (tail == null ? 0 : 1);
                    if (earliest >= i && frontier.Count <= MaxParameters && size <= MaxSteps &&
                        frontier.All(id => CanPass(body[id - 1])))
                    {
                        cut = i - 1;
                        args = [.. frontier.Order()];
                    }
                }
                if (args == null || end - cut <= 1)
                    return []; // Try a guarded region instead.

                string part = name + ".Continuation.P" + parts.Count;
                var activities = ImmutableArray.CreateBuilder<Activity>();
                for (int i = 0; i < args.Length; ++i)
                    activities.Add(new(i + 1, Form.Argument, "Parameter", body[args[i] - 1].Type, [], [], [], Literal: i));
                int Map(int id) => id > cut ? id - cut + args.Length : Array.IndexOf(args, id) + 1;
                Activity Local(Activity a) => a with
                {
                    Id = activities.Count + 1,
                    Inputs = [.. a.Inputs.Select(Map)],
                    After = [.. a.After.Select(Map)],
                    Guards = [.. a.Guards.Select(g => Math.Sign(g) * Map(Math.Abs(g)))]
                };
                for (int i = cut; i < end; ++i) activities.Add(Local(body[i]));
                if (tail != null) activities.Add(Local(tail));
                parts.Add(new(part, Plan.Create(activities.ToImmutable(), tail == null ? Map(result) : activities.Count)));
                tail = new(cut + 1, Form.Apply, "call." + part, body[result - 1].Type, [.. args], [], []);
                end = cut;
            }
            parts.Add(new(name, Plan.Create([.. body.Take(end), tail!], end + 1)));
            return parts.ToImmutable();
        }
    }
}
