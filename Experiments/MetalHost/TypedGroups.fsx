// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#r "Monad.Computation.dll"
#r "Monad.Runtime.dll"
#r "Monad.MapExecution.dll"
#r "Monad.Compiler.dll"
#r "MetalHost.dll"

open System
open System.Collections.Immutable
open System.IO
open System.Threading
open Monad.Compiler
open Monad.Computation
open Monad.MapExecution
open Monad.MetalHost

// This is an external caller. In particular, the CLI entry point never
// runs to initialize the Metal bridge or to translate the input.
[<GiveRecord("Sales.Line")>]
type Line = { Store:int; Receipt:int; Quantity:int; Cents:int }
[<GiveRecord("Sales.Daily")>]
type Daily = { Lines:int; Units:int; Amount:int; Largest:int }

let load relative =
    let file = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, relative))
    SourceText(File.ReadAllText(file), file)
let bind (text:SourceText) =
    GivePackage.BindComponent<Line[],Daily[]>("Sales.Close", ImmutableArray.Create<SourceText>(text))

let mutable checks = 0
let check ok =
    if not ok then failwithf "failure at %i" checks
    checks <- checks+1
let reject task =
    try
        task()
        failwith "bad grouped input admitted"
    with :? InvalidDataException -> checks <- checks+1

let run proof data n = GroupedMetal.Run(proof,data,n,CancellationToken.None)
let file = load "../../examples/collections/orders/Sales.gv"
let sales = bind file
let mutable calls = 0
let metal = GroupedDevice(fun proof values count cancel ->
    calls <- calls + 1
    GroupedMetal.Run(proof,values,count,cancel))
let data =
    [| { Store=1; Receipt=3701; Quantity=2; Cents=1495 }
       { Store=1; Receipt=3702; Quantity=3; Cents=2190 }
       { Store=8; Receipt=3703; Quantity=1; Cents=460 } |]
let compare (program:GiveComponent<Line[],Daily[]>) rows =
    let mutable report = Unchecked.defaultof<ComponentRun>
    let result = program.RunWithDevice(rows,metal,GroupedDeviceMode.Compare,&report)
    check (result = program.RunChecked(rows) && result = program.RunPrepared(rows))
    check (report.Path = "compare")
    report.Reduction, result

let proof, first = compare sales data
check (first.[1] = {Lines=2; Units=5; Amount=9560; Largest=6570})
check (Seq.toList proof.Reads = [0;2;3])
let staging = [|1;1;8;2;3;1;1495;2190;460|]
let table = run proof staging 3
check (table.[4..7] = [|2;5;9560;6570|])
table.[6] <- -1
check ((run proof staging 3).[6] = 9560)
for wrong in [|[||]; Array.zeroCreate 12; [|9;1;8;2;3;1;1495;2190;460|];
               [|1;1;8;4;3;1;1495;2190;460|]; [|1;1;8;2;3;1;1495;2191;460|];
               [|1;1;8;2;3;1;-1;2190;460|]|] do
    reject (fun () -> run proof wrong 3 |> ignore)
reject (fun () -> run proof (Array.zeroCreate 12) 4 |> ignore)
reject (fun () -> run proof [||] -1 |> ignore)
let mutable report = Unchecked.defaultof<ComponentRun>
let credit = [|{data.[0] with Quantity = -1}|]
let returns = sales.RunWithDevice(credit,metal,GroupedDeviceMode.Automatic,&report)
check (returns.[1].Amount = -1495 && returns.[1].Largest = 0 && calls = 2 && report.Path = "device")
let signed = report.Reduction
reject (fun () -> run signed [|1;-2;1495|] 1 |> ignore)
let narrow = [|{data.[0] with Quantity = System.Int32.MinValue; Cents = 1}
               {data.[0] with Quantity = 1; Cents = 1}
               {data.[0] with Quantity = -1; Cents = 1}|]
let conserved = sales.RunWithDevice(narrow,metal,GroupedDeviceMode.Automatic,&report)
check (conserved.[1].Amount = System.Int32.MinValue && calls = 2 && report.Path = "prepared")
let emptyProof, _ = compare sales [||]
check ((run emptyProof [||] 0) = Array.zeroCreate 64)
let _, after = compare sales data
check (after = first && calls = 4)
let none = file.Text.Replace("line.quantity * line.cents","1").Replace("day.units + line.quantity","day.units + 2").Replace("sale.store","3")
let zero, complete = compare (bind (SourceText(none,"Constant.gv"))) data
check (zero.Reads.Length = 0 && complete.[3].Units = 6)
check ((run zero [||] 3).[12..15] = [|3;6;3;1|])

// Public callers of the same API can use the byte proof only within
// each byte's numeric range, even when the record stride is correct.
let bytes = load "../ArrayFusionChecks/Orders.gv"
let package = GivePackage(ImmutableArray.Create(bytes))
let packed = GroupedRows(package.Model)
check ((run packed [|0;1;2;5|] 1).[4..7] = [|1;2;10;10|])
reject (fun () -> run packed [|0;1;256;5|] 1 |> ignore)
reject (fun () -> run packed [|0;1;2;-1|] 1 |> ignore)
reject (fun () -> run packed [||] (packed.MaximumRows + 1) |> ignore)
let canceled = CancellationToken(true)
try
    GroupedMetal.Run(proof,staging,3,canceled) |> ignore
    failwith "canceled command admitted"
with :? OperationCanceledException as error -> check (error.CancellationToken = canceled)
printfn "PASS %d external typed and byte Metal checks" checks
