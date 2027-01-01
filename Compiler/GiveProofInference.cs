// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation.Proofs;

namespace Monad.Compiler;

/// <summary>Small deterministic search over explicit neutral proof steps. This
/// helper supplies no new axiom: every candidate is accepted only by the
/// independent typed ProofChecker over the complete earlier theorem prefix.</summary>
internal static class GiveProofInference
{
    private const int MaxWork = 512;

    internal static ProofTheorem Infer(ProofTheorem candidate, ImmutableArray<ProofTheorem> earlier) =>
        InferVisible(candidate, earlier, _ => true);

    // Check dependencies using the full prefix. Search may cite only a
    // declaration that would also be accessible through an explicit Use.
    internal static ProofTheorem InferVisible(ProofTheorem candidate, ImmutableArray<ProofTheorem> earlier,
        Func<string, bool> visible)
    {
        if (candidate == null || earlier.IsDefault || !candidate.Steps.IsEmpty)
            throw new InvalidDataException("Expected one theorem without explicit proof steps and a theorem prefix.");
        var source = new ProofModel([.. earlier, candidate]);
        _ = ProofModel.Read(source.Write()); // Representation limits before search.
        ProofChecker.Check(new ProofModel(earlier));
        if (earlier.Any(theorem => theorem.Name == candidate.Name))
            throw new InvalidDataException("The theorem name already exists in the proof prefix.");
        int work = 0;
        void Spend()
        {
            if (++work > MaxWork)
                throw new InvalidDataException($"Proof inference exceeded {MaxWork} bounded candidates.");
        }
        ProofTheorem? Try(ImmutableArray<ProofStep> steps)
        {
            Spend();
            var filled = candidate with { Steps = steps };
            try { ProofChecker.Check(new ProofModel([.. earlier, filled])); return filled; }
            catch (InvalidDataException) { return null; }
        }
        ProofTheorem? Offer(ProofStep step)
        {
            if (Try([step]) is { } direct) return direct;
            // Equality orientation is explicit. A reversed use of a checked
            // one-step proof needs a second independently checked step.
            return Try([step, new ProofStep("Symmetry", [0], [])]);
        }

        var conclusion = candidate.Conclusion;
        if (conclusion is { Op: "Eq", Args.Length: 2 })
            foreach (var side in conclusion.Args)
                if (side is { Op: "Add", Args.Length: 2 } sum &&
                    sum.Args[0] is { Op: "Var", Type: "int" } value &&
                    sum.Args[1] is { Op: "Const", Type: "int", Number: 0 } &&
                    Offer(new("AddZero", [], [value])) is { } proved)
                    return proved;

        // ForAll body is arbitrary checked syntax. The checker, not this
        // search, verifies substitution, array identity, alpha binders and
        // the cited demanded bound. Premises may occur in either order.
        for (int all = 0; all < candidate.Premises.Length; all++)
        {
            if (candidate.Premises[all].Op != "ForAll") continue;
            for (int bound = 0; bound < candidate.Premises.Length; bound++)
            {
                if (candidate.Premises[bound] is not { Op: "InBounds", Args.Length: 2 } range ||
                    range.Args[1] is not { Op: "Var", Type: "int" } index) continue;
                if (Offer(new("Instantiate", [all, bound], [index])) is { } proved) return proved;
            }
        }

        // Earlier lemmas are tried newest first. Only in-scope, typed caller
        // variables can instantiate parameters. Each lemma premise must cite a
        // current premise; the checker compares the instantiated formulas.
        foreach (var lemma in earlier.Reverse())
        {
            if (!visible(lemma.Name) || lemma.Parameters.Length > 8 || lemma.Premises.Length > 16 ||
                lemma.Conclusion.Op != conclusion.Op || lemma.Conclusion.Type != conclusion.Type)
                continue;
            var actual = new ProofTerm[lemma.Parameters.Length];
            var citations = new int[lemma.Premises.Length];
            ProofTheorem? found = null;
            void Premises(int position)
            {
                Spend();
                if (found != null) return;
                if (position == citations.Length)
                {
                    found = Offer(new("Use", [.. citations], [.. actual], lemma.Name));
                    return;
                }
                for (int i = 0; i < candidate.Premises.Length && found == null; i++)
                {
                    citations[position] = i;
                    Premises(position + 1);
                }
            }
            void Parameters(int position)
            {
                Spend();
                if (found != null) return;
                if (position == actual.Length) { Premises(0); return; }
                foreach (var parameter in candidate.Parameters)
                {
                    if (parameter.Type != lemma.Parameters[position].Type) continue;
                    actual[position] = new("Var", parameter.Type, [], Name: parameter.Name);
                    Parameters(position + 1);
                    if (found != null) return;
                }
            }
            Parameters(0);
            if (found != null) return found;
        }
        throw new InvalidDataException("No checked derivation found for the theorem within the bounded search.");
    }
}
