// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using System.Text;

static ScalarPlan Compile(string source)
{
    var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Test.gv")));
    if (result.Scalar == null || !result.Diagnostics.IsEmpty)
        throw new Exception(source + "\n" + string.Join(" ", result.Diagnostics));
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
}

static void Expect(ScalarPlan plan, int input, object expected, string scenario)
{
    foreach (bool guided in new[] { false, true })
    {
        object value;
        try { value = guided ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input); }
        catch (Exception ex) when (ex.GetType().Equals(expected)) { continue; }
        if (!value.Equals(expected)) throw new Exception($"{scenario} at {input}: expected {expected}, saw {value}");
    }
}

static void BooleanPositions()
{
    // Compare both operand positions, including comparisons of comparisons.
    // The right-hand local is independent of the left, so the four inputs
    // cover the entire truth table for any pair of nonconstant producers.
    const string program = """
        int main(int bits) {
            var left = (bits & 1) != 0;
            var right = (bits & 2) != 0;
            return EXPRESSION;
        }
        const bool Enabled = true;
        bool Echo(bool b) { return b; }
        record Flag { bool value; operation bool Read() { return self.value; } }
        bool Except(bool x, bool y) { return x && !y; }
        static class Flags {
            bool EchoFlag(bool b) { return b; }
            bool ExceptStatic(bool x, bool y) { return Except(x, y); }
        }
        record Decision {
            bool allowed;
            bool blocked;
            operation bool Accept() { return self.allowed && !self.blocked; }
            operation bool Can(bool x, bool y) { return self.allowed && Except(x, y); }
        }
        """;
    (string Code, Func<bool, bool> Eval)[] forms = [
        ("true", _ => true), ("false", _ => false), ("Enabled", _ => true),
        ("{input}", x => x), ("Flag({input}).value", x => x), ("Flag({input}).Read()", x => x),
        ("Echo({input})", x => x), ("Flags.EchoFlag({input})", x => x),
        ("(!{input})", x => !x), ("({input} == false)", x => !x),
        ("(if ({input}) { true } else { false })", x => x),
        ("((if ({input}) { 2 } else { 0 }) + 1 > 2)", x => x),
        ("((!Echo({input}) || false) == (4 < 3))", x => x)
    ];
    // Asymmetric arguments catch a binder accidentally reversing the two
    // positions. Extra groups around either argument must be transparent.
    (Func<string, string, string> Apply, Func<bool, bool, bool> Expected)[] positions = [
        ((x, y) => $"{x} == {y}", (x, y) => x == y),
        ((x, y) => $"{x} != {y}", (x, y) => x != y),
        ((x, y) => $"{x} && {y}", (x, y) => x && y),
        ((x, y) => $"{x} || {y}", (x, y) => x || y),
        ((x, y) => $"Except(({x}), (({y})))", (x, y) => x && !y),
        ((x, y) => $"Flags.ExceptStatic(({x}), {y})", (x, y) => x && !y),
        ((x, y) => $"Decision(true, false).Can({x}, ({y}))", (x, y) => x && !y),
        ((x, y) => $"Decision({x}, {y}).Accept()", (x, y) => x && !y)
    ];
    int count = 0;
    foreach (var a in forms)
    foreach (var b in forms)
    foreach (var position in positions)
    {
        string term = position.Apply(a.Code.Replace("{input}", "left"), b.Code.Replace("{input}", "right"));
        string source = program.Replace("EXPRESSION", $"if ({term}) {{ 1 }} else {{ 0 }}");
        var plan = Compile(source);
        for (int bits = 0; bits < 4; bits++)
        {
            bool x = a.Eval((bits & 1) != 0), y = b.Eval((bits & 2) != 0);
            bool answer = position.Expected(x, y);
            Expect(plan, bits, answer ? 1 : 0, term);
            count++;
        }
    }
    Console.WriteLine($"PASS {forms.Length} × {forms.Length} ordered Boolean pairs across {positions.Length} contexts, {count} cases per mode");
}

static void Capture()
{
    string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Capture.gv"));
    var package = EntryPackage.Read(new GivePackage([new SourceText(source, "Capture.gv")]).Model.Write());
    var linked = package.Link(
        ["Prices.Shared", "Prices.Fresh", "Prices.Discount", "Prices.Gated", "Prices.Agree", "Prices.TwoItems"],
        [new HostBinding(new("host.Prices.Fee", [], "int", Effect.Read))]);
    foreach (bool guided in new[] { false, true })
    {
        int reads = 0;
        bool fail = true;
        object Fee(HostBinding binding, object[] args)
        {
            if (binding.Contract.Name != "host.Prices.Fee" || args.Length != 0) throw new Exception("Bad import");
            reads++;
            return fail ? throw new IOException("fee unavailable") : reads;
        }
        var shared = new EntryRunner(linked["Prices.Shared"], Fee);
        var fresh = new EntryRunner(linked["Prices.Fresh"], Fee);
        void Check(EntryRunner entry, object[] inputs, int expected, int calls)
        {
            object result = guided ? entry.Run(inputs) : entry.RunChecked(inputs);
            if (!result.Equals(expected) || reads != calls)
                throw new Exception($"Expected {expected} and {calls} reads, got {result} and {reads}");
        }
        var discount = new EntryRunner(linked["Prices.Discount"], Fee);
        var gated = new EntryRunner(linked["Prices.Gated"], Fee);
        var agree = new EntryRunner(linked["Prices.Agree"], Fee);
        var twoItems = new EntryRunner(linked["Prices.TwoItems"], Fee);
        Check(twoItems, [0], 0, 0);
        Check(gated, [0], 0, 0); // A named helper can short-circuit a parameter.
        try { Check(agree, [0], 0, 1); throw new Exception("Equality skipped its right operand"); }
        catch (IOException e) when (e.Message == "fee unavailable" && reads == 1) { }
        reads = 0;
        Check(shared, [0], 0, 0);
        Check(discount, [0], 0, 0); // Both calls run, neither needs the fee.
        try { Check(shared, [2], 0, 1); throw new Exception("Missed read failure"); }
        catch (IOException e) when (e.Message == "fee unavailable" && reads == 1) { }
        fail = false;
        reads = 0;
        Check(shared, [1], 11, 1);
        Check(shared, [2], 34, 2); // Both uses see the fee of 2.
        Check(shared, [2], 36, 3); // New request, new fee.
        Check(fresh, [], 39, 5);  // 10 + 20 + two distinct fees (4 and 5).
        Check(gated, [1], 1, 6);
        Check(agree, [0], 0, 7);
        Check(agree, [1], 1, 8);
        reads = 0;
        Check(twoItems, [10], 46, 2); // Two fee expressions, each shared across two uses.
    }
    Console.WriteLine("PASS captured producer, unused and failing reads, shared and distinct calls, fresh invocation");
}

static void Decisions()
{
    var arithmetic = Compile("""
        bool main(int n){
            return ((2 + Triple(n - 1)) * (4 - (n + 1)) < 5) == (n > 0 && n <= 3);
        }
        int Triple(int x){return 3*x;}
        """);
    for (int n = -20; n <= 20; n++)
        Expect(arithmetic, n, ((3*n - 1)*(3 - n) < 5) == (n > 0 && n <= 3), "arithmetic and equality");
    Expect(arithmetic, int.MaxValue, typeof(OverflowException), "intermediate product");

    foreach (var (op, left, answer) in new[] {
        ("&&", "false", (object)false), ("||", "true", true),
        ("==", "false", typeof(DivideByZeroException)), ("!=", "true", typeof(DivideByZeroException)) })
    {
        var plan = Compile($"bool main(int n){{return {left} {op} (1 / n == 1);}}");
        Expect(plan, 0, answer, op);
    }
    foreach (string expression in new[] { "1 == true", "false == 1", "false && Missing()", "true || 2", "1 < n < 3" })
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseText($"bool main(int n){{return {expression};}}"));
        if (result.Diagnostics.IsEmpty || result.Scalar != null)
            throw new Exception($"Expected rejection of {expression}");
    }

    var bits = Compile("int main(int n){return ((1 << n) ^ 3) & 255;}");
    for (int n = 0; n < 32; n++) Expect(bits, n, ((1 << n) ^ 3) & 255, "bit operations");
    foreach (int n in new[] { -1, 32 }) Expect(bits, n, typeof(ArgumentOutOfRangeException), "shift count");
    Console.WriteLine("PASS nested arithmetic, checked overflow, demand, type errors and fixed-width bits");
}

static void FoldBoundary()
{
    string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FoldCapture.gv"));
    var eager = Compile(source);
    string guardedSource = source.Replace("60 / n", "if (n == 0) { 0 } else { 60 / n }");
    if (source == guardedSource) throw new Exception("Lost the coefficient control");
    var guarded = Compile(guardedSource);
    for (int n = 1; n <= 64; n++)
    {
        int expected = (60 / n) * (n * (n + 1) / 2);
        Expect(eager, n, expected, "state with read-only coefficient");
        Expect(guarded, n, expected, "guarded coefficient");
    }
    // A mandatory seed is stricter than an unused capture. This is a
    // counterexample to encoding every capture as another fold state field.
    Expect(eager, 0, typeof(DivideByZeroException), "whole seed");
    Expect(guarded, 0, 0, "guarded seed");
    Console.WriteLine("PASS 64 nonempty folds and zero-step distinction between eager and guarded seeds");
}

BooleanPositions();
Decisions();
Capture();
FoldBoundary();
HostSourceChecks.Run();
HostPathChecks.Run();
ReadHelperChecks.Run();
ReadModuleChecks.Run();
ReadStorageChecks.Run();
ReadResultChecks.Run();
ConsoleLibraryChecks.Run();
ImportedBuildChecks.Run();
Substitution.Run();
NumericSigns.Run();
RangeChecks.Run();
IndexChecks.Run();
TextRangeChecks.Run();
BuildConstantChecks.Run();
BatchChecks.Run();
IterationModel.Run();
LoopChecks.Run();
CountedStartChecks.Run();
ClosedUnionChecks.Run();
CharacterLoopChecks.Run();
CharacterPortChecks.Run();
NestedPackageLoops.Run();
ArrayEachChecks.Run();
ArrayLengthChecks.Run();
ArrayLengthModelChecks.Run();
ArrayLinkIsolationChecks.Run();
RecoveryChecks.Run();
RecordRecoveryChecks.Run();
RecordDemandChecks.Run();
RecordImportChecks.Run();
RowCompositionChecks.Run();
SerialRecoveryChecks.Run();
FoldEntryChecks.Run();
FoldModelChecks.Run();
FoldRunnerChecks.Run();
FoldSpecializationChecks.Run();
FoldReuseChecks.Run();
FoldCarrierChecks.Run();
IterationReuseChecks.Test();
IterationCaptureReuseChecks.Test();
Console.WriteLine($"PASS {ActivationChecks.Run()} retained activation checks");
LexerLiteralChecks.Run();
PlainLiteralChecks.Run();
PrimitiveLiteralSpans.Run();
FragmentBoundaryChecks.Run();
UnterminatedTextChecks.Run();
UnfinishedRawChecks.Run();
UnfinishedRawHoleChecks.Run();
UnfinishedSingleRawChecks.Run();
GenericGuardSubstitutionChecks.Run();
GenericPrivacyChecks.Run();
GenericInferenceChecks.Run();
ImportedInferenceChecks.Run();
OrdinaryProjectionInferenceChecks.Run();
LoopSubstitutionChecks.Run();
OperandInferenceChecks.Run();
PeerValueInferenceChecks.Run();
InterpolationRecoveryChecks.Run();
GenericEachSubstitutionChecks.Run();
ForeachProjectionChecks.Run();
RecordTransformChecks.Run();
RecordTransformThresholdChecks.Run();
TemplateDiagnosticChecks.Run();
TemplateLinkSubstitutionChecks.Run();
TemplatePairLinkChecks.Run();
TemplateDependencyChecks.Run();
TemplateHelperPartnerChecks.Run();
ArraySubstitutionChecks.Run();
BlockChecks.Run();
LoopPartitionChecks.Run();
SuspendedProjectionChecks.Run();
FunctionPartitionChecks.Run();
CompletionPartitionChecks.Run();
TypedLocalChecks.Run();
StatementUpdateChecks.Run();
ReturnArmChecks.Run();
GenericGuardChecks.Run();
GenericStatementChecks.Run();
LocalReplayChecks.Run();
RecordReturnChecks.Run();
CaptureSubstitution.Run();
CaptureChecks.Run();
SelectionChecks.Run();
WideChecks.Run();
AccessChecks.Run();
PrivateShapeChecks.Run();
OperationResolutionChecks.Run();
LambdaChecks.Run();
OperatorChecks.Run();
ArithmeticChecks.Run();
StringTemplates.Run();
CompilerOrder.Run();
PrimitiveChecks.Run();
ValueOwnershipChecks.Run();
