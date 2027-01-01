// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class CallInference
    {
        // Keep visible imported constructors separate from local records.
        // Seeing a constructor never makes a private field visible.
        private readonly Dictionary<string, FunctionSyntax?> functions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TypeDeclarationSyntax?> foreign = new(StringComparer.Ordinal);

        internal void DeclareOrdinary(GiveTemplates.OrdinaryScope scope)
        {
            foreach (var record in scope.Records)
            {
                string name = record.Name.Text;
                if (names.Contains(name)) continue;
                if (!foreign.TryAdd(name, record)) foreign[name] = null;
            }
            foreach (var function in scope.Functions)
            {
                string name = function.Name.Text;
                if (names.Contains(name)) continue;
                if (!functions.TryAdd(name, function)) functions[name] = null;
            }
        }

        private static string Port(TextKind kind) => kind.ToString().ToLowerInvariant();

        private string? ExportedValue(string? name)
        {
            if (name == null || foreign.ContainsKey(name)) return null;
            return name == "string" || GiveTypes.ContainsKey(name) ? Closed(name) : null;
        }

        private TypeDeclarationSyntax? StoredImport(string name) =>
            imports?.Scope.RetainedElements.Contains(name) == true && !functions.ContainsKey(name) &&
            foreign.GetValueOrDefault(name) is { Kind: DeclarationKind.Record, TypeParameter: null } item ? item : null;

        private TypeDeclarationSyntax? OwnedRecord(string name)
        {
            if (records.TryGetValue(name, out var local)) return local;
            if (names.Contains(name) || foreign.ContainsKey(name) ||
                name == "string" || GiveTypes.ContainsKey(name)) return null;
            return imports?.Scope.PeerRecords.GetValueOrDefault(name);
        }

        // A null arity denotes a constant reference. Its declaration supplies
        // a type without evaluating the initializer or skipping its checks.
        private string? OrdinaryResult(string name, int? arity)
        {
            bool declared = functions.TryGetValue(name, out var fn);
            bool imported = declared && !names.Contains(name);
            if (!names.Contains(name) && !foreign.ContainsKey(name) &&
                imports?.Scope.PeerValues.TryGetValue(name, out var peer) == true)
            {
                if (declared) return null;
                declared = true;
                fn = peer;
            }
            if (imports?.Scope.Reads.TryGetValue(name, out var read) == true)
            {
                if (declared || names.Contains(name) || foreign.ContainsKey(name) ||
                    read == null || arity != read.Parameters.Length) return null;
                return ExportedValue(read.ReturnType?.Text);
            }
            if (declared)
            {
                if (fn?.ReturnType == null || fn.MutParameter != null ||
                    (arity == null) != (fn.ConstantKeyword != null) ||
                    arity != null && arity != fn.Parameters.Length) return null;
                string result = fn.ReturnType.Text;
                // A foreign result can be a receiver of a public field read.
                // Closed checks its eligibility as a storage element independently.
                if (!imported || foreign.GetValueOrDefault(result) != null) return result;
                return ExportedValue(result);
            }
            if (arity == null || names.Contains(name) || foreign.ContainsKey(name)) return null;
            if (Builtins.TryGetValue(name, out var builtin))
                return builtin.Last == Operand.Values && builtin.Arity == arity ? Port(builtin.Result) : null;
            return DataCatalog.Find(name) is { } op && arity == (op.Right == null ? 1 : 2)
                ? Port(op.Result) : null;
        }

        private string? Item(string? sequence) => sequence switch
        {
            "bytes" or "view" => "int",
            "text" => "char",
            "string" when Closed(sequence) == "text" => "char",
            _ => Element(sequence)
        };

        private string? IndexResult(string? sequence, IndexExpressionSyntax index)
        {
            if (sequence == null) return null;
            if (index.Range != null)
                return sequence is "bytes" or "view" ? "view" : Closed(sequence) == "text" ? "text" : null;
            if (Integral.Integer(sequence) && Closed(sequence) != null)
                return index.Replacement == null ? "bit" : sequence;
            return index.Replacement == null ? Item(sequence) : null;
        }

        private string? UnaryResult(SyntaxToken op, string? input)
        {
            if (op.Kind == TokenKind.Identifier) return GiveTypes.ContainsKey(op.Text) ? Closed(op.Text) : null;
            if (input == null) return null;
            if (op.Kind == TokenKind.Not) return "bool";
            if (op.Kind == TokenKind.Tilde && input == "bit") return input;
            return Integral.Integer(input) ? Closed(input) : null;
        }

        private string? BinaryResult(TokenKind op, string? left, string? right)
        {
            if (left == null || right == null) return null;
            // Less has a distinct syntax kind for legacy branches. In a Give
            // argument it produces a bool, as do the other comparisons.
            if (SyntaxFacts.IsLogical(op) || op == TokenKind.Less) return "bool";
            if (op == TokenKind.Plus)
            {
                if (left == "bytes" && right == "bytes") return "bytes";
                if (Closed(left) == "text" || Closed(right) == "text") return "text";
            }
            if (SyntaxFacts.IsShift(op)) return Integral.Integer(left) && right == "int" ? Closed(left) : null;
            // Mixed widths may involve a contextual conversion. Do not choose
            // that conversion here or inspect a caller's expected result.
            if (left != right) return null;
            if (SyntaxFacts.IsBitwise(op) && left == "bit") return left;
            return Integral.Integer(left) && (SyntaxFacts.IsBitwise(op) ||
                op is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
                ? Closed(left) : null;
        }
    }
}
