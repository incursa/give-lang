// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#load "Context.fsx"
#load "Structure.fsx"
#load "ParserCases.fsx"
#load "Runtime.fsx"
#load "Cases.fsx"
open System
open System.IO
open System.Reflection
open System.Collections
open System.Collections.Immutable
open System.Text.Json
open Monad.Compiler

let hidden = BindingFlags.NonPublic ||| BindingFlags.Static
let lex = typeof<Lexer>.GetMethod("LexGive", hidden)
let parse = typeof<SyntaxTree>.GetMethod("ParseGiveText",hidden,null,[|typeof<SourceText>;typeof<LexResult>|],null)
let fragment = typeof<SyntaxToken>.GetProperty("Fragment", BindingFlags.NonPublic ||| BindingFlags.Instance)
let span (a:JsonElement) = TextSpan(a[1].GetInt32(),a[2].GetInt32())
let materialize (json:string) =
    use doc = JsonDocument.Parse(json)
    let rows (a:JsonElement) f = a.EnumerateArray() |> Seq.map f |> ImmutableArray.CreateRange
    let trivia (a:JsonElement) = SyntaxTrivia(Enum.Parse<TriviaKind>(a[0].GetString()),a[3].GetString(),span a)
    let token (a:JsonElement) =
        let t = SyntaxToken(Enum.Parse<TokenKind>(a[0].GetString()),a[3].GetString(),span a,rows a[4] trivia,false)
        let f = a[5]
        if f.ValueKind <> JsonValueKind.Null then
            fragment.SetValue(t,Activator.CreateInstance(fragment.PropertyType,[|box(f[0].GetString());box(f[1].GetBoolean());box(f[2].GetInt32());box(f[3].GetBoolean())|]))
        t
    let issue (a:JsonElement) = Diagnostic(a[0].GetString(),a[3].GetString(),span a)
    LexResult(rows (doc.RootElement.GetProperty("tokens")) token,rows (doc.RootElement.GetProperty("diagnostics")) issue)

// C# record equality on immutable arrays compares storage identity.
// Walk the actual fields of each concrete syntax node, including private flags.
let fields = Generic.Dictionary<Type,FieldInfo[]>()
let rec same path (a:obj) (b:obj) =
    if not (Object.Equals(a,b)) then
        let mismatch () = failwithf "%s: expected %s, got %s" path (string a) (string b)
        if isNull a || isNull b || a.GetType() <> b.GetType() then mismatch()
        let t = a.GetType()
        if t = typeof<string> || t.IsValueType && not (a :? IEnumerable) then mismatch()
        elif a :? IEnumerable then
            let snapshot (o:obj) = (o :?> IEnumerable) |> Seq.cast<obj> |> Seq.toArray
            let x,y = snapshot a,snapshot b
            if x.Length <> y.Length then failwithf "%s count %d vs %d" path x.Length y.Length
            for i = 0 to x.Length-1 do same (path+"["+string i+"]") x[i] y[i]
        elif t.Assembly = typeof<Lexer>.Assembly then
            if not (fields.ContainsKey t) then
                fields[t] <- [|let mutable current = t
                               while current <> typeof<obj> do
                                   yield! current.GetFields(BindingFlags.Instance ||| BindingFlags.Public ||| BindingFlags.NonPublic ||| BindingFlags.DeclaredOnly)
                                   current <- current.BaseType|]
            for f in fields[t] do same (path+"."+f.Name) (f.GetValue(a)) (f.GetValue(b))
        else mismatch()

let mutable total,failed,tokens,trivia,errors,fragments,examples,parsed,missing,diagnostics = 0,0,0,0,0,0,0,0,0,0
let kinds = Generic.HashSet<TokenKind>()
let codes = Generic.HashSet<string>()
if fsi.CommandLineArgs.Length = 5 then
    let requested = Int64.Parse(fsi.CommandLineArgs[4])
    let actual = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes
    if actual <> requested then failwithf "Requested a %d byte managed heap limit, saw %d" requested actual
    printfn "Managed heap limit verified at %d bytes" actual
Runtime.check ()
let resolve = Context.resolve fsi.CommandLineArgs[1]
let mutable trees, clean, checkedNodes, divergent,negative = 0,0,0,0,0
let corpus = seq {
    yield! Cases.inputs fsi.CommandLineArgs[1]
    for i,x in List.indexed ParserCases.valid do yield $"valid-{i}",x
    for i,x in List.indexed ParserCases.invalid do yield $"invalid-{i}",x
}
for name,text in corpus do
    total <- total + 1
    if name.StartsWith("examples/") then examples <- examples + 1
    try
        let tape = Runtime.lex text
        let actual = materialize tape
        let expected = lex.Invoke(null,[|box text|]) :?> LexResult
        same "lexer" expected actual
        let source = SourceText(text,name)
        let baseline = SyntaxTree.ParseGiveText(source)
        let candidate = parse.Invoke(null,[|source;actual|]) :?> SyntaxTree
        if candidate.ToFullString() <> text then failwith "source round trip failed"
        same "root" baseline.Root candidate.Root
        same "insertions" baseline.MissingTokens candidate.MissingTokens
        same "diagnostics" baseline.Diagnostics candidate.Diagnostics
        same "imports" baseline.ImportsConsole candidate.ImportsConsole
        for token in actual.Tokens do
            kinds.Add(token.Kind) |> ignore
            if not (isNull(fragment.GetValue(token))) then fragments <- fragments + 1
            trivia <- trivia + token.LeadingTrivia.Length
        for d in actual.Diagnostics do codes.Add(d.Code) |> ignore
        tokens <- tokens + actual.Tokens.Length
        errors <- errors + actual.Diagnostics.Length
        missing <- missing + candidate.MissingTokens.Length
        diagnostics <- diagnostics + candidate.Diagnostics.Length
        parsed <- parsed + 1
        if name.EndsWith(".gv") || name.StartsWith("valid-") then
            let root = Structure.readTree actual.Tokens.Length (Runtime.parse text)
            trees <- trees + 1
            let reference =
                if baseline.Diagnostics.IsEmpty then
                    clean <- clean + 1
                    baseline.Root
                else
                    if not (name.StartsWith("examples/") || List.contains name ["Lexer.gv"; "Parser.gv"; "Assemble.gv"; "StackChecks.gv"]) then failwithf "Unexpected C# diagnostic %A" baseline.Diagnostics[0]
                    let original = resolve name source expected
                    same "contextual root" original (resolve name source actual)
                    divergent <- divergent + 1
                    original
            let n,diff = Structure.compare baseline reference root
            if not diff.IsEmpty then failwithf "shape difference %A" (Seq.truncate 4 diff |> Seq.toList)
            checkedNodes <- checkedNodes + n
        if name.StartsWith("invalid-") then
            let result = Runtime.parse text
            if baseline.Diagnostics.IsEmpty || not (result.Contains("\"error\"")) then failwithf "Expected rejection, got %s" result
            negative <- negative + 1
    with ex ->
        failed <- failed + 1
        if failed < 10 then printfn "FAIL %s %s" name (ex.GetBaseException().Message)
printfn "%d inputs including %d examples, %d matched, %d failures" total examples parsed failed
printfn "%d tokens (%d kinds), %d trivia, %d decoded fragments" tokens kinds.Count trivia fragments
printfn "%d lexical diagnostics (%d codes), %d combined diagnostics, %d missing tokens" errors codes.Count diagnostics missing
printfn "Give parser: %d complete trees, %d C# clean, %d matching selected nodes, %d files rechecked with generic context, %d malformed cases rejected by both" trees clean checkedNodes divergent negative
if failed <> 0 || examples = 0 || kinds.Count <> Enum.GetValues<TokenKind>().Length || codes.Count <> 8 then exit 1
