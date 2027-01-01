// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private Dictionary<string, GivePackage.RecordExport>? importedRecordTypes;

        // Importing a record must not reserve a previously legal local name.
        private bool ImportedResult(string name) => importedRecordTypes != null &&
            recordResults.TryGetValue(name, out var payload) && importedRecordTypes.ContainsKey(payload);

        // A private type called PairResult in the defining unit is invisible
        // to a client using Attempt on its public Pair. Keep a distinct, stable
        // storage identity in that unit without publishing private declarations.
        private static Dictionary<string, string>? ResultLabels(ImmutableArray<TypeDeclarationSyntax> types)
        {
            if (types.IsEmpty) return null;
            var used = types.Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            Dictionary<string, string>? labels = null;
            int next = 0;
            foreach (string name in types.Select(t => t.Name.Text).Order(StringComparer.Ordinal))
            {
                if (name.Length + 6 <= MaxPublicNameLength && !used.Contains(name + "Result")) continue;
                string label;
                do label = "_Outcome" + (++next).ToString(System.Globalization.CultureInfo.InvariantCulture);
                while (!used.Add(label));
                (labels ??= []).Add(name, label);
            }
            return labels;
        }

        private string ResultDescriptor(string name, string payload, Dictionary<string, string>? local)
        {
            var label = importedRecordTypes?.TryGetValue(payload, out var import) == true
                ? import.ResultLabel : local?.GetValueOrDefault(payload);
            string descriptor = DescribeRecord(name, nestedOwners);
            return label == null ? descriptor : "record." + label + descriptor[("record.".Length + name.Length)..];
        }

        // Do this after checking private effects, before splitting the body.
        // Existing prerequisite edges and checked observations can describe
        // an atomic attempt without a new instruction or a second evaluation.
        private static ImmutableArray<Activity>.Builder ObserveRecords(Definition fn,
            ImmutableArray<Activity>.Builder source, ref int result, out TextSpan[] expanded)
        {
            // A result used only through its fields need not materialize the
            // opaque container or a masked copy of each payload field. The
            // original record stays private behind its success check. Escaping
            // results (including aliases, helpers and joins) keep the full layout.
            var direct = new bool[source.Count + 1];
            foreach (var a in source)
            {
                direct[a.Id] = a.Name == "CaptureRecord";
                if (a.Name is not ("Field.0" or "Field.1" or "ResultPayload"))
                    foreach (int id in a.Inputs) direct[id] = false;
            }
            direct[result] = false;

            var body = ImmutableArray.CreateBuilder<Activity>();
            var spans = new List<TextSpan>();
            int n = fn.Parameters.Length;
            int[] slots = new int[source.Count + 1];
            foreach (var old in source)
            {
                int index = old.Id - n - 1;
                var step = (uint)index < (uint)fn.Steps.Count ? fn.Steps[index] : null;
                var span = step?.Span ?? fn.Syntax.Name.Span;
                var op = old with
                {
                    Inputs = [.. old.Inputs.Select(i => slots[i])],
                    Guards = [.. old.Guards.Select(g => Math.Sign(g) * slots[Math.Abs(g)])],
                    After = [.. old.After.Select(i => slots[i])]
                };
                if (old.Inputs is [var receiver] && direct[receiver])
                {
                    int code = op.Inputs[0];
                    slots[old.Id] = op.Name switch
                    {
                        "Field.1" => Add(op with { Name = "Copy" }),
                        "Field.0" => Add(op with { Name = "Less", Inputs = [code, One()] }),
                        "ResultPayload" => Payload(slots[source[receiver - 1].Inputs[0]]),
                        _ => throw new InvalidDataException("Expected a result projection.")
                    };
                    continue;
                }
                slots[old.Id] = step switch
                {
                    { Target: null, Op: "CaptureRecord" } => Capture(),
                    { Target: null, Op: "Recover", Kind: TextKind.Record } => Recover(),
                    { Target: null, Op: "ResultPayload" } => Payload(0),
                    _ => Add(op)
                };

                int Add(Activity a)
                {
                    if (body.Count >= MaxSteps * 1024)
                        throw new InvalidDataException("Record observation exceeds the package activity limit.");
                    body.Add(a with { Id = body.Count + 1 });
                    if (body.Count > n) spans.Add(span);
                    return body.Count;
                }

                int Apply(string name, string type, ImmutableArray<int> inputs) =>
                    Add(new(0, Form.Apply, name, type, inputs, op.Guards, []));

                // Pack on the scalar path stops at the first failed leaf.
                // After on the product itself would settle every field, even
                // loops or reads beyond the failure. Chain scalar projections
                // instead. Each selected field retains its ordinary join rules.
                int Complete(int producer, ImmutableArray<int> guards, List<int>? save = null)
                {
                    int last = 0;
                    var (_, root, _) = RecordLayout.Ports(body[producer - 1].Type).First();
                    Walk(root, producer);
                    return last;

                    void Walk(RecordLayout record, int id)
                    {
                        foreach (var f in record.Fields)
                        {
                            int field = Add(new(0, Form.Apply, "Field." + f.Offset,
                                f.Port, [id], guards,
                                last == 0 ? [] : [last]));
                            if (f.Child == null)
                            {
                                last = field;
                                save?.Add(field);
                            }
                            else
                            {
                                // The parent projection already has the edge.
                                last = 0;
                                Walk(f.Child, field);
                            }
                        }
                    }
                }

                int Recover()
                {
                    int first = op.Inputs[0], second = op.Inputs[1];
                    int error = Apply("FailureCode", "int", [Complete(first, op.Guards)]);
                    var failed = op.Guards.Add(error);
                    int last = Complete(second, failed);
                    int fallback = Add(new(0, Form.Apply, "Copy", op.Type, [second], failed, [last]));
                    return Add(op with { Form = Form.Select, Name = "Select", Inputs = [error, fallback, first] });
                }

                int One() => Add(new(0, Form.Constant, "Const", "int", [], op.Guards, [], Literal: 1));

                int Capture()
                {
                    int original = op.Inputs[0];
                    if (direct[old.Id])
                        return Add(op with { Name = "FailureCode", Type = "int", Inputs = [Complete(original, op.Guards)] });
                    var leaves = new List<int>();
                    int position = 0;
                    int last = Complete(original, op.Guards, leaves);
                    int error = Apply("FailureCode", "int", [last]);
                    int ok = Apply("Less", "int", [error, One()]);
                    var (_, layout, _) = RecordLayout.Ports(body[original - 1].Type).First();
                    int saved = Mask(layout);
                    return Add(op with { Name = "Record", Inputs = [ok, error, saved] });

                    // Completion of the result itself (for example in a serial
                    // join) must succeed on a handled failure. Store exactly the
                    // same masked leaves as scalar Attempt, never a valid prefix.
                    int Mask(RecordLayout product)
                    {
                        var fields = ImmutableArray.CreateBuilder<int>(product.Fields.Length);
                        foreach (var f in product.Fields)
                            fields.Add(f.Child == null ? Apply("OptionalValue", f.Type, [ok, leaves[position++]]) : Mask(f.Child));
                        return Apply("Record", product.Port, fields.MoveToImmutable());
                    }
                }

                int Payload(int original)
                {
                    // Never expose the masked storage as a concrete value, not
                    // even to a consumer which asks only for its constructor.
                    int ok = original == 0 ? Apply("Field.0", "int", op.Inputs) :
                        Apply("Less", "int", [op.Inputs[0], One()]);
                    int gate = Add(new(0, Form.Apply, "Require", "int", [ok, ok], op.Guards, op.After));
                    return Add(original == 0 ? op with { Name = "Field." + step!.Literal, After = [gate] } :
                        op with { Name = "Copy", Inputs = [original], After = [gate] });
                }
            }
            expanded = spans.ToArray();
            result = slots[result];
            return body;
        }
    }
}
