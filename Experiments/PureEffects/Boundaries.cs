// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using FrozenContracts;
using FrozenEffects;
using Monad.MapExecution;
using static FrozenContracts.Analysis;
using static FrozenEffects.Mark;

namespace PureEffects;

internal static class Boundaries
{
    internal static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    internal static void Reject(Action invalid, string reason)
    {
        try { invalid(); }
        catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected rejection containing '{reason}'.");
    }

    internal static void Builders()
    {
        // Complete finite ownership facts, independent of the Give fixture.
        const string log = "host.Study.Log";
        var append = new Routine("Append", Visibility.Private, new([Infer]), [new Use(0, UseKind.Write)]);
        Routine make(params Fact[] facts) => new("Make", Visibility.Public, new([Read]), [.. facts]);
        var fill = new Call("Append", [Local]);
        var closed = Signature.Analyze([log], append, make(fill))["Make"];
        Check(closed.LocalMutation && closed.Mutates == 0 && closed.Escapes == 0 && closed.Uses.IsEmpty,
            "Exclusive scratch write leaked");
        Reject(() => Signature.Analyze([log], append, make(fill, new Use(Local, UseKind.Escape))), "Local may escape");
        Reject(() => Signature.Analyze([log], append, make(new Call("Append", [0]))), "cannot satisfy Writable");
        Reject(() => Signature.Analyze([log], append, make(fill, new Host(log))), "Undeclared host");
    }

    // A deterministic finite reduction machine. Returning to the same
    // complete state proves this particular run diverges. No unbounded call.
    internal enum Outcome { Success, Failure, Divergence }
    internal static Outcome Reduce(EntryRunner runner, bool prepared, int start, ref int runs)
    {
        var seen = new HashSet<int>();
        int state = start;
        while (state != 10)
        {
            if (state is < 0 or > 3) throw new InvalidDataException("Outside the finite state set.");
            if (!seen.Add(state)) return Outcome.Divergence;
            runs++;
            try { state = (int)(prepared ? runner.Run([state]) : runner.RunChecked([state])); }
            catch (DivideByZeroException) { return Outcome.Failure; }
        }
        return Outcome.Success;
    }
}
