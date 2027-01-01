// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the actual emitted DLLs on both sides of the vector threshold,
// at every possible tail, and on inputs much larger than a ushort subtotal.
open System
open System.IO
open System.Reflection
open System.Text.Json
open System.Runtime.Intrinsics

type Run = delegate of byte[][] * byref<int> -> int
let rng = Random 443
let bytes n = Array.init n (fun _ -> byte(rng.Next 256))
let mutable calls = 0
if Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic") = "0" && Vector128.IsHardwareAccelerated then
    failwith "The hardware-disabled run still has vector acceleration."

let load name prefix =
    let path = prefix + name + "/"
    use meta = JsonDocument.Parse(File.ReadAllBytes(path+"api.json"))
    let root = meta.RootElement
    let hash = root.GetProperty("planSha256").GetString()
    let catalog = root.GetProperty("cpuCatalogSha256").GetString()
    let expected =
        match prefix with
        | "" -> ["arm64"; "x64"]
        | "base-" -> ["x64"; "arm64"; "any"]
        | "portable-" | "wide-" -> ["any"]
        | "x64-" -> ["x64"]
        | "arm64-" -> ["arm64"]
        | _ -> []
    for c in root.GetProperty("columns").EnumerateArray() do
        let paths = [for p in c.GetProperty("vectorPaths").EnumerateArray() -> p.GetProperty("architecture").GetString()]
        if not (c.GetProperty("fused").GetBoolean()) || paths <> expected then
            failwithf "Unexpected plan for %s" path
    let image = File.ReadAllBytes(path+"GiveArrays.dll")
    let metadata = Text.Encoding.ASCII.GetString(image)
    if metadata.Contains("LoadUnsafe") <> (not expected.IsEmpty) then failwithf "Unexpected emitted loads %s" path
    let words = name <> "scale" && name <> "affine"
    let x64 = prefix = "" || prefix = "x64-"
    let arm64 = prefix = "" || prefix = "arm64-"
    if metadata.Contains("Ssse3") <> x64 || metadata.Contains("AdvSimd") <> arm64 ||
       metadata.Contains("X86Base") <> (prefix = "base-") || metadata.Contains("ArmBase") <> (prefix = "base-") ||
       metadata.Contains("SumAbsoluteDifferences") <> (words && x64) ||
       metadata.Contains("AddPairwiseWideningAndAdd") <> (words && arm64) then
        failwithf "Unexpected ISA guards or word reduction in %s" path
    let asm = Assembly.Load(image)
    let run = asm.GetType("Give.Generated.Arrays").GetMethod("Run").CreateDelegate<Run>()
    let check input expected =
        let mutable result = -1
        let status = run.Invoke(input,&result)
        calls <- calls + 1
        if expected <> (status,result) then failwithf "%s expected %A, got %d/%d" path expected status result
    hash,catalog,check

let counts = Array.init 256 (fun n -> [0..7] |> List.sumBy (fun i -> n >>> i &&& 1))
for name in ["set";"distance";"selected";"scale";"affine";"wide-selected-lanes"] do
    let prefixes =
        if name="wide-selected-lanes" then ["scalar-";"portable-"]
        else ["";"scalar-";"portable-";"cheap-";"wide-";"x64-";"arm64-";"base-"]
    let versions = List.map (load name) prefixes
    if (versions |> List.distinctBy(fun (p,_,_) -> p)).Length <> 1 ||
       (versions |> List.distinctBy(fun (_,c,_) -> c)).Length <> versions.Length then failwith "identity"
    let verify input expected = for _,_,check in versions do check input expected
    if name="wide-selected-lanes" then
        // Four words make one portable block. The fifth is the scalar tail.
        let left,right = Array.zeroCreate<byte> 40,Array.zeroCreate<byte> 40
        let input = [|left;right;[||];[||]|]
        left.[0] <- 0x01uy
        right.[7] <- 0x01uy // Opposite byte orders cancel the first selected bit.
        left.[32] <- 0x04uy
        verify input (0,1)
        right.[7] <- 0uy
        verify input (0,2)
        // Odd bit positions must be ignored in both the block and the tail.
        left.[0] <- 0xAAuy
        left.[32] <- 0xAAuy
        verify input (0,0)
    elif name="scale" || name="affine" then
        for n in [0..144] @ [1023;1024;65537;262133] do
            let data = bytes n
            let term b = if name="scale" then 2*int b else (3*int b+37) ^^^ 9
            let expected = Array.sumBy term data + (if name="scale" then 0 else 23)
            verify [|data|] (0,expected)
        verify [|Array.zeroCreate 262134|] (5,0)
        verify [|null|] (5,0)
    else
        let answer (a:byte[]) (b:byte[]) =
            let mutable total = 0
            for i=0 to a.Length-1 do
                let x =
                    match name with
                    | "set" -> a.[i] &&& b.[i]
                    | "distance" -> a.[i] ^^^ b.[i]
                    | _ -> (a.[i ^^^ 7] ^^^ b.[i]) &&& 0x55uy
                total <- total + counts.[int x]
            total
        for words in [0..40] @ [511;4097;131066] do
            let a,b,c,d = bytes (words*8),bytes (words*8),bytes 96,bytes 96
            verify [|a;b;c;d|] (0,answer a b + answer c d)
            verify [|a;a;d;d|] (0,answer a a + answer d d)
        let ones = Array.create (131066*8) 255uy
        let right = if name="set" then ones else Array.zeroCreate ones.Length
        verify [|ones;right;ones;right|] (0,2*answer ones right)
        let over = Array.zeroCreate (131067*8)
        verify [|over;over;[||];[||]|] (5,0)
        verify [|ones;ones;bytes 8;bytes 16|] (4,0)
        verify [|bytes 8;bytes 16;over;over|] (4,0)
        verify [|over;over;bytes 8;bytes 16|] (5,0)
printfn "PASS %d array calls, vector hardware enabled %b" calls Vector128.IsHardwareAccelerated
