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

let contrast weight (data:byte[]) =
    let sorted = Array.sort data
    let k = data.Length/100
    Array.map (fun x ->
        let lo = int sorted.[k/weight]
        let hi = int sorted.[(sorted.Length-k-1)/weight]
        if hi<=lo then x
        else byte (Math.Clamp((int x-lo)*255/(hi-lo),0,255))) data

let reference work =
    try 0,unbox<byte[]> (work())
    with e ->
        match string (ScalarRunner.Classify e) with
        | "Overflow" -> 1,null
        | "DivisionByZero" -> 2,null
        | _ -> reraise()

let check label (expected:int*byte[]) (actual:int*byte[]) =
    let status,bytes=actual
    let code,answer=expected
    if code<>status || (isNull answer <> isNull bytes) ||
       (not (isNull answer) && not (answer.AsSpan().SequenceEqual(bytes.AsSpan()))) then
        failwithf "%s expected %d and got %d, including output comparison" label code status

let rng=Random 431
let sample n =
    let b=Array.zeroCreate<byte> n
    rng.NextBytes b
    b

// Independent 3 by 3 convolutions on complete and partial rows.
let edges (data:byte[]) =
    let w = 19
    let pass (pixels:byte[]) project =
        Array.init pixels.Length (fun i ->
            if i<w+1 || i>=pixels.Length-w-1 || i%w=0 || i%w=w-1 then 0uy
            else
                let convolve (weights:int[]) =
                    let mutable sum=0
                    for j in 0..8 do
                        sum <- sum + weights.[j] * int pixels.[i+(j/3-1)*w+j%3-1]
                    sum
                byte (project convolve))
    let blur = [|1;2;1;2;4;2;1;2;1|]
    let dx = [|-1;0;1;-2;0;2;-1;0;1|]
    let dy = [|-1;-2;-1;0;0;0;1;2;1|]
    let filtered = pass data (fun f -> (f blur + 8) / 16)
    pass filtered (fun f -> min 255 (abs(f dx) + abs(f dy)))

let pulse (data:byte[]) =
    let smooth (xs:byte[]) =
        Array.init xs.Length (fun i ->
            if i=0 || i+1>=xs.Length then 0uy
            else byte ((int xs.[i-1] + 2*int xs.[i] + int xs.[i+1])/4))
    let xs = smooth (smooth data)
    Array.init xs.Length (fun i ->
        if i<2 || i+3>=xs.Length then 0uy
        else byte (abs (int xs.[i+3] - int xs.[i-2]))) |> smooth

let reduce (x:byte) = byte ((int x*3+2)/4)
let invert (x:byte) = 255uy-x

let fused = ["Edges";"Pulse";"Curve";"Mixed"]
let indexed = ["Contrast";"Rare";"LongTable";"Bad";"Channels";"EventsInline";"Faults";"DoubleWeight";"Reversed";"MaxWeight";"ZeroWeight"]
let names =
    if fsi.CommandLineArgs |> Array.contains "--fusion-only" then fused
    elif fsi.CommandLineArgs |> Array.contains "--portable" then ["Contrast";"Channels";"Faults"] @ fused
    else indexed @ fused
for name in names do
    let phases = match name with "Pulse" -> 4 | "Curve" -> 3 | "Mixed" -> 5 | _ -> 2
    let traceLength = phases * 12
    let file=File.ReadAllBytes(name+"/GiveArrays.dll")
    let pkg=EntryPackage.Read(File.ReadAllBytes(name+".json").AsSpan())
    if not (file.AsSpan().SequenceEqual((Cil.EmitArrays pkg).AsSpan())) then failwith "different library"
    if name="Channels" then
        try
            MetalLoops.Emit(pkg) |> ignore
            failwith "unimplemented device regroup accepted"
        with :? NotSupportedException -> ()
    let runner=EntryRunner(pkg.Link(pkg.Exports,ImmutableArray<HostBinding>.Empty).[pkg.Exports.[0]],fun _ _ -> failwith "host")
    let api=Assembly.Load(file).GetType("Give.Generated.Arrays")
    let invoke=api.GetMethod("RunScheduled").CreateDelegate<Run>()
    let call args w trace =
        let mutable result=[|19uy|]
        let status=invoke.Invoke(args,&result,w,trace)
        status,result
    let oracle (data:byte[]) =
        match name with
        | "Contrast" -> 0,contrast 1 data
        | "DoubleWeight" -> 0,contrast 2 data
        | "Edges" -> 0,edges data
        | "Pulse" -> 0,pulse data
        | "Curve" -> 0,Array.map (reduce >> invert >> reduce) data
        | "Mixed" ->
            0,Array.init data.Length (fun i ->
                if i+17>=data.Length then 255uy else invert (reduce data.[i+8]))
        | "Channels" | "Reversed" | "EventsInline" | "Faults" ->
            let channels=Array.zeroCreate<int> 16
            for code in data do
                let k = int code % 16
                channels.[k] <- channels.[k] + 1 + (int code >>> 4)
            try
                0, Array.map (fun code ->
                    let ticks = channels.[int code % 16]
                    if name<>"Faults" then byte (ticks % 256)
                    elif code=2uy then raise (OverflowException())
                    else Checked.byte (ticks / int code)) data
            with :? OverflowException -> 1,null
               | :? DivideByZeroException -> 2,null
        | "MaxWeight" -> 0, Array.create data.Length (byte ((2047 * data.Length) % 256))
        | "ZeroWeight" -> 0, Array.create data.Length 19uy
        | "Rare" | "LongTable" ->
            let bins=Array.zeroCreate<int> 256
            for x in data do bins.[int x]<-bins.[int x]+1
            0,Array.map (fun x->if bins.[int x]<3 then 0uy else x) data
        | _ ->
            let bins=Array.zeroCreate<int> 256
            for x in data do bins.[int x]<-bins.[int x]+1
            try
                0,Array.map (fun x->
                    let v = if x=2uy then 300 else bins.[int x]/int x
                    if v>255 then raise (OverflowException())
                    byte v) data
            with :? OverflowException -> 1,null
               | :? DivideByZeroException -> 2,null
    let test compare (data:byte[]) =
        let before=Array.copy data
        let expected=oracle data
        if compare then
            let args=[|box data|]
            check (name+" checked") expected (reference (fun () -> runner.RunChecked(args)))
            check (name+" prepared") expected (reference (fun () -> runner.Run(args)))
        for w in 0..4 do
            let trace=Array.create traceLength -1L
            let actual=call [|data|] w trace
            check name expected actual
            // Also exercise untraced execution and publication of private counts.
            if List.contains name fused || name="Channels" || name="Contrast" then
                check (name+" untraced") expected (call [|data|] w null)
            if Object.ReferenceEquals(data,snd actual) && data.Length>0 then failwith "aliased input"
            if fst actual=0 && data.Length>0 then
                let ranges=trace |> Array.chunkBySize 3
                let active a = a |> Array.filter (fun (v:int64[]) -> v.[0]<>0L)
                let groups = ranges |> Array.chunkBySize 4 |> Array.map active
                for first,last in Array.pairwise groups do
                    if first.Length=0 || first.Length<>last.Length ||
                       (w>0 && first.Length<>min data.Length (min Environment.ProcessorCount w)) ||
                       (first |> Array.map (fun v -> v.[2]) |> Array.max) > (last |> Array.map (fun v -> v.[1]) |> Array.min)
                       then failwith "lost phase boundary"
        if not (before.AsSpan().SequenceEqual(data.AsSpan())) then failwith "modified input"
    for b in [[||];[|91uy|];[|2uy;0uy|];[|0uy;2uy|];[|6uy;6uy;1uy;6uy|];Array.create 100 0uy
              Array.append [|0uy;255uy|] (Array.create 98 101uy);[|0uy..255uy|];sample 99;sample 100;sample 257] do
        test true b
    for n in [1..65] @ [255;32767;32768;65537;262134;1048575;1048576] do test false (sample n)
    if List.contains name fused then
        for n in [16383;16384;16385;32769;32786;32787;32808;32809;131145;131146;196613] do
            test false (sample n)
    if name="Contrast" || name="Channels" || name="MaxWeight" then
        for n in [997;65537;1048576] do
            test false (Array.create n 255uy)
            test false (Array.init n (fun i -> if i%3=0 then 0uy else 255uy))
    if name="Channels" || name="Contrast" then
        // Put frequent updates on both ends of adjacent lanes. Rotate through
        // lane assignments and uneven range tails, then exercise every block
        // of four counters with a nonuniform number of contributions.
        let pattern = [|0uy;32uy;64uy;96uy;128uy;160uy;192uy;255uy|]
        for shift in 0..pattern.Length-1 do
            test false (Array.init (65536+shift) (fun i -> pattern.[(i+shift)%pattern.Length]))
        let blocks = [| for key in 0..255 do
                            for _ in 0..(key%11) do yield byte key |]
        test true (blocks.[0..127])
        test false (Array.init 196613 (fun i -> blocks.[i%blocks.Length]))
    for w in [-1;5] do check "degree" (5,null) (call [|sample 42|] w null)
    for args in [null;[||];[|null|];[|sample 1;sample 1|];[|sample 1048577|]] do
        let trace=Array.create traceLength 123L
        check "input" (5,null) (call args 0 trace)
        if trace |> Array.exists ((<>) 0L) then failwith "stale trace"
    check "short trace" (5,null) (call [|sample 1|] 1 (Array.zeroCreate (traceLength-1)))
    if phases > 2 then
        check "two-phase trace" (5,null) (call [|sample 10|] 2 (Array.zeroCreate 24))
    let inputs=[|sample 32769;sample 65535;sample 65536;sample 196613|]
    let answers=Array.map oracle inputs
    let options=System.Threading.Tasks.ParallelOptions(MaxDegreeOfParallelism=2)
    System.Threading.Tasks.Parallel.For(0,80,options,fun i ->
        let j=i%4
        check "shared callers" answers.[j] (call [|inputs.[j]|] (if i%3=0 then 4 else 0) null)) |> ignore
    printfn "PASS %s checked, prepared, scheduled and concurrent transforms" name

for name,stages,scratch in ["Curve",1,0;"Pulse",4,32786;"Mixed",4,32820;"Edges",2,32808;
                             "Far",0,0;"Smooth",0,0;"Contrast",0,0] do
    use doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(name+"/api.json"))
    let present,info = doc.RootElement.TryGetProperty("cpuFusion")
    if present<>(stages>0) || (present && (info.GetProperty("stages").GetInt32()<>stages ||
        info.GetProperty("minimumWorkers").GetInt32()<>(if scratch=0 then 1 else 2) ||
        info.GetProperty("scratchBytesPerWorker").GetInt32()<>scratch)) then
        failwithf "unexpected fusion decision %s" name
