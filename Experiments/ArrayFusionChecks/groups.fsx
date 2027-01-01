// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#r "Monad.Computation.dll"
#r "Monad.Compiler.dll"
#r "Monad.MapExecution.dll"
#r "Monad.Runtime.dll"
#r "Monad.Library.dll"

open System
open System.IO
open System.Reflection
open System.Collections.Immutable
open Monad.Computation
open Monad.Library
open Monad.MapExecution

type Run = delegate of byte[][] * byref<byte[]> * int * int64[] -> int
let bytes (v:int) = [|for shift in [0;8;16;24] -> byte ((v >>> shift) &&& 255)|]
let orders (data:byte[]) =
    let result = Array.zeroCreate<int> 4096
    for i in 0..4..data.Length-1 do
        let offset = 4*((int data.[i]*256+int data.[i+1])%1024)
        let units = int data.[i+2]%32
        let cost = units * int data.[i+3]
        result.[offset] <- result.[offset]+1
        result.[offset+1] <- result.[offset+1]+units
        result.[offset+2] <- result.[offset+2]+cost
        result.[offset+3] <- max cost result.[offset+3]
    result |> Array.collect bytes

let telemetry (data:byte[]) =
    let totals = Array.zeroCreate<int> 37
    let peaks = Array.zeroCreate<int> 37
    for i in 0..3..data.Length-1 do
        let k = (int data.[i]+int data.[i+1]) % 37
        let value = int data.[i+2]
        totals.[k] <- totals.[k]+value
        peaks.[k] <- max peaks.[k] value
    [| for i in 0..36 do yield byte peaks.[i]; yield byte (totals.[i]%251) |]

let rng = Random 243
let sample length =
    let a = Array.zeroCreate<byte> length
    rng.NextBytes a
    a

for name,stride,oracle in ["Orders",4,orders;"Telemetry",3,telemetry;"MixedRows",3,telemetry] do
    let package = EntryPackage.Read(File.ReadAllBytes(name+".json").AsSpan())
    let runner = EntryRunner(package.Link(package.Exports,ImmutableArray<HostBinding>.Empty).[package.Exports.[0]],fun _ _ -> failwith "host")
    let dll=File.ReadAllBytes(name+"/GiveArrays.dll")
    if not (dll.AsSpan().SequenceEqual((Cil.EmitArrays package).AsSpan())) then failwith "image drift"
    let invoke = Assembly.Load(dll).GetType("Give.Generated.Arrays").GetMethod("RunScheduled").CreateDelegate<Run>()
    let run (data:byte[]) workers (trace:int64[]) =
        let mutable output = [|99uy|]
        let status = invoke.Invoke([|data|],&output,workers,trace)
        status,output
    let test compare (data:byte[]) =
        let before=Array.copy data
        let want = if data.Length%stride=0 then 0,oracle data else 4,null
        if compare then
            for mode in [runner.RunChecked;runner.Run] do
                let got =
                    try 0,unbox<byte[]> (mode [|box data|])
                    with e when string (ScalarRunner.Classify e)="Contract" -> 4,null
                if got<>want then failwithf "%s reference %d" name data.Length
        for w in 0..4 do
            let trace=Array.create 24 -1L
            if run data w trace<>want || run data w null<>want then failwithf "%s length %d degree %d" name data.Length w
            if fst want=4 then
                if Array.exists ((<>) 0L) trace then failwith "started before contract"
            else
                let parts=trace.[0..11] |> Array.chunkBySize 3 |> Array.filter (fun row -> row.[0]<>0L)
                let expected=min Environment.ProcessorCount (min w (max 1 (data.Length/stride)))
                if parts.Length=0 || (w>0 && parts.Length<>expected) || trace.[12]=0L ||
                   (parts |> Array.exists (fun row -> row.[2]>trace.[13])) || trace.[14]<trace.[13] ||
                   Array.exists ((<>) 0L) trace.[15..] then failwith "range or merge ordering"
        if before<>data then failwith "modified input"
    for n in [0;1;2;3;7;63;64;65] do test true (sample (stride*n))
    for n in 1..stride-1 do test true (sample (stride*3+n))
    for n in [127;128;129;191;192;193;255;256;257;8193;1048576/stride] do
        test false (sample (stride*n))
        test false (Array.create (stride*n) 255uy)
    // Seven hits switch to direct updates, eight hits retain the register.
    // Return to a previous key after the boundary and after a long hot run.
    for hits in [0;7;8;63] do
        let data=sample (stride*131)
        for i in 0..130 do
            data.[stride*i] <- 0uy
            data.[stride*i+1] <- if i<=hits || i=65 || i=130 then 0uy else byte i
        test true data
    for bad in [-1;5] do
        if run (sample stride) bad null<>(5,null) then failwith "invalid degree"
    if run (sample 1048577) 0 null<>(5,null) || run [||] 0 (Array.zeroCreate 23)<>(5,null) then failwith "invalid size"
    let cases=[|for i in 0..3 -> sample (stride*(8192+i))|]
    let expected=Array.map oracle cases
    System.Threading.Tasks.Parallel.For(0,32,System.Threading.Tasks.ParallelOptions(MaxDegreeOfParallelism=2),fun i ->
        let j=i%4
        if run cases.[j] 4 null<>(0,expected.[j]) then failwith "cross-request result") |> ignore
    printfn "PASS %s grouped rows, checked/prepared, switching, trace, concurrent and maximum-size" name
