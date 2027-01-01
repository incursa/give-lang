// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        internal int? ConsoleArity { get; init; }
        internal string? ConsoleProvider { get; init; }
        internal HashSet<Definition>? ConsoleHelpers { get; init; }
        internal bool IsConsoleHelper(Definition fn) => ConsoleHelpers?.Contains(fn) == true;
        internal bool IsConsoleProvider(Definition fn) =>
            ConsoleProvider != null && importedDeclarations?.GetValueOrDefault(fn) == ConsoleProvider;
    }

    // A console application links an ordered host contract into an ordinary
    // entry package. Neither binding nor plan loading performs any I/O.
    private static GiveUnit WithConsole(GiveUnit unit, TextSpan header, out int? arity, bool duplex = false)
    {
        var main = unit.Root.Functions.FirstOrDefault(f => f.Name.Text == "main");
        if (main == null || !unit.Public.Contains("main") || main.ReturnType?.Text != "int" ||
            main.Parameters.Length > 1 || main.ParameterTypes.Any(t =>
                t.Text is not ("int" or "long" or "bool" or "text") &&
                (!Integral.Extended(t.Text) || unit.Root.Types.Any(u => u.Name.Text == t.Text))))
            throw unit.Error(new("GV2022", "A console program needs public int main() or one integer, bit, char, bool or text parameter.",
                main?.Name.Span ?? header));
        arity = main.Parameters.Length;

        static SyntaxToken Token(string name) => new(TokenKind.Identifier, name, default, []);
        // The standard profile orders reads with prompts on stdout. Only
        // the explicit experiment supplies an independent input receiver.
        GiveHook Hook(ConsoleOperation operation) => new(
            new FunctionSyntax(Token(operation.Member),
                [.. operation.Inputs.Select((_, i) => Token(i == 0 ? "message" :
                    operation.Role == ConsoleRole.Measurement ? "index" : "style"))],
                [], [], default)
                { ParameterTypes = [.. operation.Inputs.Select(Token)], ReturnType = Token(operation.Result) },
            operation.Effect, duplex && operation.Role == ConsoleRole.Input ? "stdin" : operation.Resource, default);
        return unit with { Hooks = [.. ConsoleOperations.All.Select(Hook)] };
    }

    private static void CheckConsoleAccess(GiveUnit console, Analysis analysis, TextSpan header)
    {
        foreach (var fn in analysis.effectful)
            if ((fn.LexicalOwner ?? fn).Syntax.Name.Text != "main" &&
                !analysis.IsConsoleProvider(fn) && !analysis.IsConsoleHelper(fn) &&
                !console.Hooks.Any(h => ReferenceEquals(h.Signature, fn.Syntax)))
                throw console.Error(new("GV2023", "Only main can access the console. Return a value from the helper.", header));
    }

    private static GiveBinding BindConsole(GiveUnit unit, TextSpan header, GiveTextMode textMode, bool replay,
        ConstantBuild build)
    {
        try
        {
            var console = WithConsole(unit, header, out var arity);
            var analysis = new Analysis(true, [], unified: true, textMode, replay)
                { Build = build, ConsoleArity = arity };
            var definitions = analysis.BindUnit(console, [], [], out _, out _);
            var entry = unit.Name + ".main";
            CheckConsoleAccess(console, analysis, header);
            var app = replay || textMode == GiveTextMode.LegacyExpansion
                ? new EntryPackage([.. definitions.SelectMany(d => d.Plans.Value)], [entry])
                : GivePackage.Emit(definitions, [entry]);
            if (app.UsesRecovery && (replay || textMode == GiveTextMode.LegacyExpansion))
                return new([new("GV2078", "Retained recovery requires current lowering. Remove --legacy-text or --rebuild-original.", header)]);
            return analysis.SuccessfulBinding(() => new(null, []) { Entries = app },
                entryViews: app.Version == EntryPackage.ViewSchema,
                readsConsoleInput: ConsoleOperations.ReadsInput(unit.Name, app.Analyze(entry).Requirements.Select(r => r.Name)));
        }
        catch (InvalidDataException error) when (error.InnerException is GiveSourceError source)
        {
            return new([source.Issue]);
        }
        catch (InvalidDataException error)
        {
            return new([new("GV2023", error.Message, header)]);
        }
    }
}
