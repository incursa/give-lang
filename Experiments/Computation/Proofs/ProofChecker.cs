// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;

namespace Monad.Computation.Proofs;

/// <summary>Checks conditional, typed equations over the closed checked v1
/// primitives. A checked theorem proves no premise at a use site and grants no
/// permission to omit demand, effects, validations, faults or quota charges.</summary>
public static class ProofChecker
{
    public static void Check(ProofModel model)
    {
        if (model == null) throw new InvalidDataException("Missing theorem model.");
        ProofModel checkedModel;
        try { checkedModel = ProofModel.Read(model.Write()); }
        catch (JsonException error) { throw new InvalidDataException("Malformed theorem model.", error); }
        var proved = new Dictionary<string, ProofTheorem>(StringComparer.Ordinal);
        foreach (var theorem in checkedModel.Theorems)
        {
            if (theorem.Steps.IsEmpty)
                throw new InvalidDataException($"Theorem {theorem.Name} has no derivation.");
            if (proved.ContainsKey(theorem.Name))
                throw new InvalidDataException($"Duplicate theorem {theorem.Name}.");
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var parameter in theorem.Parameters)
                if (!parameters.TryAdd(parameter.Name, parameter.Type))
                    throw new InvalidDataException($"Repeated theorem parameter {parameter.Name}.");
            foreach (var premise in theorem.Premises)
            {
                ValidateTerm(premise, parameters, new Dictionary<string, string>(StringComparer.Ordinal));
                if (premise.Type != "bool")
                    throw new InvalidDataException("A theorem premise must be bool.");
            }
            ValidateTerm(theorem.Conclusion, parameters, new Dictionary<string, string>(StringComparer.Ordinal));
            if (!Equation(theorem.Conclusion))
                throw new InvalidDataException("A theorem must conclude a typed equality.");
            var derived = new List<ProofTerm>(theorem.Steps.Length);
            foreach (var step in theorem.Steps)
            {
                foreach (var argument in step.Arguments)
                    ValidateTerm(argument, parameters, new Dictionary<string, string>(StringComparer.Ordinal));
                var result = Derive(step, theorem, derived, proved, parameters);
                if (result.Type != "bool") throw new InvalidDataException("A proof step did not derive bool.");
                derived.Add(result);
            }
            if (!AlphaEqual(derived[^1], theorem.Conclusion))
                throw new InvalidDataException($"Proof does not establish theorem {theorem.Name}.");
            proved.Add(theorem.Name, theorem);
        }
    }

    private static ProofTerm Derive(ProofStep step, ProofTheorem theorem, List<ProofTerm> derived,
        Dictionary<string, ProofTheorem> proved, Dictionary<string, string> parameters)
    {
        return step.Kind switch
        {
            "Instantiate" => Instantiate(step, theorem),
            "AddZero" => AddZero(step),
            "Use" => Use(step, theorem, proved, parameters),
            "Symmetry" => Symmetry(step, derived),
            "Transitive" => Transitive(step, derived),
            "Congruence" => Congruence(step, derived),
            _ => throw new InvalidDataException($"Unknown proof step {step.Kind}.")
        };
    }

    private static ProofTerm Instantiate(ProofStep step, ProofTheorem theorem)
    {
        NoLemma(step);
        if (step.References.Length != 2 || step.Arguments.Length != 1 ||
            !Premise(theorem, step.References[0], out var quantified) || quantified.Op != "ForAll" ||
            !Premise(theorem, step.References[1], out var bound) || bound.Op != "InBounds")
            throw new InvalidDataException("Instantiate needs a ForAll and InBounds premise.");
        var value = step.Arguments[0];
        if (value is not { Op: "Var", Type: "int", Name: not null } ||
            !AlphaEqual(quantified.Args[0], bound.Args[0]) ||
            !AlphaEqual(value, bound.Args[1]))
            throw new InvalidDataException("Instantiate requires the same array and demanded bounded index.");
        return ReplaceBound(quantified.Args[1], quantified.Name!, value);
    }

    private static ProofTerm AddZero(ProofStep step)
    {
        NoLemma(step);
        if (!step.References.IsEmpty || step.Arguments is not [var value] ||
            value is not { Op: "Var", Type: "int" })
            throw new InvalidDataException("AddZero needs one int variable and no citations.");
        return Equal(new("Add", "int", [value, new("Const", "int", [], Number: 0)]), value);
    }

    private static ProofTerm Use(ProofStep step, ProofTheorem current,
        Dictionary<string, ProofTheorem> proved, Dictionary<string, string> parameters)
    {
        if (step.Lemma == null || !proved.TryGetValue(step.Lemma, out var lemma))
            throw new InvalidDataException("Use must cite an earlier proved theorem.");
        if (step.Arguments.Length != lemma.Parameters.Length || step.References.Length != lemma.Premises.Length)
            throw new InvalidDataException("Use has the wrong parameter or premise arity.");
        var actual = new Dictionary<string, ProofTerm>(StringComparer.Ordinal);
        for (int i = 0; i < lemma.Parameters.Length; i++)
        {
            var argument = step.Arguments[i];
            if (argument.Op != "Var" || argument.Name == null ||
                !parameters.TryGetValue(argument.Name, out string? type) ||
                type != lemma.Parameters[i].Type)
                throw new InvalidDataException("Use takes typed caller variables in declaration order.");
            actual.Add(lemma.Parameters[i].Name, argument);
        }
        var usedNames = new HashSet<string>(parameters.Keys, StringComparer.Ordinal);
        foreach (var argument in step.Arguments) usedNames.Add(argument.Name!);
        int fresh = 0;
        ProofTerm Apply(ProofTerm term) => InstantiateLemma(term, actual,
            new Dictionary<string, string>(StringComparer.Ordinal), usedNames, ref fresh);
        for (int i = 0; i < lemma.Premises.Length; i++)
        {
            if (!Premise(current, step.References[i], out var cited) ||
                !AlphaEqual(Apply(lemma.Premises[i]), cited))
                throw new InvalidDataException("Use has an unproved or mismatched lemma premise.");
        }
        return Apply(lemma.Conclusion);
    }

    private static ProofTerm Symmetry(ProofStep step, List<ProofTerm> derived)
    {
        NoLemma(step);
        if (step.References.Length != 1 || !step.Arguments.IsEmpty ||
            !Previous(derived, step.References[0], out var equality) || !Equation(equality))
            throw new InvalidDataException("Symmetry needs one earlier equality.");
        return Equal(equality.Args[1], equality.Args[0]);
    }

    private static ProofTerm Transitive(ProofStep step, List<ProofTerm> derived)
    {
        NoLemma(step);
        if (step.References.Length != 2 || !step.Arguments.IsEmpty ||
            !Previous(derived, step.References[0], out var first) || !Equation(first) ||
            !Previous(derived, step.References[1], out var second) || !Equation(second) ||
            !AlphaEqual(first.Args[1], second.Args[0]))
            throw new InvalidDataException("Transitive needs matching earlier equalities.");
        return Equal(first.Args[0], second.Args[1]);
    }

    private static ProofTerm Congruence(ProofStep step, List<ProofTerm> derived)
    {
        NoLemma(step);
        if (step.Arguments.Length != 2 || step.References.Length > 8)
            throw new InvalidDataException("Congruence needs two typed terms and at most eight citations.");
        var left = step.Arguments[0];
        var right = step.Arguments[1];
        // A bare equality of two faulting expressions is not a total theorem.
        // Admit congruence only when both applications and all operands are
        // independently total over their declared parameter domains.
        if (left.Op is not ("Eq" or "InBounds" or "Add" or "Sub" or "Mul") ||
            left.Op != right.Op || left.Type != right.Type ||
            left.Args.Length != right.Args.Length || !Total(left) || !Total(right))
            throw new InvalidDataException("Congruence needs total checked applications.");
        var used = new bool[step.References.Length];
        for (int i = 0; i < left.Args.Length; i++)
        {
            if (AlphaEqual(left.Args[i], right.Args[i])) continue;
            bool justified = false;
            for (int j = 0; j < step.References.Length; j++)
            {
                if (!Previous(derived, step.References[j], out var equality) || !Equation(equality))
                    throw new InvalidDataException("Congruence cites a non-equality or future step.");
                if (AlphaEqual(equality.Args[0], left.Args[i]) && AlphaEqual(equality.Args[1], right.Args[i]) ||
                    AlphaEqual(equality.Args[1], left.Args[i]) && AlphaEqual(equality.Args[0], right.Args[i]))
                { used[j] = justified = true; break; }
            }
            if (!justified) throw new InvalidDataException("Congruence lacks an operand equality.");
        }
        if (used.Any(value => !value)) throw new InvalidDataException("Congruence has an unused citation.");
        return Equal(left, right);
    }

    private static void ValidateTerm(ProofTerm term, Dictionary<string, string> parameters,
        Dictionary<string, string> bound)
    {
        if (term == null || term.Args.IsDefault)
            throw new InvalidDataException("Malformed proof term.");
        bool NoMetadata() => term.Name == null && term.Number == null;
        void Args(int count)
        {
            if (term.Args.Length != count) throw new InvalidDataException("Wrong proof operation arity.");
            foreach (var argument in term.Args) ValidateTerm(argument, parameters, bound);
        }
        switch (term.Op)
        {
            case "Var":
                if (term.Args.Length != 0 || term.Name == null || term.Number != null ||
                    !(bound.TryGetValue(term.Name, out var boundType) ||
                      parameters.TryGetValue(term.Name, out boundType)) || boundType != term.Type)
                    throw new InvalidDataException("Unbound or ill-typed proof variable.");
                break;
            case "Const":
                if (term.Type != "int" || term.Args.Length != 0 || term.Name != null || term.Number == null)
                    throw new InvalidDataException("Expected an int literal proof term.");
                break;
            case "ForAll":
                if (term.Type != "bool" || term.Args.Length != 2 || term.Name == null ||
                    term.Number != null || parameters.ContainsKey(term.Name) || bound.ContainsKey(term.Name) ||
                    term.Args[0].Type != "int[]" || term.Args[1].Type != "bool")
                    throw new InvalidDataException("Malformed or capturing ForAll binder.");
                ValidateTerm(term.Args[0], parameters, bound);
                var nested = new Dictionary<string, string>(bound, StringComparer.Ordinal) { [term.Name] = "int" };
                ValidateTerm(term.Args[1], parameters, nested);
                break;
            case "Add" or "Sub" or "Mul":
                if (term.Type != "int" || !NoMetadata())
                    throw new InvalidDataException("Ill-typed checked arithmetic proof term.");
                Args(2);
                if (term.Args.Any(arg => arg.Type != "int"))
                    throw new InvalidDataException("Checked arithmetic needs int operands.");
                break;
            case "Eq":
                if (term.Type != "bool" || !NoMetadata())
                    throw new InvalidDataException("Ill-typed equality proof term.");
                Args(2);
                if (term.Args[0].Type != term.Args[1].Type || term.Args[0].Type is not ("int" or "bool"))
                    throw new InvalidDataException("Equality needs matching scalar types.");
                break;
            case "ColumnGet.int" or "InBounds":
                if (term.Type != (term.Op == "InBounds" ? "bool" : "int") || !NoMetadata())
                    throw new InvalidDataException("Ill-typed column proof term.");
                Args(2);
                if (term.Args[0].Type != "int[]" || term.Args[1].Type != "int")
                    throw new InvalidDataException("Column operations need int[] and int.");
                break;
            default: throw new InvalidDataException($"Unknown checked proof operation {term.Op}.");
        }
    }

    private static ProofTerm ReplaceBound(ProofTerm term, string binder, ProofTerm actual)
    {
        if (term.Op == "Var" && term.Name == binder) return actual;
        if (term.Op == "ForAll" && term.Name == binder) return term;
        return term.Args.IsEmpty ? term : term with
        { Args = [.. term.Args.Select(arg => ReplaceBound(arg, binder, actual))] };
    }

    private static ProofTerm InstantiateLemma(ProofTerm term, Dictionary<string, ProofTerm> actual,
        Dictionary<string, string> bound, HashSet<string> usedNames, ref int fresh)
    {
        if (term.Op == "Var")
        {
            if (bound.TryGetValue(term.Name!, out string? replacement))
                return term with { Name = replacement };
            return actual.GetValueOrDefault(term.Name!) ?? term;
        }
        if (term.Op == "ForAll")
        {
            string name;
            do { name = "_proof" + fresh++; } while (!usedNames.Add(name));
            var nested = new Dictionary<string, string>(bound, StringComparer.Ordinal) { [term.Name!] = name };
            var array = InstantiateLemma(term.Args[0], actual, bound, usedNames, ref fresh);
            var predicate = InstantiateLemma(term.Args[1], actual, nested, usedNames, ref fresh);
            return term with { Name = name, Args = [array, predicate] };
        }
        if (term.Args.IsEmpty) return term;
        var items = ImmutableArray.CreateBuilder<ProofTerm>(term.Args.Length);
        foreach (var argument in term.Args)
            items.Add(InstantiateLemma(argument, actual, bound, usedNames, ref fresh));
        return term with { Args = items.MoveToImmutable() };
    }

    private static bool AlphaEqual(ProofTerm left, ProofTerm right) =>
        AlphaEqual(left, right, new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal));

    private static bool AlphaEqual(ProofTerm left, ProofTerm right, Dictionary<string, string> forward,
        Dictionary<string, string> backward)
    {
        if (left.Op != right.Op || left.Type != right.Type || left.Number != right.Number ||
            left.Args.Length != right.Args.Length) return false;
        if (left.Op == "Var")
        {
            if (left.Name == null || right.Name == null) return false;
            return forward.TryGetValue(left.Name, out string? mapped) ? mapped == right.Name :
                !backward.ContainsKey(right.Name) && left.Name == right.Name;
        }
        if (left.Op == "ForAll")
        {
            if (!AlphaEqual(left.Args[0], right.Args[0], forward, backward) ||
                left.Name == null || right.Name == null || forward.ContainsKey(left.Name) ||
                backward.ContainsKey(right.Name)) return false;
            var nextForward = new Dictionary<string, string>(forward, StringComparer.Ordinal)
            { [left.Name] = right.Name };
            var nextBackward = new Dictionary<string, string>(backward, StringComparer.Ordinal)
            { [right.Name] = left.Name };
            return AlphaEqual(left.Args[1], right.Args[1], nextForward, nextBackward);
        }
        if (left.Name != right.Name) return false;
        for (int i = 0; i < left.Args.Length; i++)
            if (!AlphaEqual(left.Args[i], right.Args[i], forward, backward)) return false;
        return true;
    }

    private static bool Equation(ProofTerm term) => term.Op == "Eq" && term.Type == "bool" &&
        term.Args.Length == 2 && term.Args[0].Type == term.Args[1].Type;
    private static bool Total(ProofTerm term)
    {
        if (term.Op is "Var" or "Const") return true;
        if (term.Op is "Eq" or "InBounds") return term.Args.All(Total);
        if (term.Op is not ("Add" or "Sub" or "Mul") || !term.Args.All(Total)) return false;
        if (term.Args is [var left, var right] && left.Op == "Const" && right.Op == "Const")
        {
            try { _ = CheckedInteger.Apply(term.Op, "int", left.Number!.Value, right.Number!.Value); return true; }
            catch (OverflowException) { return false; }
        }
        return term.Op is "Add" or "Sub" && term.Args[1] is { Op: "Const", Number: 0 } ||
            term.Op == "Add" && term.Args[0] is { Op: "Const", Number: 0 } ||
            term.Op == "Mul" && (term.Args[0] is { Op: "Const", Number: 0 } ||
                                  term.Args[1] is { Op: "Const", Number: 0 });
    }
    private static ProofTerm Equal(ProofTerm left, ProofTerm right) =>
        new("Eq", "bool", [left, right]);
    private static void NoLemma(ProofStep step)
    {
        if (step.Lemma != null) throw new InvalidDataException("Only Use may name a lemma.");
    }
    private static bool Premise(ProofTheorem theorem, int index, out ProofTerm term)
    {
        term = null!;
        if (index < 0 || index >= theorem.Premises.Length) return false;
        term = theorem.Premises[index];
        return true;
    }
    private static bool Previous(List<ProofTerm> derived, int index, out ProofTerm term)
    {
        term = null!;
        if (index < 0 || index >= derived.Count) return false;
        term = derived[index];
        return true;
    }
}
