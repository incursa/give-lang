// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class CountedStartChecks
{
    private static void CursorStrides()
    {
        int[] inputs = [int.MinValue, -2, -1, 0, 1, 2, 3, 5, 8, 11, 12, 13, 71, int.MaxValue];
        static int Rounded(int n) => n <= 0 ? 0 : ((11 / n) + 1) * n;
        foreach (var guard in new[] { "n>0", "0<n", "n>=1", "1<=n", "!(n<=0)", "!(1>n)",
            "n>0 && (i<99 || i==1)", "(i<99 && n>=1)", "!(n<=0 || i==99)" })
        {
            string loop = $"var i=0;while(i<12 && ({guard})){{i+=n;}}return i;";
            Compare(loop, n => Rounded(n), inputs);
        }
        Compare("var i=0;while(i<12){if(n<1){break;}i=i+n;}return i;", n => Rounded(n), inputs);
        Compare("var i=0;while(i<12){if(n<=0){i++;continue;}i+=n;}return i;",
            n => n <= 0 ? 12 : Rounded(n), inputs);
        Compare("var i=0;while(i<12){if(n!=2){break;}i+=n;}return i;", n => n==2 ? 12 : 0, inputs);
        Compare("var i=0;while(i<12){var w=n-i;if(w<=0){break;}i+=w;}return i;",
            n => Math.Max(0,n), inputs);
        Compare("var i=1;while(i<12 && n>0){i+=n;}return i;", n =>
            n == int.MaxValue ? ScalarFailure.Overflow : n <= 0 ? 1 : (object)(1+((10/n)+1)*n), inputs);
        // A new read can return a different value. The positive test must
        // establish progress for the same captured value used in the add.
        const string body = """
            namespace Pages;
            read int Width(int position);
            public int main(int n) {
                var position=0;
                while(position<n) {
                    var width=Width(position);
                    if(width<=0) {break;}
                    position+=width;
                }
                return position;
            }
            """;
        try
        {
            _ = new GivePackage([new(body.Replace("position+=width;", "position+=Width(position);"), "Pages.gv")]).Model;
            throw new Exception("Used the result of a different read as positive evidence");
        }
        catch (InvalidDataException e) when (e.Message.Contains("GV2139", StringComparison.Ordinal)) { checks++; }

        var package = new GivePackage([new(body,"Pages.gv")]).Model;
        foreach (var plain in new[] { package, GiveSpecialization.Apply(package) })
        {
            var linked = EntryPackage.Read(plain.Write()).Link(["Pages.main"],
                [new HostBinding(new("host.Pages.Width", ["int"], "int", Effect.Read))])["Pages.main"];
            var seen = new List<int>();
            object Read(HostBinding _, object[] args)
            {
                int at = (int)args[0];
                seen.Add(at);
                return at switch { 0=>3, 3=>2, 5=>0, _=>throw new Exception("invalid read") };
            }
            var sync = new EntryRunner(linked, Read);
            var asyncRunner = new AsyncEntryRunner(linked, (port, args, _) => Task.FromResult(Read(port, args)));
            foreach (var run in new Invoke[] {
                (n,t,o)=>sync.Run([n],t,o),
                (n,t,o)=>sync.RunChecked([n],t,o),
                (n,t,o)=>asyncRunner.RunAsync([n],t,o).GetAwaiter().GetResult(),
                (n,t,o)=>asyncRunner.RunCheckedAsync([n],t,o).GetAwaiter().GetResult() })
            foreach ((int limit, int answer, int[] positions) in new (int,int,int[])[] {
                (0,0,[]), (1,3,[0]), (3,3,[0]), (4,5,[0,3]), (5,5,[0,3]), (6,5,[0,3,5]) })
            {
                seen.Clear();
                Check(run(limit,default,new(positions.Length)).Equals(answer) && seen.SequenceEqual(positions),
                    $"variable stride, limit {limit}");
                if (positions.Length == 0) continue;
                seen.Clear();
                long quota=positions.Length-1;
                Check(Observe(()=>run(limit,default,new(quota))).Equals(("limit",quota)) &&
                    seen.SequenceEqual(positions[..^1]), "no read past the visit limit");
            }
        }
    }
}
