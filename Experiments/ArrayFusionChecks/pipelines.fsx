// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#r "Monad.Computation.dll"
#r "Monad.Compiler.dll"
#r "Monad.MapExecution.dll"
#r "Monad.Runtime.dll"
#r "Monad.Library.dll"

open System
open System.IO
open System.Text.Json
open System.Reflection
open System.Collections.Immutable
open Monad.Computation
open Monad.Library
open Monad.MapExecution

type Scheduled = delegate of byte[][] * byref<int> * int * int64[] -> int
type Arrays = delegate of byte[][] * byref<int> -> int
let check label expected actual =
    if actual <> expected then failwithf "%s expected %A, got %A" label expected actual

let reference (work:unit -> obj) =
    try 0,unbox<int>(work())
    with e ->
        match string (ScalarRunner.Classify e) with
        | "Contract" -> 4,0
        | "Overflow" -> 1,0
        | "DivisionByZero" -> 2,0
        | _ -> reraise()


// An independent calculation checks the checked plan, prepared plan and
// emitted DLL. Large capacity cases run directly against the generated DLL.
let rng = Random 9328
let bytes n = Array.init n (fun _ -> byte (rng.Next(256)))
let cases = [ [|0uy;11uy;12uy;13uy;20uy;21uy;100uy;255uy|]
              Array.create 16 255uy
              for n in [0;1;15;16;31;32;63;64;65;79;80;81;131] do bytes n ]
let capacity = ColumnOperation.Capacity("int")
for name,first,last in
    [ "exposure","",""; "bright","","potential reduction fault"; "lines","",""
      "tickets","",""; "direct","",""; "chain","",""; "skip","",""; "full","",""; "signal","",""
      "parity","",""; "limit","",""; "young","",""
      "risk","","potential reduction fault"; "length","","observed length"
      "twice","shared column",""; "barrier","completion dependency","completion dependency" ] do
    use api = JsonDocument.Parse(File.ReadAllText(name + "/api.json"))
    let cols = api.RootElement.GetProperty("columns")
    let count = if name="chain" then 3 elif name="lines" || name="direct" then 1 else 2
    check name count (cols.GetArrayLength())
    for i in 0..count-1 do
        let reason = if i=0 then first else last
        check name reason (string (cols.[i].GetProperty("reason")))
        check name (reason="") (cols.[i].GetProperty("fused").GetBoolean())
    check name (first="" && last="" && name<>"chain") (cols.[count-1].GetProperty("vectorPaths").GetArrayLength() > 0)
    let pkg = EntryPackage.Read(File.ReadAllBytes(name+".json").AsSpan())
    let linked = pkg.Link(pkg.Exports,ImmutableArray<HostBinding>.Empty).[pkg.Exports.[0]]
    let runner = EntryRunner(linked,fun _ _ -> failwith "unexpected host")
    let asm = Assembly.Load(File.ReadAllBytes(name+"/GiveArrays.dll"))
    let run = asm.GetType("Give.Generated.Arrays").GetMethod("Run").CreateDelegate<Arrays>()
    let invoke data =
        let mutable result = -1
        let code = run.Invoke([|data|],&result)
        code,result
    let expected (data:byte[]) =
        let mutable kept = 0
        let mutable total = if name="signal" || name="direct" then 7L else 0L
        for x in data do
            let a = int x
            let includeItem =
                match name with
                | "signal" | "exposure" | "bright" -> a <> 255
                | "lines" -> a = 10
                | "parity" -> a % 2 = 0
                | "young" -> a < 100
                | "limit" -> a <= 100
                | "full" -> true
                | _ -> a >= 12
            if includeItem then
                kept <- kept + 1
                total <- total + int64 (
                    match name with
                    | "signal" -> if a % 64 > 20 then a % 64 else 0
                    | "exposure" -> (a%64)*(a%64)
                    | "bright" -> (a%128)*(a%128)
                    | "lines" -> 1
                    | "chain" -> (a * 3 + 25) * 3 + 25
                    | "risk" -> a * 1000000
                    | "length" -> a * 3 + 26
                    | "twice" -> a * 4 + 25
                    | _ -> a * 3 + 25)
        if (name<>"direct" && kept > capacity) || data.Length > 1048576 then 5,0
        elif total > int64 Int32.MaxValue then 1,0
        else 0,int total
    for data in cases do
        let args = [|box data|]
        check name (expected data) (reference (fun () -> runner.RunChecked(args)))
        check name (expected data) (reference (fun () -> runner.Run(args)))
        check name (expected data) (invoke data)
    for n in 48..143 do
        let data = bytes n
        check name (expected data) (invoke data)
    let keep,drop =
        match name with
        | "signal" -> 0uy,255uy
        | "exposure" | "bright" -> 127uy,255uy
        | "lines" -> 10uy,13uy
        | _ -> 12uy,1uy
    let scheduled = asm.GetType("Give.Generated.Arrays").GetMethod("RunScheduled")
    let eligible = first="" && last="" && name<>"chain"
    check name eligible (not (isNull scheduled))
    if eligible then
        let call = scheduled.CreateDelegate<Scheduled>()
        let runWith data degree trace =
            let mutable result = -1
            let status = call.Invoke([|data|],&result,degree,trace)
            status,result
        let cpu = min Environment.ProcessorCount 4
        let probe data degree answer =
            let slots = Array.create 12 -1L
            check name answer (runWith data degree slots)
            let active = slots |> Array.chunkBySize 3 |> Array.filter (fun row -> row.[0] <> 0L)
            for row in active do
                if row.[0]<=0L || row.[2]<row.[1] then failwith "invalid range observation"
            if degree<>0 then check name (max 1 (min (data.Length/16) (min cpu degree))) active.Length
            active.Length
        check name (5,0) (runWith [|22uy|] -1 null)
        check name (5,0) (runWith [|22uy|] 5 null)
        check name (5,0) (runWith [|22uy|] 0 (Array.zeroCreate 11))
        let rejected = Array.create 12 99L
        check name (5,0) (runWith [|22uy|] 5 rejected)
        check "no stale observations" true (Array.forall ((=)0L) rejected)
        for n in [0;15;16;31;32;47;48;63;64;65;127;191;192;193;255;256;257;32767;32768;65535;65536;131072] do
            let data = bytes n
            let answer = expected data
            for w in 1..4 do probe data w answer |> ignore
        // For Signal, every zero passes the first filter but fails the second.
        // A global first-column failure must survive a locally legal split.
        for data in [ Array.create capacity keep
                      Array.create (capacity+1) keep
                      Array.create 1048576 drop
                      Array.append (Array.create capacity keep) [|drop|]
                      Array.create 1048576 keep ] do
            let answer = expected data
            for w in 1..4 do check name answer (runWith data w null)
        if name="tickets" || name="signal" then
            let data = bytes 256003
            let answer = expected data
            // Exclude incidental pauses by resetting only the last-start tick.
            // Real gaps and changes in cadence have independent tests below.
            let costs = asm.GetType("Give.Generated.Arrays").GetField("costs",BindingFlags.NonPublic ||| BindingFlags.Static).GetValue(null) :?> int64[]
            let continuous () =
                costs.[2*16+14] <- 0L
                probe data 0 answer
            let mutable screened = false
            for n in 1..(8+cpu*3) do
                let active = continuous ()
                if n=6 && active=1 then screened <- true
                let trial = n-12
                let degree =
                    if n<=5 || cpu=1 || screened then 1
                    elif n<=11 then cpu
                    else 2 + (trial + trial/(cpu-1))%(cpu-1)
                check (name+" warmup") degree active
            let selected = continuous ()
            if selected<1 || selected>cpu then failwith "invalid schedule"
            check name selected (continuous ())
            let small = bytes 16384
            check name 1 (probe small 0 (expected small))
            // Multiple callers use the same compiled type, distinct inputs
            // and results, and an untrained size band.
            let left = Array.create 524291 drop
            let right = Array.append (Array.create 524288 drop) [|21uy;22uy;23uy|]
            let a,b = expected left,expected right
            let options = System.Threading.Tasks.ParallelOptions(MaxDegreeOfParallelism=2)
            System.Threading.Tasks.Parallel.For(0,60,options,fun i ->
                let arg,result = if i%2=0 then left,a else right,b
                check name result (invoke arg)) |> ignore
            printfn "PASS %s selected %d of %d" name selected cpu

    for data in [ Array.create capacity keep
                  Array.create (capacity+1) keep
                  Array.append [|drop|] (Array.create capacity keep)
                  Array.create 1048576 drop
                  Array.create 1048577 drop ] do
        check name (expected data) (invoke data)
    printfn "PASS pipeline %s" name

// Timing noise must not decide the test. Populate only the private timing
// samples of a fresh test assembly, then let the emitted chooser decide.
// An incomplete sample must never block or commit a permanent decision.
if Environment.ProcessorCount >= 2 then
    for parallelCost,winner in [110L,1;90L,1;89L,2;0L,1] do
        let t = Assembly.Load(File.ReadAllBytes("tickets/GiveArrays.dll")).GetType("Give.Generated.Arrays")
        let call = t.GetMethod("RunScheduled").CreateDelegate<Scheduled>()
        let costs = t.GetField("costs",BindingFlags.NonPublic ||| BindingFlags.Static).GetValue(null) :?> int64[]
        let input = [|Array.create 32768 12uy|]
        let trace = Array.zeroCreate<int64> 12
        let mutable result = -1
        let cpu = min Environment.ProcessorCount 4
        costs.[1] <- int64 (8 + cpu*3)
        costs.[15] <- -2L // full comparison
        for d in 1..cpu do
            for trial in 0..2 do
                costs.[2+3*(d-1)+trial] <-
                    if d=1 then 100L
                    elif d>2 || trial=0 then 500L
                    else parallelCost
        check "schedule result" 0 (call.Invoke(input,&result,0,trace))
        check "schedule sum" (32768*61) result
        check "schedule choice" winner (trace |> Array.chunkBySize 3 |> Array.filter (fun row -> row.[0]>0L) |> Array.length)
        check "cache only complete samples" (if parallelCost=0L then 0L else int64 winner) costs.[0]
    printfn "PASS schedule margin, outliers and incomplete samples"

    // A cheap sequential sample should not dispatch a single helper. A
    // saturated queue must allow the caller to claim every forced range.
    let t = Assembly.Load(File.ReadAllBytes("tickets/GiveArrays.dll")).GetType("Give.Generated.Arrays")
    let call = t.GetMethod("RunScheduled").CreateDelegate<Scheduled>()
    let field key = t.GetField(key,BindingFlags.NonPublic ||| BindingFlags.Static)
    let history = (field "costs").GetValue(null) :?> int64[]
    let mutable result = 0
    let input = [|Array.create 32768 12uy|]
    let trace = Array.zeroCreate<int64> 12
    history.[1] <- 5L
    Array.fill history 2 3 1L
    check "cutoff" 0 (call.Invoke(input,&result,0,trace))
    check "provisional single" 0L history.[0]
    check "defer exploration" -1L history.[15]
    check "no helper" 0L trace.[3]
    (field "pending").SetValue(null,3)
    check "fallback" 0 (call.Invoke(input,&result,4,trace))
    check "fallback sum" (32768*61) result
    check "helper reservation" 3 (unbox<int>((field "pending").GetValue(null)))
    for i in 0..min 4 Environment.ProcessorCount-1 do
        check "caller owns every claim" (int64 Environment.CurrentManagedThreadId) trace.[i*3]
    (field "pending").SetValue(null,0)
    printfn "PASS sequential cutoff and saturated helper queue"


    // Give a sustained cheap stream a chance to use the pool after 24
    // extra serial calls. Forced runs must leave the trial count alone.
    let cpu = min 4 Environment.ProcessorCount
    let auto (data:byte[][]) =
        check "automatic call" 0 (call.Invoke(data,&result,0,trace))
        trace |> Array.chunkBySize 3 |> Array.filter (fun row -> row.[0]<>0L) |> Array.length
    check "forced calls excluded" 6L history.[1]
    for i in 7..30 do
        history.[14] <- 0L
        check "short burst" (if i<30 then 1 else cpu) (auto input)
    // Manufacture a completed comparison. A different length must time
    // its own serial path and confirm the winner before publishing it.
    let seed i n value = Array.fill history (16*i+2+3*(n-1)) 3 value
    for outcome,choice in [80L,2;95L,1] do
        Array.Clear(history)
        history.[1] <- int64 (8+cpu*3)
        history.[15] <- -2L
        for d in 1..cpu do seed 0 d (if d=2 then 80L else 100L)
        check "learn degree" 2 (auto input)
        let next = [|Array.create 65536 12uy|]
        for n in 1..10 do
            history.[16+14] <- 0L
            check "warm and validate" (if n<=5 then 1 else 2) (auto next)
            check "no premature commit" 0L history.[16]
        check "private hint" 2L history.[16+15]
        seed 1 1 100L
        seed 1 2 outcome
        history.[16+14] <- 0L
        check "local decision" choice (auto next)
        check "cached choice" (int64 choice) history.[16]
        // No hint may cross into kernels which also count the first column.
        history.[3*16+1] <- 5L
        seed 3 1 1L
        check "counted kernel stays separate" 1 (auto [|Array.zeroCreate 300000|])
        check "different trial policy" -1L history.[3*16+15]
        history.[14] <- System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency
        check "spaced call" 1 (auto input)
        check "saved decision" 2L history.[0]
        history.[14] <- 0L
        check "burst resumes" 2 (auto input)
    printfn "PASS delayed trials, hint acceptance and rejection, capacity boundary and idle resume"
