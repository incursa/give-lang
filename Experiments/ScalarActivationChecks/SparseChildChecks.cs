// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void SparseChildren()
    {
        // A postorder scan can ask for positions before it asks for
        // child counts. Every other node has no children.
        var nodes = new Subject("""
            var starts=0;
            var limits=0;
            var children=0;
            var total=0;
            for(var i=0;i<n;i++){
                var width=0;
                var payload=0;
                for(var k=0;k<(i&1);k++){
                    width++;
                    payload+=i&7;
                }
                starts+=i&3;
                limits+=i&7;
                children+=width;
                total+=payload;
            }
            return starts+limits+children+total;
            """);
        const int rows = 1024;
        const int visits = rows + rows / 2;
        const int expected = rows / 8 * (12 + 28 + 4 + 16);
        VerifyVisits(nodes, rows, visits, expected, observe: true);

        foreach (string mode in new[] { "scalar", "checked", "prepared" })
        {
            var options = new IterationOptions(visits);
            var entry = new EntryRunner.ComponentExecution(mode == "checked", default, options, null);
            var session = entry.Session;
            int opened = 0;
            session.Windows.Opened = _ => opened++;
            long before = GC.GetAllocatedBytesForCurrentThread();
            object value = mode == "scalar" ? ScalarRunner.RunWithProof(nodes.Plan, rows, null, session)
                : entry.Invoke(nodes.Runner, [rows]);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"{mode} sparse children: {opened} windows, {allocated} bytes for {rows} nodes");
            Check(value.Equals(expected) && opened > 0, mode + " sparse result");
            Check(opened < rows, mode + " reconstructed each node separately");
        }
        CheckLateChildren();
    }

    private static void CheckLateChildren()
    {
        // A position total is independent of the child lists. A reader
        // can ask for it first, then discover an expensive inner scan.
        var nodes = new Subject("""
            var positions=0;
            var weight=0;
            var children=0;
            for(var i=0;i<n;i++){
                positions+=i&1;
                for(var k=0;k<n/8;k++){
                    weight+=(i+k)&7;
                    children++;
                }
            }
            return positions+weight+children;
            """);
        const int rows = 1024;
        const int width = rows / 8;
        const int expected = rows / 2 + rows * (width / 8 * 28 + width);
        foreach (string mode in new[] { "scalar", "checked", "prepared" })
        {
            var options = new IterationOptions(rows * (width + 1));
            var entry = new EntryRunner.ComponentExecution(mode == "checked", default, options, null);
            var session = entry.Session;
            var windows = new List<WeakReference>();
            long baseline = GC.GetTotalMemory(true), growth = 0;
            int peak = 0;
            session.Windows.Opened = window =>
            {
                windows.Add(window);
                if (windows.Count != 4 && windows.Count % 32 != 0) return;
                growth = Math.Max(growth, GC.GetTotalMemory(true) - baseline);
                peak = Math.Max(peak, windows.Count(w => w.IsAlive));
            };
            object value = mode == "scalar" ? ScalarRunner.RunWithProof(nodes.Plan, rows, null, session)
                : entry.Invoke(nodes.Runner, [rows]);
            Console.WriteLine($"{mode} late child scan: {windows.Count} windows, {peak} live in samples, {growth} bytes growth");
            Check(value.Equals(expected) && peak is > 0 and <= RecentVisits.Limit, mode + " late child scan");
            Check(growth < 8 * 1024 * 1024, mode + " retained the late traversal");
        }
    }
}
