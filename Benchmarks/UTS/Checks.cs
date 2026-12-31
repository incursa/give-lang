namespace Uts;

internal static class Checks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    public static void Verify(Func<Tree, Engine, int, int, Sample> run)
    {
        // Known answers from Python hashlib, including a multi-byte child index.
        var root = Node.Root(Tree.T3);
        var child = root.Child(1999);
        Require(Convert.ToHexStringLower(root.Hash) == "a11dabbcec7aab309c890ab3dbc256eaeb582782", "root");
        Require(Convert.ToHexStringLower(child.Hash) == "4668bd9a069d0ade91bf9d55f8654a07b083620b", "spawn");
        Require(child.Draw == 0x3083620b && child.Depth == 1, "draw");
        Require(Branches.Fixed(10, 0, _ => throw new Exception("unexpected draw")) == 0, "T1 cutoff");
        Require(Branches.Fixed(9, 0, _ => 101) == 100, "T1 cap");
        Require(Branches.Binomial(0, int.MaxValue) == 2000 &&
                Branches.Binomial(1, 268167020) == 8 && Branches.Binomial(1, 268167021) == 0, "T3 threshold");

        foreach (var tree in Enum.GetValues<Tree>())
        foreach (var engine in Enum.GetValues<Engine>())
        foreach (var (workers, cutoff) in new[] { (1, 0), (2, 0), (2, 1), (2, 256), (2, 65536) })
        {
            var s = run(tree, engine, workers, cutoff);
            Require(s.Team.Length == workers && s.Team.All(w => w.Stack.Count == 0 &&
                    w.PeakPending <= 16384), "frontier bounds and drain");
            Require(s.NodesPerSecond > 0 && double.IsFinite(s.NodesPerSecond), "throughput overflow");
            Require(s.SkippedInverseCdf == (tree == Tree.T1 ? 3098802 : 0), "depth-limit count");
            Require(s.Transfers <= s.TransferredNodes, "empty handoff");
            if (cutoff == 0)
            {
                Require(s.Transfers == 0 && s.Batches == workers, "static scheduling");
                if (workers == 2)
                    Require(s.Team[0].Result.Nodes == (tree == Tree.T1 ? 3513379 : 2655393), "static partition");
            }
            if (cutoff == 1) Require(s.Batches == s.Result.Nodes - 1, "one batch per non-root node");
        }
    }
}
