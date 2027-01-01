// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

// Syntax only. A successful parse makes no claim about the element type,
// visibility, admissibility of an operation or the result of any index.
static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static SyntaxTree Parse(string code, bool valid = true)
{
    var tree = SyntaxTree.ParseGiveText(new SourceText(code));
    Check(tree.ToFullString() == code, "The original token tape must round-trip.");
    Check(tree.Diagnostics.IsEmpty == valid, $"{code}: {string.Join(", ", tree.Diagnostics)}");
    Check(!valid || tree.MissingTokens.IsEmpty, "Inserted token in a valid source.");
    return tree;
}

const string library = """
    namespace Samples;
    private record Series<T> { T /* 🪴 */ [ ] values; }
    private Series<T> Start<T>() { return Series<T>(T [/**/] ()); }
    private Series<T> Push<T>(Series<T> xs,T value) { return Series<T>(Append(xs.values,value)); }
    private T Read<T>(Series<T> xs,int n,T fallback) {
        return if(n<0){fallback}else{if(n<Count(xs.values)){xs.values[n]}else{fallback}};
    }
    private Series<T> Change<T>(Series<T> xs,int n,T value) {
        return Series<T>(ReplaceAt(xs.values,n,value));
    }
    private const Series<int> Saved=Push<int>(Start<int>(),7);
    public int Main(int i){return Read<int>(Push<int>(Saved,8),i,-1);}
    """;
var source = Parse(library);
var field = source.Root.Types.Single().Fields.Single();
Check(field.Type is { Text: "T[]", Kind: TokenKind.Identifier } &&
    library[field.Type.Span.Start..field.Type.Span.End] == "T /* 🪴 */ [ ]", "Field type text or span.");
var empty = source.Root.DescendantNodes().OfType<InvocationSyntax>().Single(i => i.Name.Text == "T[]");
Check(empty is { IsCall: false, IsMember: false, TypeArgument: null, Arguments.IsEmpty: true } &&
    library[empty.Name.Span.Start..empty.Name.Span.End] == "T [/**/]" &&
    library[empty.Span.Start..empty.Span.End] == "T [/**/] ()", "Constructor shape or span.");
Check(source.Tokens.Where(t => t.Span.Start >= empty.Name.Span.Start && t.Span.End <= empty.Name.Span.End)
    .Select(t => t.Kind).SequenceEqual([TokenKind.Identifier, TokenKind.OpenBracket, TokenKind.CloseBracket]),
    "The constructor name must preserve its three source tokens.");
Check(source.Root.DescendantNodes().OfType<IndexExpressionSyntax>().Single() is
    { Receiver: ReferenceExpressionSyntax { Reference.Port.Text: "values" }, Start.Distance: ReferenceExpressionSyntax },
    "The field selection must precede the index.");

var forms = Parse("""
    record Rate { int units; }
    const Rate[] Saved = Empty<Rate>();
    X[] Empty<X>() { return X[](); }
    Rate[] Add(Rate[] prior, Rate item) { var later = Append(prior,item); return later; }
    int Read(int n) {
        var get = (Rate[] rows, int i) => rows[i].units;
        var blank = Rate[]();
        return get((Add(blank,Rate(0))),n);
    }
    """).Root;
Check(forms.Functions[0] is { ConstantKeyword: not null, ReturnType.Text: "Rate[]",
    ReturnExpression: InvocationSyntax { Name.Text: "Empty", TypeArgument.Text: "Rate" } } &&
    forms.Functions[1] is { ReturnType.Text: "X[]", TypeParameter.Text: "X" } &&
    forms.Functions[2] is { ReturnType.Text: "Rate[]", ParameterTypes: [{ Text: "Rate[]" }, { Text: "Rate" }] },
    "Named element, constant, forward call or helper signature.");
Check(forms.DescendantNodes().OfType<LambdaSyntax>().Single().ParameterTypes[0].Text == "Rate[]",
    "An existing typed lambda slot lost its suffix.");

// Contextual type-declaration words may also be ordinary record names.
foreach (var name in new[] { "type", "shape", "record", "interface" })
{
    var root = Parse($"record {name} {{int x;}} {name}[] Empty<T>(){{return {name}[]();}}").Root;
    Check(root.Functions.Single().ReturnType?.Text == name + "[]", $"Lost contextual name {name}.");
}
var partial = Parse("int[] Init", false);
Check(partial.Root.Functions is [{ Name.Text: "Init", ReturnType.Text: "int[]" }], "Lost incomplete header.");

var indexed = Parse("int main(){return (int[]())[^1];}").Root.Functions.Single();
Check(indexed.ReturnExpression is IndexExpressionSyntax
    { Receiver: ParenthesizedExpressionSyntax { Expression: InvocationSyntax { Name.Text: "int[]" } },
      Start.FromEnd: not null, Range: null }, "Grouped empty construction followed by a from-end index.");
foreach (var expr in new[] { "x[0]", "x[^1]", "x[..]", "x[1..^1]", "(x)[0]", "x[0][1]" })
{
    var node = Parse($"int F(int x){{return {expr};}}").Root.Functions.Single().ReturnExpression;
    Check(node is IndexExpressionSyntax index && (index.Range != null) == expr.Contains("..") &&
        index.Span.Length == expr.Length, $"Changed access {expr}.");
}
foreach (var name in new[] { "Count", "Append", "ReplaceAt" })
{
    var node = Parse($"int F(int x){{return {name}(x);}}").Root.Functions.Single().ReturnExpression;
    Check(node is InvocationSyntax call && call.Name.Text == name && call.TypeArgument == null, $"Reserved {name}.");
}

foreach (var code in new[] { "int[] F(){return 0;}", "int F(int[] x){return 0;}", "int F(){return int[]();}" })
{
    Parse(code);
    Check(!SyntaxTree.ParseText(code).Diagnostics.IsEmpty, "Array syntax leaked into the older grammar.");
}
const string closed = "record Box<T>{T x;} Box<int> /* rows */ [] F(){return Box<int>[ ]();}";
var boxes = Parse(closed).Root.Functions.Single();
Check(boxes.ReturnType is { Text: "Box<int>[]" } type &&
    closed[type.Span.Start..type.Span.End] == "Box<int> /* rows */ []" &&
    boxes.ReturnExpression is InvocationSyntax { Name.Text: "Box<int>[]", TypeArgument: null, Arguments.IsEmpty: true } init &&
    closed[init.Name.Span.Start..init.Name.Span.End] == "Box<int>[ ]", "Closed element type or constructor span.");
Check(!SyntaxTree.ParseText(closed).Diagnostics.IsEmpty, "Closed arrays leaked into the older grammar.");
foreach (var code in new[] {
    "int[][] F(){return 0;}", "int F(int[][] x){return 0;}", "int F(){return int[][]();}",
    "int F(){return int[](1);}", "int F(){return (int[])();}", "int F(){return x[^];}",
    "T Id<T>(T x){return x;} int F(){return Id<int[]>(0);}",
    "record Box<T>{T x;} int F(Box<int[]> x){return 0;}",
    "record Box<T>{T x;} Box<int>[][] F(){return 0;}",
    "record Box<T>{T x;} int F(){return Box<int>[](1);}" })
    Parse(code, false);
var damaged = Parse("int F(){return x[];}", false);
Check(damaged.Diagnostics[0].Code == "GV2030", "An empty index still requires an operand.");
var repaired = damaged.WithChanges([new(new(damaged.SourceText.Text.IndexOf(']') + 1, 0), "()")]);
Check(repaired.Diagnostics.IsEmpty && repaired.Root.Functions.Single().ReturnExpression is InvocationSyntax { Name.Text: "x[]" },
    "Repairing an empty index must reparse it as an empty construction.");
Console.WriteLine("PASS Give array syntax, generics, original spans, postfix access, profile isolation and edits");
