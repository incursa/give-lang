// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace LanguageLab;

internal sealed partial class Declarations
{
    // A private, uncalled body is still checked. Edges represent a reference
    // to a declaration, not a promise to execute an unselected branch.
    private readonly Dictionary<Word, Dictionary<Word, Word>> dependencies = [];

    internal void Depends(Word source, Word target, Word use)
    {
        if (!dependencies.TryGetValue(source, out var edges)) dependencies.Add(source, edges = []);
        edges.TryAdd(target, use);
    }

    internal void CheckDependencies()
    {
        var seen = new Dictionary<Word, int>();
        var path = new HashSet<Word>();
        foreach (var source in dependencies.Keys) Visit(source, source);
        int Visit(Word name, Word at)
        {
            if (seen.TryGetValue(name, out int known)) return known;
            if (path.Count >= 64 || !path.Add(name))
                throw at.Error("LAB300", $"Cycle or excessive dependency depth at '{name.Text}'.");
            int depth = 1;
            if (dependencies.TryGetValue(name, out var edges))
                foreach (var (target, use) in edges) depth = Math.Max(depth, 1 + Visit(target, use));
            if (depth > 64) throw at.Error("LAB300", "Exceeded 64 levels of dependency.");
            path.Remove(name);
            seen.Add(name, depth);
            return depth;
        }

        // Use constructed identities, so Box<Box<int>> is finite. A field
        // like Box<Node> inside Node, or an ever-growing type, must fail.
        var depths = new Dictionary<Kind, int>();
        var active = new HashSet<Kind>();
        foreach (var layout in Layouts.Values) Fields(layout.Type, layout.Source.Name);
        foreach (var u in Unions.Values) Fields(u.Type, u.Source.Name);
        int Fields(Kind type, Word at, Word? argumentSource = null)
        {
            if (Kind.Builtin(type.Name) || type == Kind.Variable) return 0;
            if (depths.TryGetValue(type, out int known)) return known;
            if (active.Count >= 16 || !active.Add(type))
                throw at.Error("LAB300", $"Cyclic or excessively nested layout at '{type}'.");
            int depth = 1;
            foreach (var field in PayloadFields(type))
            {
                // Box<Node> is recursive because of the use in Node. Point
                // to that argument, not to the perfectly valid Box<T>.Value.
                var source = field.Source;
                Word here = field.Type == Kind.Variable ? argumentSource ?? source.Name : source.Name;
                Word? origin = field.Type.Argument == Kind.Variable ? argumentSource : source.Argument?.Name;
                depth = Math.Max(depth, 1 + Fields(field.Type.In(type.Argument), here, origin));
            }
            active.Remove(type);
            if (depth > 16 || depths.Count >= 4096) throw at.Error("LAB301", "Trial layout limit exceeded.");
            depths.Add(type, depth);
            return depth;
        }
    }
}
