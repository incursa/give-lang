// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class Program
{
    private const string Usage = """
        dotnet run -- <command> [arguments]
          profile auto|integer|text|data TEXT.gv
          tokens TEXT.gv
          syntax TEXT.gv
          query TEXT.gv LINE COLUMN [EDITS.json]
          effects SOURCE
          check SOURCE
          stress-edits SEED COUNT
          generate-text SEED COUNT
          generate SEED COUNT OUTPUT_DIRECTORY
          compile SOURCE
          verify GRAPH [SOURCE]
          run SOURCE [FAULT_ID ...]
          pause SOURCE HOLD_READ_ID [FAULT_ID ...]
          explain SOURCE [FAULT_ID ...]
          schedule SOURCE ORDER_FILE [FAULT_ID ...]
          explore SOURCE TOTAL_RUN_LIMIT MAX_FAULTS [WITNESS_FILE]
          counterexample SOURCE TARGET PREDECESSOR WITNESS_FILE [FAULT_ID ...]
          replay WITNESS_FILE
          test
          test-boundaries [--stress]
        Source files are .gv or .msf text or v0 JSON. Fault IDs name modeled effects. Run from repository root for tests.
        """;

    public static int Main(string[] args)
    {
        try { return Dispatch(args); }
        catch (Exception error) when (args is not ["test"] && error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"error: {error.Message}");
            return 1;
        }
    }

    private static T Load<T>(string file) => Format.Parse<T>(File.ReadAllText(file));
    private static void Print<T>(T value) => Console.WriteLine(Format.Json(value));

    // Keep the same regressions in the fast focused command and the default suite.
    private static void TestBoundaries()
    {
        LexerBoundaryTests.Test();
        LexerAdversaryTests.Test();
        ParserBoundaryTests.Test();
        ParserAdversaryTests.Test();
        SemanticBoundaryTests.Test();
        SemanticAdversaryTests.Test();
        DirectReturnTests.Test();
        ArgumentExpressionTests.Test();
        ConditionalExpressionTests.Test();
        PredicateExpressionTests.Test();
        PlanBoundaryTests.Test();
        PlanAdversaryTests.Test();
    }

    private static int Dispatch(string[] args)
    {
        if (args is [] or ["--help"] or ["help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args is ["profile", var selection, var filename])
        {
            var sourceTree = SyntaxTree.ParseText(File.ReadAllText(filename), filename);
            var bound = SourceProfile.Analyze(sourceTree, selection);
            Print(new { selection, bound.Execution, bound.Diagnostics });
            return bound.Diagnostics.IsEmpty ? 0 : 1;
        }

        if (args is ["test-boundaries"] or ["test-boundaries", "--stress"])
        {
            if (args.Length == 2) Environment.SetEnvironmentVariable("MONADSHARP_STRESS", "1");
            TestBoundaries();
            return 0;
        }

        if (args is ["test"])
        {
            TestBoundaries();
            LexerTests.Test();
            ParserTests.Test();
            SourceTextTests.Test();
            BinderTests.Test();
            StressTests.Test();
            LexicalFactsTests.Test();
            NavigationTests.Test();
            SemanticModelTests.Test();
            TextChangeTests.Test();
            EditStressTests.Test();
            QueryTests.Test();
            CompilerChecks.Test();
            SerialExecutionTests.Test();
            EffectAnalysisTests.Test();
            TypedParserTests.Test();
            GiveTrailingCommaTests.Test();
            GiveListRecoveryTests.Test();
            GivePostfixRecoveryTests.Test();
            GiveDelimiterRecoveryTests.Test();
            GiveForeachRecoveryTests.Test();
            GiveBranchRecoveryTests.Test();
            GiveNamedRegionRecoveryTests.Test();
            GiveCallTailRecoveryTests.Test();
            TypedNavigationTests.Test();
            TypedBinderTests.Test();
            TypedStressTests.Test();
            ViewStressTests.Test();
            ChoiceGraphTests.Test();
            ChoiceExtractionTests.Test();
            ChoiceStressTests.Test();
            ArithmeticTests.Test();
            ResourceTests.Test();
            AdversarialExpressionTests.Test();
            ExtractionFuzzTests.Test();
            RecoveryTests.Test();
            EditorModelTests.Test();
            EditorStressTests.Test();
            OriginTests.Test();
            TextCompilerTests.Test();
            DataVerifierTests.Test();
            DataCompilerTests.Test();
            DataStressTests.Test();
            LibraryProjectTests.Test();
            LibraryCompilerTests.Test();
            LibraryVerifierTests.Test();
            OrderExampleTests.Test();
            GeneratedChecks.TextTest();
            GeneratedChecks.Test();
            Checks.Test();
            Corpus.Test();
            Adversarial.Test();
            Console.WriteLine("PASS integrated and adversarial suites");
            return 0;
        }

        if (args is ["tokens" or "syntax", var textFile])
            return Input.Inspect(textFile, args[0] == "tokens");
        if (args is ["effects", var effectFile])
        {
            Print(EffectAnalysis.Analyze(Input.ReadSource(effectFile)));
            return 0;
        }
        if (args is ["query", var pathToText, var lineText, var columnText, .. var edits]
            && edits.Length <= 1 && int.TryParse(lineText, out int line) && int.TryParse(columnText, out int column))
        {
            var result = EditorQuery.Read(pathToText, line, column, edits.ElementAtOrDefault(0));
            Print(result);
            return result.Diagnostics.IsEmpty ? 0 : 1;
        }
        if (args is ["generate-text" or "stress-edits", var seedArgument, var countArgument]
            && int.TryParse(seedArgument, out int batchSeed)
            && int.TryParse(countArgument, out int batchSize) && batchSize > 0)
        {
            if (args[0] == "generate-text") GeneratedChecks.TextSearch(batchSeed, batchSize);
            else
            {
                EditStressTests.Run(batchSeed, batchSize);
                Console.WriteLine($"PASS source edits seed={batchSeed} edits={batchSize}");
            }
            return 0;
        }
        if (args is ["generate", var seedText, var countText, var directory]
            && int.TryParse(seedText, out int seed) && int.TryParse(countText, out int count))
        {
            GeneratedChecks.Search(seed, count, directory);
            return 0;
        }

        if (args is ["verify", var file, .. var optional] && optional.Length <= 1)
        {
            var flow = Load<Flow>(file);
            if (optional.Length == 0) Verifier.Verify(flow);
            else Validation.CheckTranslation(Input.Read(optional[0]).Source, flow);
            Console.WriteLine(optional.Length == 0 ? "Valid structure" : "Valid structure and canonical lowering");
            return 0;
        }

        if (args is ["replay", var path])
        {
            var witness = Load<Witness>(path);
            var sourceGraph = Validation.Compile(witness.Source);
            var (run, matches) = Validation.Replay(witness);
            Print(new { reproduced = true, canonical = Validation.SameGraph(sourceGraph, witness.Graph),
                matchesSource = matches, expected = Reference.Evaluate(witness.Source, witness.Faults), actual = run.Observation });
            return 0; // Successful reproduction includes faithfully reproduced counterexamples.
        }

        if (args is not [var command, var input, .. var rest])
            throw new InvalidDataException(Usage);
        var program = Input.Read(input);
        var source = program.Source;
        var graph = program.Graph;
        switch (command)
        {
            case "check" when rest.Length == 0:
                Console.WriteLine($"Valid source and graph ({graph.Nodes.Length} nodes)");
                return 0;
            case "compile" when rest.Length == 0:
                Print(graph);
                return 0;
            case "schedule" when rest is [var orderFile, .. var injected]:
                Validation.CheckFaults(graph, injected);
                var ordered = Simulator.Execute(graph, injected, Load<string[]>(orderFile));
                Console.WriteLine(program.ExplainTrace(ordered));
                return Compare.Equal(Reference.Evaluate(source, injected), ordered.Observation) ? 0 : 2;
            case "pause" when rest is [var held, .. var faultsToInject]:
                Print(Simulator.Pause(graph, faultsToInject, [held]));
                return 0;
            case "run":
            case "explain":
                Validation.CheckFaults(graph, rest);
                var run = Simulator.Execute(graph, rest);
                var expected = Reference.Evaluate(source, rest);
                var matches = Compare.Equal(expected, run.Observation);
                if (command == "run") Print(new { matchesSource = matches, expected, run });
                else Console.WriteLine(program.ExplainTrace(run));
                return matches ? 0 : 2;
            case "explore" when rest.Length is 2 or 3 && int.TryParse(rest[0], out int limit)
                && limit > 0 && int.TryParse(rest[1], out int maxFaults) && maxFaults >= 0:
                return Explore(source, graph, limit, maxFaults, rest.ElementAtOrDefault(2));
            case "counterexample" when rest is [var target, var predecessor, var output, .. var faults]:
                Validation.CheckFaults(graph, faults);
                var broken = Validation.RemoveSuccess(graph, target, predecessor);
                Verifier.Verify(broken);
                var observed = Simulator.Execute(broken, faults);
                var oracle = Reference.Evaluate(source, faults);
                if (Compare.Equal(oracle, observed.Observation))
                    throw new InvalidDataException("No difference on this schedule. No witness written.");
                Save(output, new Witness(source, broken, faults, observed));
                Print(new { removedSuccess = new { target, predecessor }, expected = oracle, actual = observed.Observation });
                return 0;
            default:
                throw new InvalidDataException(Usage);
        }
    }

    private static void Save(string file, Witness witness)
    {
        var json = Format.Json(witness);
        Validation.Replay(Format.Parse<Witness>(json));
        File.WriteAllText(file, json + Environment.NewLine);
    }

    private static int Explore(Source source, Flow graph, int limit, int maxFaults, string? file)
    {
        int cases = 0, schedules = 0;
        bool complete = true;
        foreach (var faults in Validation.FaultSets(graph, maxFaults))
        {
            if (schedules == limit) { complete = false; break; }
            var oracle = Reference.Evaluate(source, faults);
            cases++;
            bool mismatch = false;
            complete = Simulator.Visit(graph, faults, limit - schedules, run =>
            {
                schedules++;
                if (Compare.Equal(oracle, run.Observation)) return true;
                var witness = new Witness(source, graph, faults, run);
                if (file != null) Save(file, witness);
                Print(new { cases, schedules, matchesSource = false, oracle, witness });
                mismatch = true;
                return false;
            });
            if (mismatch) return 2;
            if (!complete) break;
        }
        Print(new { limit, maxFaults, cases, schedules, complete, mismatches = 0 });
        return complete ? 0 : 3;
    }
}
