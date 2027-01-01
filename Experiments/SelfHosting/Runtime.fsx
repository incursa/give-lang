// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

open System
open System.IO
open System.Collections.Immutable
open Monad.Computation
open Monad.MapExecution

let runner path (name:string) =
    let package = EntryPackage.Read(ReadOnlySpan<byte>(File.ReadAllBytes(path)))
    let linked = package.Link(ImmutableArray.Create<string>(name), ImmutableArray<HostBinding>.Empty)
    EntryRunner(linked[name], Func<_,_,_>(fun _ _ -> failwith "Unexpected host call"))

let lexer = runner fsi.CommandLineArgs[2] "Frontend.Lex"
let parser = runner fsi.CommandLineArgs[2] "Frontend.main"
let lex (source:string) = lexer.Run([|box source|]) :?> string
let parse (source:string) = parser.Run([|box source|]) :?> string

// Both calls take the original source. No host code supplies a token stream,
// selects a second scan, or controls the order of the Give stages.
let check () =
    let probe = runner fsi.CommandLineArgs[3] "FrameChecks.Probe"
    let spans = runner fsi.CommandLineArgs[3] "TokenChecks.Spans"
    let replace = runner fsi.CommandLineArgs[3] "TokenChecks.Replace"
    let positions = runner fsi.CommandLineArgs[3] "FrameChecks.Position"
    for prepared in [false; true] do
        let invoke (entry:EntryRunner) arg =
            if prepared then entry.Run([|arg|]) else entry.RunChecked([|arg|])
        if not (invoke spans (box "// 🎸\r\nlet x ") :?> bool) then failwith "Token text or UTF-16 span"
        let rejection = invoke replace (box true) :?> string
        if rejection <> """{"error":"atom","token":8,"start":70003,"width":1}""" then
            failwithf "Replacement was lost: %s" rejection
        if invoke replace (box false) :?> string <> parse "int main(){return 1 + 2;}" then
            failwith "Replacement changed original token rows"
        let position (i:int) =
            (if prepared then positions.Run([|box i|]) else positions.RunChecked([|box i|])) :?> int
        for i,expected in List.indexed [10; 124; 14; 14; 14; -1] do
            if position i <> expected then failwithf "Scalar position %d" i
        for i in [-1; 6] do
            try
                position i |> ignore
                failwith "Invalid scalar offset"
            with :? ContractException -> ()
        let run (i:int) =
            let args = [|box i|]
            (if prepared then probe.Run(args) else probe.RunChecked(args)) :?> int
        for i,value in List.indexed [0; 100003; 5; 8; 2; 100003] do
            if run i <> value then failwithf "Stack snapshot %d (prepared=%b)" i prepared
        try
            run 6 |> ignore
            failwith "Peek read a popped element"
        with :? ArgumentOutOfRangeException -> ()
    for source in ["int main(){return 1;}"; "int main(){return ;"; "$\"{foo(3)}\""; "$\"\\q\""] do
        for engine, run in [lexer,lex; parser,parse] do
            if engine.RunChecked([|box source|]) :?> string <> run source then
                failwith "Checked and prepared Give executions disagree"
    try
        lexer.Run([|box "int main(){return 1;}"|], Threading.CancellationToken.None, IterationOptions(1L))
        |> ignore
        failwith "Expected visit refusal"
    with :? IterationLimitException -> ()
    printfn "Typed token replacement, Unicode positions, record stack snapshots, empty peek, checked/prepared samples and explicit quota passed"
