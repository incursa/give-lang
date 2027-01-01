// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Inspect the actual published method metadata. JIT timings and code shape
// vary by machine, so neither is a portable correctness assertion.
open System
open System.IO
open System.Reflection

let verify file typeName expected =
    let api = Assembly.Load(File.ReadAllBytes(file)).GetType("Give.Generated." + typeName, true)
    let flags = BindingFlags.Public ||| BindingFlags.NonPublic ||| BindingFlags.Static |||
                BindingFlags.Instance ||| BindingFlags.DeclaredOnly
    let marked =
        api.GetMethods(flags)
        |> Array.filter (fun m -> m.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveOptimization))
        |> Array.map (fun m -> m.Name)
        |> Array.sort
    if marked <> Array.sort expected then
        failwithf "%s expected optimized methods %A, found %A" file expected marked

match fsi.CommandLineArgs.[1..] with
| [|"batch"|] ->
    let core = [|"Encode";"Decode";"Combine";"Reduce"|]
    for name in ["codec";"other";"failure";"fallible"] do
        verify (name+"/GiveBatch.dll") "Batch" core
    verify "single/GiveBatch.dll" "Batch" (Array.append core [|"Stream";"Width"|])
    verify "weighted/GiveBatch.dll" "Batch" (Array.append core [|"Stream"|])
| [|"arrays"|] ->
    let check name = verify (name+"/GiveArrays.dll") "Arrays"
    for name in ["set";"helper";"scale";"affine";"distance"] do check name [|"Run"|]
    for name in ["scalar-set";"serial";"divide";"Smooth"] do check name [||]
    for name in ["Channels";"Contrast";"Rare"] do check name [|"Process";"BuildTable"|]
    check "LongTable" [|"Process"|]
    check "tickets" [|"Range";"CountedRange"|]
    check "direct" [|"Range"|]
    for name in ["Edges";"Pulse";"Curve"] do check name [|"Process";"ProcessFused"|]
| _ -> failwith "Expected arrays or batch"
printfn "PASS kernel optimization flags (%s)" fsi.CommandLineArgs.[1]
