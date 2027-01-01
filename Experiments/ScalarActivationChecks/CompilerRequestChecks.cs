// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Keep the linked runners alive across edits. Only the input and the
// published result belong to one request. The host never supplies tokens.
internal static class CompilerRequestChecks
{
    internal static void Run(string root, bool emit)
    {
        string entry = emit ? "Browser.main" : "Frontend.main";
        const string offset = "Playground.ErrorOffset";
        const string home = "Experiments/SelfHosting/";
        const string compiler = home + "WasmCompiler/";
        List<SourceText> sources = [];
        void Include(string path) => sources.Add(new(File.ReadAllText(Path.Combine(root, path)), path));
        Include("examples/collections/Stack.gv");
        Include("Experiments/TypesBcl/ScalarText/Positions.gv");
        foreach (string file in new[] { "Lexer", "Assemble", "Parser" }) Include(home + file + ".gv");
        if (emit)
        {
            foreach (string file in new[] { "Digit", "Wasm", "Compiler", "Browser" }) Include(compiler + file + ".gv");
        }
        else Include(home + "Frontend.gv");
        var model = new GivePackage([.. sources], entries: emit ? [entry, offset] : [entry]).Model;
        var reopened = EntryPackage.Read(model.Write());
        EntryRunner Runner(string name) => new(reopened.Link([name], [])[name],
            (_, _) => throw new Exception("Unexpected compiler host call"));
        var run = Runner(entry);
        var locate = emit ? Runner(offset) : null;
        var inputs = new List<WeakReference>();
        var outputs = new List<WeakReference>();
        string? original = null, edit = null;
        foreach (bool reference in new[] { true, false })
        {
            string Invoke(Edit change, int length) => Request(run, locate, reference, change, length, inputs, outputs);
            string first = Invoke(Edit.Original, 0);
            original ??= first;
            Require(first == original, "different initial result");
            for (int pass = 0; pass < 3; pass++)
            {
                int length = 64 * (pass + 1);
                Invoke(Edit.Refused, length);
                Invoke(Edit.Limited, length);
                Invoke(Edit.Canceled, length);
                string revised = Invoke(Edit.Revised, length);
                edit ??= revised;
                Require(revised != original && revised == edit, "stale or inconsistent edit");
                Require(Invoke(Edit.Original, length) == original, "stale state after undo");
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                Require(inputs.All(w => !w.IsAlive), "retained an earlier source");
                Require(outputs.All(w => !w.IsAlive), "retained a published result");
            }
            Console.WriteLine($"{entry} checked={reference}: {inputs.Count} edits so far, no input or result retained");
        }
        GC.KeepAlive(run);
        GC.KeepAlive(locate);
        Console.WriteLine($"PASS {entry} repeated requests, UTF-16 refusals, interruption and undo");
    }

    private enum Edit { Original, Revised, Refused, Limited, Canceled }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Request(EntryRunner runner, EntryRunner? locate, bool reference, Edit edit, int length,
        List<WeakReference> inputs, List<WeakReference> outputs)
    {
        bool emit = locate != null;
        string expression = edit switch { Edit.Revised => "40+3", Edit.Refused => "1 + ", _ => "42" };
        string source = (emit ? "namespace Sample; " : "") + "/*" + new string('x', length) +
            "\U0001F3B8*/ " + (emit ? "public " : "") + "int main(){return " + expression + ";}";
        inputs.Add(new WeakReference(source));
        using var stop = new CancellationTokenSource();
        var options = edit switch
        {
            Edit.Limited => new IterationOptions(1),
            Edit.Canceled => new IterationOptions(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit) stop.Cancel();
            }),
            _ => null
        };
        object Call(EntryRunner entry) => reference
            ? entry.RunChecked([source], stop.Token, options)
            : entry.Run([source], stop.Token, options);
        object value;
        try { value = Call(runner); }
        catch (IterationLimitException e) when (edit == Edit.Limited && e.Limit == 1) { return ""; }
        catch (OperationCanceledException e) when (edit == Edit.Canceled && e.CancellationToken == stop.Token)
        { return ""; }
        Require(edit is not (Edit.Limited or Edit.Canceled), "ignored a host stop");

        bool refused = edit == Edit.Refused;
        int expected = refused ? source.LastIndexOf(';') : -1;
        if (locate != null)
        {
            byte[] bytes = (byte[])value;
            Require((int)Call(locate) == expected, "wrong diagnostic position");
            if (refused) Require(bytes.Length == 0, "published a failed compile");
            else
            {
                Require(bytes.AsSpan().StartsWith("\0asm"u8), "missing module header");
                outputs.Add(new WeakReference(bytes));
            }
            return Convert.ToHexString(bytes);
        }

        string tree = (string)value;
        using var json = JsonDocument.Parse(tree);
        var result = json.RootElement;
        if (refused)
            Require(result.GetProperty("error").GetString() == "atom" &&
                result.GetProperty("start").GetInt32() == expected, "wrong parse diagnostic");
        else
        {
            var nodes = result.GetProperty("nodes");
            Require(nodes[nodes.GetArrayLength() - 1][0].GetString() == "Unit", "missing parse root");
        }
        outputs.Add(new WeakReference(tree));
        return Convert.ToHexString(Encoding.UTF8.GetBytes(tree));
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception("Compiler requests: " + message);
    }
}
