// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class SourceStateChecks
{
    internal static void Run()
    {
        // One line spans a complete page of Unicode scalar positions.
        string source = string.Concat(Enumerable.Repeat(new string('a', 61) + " \U0001F3B8\n", 256));
        int length = source.EnumerateRunes().Count();
        var owner = new IterationSession(default, null);
        long scans = 0;
        for (int i = 0; i < 32; i++)
        {
            var replay = new IterationSession(default, null) { Replay = new WindowAccount(owner, null) };
            var index = replay.Text(source);
            long prior = index.Scanned;
            Check(index.At(length - 1 - i * 64, default) == '\n', "wrong line end");
            scans += index.Scanned - prior;
        }
        Console.WriteLine($"32 deferred lookups into {length} scalars decoded {scans} scalars");
        Check(scans <= length + 31 * 64, "each reconstruction decoded the source prefix again");
        Check(owner.Text(source).Scanned == scans, "source positions escaped the owning session");
        Check(new IterationSession(default, null).Text(source).Scanned == 0, "warm index crossed requests");

        ReverseLookups();
        var pieces = ResolveFragments(owner);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        Check(!pieces.IsAlive, "a cached position table retained the original concatenation");
        GC.KeepAlive(owner);

        using var stop = new CancellationTokenSource();
        var active = new IterationSession(stop.Token, null);
        var joined = (TextPieces)TextPieces.Join(new string('a', 4096), source, null);
        active.Resolve(joined);
        stop.Cancel();
        try
        {
            active.Resolve(joined);
            throw new Exception("Canceled materialization returned a cached source");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }

        Scan(source, length);
        Console.WriteLine("PASS deferred source lookup, ownership, cancellation and visit limits");
    }

    private static void ReverseLookups()
    {
        string text = string.Concat(Enumerable.Repeat("\U0001F3B8\U0001D11Ee\u0301z", 99));
        var scalars = text.EnumerateRunes().ToArray();
        var index = new TextIndex(text);
        Check(index.Count(default) == scalars.Length, "wrong source width");
        long before = index.Scanned;
        for (int i = scalars.Length - 1; i >= 0; i--)
        {
            Check(index.At(i, default) == scalars[i].Value, "reverse scalar");
            if (i % 8 == 0) Check(index.Count(default) == scalars.Length, "count after a reverse read");
        }
        Check(index.Scanned - before < scalars.Length + 64, "backward reads rescanned a page per step");
        Check(index.At(64, default) == scalars[64].Value &&
            index.Slice(3, 5, default) == "\u0301z" &&
            index.At(63, default) == scalars[63].Value, "interleaved slice moved the last lookup");
        try
        {
            index.At(-1, default);
            throw new Exception("Negative source position was accepted");
        }
        catch (ArgumentOutOfRangeException) { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ResolveFragments(IterationSession owner)
    {
        object prefix = "";
        for (int i = 0; i < 2048; i++) prefix = TextPieces.Join(prefix, new string('x', 33), null);
        var source = (TextPieces)prefix;
        var flat = owner.Resolve(source);
        Check(flat.Length == 33 * 2048 && ReferenceEquals(flat, owner.Resolve(source)), "live source reuse");
        return new WeakReference(source);
    }

    private static void Scan(string text, int length)
    {
        var source = new SourceText("""
            namespace Locations;
            public int main(string s) {
                var width=0;
                var lines=0;
                var end=CodePointCount(s);
                for(var i=0;i<end;i++){
                    width+=1;
                    if((int)s[i]>=65536){width++;}
                    if(s[i]=='\n'){lines++;}
                }
                return width+lines;
            }
            """, "Locations.gv");
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
        var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
        var model = EntryPackage.Read(new GivePackage([source]).Model.Write());
        var runner = new EntryRunner(model.Link(["Locations.main"], [])["Locations.main"],
            (_, _) => throw new Exception("Unexpected provider"));
        foreach (string mode in new[] { "scalar", "scalar prepared", "checked", "prepared" })
        {
            object Run(int quota)
            {
                var options = new IterationOptions(quota);
                var entry = mode.StartsWith("scalar", StringComparison.Ordinal) ? null :
                    new EntryRunner.ComponentExecution(mode == "checked", default, options, null);
                var session = entry?.Session ?? new IterationSession(default, options);
                int opened = 0;
                session.Windows.Opened = _ => opened++;
                object answer = entry == null
                    ? ScalarRunner.RunWithProof(plan, text, mode == "scalar" ? null : plan.Proof, session)
                    : entry.Invoke(runner, [text]);
                var index = session.Text(text);
                Console.WriteLine($"{mode}: {opened} windows, {index.Scanned} decoded scalars");
                Check(opened > 4 && index.Scanned > length && index.Scanned <= 8L * length,
                    mode + " lost the shared index during reconstruction");
                return answer;
            }
            try
            {
                Run(length - 1);
                throw new Exception(mode + " short quota ran to completion");
            }
            catch (IterationLimitException error) when (error.Limit == length - 1) { }
            Check(Run(length).Equals(text.Length + text.Count(c => c == '\n')), mode + " position result");
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Source state: " + message);
    }
}
