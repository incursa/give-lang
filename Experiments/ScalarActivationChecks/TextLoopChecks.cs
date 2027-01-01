// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TextLoopChecks
{
    internal static void Run()
    {
        // A token classifier can overwrite an invalid earlier token.
        // Counting the prefix is a separate demand.
        var last = new Scan("""
            var token=0;
            var count=0;
            foreach(var c in s){
                token=if(c=='!'){1/((int)c-33)}else{(int)c};
                count++;
            }
            return if(Length(s)==0){count}else{token};
            """);
        var indexed = new Scan("""
            var token=0;
            var count=0;
            var end=CodePointCount(s);
            for(var i=0;i<end;i++){
                var c=s[i];
                token=if(c=='!'){1/((int)c-33)}else{(int)c};
                count++;
            }
            return token+count;
            """);
        var lines = new Scan("""
            var width=0;
            var lines=0;
            foreach(var c in s){
                width++;
                if((int)c>=65536){width++;}
                if(c=='\n'){lines++;}
            }
            return width+lines;
            """);
        var joined = new Scan("""
            var count=0;
            var token=0;
            var full=s+"\n";
            foreach(var c in full){
                token=(int)c;
                count++;
            }
            return token+count;
            """);
        // Exactly 4096 increments reach Int32.MaxValue. A later step
        // may ask for that counter or just replace the token.
        var nearLimit = new Scan("""
            var count=2147479551;
            var token=0;
            foreach(var c in s){
                token=(int)c;
                count++;
            }
            return if(token==33){token}else{count};
            """);
        var stop = new Scan("""
            var width=0;
            var count=0;
            foreach(var c in s){
                width+=(int)c;
                count++;
                if(c=='|'){break;}
            }
            return width+count;
            """);
        string shortText = "!" + new string('a', 4094) + "\U0001D11E";
        string longText = "!" + new string('a', 32766) + "\U0001D11E";
        string mixed = string.Concat(Enumerable.Repeat(new string('x', 62) + "\U0001F3B8\n", 128));
        var index = new TextIndex(mixed);
        if (index.CountForAdmission(default, 0) != 1 || index.Scanned != 0 ||
            index.CountForAdmission(default, 62) != 63 || index.Scanned != 62 ||
            index.CountForAdmission(default, 63) != 64 || index.Scanned != 63 ||
            index.CountForAdmission(default, 64) != 65 || index.Scanned != 64 ||
            index.Count(default) != 8192 || index.Scanned != 8192)
            throw new Exception("A refused visit read a character or lost the prefix");
        foreach (string mode in new[] { "scalar", "scalar prepared", "checked", "prepared" })
        {
            int opened = 0;
            int Run(Scan scan, string text, long limit, Action<IterationEvent>? observe = null,
                CancellationTokenSource? cancel = null)
            {
                opened = 0;
                var options = new IterationOptions(limit, observe);
                var token = cancel?.Token ?? default;
                var entry = mode.StartsWith("scalar", StringComparison.Ordinal) ? null :
                    new EntryRunner.ComponentExecution(mode == "checked", token, options, null);
                var session = entry?.Session ?? new IterationSession(token, options);
                session.Windows.Opened = _ =>
                {
                    if (++opened == 5) cancel?.Cancel();
                };
                return (int)(entry == null ? ScalarRunner.RunWithProof(scan.Plan, text,
                    mode == "scalar" ? null : scan.Plan.Proof, session) : entry.Invoke(scan.Runner, [text]));
            }
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception(mode + " text loop: " + label);
            }
            void Refused(Scan scan, string text, int quota)
            {
                try
                {
                    Run(scan, text, quota);
                    throw new Exception("Expected a text visit refusal");
                }
                catch (IterationLimitException e) when (e.Limit == quota)
                {
                    Check(opened == 0, "opened a window before admission");
                }
            }
            foreach (var (scan, name) in new[] { (last, "foreach"), (indexed, "indexed") })
            {
                long Allocated(string text)
                {
                    int length = text.Length - 1;
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    int value = Run(scan, text, length);
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    Check(value == 0x1d11e + (scan == indexed ? length : 0), "wrong supplementary token");
                    return bytes;
                }
                _ = Allocated(shortText);
                long small = Allocated(shortText), large = Allocated(longText);
                Console.WriteLine($"{mode} {name} final character allocated {small} / {large} bytes for 4096 / 32768 scalars");
                Check(large < small + 256 * 1024 && opened == 1, name + " allocated frames for overwritten tokens");
                try
                {
                    Run(scan, shortText + "!", 4097);
                    throw new Exception("A required division was skipped");
                }
                catch (DivideByZeroException) { }
                Refused(scan, shortText + "!", 4096);
            }
            Check(Run(joined, longText, 32769) == 32769 + '\n' && opened == 1,
                $"a summarized counter took {opened} windows on a concatenation");
            Check(Run(last, "", 0) == 0 && Run(last, "!\U0001F3B8", 2) == 0x1f3b8, "empty or overwritten token");
            Check(Run(indexed, "", 0) == 0 && Run(indexed, "!\U0001F3B8", 2) == 0x1f3ba, "indexed token and count");
            Check(Run(nearLimit, shortText, 4096) == int.MaxValue && opened == 1, "last safe counter");
            Check(Run(nearLimit, shortText + "a!", 4098) == '!', "forced dormant overflow");
            foreach (string suffix in new[] { "a", "aa" })
            {
                try
                {
                    Run(nearLimit, shortText + suffix, 4096 + suffix.Length);
                    throw new Exception("Skipped a counter overflow");
                }
                catch (OverflowException) { }
            }
            int count = 128 * 64, expected = mixed.Length + 128;
            Check(Run(lines, mixed, count) == expected && opened > 4, "delayed line positions");
            int visits = 0;
            Check(Run(lines, mixed, count, e =>
            {
                if (e.Phase == IterationPhase.Visit) visits++;
                Check(!e.HasKnownCount, "fabricated an observed text length");
            }) == expected && visits == count && opened == 0, "observed execution");
            foreach (int quota in new[] { 0, 1, 4095, 4096, count - 1 }) Refused(lines, mixed, quota);
            Check(Run(stop, "|" + longText, 1) == '|' + 1 && opened == 0, "break read the suffix");
            using var cancel = new CancellationTokenSource();
            try
            {
                Run(lines, mixed, count, cancel: cancel);
                throw new Exception("Text replay ignored cancellation");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token) { }
            Check(Run(lines, mixed, count) == expected, "fresh request after cancellation");
        }
        Console.WriteLine("PASS deferred character state, demand order, cancellation and scalar quotas");
    }

    private sealed class Scan
    {
        internal readonly ScalarPlan Plan;
        internal readonly EntryRunner Runner;
        internal Scan(string body)
        {
            var source = new SourceText("namespace Scan; public int main(string s){" + body + "}", "Scan.gv");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
            Plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            var package = EntryPackage.Read(new GivePackage([source]).Model.Write());
            Runner = new(package.Link(["Scan.main"], [])["Scan.main"], (_, _) => throw new Exception("Unexpected host"));
        }
    }
}
