// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Only time and compare the generated Give delegates. Each block tests
// both execution orders on the same immutable bytes and worker setting.
open System
open System.IO
open System.Reflection
open System.Diagnostics
open System.Text.Json

type Run = delegate of byte[][] * byref<byte[]> * int * int64[] -> int
let load root name =
    let path = Path.Combine(root+"-"+name,"GiveArrays.dll")
    let image = File.ReadAllBytes path
    let api=Assembly.Load(image).GetType("Give.Generated.Arrays")
    api.GetMethod("RunScheduled").CreateDelegate<Run>()

let measure (data:byte[][]) workers (run:Run) =
    let mutable output = Unchecked.defaultof<byte[]>
    let allocated = GC.GetAllocatedBytesForCurrentThread()
    let start = Stopwatch.GetTimestamp()
    let status = run.Invoke(data,&output,workers,null)
    let elapsed = Stopwatch.GetElapsedTime(start).TotalMicroseconds
    let size = GC.GetAllocatedBytesForCurrentThread()-allocated
    if status<>0 then failwithf "status %d" status
    struct (elapsed, size, output)

let args = fsi.CommandLineArgs
let seed = int args.[3]
let trials = int args.[4]
let names = [|"Curve";"Pulse";"Edges";"Smooth"|]
for k in 0..names.Length-1 do
    let name=names.[(k+seed)%names.Length]
    let before=load args.[1] name
    let after=load args.[2] name
    let a=Array.zeroCreate<byte> 1048576
    Random(991+seed).NextBytes a
    let data=[|a|]
    let struct(_,_,expected)=measure data 1 before
    let time workers run =
        let struct(us,size,actual)=measure data workers run
        if not (actual.AsSpan().SequenceEqual(expected.AsSpan())) then failwithf "mismatch %s" name
        struct(us,size)
    for workers in [1;4;0] do
        for i in 1..(if workers=0 then 32 else 6) do
            time workers before |> ignore
            time workers after |> ignore
        for i in 1..trials do
            let reverse = (i+seed)%2=0
            let x,y=if reverse then after,before else before,after
            let w=time workers x
            let b=time workers y
            let c=time workers y
            let d=time workers x
            let ordered=if reverse then [|b;c;w;d|] else [|w;d;b;c|]
            let us=ordered |> Array.map (fun struct(t,_) -> t)
            let alloc=ordered |> Array.map (fun struct(_,s) -> s)
            printfn "%s" (JsonSerializer.Serialize {| name=name; workers=workers; trial=i; trialSet=seed; fusedFirst=reverse; us=us; alloc=alloc |})
