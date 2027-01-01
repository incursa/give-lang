// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private readonly record struct OpenLayout(int Depth, int Leaves, bool Storage, bool Metadata);
        private Dictionary<string, OpenLayout>? openLayouts;

        // The parser normalizes both annotations and empty array constructors
        // into a single token. Keep the outer array distinct from the slots.
        private static (string Name, string Arguments, bool IsArray)? AppliedType(string type)
        {
            int angle = type.IndexOf('<');
            if (angle <= 0) return null;
            bool array = type.EndsWith(">[]", StringComparison.Ordinal);
            return (type[..angle], type[(angle + 1)..^(array ? 3 : 1)], array);
        }

        // Resolve forward references after collecting every template. Each
        // argument denotes a scalar leaf until specialization. A fixed
        // scalar in a pair therefore leaves the abstract layout unchanged.
        private void CheckNestedFields()
        {
            openLayouts = new(StringComparer.Ordinal);
            foreach (var type in recordTemplates.Values) Visit(type, type.Name).Run();

            async Traversal<OpenLayout> Visit(TypeDeclarationSyntax type, SyntaxToken at)
            {
                string name = type.Name.Text;
                if (openLayouts.TryGetValue(name, out var cached))
                {
                    if (cached.Depth == 0)
                        throw new GenericError("GV2085", at, $"Recursive record field involving '{name}'.");
                    return cached;
                }
                // Check depth when the child layout is known. An unfinished
                // path may still lead to a cycle or a missing declaration.
                Build.Cancellation.ThrowIfCancellationRequested();
                openLayouts.Add(name, default);
                int depth = 1;
                long leaves = 0;
                bool storage = false, metadata = false;
                foreach (var field in type.Fields)
                {
                    var token = field.Type;
                    if (AppliedType(token.Text) is (var product, var arguments, var array))
                    {
                        if (!recordTemplates.TryGetValue(product, out var target))
                            throw new GenericError("GV2085", token, $"Unknown record template '{product}'.");
                        string parameters = type.TypeParameter!.Text;
                        if (arguments.Contains(',') != target.TypeParameter!.Text.Contains(',') ||
                            arguments != parameters && FixedSlot.Match(parameters, arguments) == null)
                            throw new GenericError("GV2085", token,
                                "Forward the enclosing type parameters in order, optionally pairing one parameter with a fixed scalar.");
                        if (recordFileStarts != null && !templateScope.Records.Contains(product) &&
                            RecordFile(token.Span) != RecordFile(target.Name.Span))
                            throw new GenericError("GV2084", token, $"Use private record template '{product}' in its declaring file.");
                        var child = await Visit(target, token);
                        depth = Math.Max(depth, child.Depth + 1);
                        leaves += child.Leaves;
                        // Even an unused declaration needs the nested storage
                        // profile. Widths and column owners are checked again
                        // for each concrete element when the client binds it.
                        UsesPrivateCollections |= array && child.Storage &&
                            templateScope.OwnerOf(name) == null;
                        storage |= array || child.Storage;
                        metadata |= child.Metadata || arguments != parameters;
                    }
                    else
                    {
                        leaves++;
                        storage |= token.Text.EndsWith("[]", StringComparison.Ordinal);
                        metadata |= token.Text is "int" or "bool";
                    }
                    if (depth > RecordDepth || leaves > RecordLeaves)
                        throw new GenericError("GV2085", token,
                            $"A record may contain up to {RecordLeaves} scalar leaves and {RecordDepth} levels.");
                }
                return openLayouts[name] = new(depth, (int)leaves, storage, metadata);
            }
        }
    }
}
