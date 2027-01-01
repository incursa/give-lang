// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static void CheckLoops(string path, string output)
    {
        const ModelProfile profile = ModelProfile.LoopEntries;
        static void Invalid(Action read, string why)
        {
            try { read(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted " + why);
        }
        var tally = RoundTrip(path, output, profile);
        var source = File.ReadAllText(path);
        Require(ListingOf(tally) == source && tally.Package.Version == EntryPackage.IterationSchema,
            "Expected the exact authored Tally listing.");
        var bytes = CompactModel.Write(tally);
        Require(bytes[4] == 7, "Expected GML 7.");
        foreach (var earlier in Enum.GetValues<ModelProfile>().Where(p => p < profile))
        {
            Invalid(() => new CheckedModel(tally.Package, earlier), "wrong profile");
            Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(source), earlier), "downgraded listing");
            var changed = (byte[])bytes.Clone();
            changed[4] = (byte)earlier;
            Invalid(() => CompactModel.Read(changed, earlier), "downgraded loop opcodes");
        }

        foreach (var (old, replacement) in new[] {
            ("ordered journal(%1", "pure(%1"), ("ordered journal(%1", "ordered other(%1"),
            ("ordered journal(%1", "read(%1"), ("ordered journal(%1", "quiet(%1"),
            ("iteration.result(%4", "iteration.result(%5"), ("iteration.int", "iteration.long"),
            ("iterate.bytes", "iterate.count"), ("private Tally", "export Tally"),
            ("previous %4", "previous %3"), ("complete (%6)", ""), ("when (-%5)", "when (+%5)"),
            ("Tally.Advance ordered", "Tally.Absent ordered")
        })
        {
            var changed = source.Replace(old, replacement);
            Require(changed != source, "Mutation missed its target.");
            Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(changed), profile), replacement);
        }
        for (int i = 0; i < bytes.Length; i++)
            Invalid(() => CompactModel.Read(bytes.AsSpan(0, i), profile), "truncated loop");
        // In the caller the step name is immediately followed by one effect byte.
        int effect = bytes.AsSpan().LastIndexOf("Tally.Advance"u8) + "Tally.Advance".Length;
        Require(bytes[effect] == (byte)Effect.Ordered, "Expected explicit ordered effect.");
        bytes[effect] = 255;
        Invalid(() => CompactModel.Read(bytes, profile), "unknown loop effect");

        var route = tally.Package.Link(["Tally.Sum"], [
            new(new("host.Tally.Log", ["int"], "int", Effect.Ordered, "journal"), "journal")
        ])["Tally.Sum"];
        foreach (bool guided in new[] { false, true })
        {
            var log = new List<int>();
            var runner = new EntryRunner(route, (_, args) => { log.Add((int)args[0]); return args[0]; });
            var input = new byte[] { 2, 3, 255, 9 };
            var total = guided ? runner.Run([input]) : runner.RunChecked([input]);
            Require(total.Equals(5) && log.SequenceEqual([0, 2, 3, 5]), "Changed order or probed suffix.");
            log.Clear();
            try
            {
                if (guided) runner.Run([input], default, new(1));
                else runner.RunChecked([input], default, new(1));
                throw new Exception("Ignored host quota.");
            }
            catch (IterationLimitException) { Require(log.SequenceEqual([0, 2]), "Lost committed prefix."); }
        }
        const string linked = """
            give.model.0 checked.loops.1
            type t0 = "iteration.int"

            part Link.Add
              main(%1: i32) -> i32
                %2: i32 = const 0
                %3: i32 = const 5
                %4: i32 = iterate.count 0 pure(%1, %2, %3)
                result %4
              end
              step 0(%1: i32, %2: i32, %3: i32) -> t0
                %4: i32 = const 0
                %5: bool = truth(%4)
                %6: i32 = add.checked(%1, %3)
                %7: t0 = iteration.result(%5, %6)
                result %7
              end
            end
            route Link.Both(Link.Add, Link.Add)

            export Walk.Twice(%1: i32) -> i32
              %2: i32 = use Link.Both(%1)
              result %2
            end
            """;
        var app = ModelText.Read(Encoding.UTF8.GetBytes(linked), profile);
        var restored = CompactModel.Read(CompactModel.Write(app), profile);
        Require(ListingOf(restored).TrimEnd() == linked && restored.Package.Library?.Version == ScalarComposition.IterationSchema,
            "Linked scalar step or descriptor lost.");
        var entry = restored.Package.Link(["Walk.Twice"], [])["Walk.Twice"];
        var linkedRunner = new EntryRunner(entry, (_, _) => throw new Exception("unexpected provider"));
        foreach (bool guided in new[] { false, true })
        {
            object Run(int limit) => guided ? linkedRunner.Run([2], default, new(limit))
                : linkedRunner.RunChecked([2], default, new(limit));
            Require(Run(12).Equals(50), "Linked loop execution");
            try { Run(11); throw new Exception("Lost linked quota."); }
            catch (IterationLimitException) { }
        }
        // A route can enter a second loop through a normal call. Recheck
        // the entire path, including the linked scalar part, before running.
        const string wrapper = """


            private Walk.Visit(%1: i32, %2: i32) -> t0
              %3: i32 = const 1
              %4: bool = truth(%3)
              %5: i32 = call Walk.Twice(%1)
              %6: t0 = block.result(%4, %5)
              result %6
            end

            export Walk.Outer(%1: i32) -> i32
              %2: i32 = iterate.count Walk.Visit pure(%1, %1)
              result %2
            end
            """;
        var layered = linked + wrapper;
        Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(layered.Replace("block.result", "iteration.result")), profile),
            "nested scalar hidden by a named call under checked.loops.1");
        const ModelProfile blocks = ModelProfile.BlockEntries;
        // Cross both the old descriptor length and the one-byte index boundary.
        string state = "locals." + string.Join(".", Enumerable.Repeat("int", 130));
        string Fields(string slot) => string.Join(", ", Enumerable.Repeat(slot, 130));
        string wide = $"""
            give.model.0 checked.blocks.1
            type t0 = "iteration.{state}"
            type t1 = "{state}"

            private Wide.Step(%1: t1, %2: i32) -> t0
              %3: i32 = block.field 129(%1)
              %4: bool = truth(%3)
              %5: t1 = block.state({Fields("%3")})
              %6: t0 = block.result(%4, %5)
              result %6
            end

            export Wide.main(%1: i32) -> i32
              %2: t1 = block.state({Fields("%1")})
              %3: t1 = iterate.count Wide.Step pure(%1, %2)
              %4: i32 = block.field 129(%3)
              result %4
            end
            """;
        var wideModel = ModelText.Read(Encoding.UTF8.GetBytes(wide), blocks);
        var decoded = CompactModel.Read(CompactModel.Write(wideModel), blocks);
        Require(wideModel.Package.Write().SequenceEqual(decoded.Package.Write()), "Wide block changed in transit.");
        Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(wide.Replace("field 129", "field 130")), blocks),
            "field past the end of a wide state");

        foreach (bool markInner in new[] { false, true })
        {
            var text = layered.Replace("checked.loops.1", "checked.blocks.1");
            if (markInner) text = text.Replace("iteration.result", "block.result");
            var parsed = ModelText.Read(Encoding.UTF8.GetBytes(text), blocks);
            var packed = CompactModel.Write(parsed);
            var unpacked = CompactModel.Read(packed, blocks);
            Require(packed[4] == 8 && unpacked.Package.Version == EntryPackage.BlockSchema &&
                unpacked.Package.Library?.Version == (markInner ? ScalarComposition.BlockSchema : ScalarComposition.IterationSchema) &&
                packed.SequenceEqual(CompactModel.Write(unpacked)), "Linked step profile or bytes changed");
            var exports = EntryPackage.Read(unpacked.Package.Write()).Link(["Walk.Outer"], []);
            var runner = new EntryRunner(exports["Walk.Outer"], (_, _) => throw new Exception("unexpected host"));
            foreach (bool guided in new[] { false, true })
            {
                object Run(int limit, int n) => guided ? runner.Run([n], default, new(limit))
                    : runner.RunChecked([n], default, new(limit));
                Require(Run(13, 2).Equals(50) && Run(0, 0).Equals(0), "Nested linked route");
                try { Run(12, 2); throw new Exception("Quota reset across scalar boundary."); }
                catch (IterationLimitException) { }
            }
            for (int i = 0; i < packed.Length; i++)
                Invalid(() => CompactModel.Read(packed.AsSpan(0, i), blocks), "truncated nested loop");
        }
        Console.WriteLine("PASS linked blocks, shared allowance, private scalar steps and transitive profile checks");
        Console.WriteLine("PASS authored Tally, linked scalar, exact ordered writes, dormant suffix, quota prefix and mixed-profile rejections");
    }
}
