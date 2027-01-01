// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private readonly Dictionary<string, ScalarPart[]> routes = new(StringComparer.Ordinal);
        private string? scope;

        // A part owns its step names. Neither separator can occur in a
        // qualified model name, including a retained call with the same name.
        private static string Scope(string name) => "@" + name + "/";

        private List<(string Name, Plan Plan, string? Scope)> Members(
            IEnumerable<EntrySummary> closure, ScalarComposition? library)
        {
            var entries = closure.DistinctBy(d => d.Name).OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
            List<(string Name, Plan Plan, string? Scope)> members = [];
            foreach (var entry in entries) members.Add((entry.Name, entry.Plan, null));
            if (library == null) return members;

            var linked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            foreach (var step in entry.Plan.Steps)
            {
                string name = step.Activity.Name;
                if (!name.StartsWith("scalar.", StringComparison.Ordinal) || routes.ContainsKey(name)) continue;
                var calls = library.Entry(name[7..]).Calls;
                var route = calls.Select(call => library.Definitions[call]).ToArray();
                routes.Add(name, route);
                foreach (var part in route)
                {
                    if (!linked.Add(part.Name)) continue;
                    string owner = Scope(part.Name);
                    members.Add((owner + "main", part.Plan.Body, owner));
                    foreach (var (local, body) in part.Plan.Functions.OrderBy(p => p.Key, StringComparer.Ordinal))
                        members.Add((owner + local, body, owner));
                }
            }
            return members;
        }

        // The caller supplies its frame and slot followed by the input.
        // Unlike a retained call, a route admits the next stage only after
        // the entire preceding value has settled. Bind a fresh frame for
        // every visit, even for consecutive calls to the same part.
        private void Compose(ScalarPart[] route)
        {
            Get(0); Get(1); Host("resume", "ri"); int saved = Save(Ref);
            int child = Local(Ref), stage = Local();
            Get(saved); Op(0xd1, 0x45); If();
            As(saved, Cells); Number(0); ArrayGet(Cells); Set(child);
            As(saved, Cells); Number(1); ArrayGet(Cells); Unbox(); Set(stage);
            End();

            for (int i = 0; i < route.Length; i++)
            {
                string name = Scope(route[i].Name) + "main";
                Get(stage); Number(i); Op(0x4d); If();
                Get(child); Op(0xd1); If();
                Frame(name); Set(child);
                if (route[i].Plan.Input != null)
                {
                    Get(child); Number(1); Get(2); Host("write", "rir", "");
                }
                End();
                InvokeChild(name, child, complete: true, () =>
                {
                    Get(0); Get(1); Get(child); Number(i);
                });
                Set(2); Null(); Set(child);
                End();
            }
            Get(2);
        }

        // Scalar publication supplies flattened leaves in declaration
        // order. Reconstruct direct products for retained consumers. Pack
        // is also eager, but its fold state has no nested fields.
        private void PublishFields(Activity a)
        {
            void ProductOf(int count)
            {
                Op(0xfb, 8, Cells); Leb(code, count); Struct(Product);
            }
            int leaf = 0;
            void Publish(RecordLayout layout)
            {
                foreach (var field in layout.Fields)
                {
                    if (field.Child == null) Demand(a.Inputs[leaf++]);
                    else Publish(field.Child);
                }
                ProductOf(layout.Fields.Length);
            }
            if (a.Name == "PublishRecord") Publish(RecordLayout.Parse(a.Type));
            else
            {
                foreach (int input in a.Inputs) Demand(input);
                ProductOf(a.Inputs.Length);
            }
        }

        private void ProjectLeaf(string port, int offset)
        {
            var layout = RecordLayout.Parse(port);
            while (true)
            {
                int i = layout.Fields.Length - 1;
                while (layout.Fields[i].Offset > offset) i--;
                var field = layout.Fields[i];
                Number(i); Host("read", "ri"); Call(Force);
                if (field.Child == null) return;
                offset -= field.Offset;
                layout = field.Child;
            }
        }
    }
}
