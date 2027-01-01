// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// A few examples are generic libraries or callers requiring a library or
// peer's headers. Use the compiler's own template environment for that pass.
open System
open System.IO
open System.Reflection
open System.Collections.Immutable
open Monad.Compiler

let flags = BindingFlags.Static ||| BindingFlags.NonPublic
let asm = typeof<Lexer>.Assembly
let unitType = asm.GetType("Monad.Compiler.GiveUnit",true)
let templates = asm.GetType("Monad.Compiler.GiveTemplates",true)
let none = templates.GetField("None",flags).GetValue(null)
let core = unitType.GetMethod("ParseCore",flags)
let header = unitType.GetMethod("Header",flags)
let includeUnits = templates.GetMethod("Include",BindingFlags.Instance ||| BindingFlags.NonPublic)
let makeUnit source tokens environment library peers =
    core.Invoke(null,[|box source; box tokens; environment; box library; peers|])
let addLibrary environment library =
    let create = typeof<ImmutableArray>.GetMethods() |> Array.find (fun m ->
        m.Name="Create" && m.IsGenericMethod && m.GetParameters().Length=1 &&
        m.GetParameters().[0].ParameterType.IsGenericParameter)
    let units = create.MakeGenericMethod([|unitType|]).Invoke(null,[|library|])
    includeUnits.Invoke(environment,[|units|])

let providers (name:string) =
    let collection = "examples/collections/"
    if name = collection + "growth/ParcelDesk.gv" then
        [collection + "Sequences.gv"; collection + "Stack.gv"]
    elif List.contains name ["Lexer.gv"; "Parser.gv"; "Assemble.gv"; "StackChecks.gv"] then
        [collection + "Stack.gv"]
    elif name.EndsWith("/Stock.gv") && name.Contains("/bins/") || name.EndsWith("/dictionary/Alphabet.gv") || name.EndsWith("/frozen/Alphabet.gv") then
        [collection + (if name.Contains("/frozen/") then "FrozenDictionary.gv" else "Dictionary.gv")]
    elif name.Contains("/readings/") || name.EndsWith("/grow/Stock.gv") || name.EndsWith("/array/Alphabet.gv") then
        ["Experiments/ArrayExamples/Series.gv"]
    elif name.EndsWith("/Stock.gv") || name.EndsWith("/shared/Alphabet.gv") then [collection + "Page.gv"]
    elif name.EndsWith("/Picking.gv") then [collection + "sets/Set.gv"]
    elif name.EndsWith("Checks.gv") then [collection + "predicates/Predicates.gv"]
    else []

let resolve root =
    let libraries = System.Collections.Generic.Dictionary<string,obj>()
    let includePath environment (path:string) =
        if not (libraries.ContainsKey(path)) then
            let source = SourceText(File.ReadAllText(Path.Combine(root,path)),path)
            libraries.Add(path,makeUnit source null none true null)
        addLibrary environment libraries[path]
    fun name (source:SourceText) (tokens:LexResult) ->
        // Resolve new callers by their actual imports. Retain the fixture
        // paths above for examples with colliding collection namespaces.
        let struct (_,imports,_,_) =
            unbox<struct (string * ImmutableArray<string> * int * TextSpan)>
                (header.Invoke(null,[|box source; box tokens|]))
        let paths = [
            yield! providers name
            if imports.Contains("Indexes") then "examples/collections/IndexedDictionary.gv"
            if imports.Contains("Give.Buckets") then "examples/collections/Buckets.gv"
            if imports.Contains("Give.Queues") then "examples/collections/Queue.gv"
        ]
        let env = List.fold includePath none paths
        let peers =
            if name.EndsWith("/Station.gv") then
                box (Func<ImmutableHashSet<string>>(fun () -> ImmutableHashSet.Create<string>("LastOr")))
            else null
        let unit = makeUnit source tokens env paths.IsEmpty peers
        unitType.GetProperty("Root").GetValue(unit) :?> CompilationUnitSyntax
