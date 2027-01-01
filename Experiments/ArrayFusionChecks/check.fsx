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
open Monad.Compiler
open Monad.Library
open Monad.MapExecution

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

let rng = Random 203
let bytes n = Array.init n (fun _ -> byte (rng.Next(256)))
let bits (n:byte) = [0..7] |> List.sumBy(fun i -> int (n >>> i &&& 1uy))
let paired = [ for n in [0;8;16;24;64;72] -> [| bytes n; bytes n; bytes (72-n); bytes (72-n) |] ]
let singles = [ [||]; [|0uy|]; [|1uy;2uy;255uy|]; Array.create 10 255uy; bytes 11; bytes 67 ]
for name,reason in ["set",""; "distance",""; "selected",""; "serial","completion dependency"; "shared","shared column";
                    "scale",""; "affine",""; "ordered","completion dependency"; "divide","potential reduction fault"; "large","potential reduction fault"] do
    use api = JsonDocument.Parse(File.ReadAllText(name + "/api.json"))
    for c in api.RootElement.GetProperty("columns").EnumerateArray() do
        check name (reason="") (c.GetProperty("fused").GetBoolean())
        check name (reason="") (c.GetProperty("vectorPaths").GetArrayLength() > 0)
        if reason<>"" then check name reason (c.GetProperty("reason").GetString())
    let pkg = EntryPackage.Read(File.ReadAllBytes(name+".json").AsSpan())
    let linked = pkg.Link(pkg.Exports,ImmutableArray<HostBinding>.Empty).[pkg.Exports.[0]]
    let runner = EntryRunner(linked,fun _ _ -> failwith "unexpected host")
    let asm = Assembly.Load(File.ReadAllBytes(name+"/GiveArrays.dll"))
    let run = asm.GetType("Give.Generated.Arrays").GetMethod("Run").CreateDelegate<Arrays>()
    let invoke data =
        let mutable result = 77
        let code = run.Invoke(data,&result)
        code,result
    let verify data expected =
        let args = Array.map box data
        check (name+" checked") expected (reference (fun () -> runner.RunChecked(args)))
        check (name+" prepared") expected (reference (fun () -> runner.Run(args)))
        check (name+" CIL") expected (invoke data)
    if api.RootElement.GetProperty("inputs").GetInt32() = 4 then
        let combine = if name="distance" then (^^^) else (&&&)
        for input in paired do
            let subtotal i =
                if name="selected" then
                    input.[i+1] |> Array.mapi(fun k b -> bits ((b ^^^ input.[i].[k ^^^ 7]) &&& 0x55uy)) |> Array.sum
                else Array.map2 combine input.[i] input.[i+1] |> Array.sumBy bits
            verify input (0,subtotal 0 + subtotal (if name="shared" then 0 else 2))
        verify [|bytes 8;bytes 0;bytes 0;bytes 0|] (4,0)
        verify [|bytes 1;bytes 1;bytes 0;bytes 0|] (4,0)
        verify [|bytes 0;bytes 0;bytes 7;bytes 7|] (if name="shared" then 0,0 else 4,0)
    else
        for data in singles do
            let total = data |> Array.sumBy(fun b -> int64 b * (if name="large" then 1000000L else 2L))
            let expected =
                if name="divide" && Array.contains 0uy data then 2,0
                elif name="divide" then 0,Array.sumBy (fun b -> 100 / (2 * int b)) data
                elif name="affine" then 0,23 + Array.sumBy (fun b -> (3 * int b + 37) ^^^ 9) data
                elif total > int64 Int32.MaxValue then 1,0
                else 0,int total
            verify [|data|] expected
        check name (5,0) (invoke [|Array.zeroCreate 262134|])
    check name (5,0) (invoke null)
    check name (5,0) (invoke [||])
    printfn "PASS %s" name

// Compile only the verified array package on a limited stack. The nested
// step needs more scratch than this stack if allocated per activity.
let emitOnSmallStack name =
    let package = EntryPackage.Read(File.ReadAllBytes(name+".json").AsSpan())
    let mutable result = Error (Exception("Missing array image"))
    let worker = Threading.Thread(Threading.ThreadStart(fun () ->
        result <- try Ok (Cil.EmitArrays(package,"scalar.json")) with e -> Error e), 256 * 1024)
    worker.Start()
    worker.Join()
    match result with
    | Ok image -> image
    | Error e -> raise e

check "wide selected lanes" (emitOnSmallStack "selected") (emitOnSmallStack "wide-selected-lanes")
try
    emitOnSmallStack "wide-repeated-lanes" |> ignore
    failwith "Accepted a duplicate bit position in a wide step"
with :? InvalidDataException as e when e.Message.Contains("GV3010") && e.Message.Contains("nested iteration") -> ()

printfn "PASS wide selected lanes and duplicate refusal"

// All of these loops are user code. The expected lane set is computed
// independently, including duplicates which must retain their multiplicity.
type Scalar = delegate of int64[] * byref<int64> -> int
let inputs = [0UL;UInt64.MaxValue; yield! [for i in 0..63 do yield 1UL <<< i; yield ~~~(1UL <<< i)]; yield! [for _ in 1..80 -> BitConverter.ToUInt64(bytes 8)]]
let writer = File.CreateText("results.csv")
let checkedIndex i = Checked.(+) Int32.MaxValue i - Int32.MaxValue
for name,visits,position,index,seed,lower in
    ["asc",64,"i",id,0,true; "desc",64,"63-i",(fun i -> 63-i),0,true
     "even",32,"i*2",(fun i -> i*2),1,true; "xor",64,"i^31",(fun i -> i^^^31),0,true
     "repeat",64,"i&7",(fun i -> i&&&7),0,false
     "lastRepeat",33,"(i*2)&63",(fun i -> (i*2)&&&63),0,false
     "invalid",64,"i+1",(fun i -> i+1),0,false
     "firstFault",64,"i+1",(fun i -> i+1),Int32.MaxValue,false
     "checkedIndex",2,"(2147483647+i)-2147483647",checkedIndex,0,false
     "zeroFromEnd",64,"^i",(fun i -> 64-i),0,false
     "end",64,"^(i+1)",(fun i -> 63-i),0,true
     "boundary",64,"i",id,Int32.MaxValue-32,true
     "max",64,"i",id,Int32.MaxValue,true] do
    let code = sprintf "namespace Sample; public int main(ulong x) { var n=%d; for(var i=0;i<%d;i++){n=(int)x[%s]+n;} return n; }" seed visits position
    let plan = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(code,"Sample.gv")).Scalar
    if isNull plan then failwith code
    let image = Cil.EmitNumeric(plan)
    check name lower (Text.Encoding.ASCII.GetString(image).Contains("PopCount"))
    File.WriteAllBytes(name+".wasm",NumericWasm.Emit plan)
    let kernel = Assembly.Load(image).GetType("Give.Generated.Numeric").GetMethod("Run").CreateDelegate<Scalar>()
    for w in inputs do
        let mutable result = -1L
        let code = kernel.Invoke([|int64 w|],&result)
        // The first failing visit wins. A later out-of-range position cannot
        // replace an earlier overflow, even when both faults are possible.
        let status,expected =
            try
                let mutable sum = seed
                for i in 0..visits-1 do
                    let bit = index i
                    if bit < 0 || bit >= 64 then raise (IndexOutOfRangeException())
                    sum <- Checked.(+) sum (int ((w >>> bit) &&& 1UL))
                0,int64 sum
            with
            | :? IndexOutOfRangeException -> 3,0L
            | :? OverflowException -> 1,0L
        check name (status,expected) (code,result)
        writer.WriteLine(sprintf "%s,%d,%d,%d" name (int64 w) status expected)
    printfn "PASS %s, lowered %b" name lower
writer.Close()
