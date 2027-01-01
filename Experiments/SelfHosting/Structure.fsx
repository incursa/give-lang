// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The Give parser returns postorder nodes. Validate each reduction before
// comparing syntax. No C# parse information is used to construct the tree.
open System
open System.Collections
open System.Collections.Generic
open System.Reflection
open System.Text.Json
open Monad.Compiler

type Node = { Kind:string; First:int; Limit:int; Children:Node list }
let readTree tokenCount (output:string) =
    use doc = JsonDocument.Parse(output)
    if doc.RootElement.TryGetProperty("error") |> fst then failwith output
    let stack = Stack<Node>()
    for row in doc.RootElement.GetProperty("nodes").EnumerateArray() do
        let kind,first,limit,count = row[0].GetString(),row[1].GetInt32(),row[2].GetInt32(),row[3].GetInt32()
        if first < 0 || limit <= first || limit > tokenCount || count < 0 || count > stack.Count then
            failwithf "Invalid reduction %s" (row.GetRawText())
        let children = [for _ in 1..count -> stack.Pop()] |> List.rev
        let mutable boundary = first
        for child in children do
            if child.First < boundary || child.Limit > limit then failwithf "Overlap in %s" kind
            boundary <- child.Limit
        stack.Push({ Kind=kind; First=first; Limit=limit; Children=children })
    if stack.Count <> 1 || stack.Peek().Kind <> "Unit" || stack.Peek().First <> 0 || stack.Peek().Limit <> tokenCount then
        failwith "Expected a single complete compilation unit"
    stack.Pop()

let rec descendants node = seq {
    for c in node.Children do yield! descendants c
    yield node
}

let rec syntax (item:obj) = seq {
    match item with
    | :? SyntaxNode as n ->
        for f in n.GetType().GetFields(BindingFlags.Public ||| BindingFlags.NonPublic ||| BindingFlags.Instance) do
            yield! syntax (f.GetValue(n))
        yield n
    | :? string -> ()
    | :? IEnumerable as a -> for element in a do yield! syntax element
    | _ -> ()
}

let shape (node:SyntaxNode) =
    match node with
    | :? ConditionSyntax as c when not (isNull c.Less) -> "Binary"
    | :? BinaryExpressionSyntax as b when isNull b.UpdateSuffix -> "Binary"
    | :? UnaryExpressionSyntax as u -> if u.Operator.Kind = TokenKind.Identifier then "Cast" else "Unary"
    | :? ParenthesizedExpressionSyntax -> "Group"
    | :? IntegerSyntax -> "Integer"
    | :? TextLiteralSyntax -> "Text"
    | :? InvocationSyntax as call -> if call.IsMember then "MemberCall" else "Call"
    | :? FieldExpressionSyntax -> "Field"
    | :? ReferenceSyntax as r when not (isNull r.Port) -> "Field"
    | :? TemplateSyntax -> "Template"
    | :? InterpolationSyntax -> "Hole"
    | :? ConditionalExpressionSyntax -> "Choice"
    | :? UnionCaseSyntax -> "Variant"
    | :? SwitchArmSyntax -> "Case"
    | :? SwitchExpressionSyntax -> "Switch"
    | :? IndexExpressionSyntax -> "Index"
    | :? LambdaSyntax -> "Lambda"
    | :? LetSyntax -> "Let"
    | _ -> ""

let compare (tree:SyntaxTree) (reference:CompilationUnitSyntax) root =
    // Compare multiplicity as well as range. A duplicate node at the same
    // source position must not disappear when constructing the difference.
    let counts nodes = nodes |> Seq.countBy id |> Set.ofSeq
    let expected = syntax reference |> Seq.choose (fun n ->
        let kind = shape n
        if kind = "" then None
        else
            match n with
            | :? IndexExpressionSyntax as i -> Some(kind,i.Span.Start,i.Close.Span.End)
            | _ -> Some(kind,n.Span.Start,n.Span.End)) |> counts
    let actual = descendants root |> Seq.map (fun n ->
        n.Kind, tree.Tokens[n.First].Span.Start, tree.Tokens[n.Limit-1].Span.End)
    let names = set ["Binary";"Unary";"Cast";"Group";"Integer";"Text";"MemberCall";"Call";"Field";"Template";"Hole";"Choice";"Index";"Lambda";"Let";"Variant";"Case";"Switch"]
    let extras = actual |> Seq.filter (fun (kind,_,_) -> Set.contains kind names) |> counts
    (expected |> Seq.sumBy snd), Set.union (expected - extras) (extras - expected)
