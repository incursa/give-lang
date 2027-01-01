// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

open System
open System.Diagnostics
open System.IO

// Only byte framing and optional measurement live here. The same static
// reference to the compiled Give entry is visible to the JIT and Native AOT.
let readBuffer path =
    use file = File.OpenRead(path)
    if file.Length > 1048576L then raise (InvalidDataException("Input exceeds 1 MiB."))
    let data = Array.zeroCreate<byte> (int file.Length)
    file.ReadExactly(data.AsSpan())
    if file.ReadByte() <> -1 then raise (IOException("Input grew while reading."))
    data

#if BYTE_TRANSFORM
// File framing and measurements only. The DLL owns both parallel phases,
// the reduction, all scalar expressions and the mapping table.
let transform (inputs:byte[][]) degree (trace:int64[]) =
    let mutable output = Unchecked.defaultof<byte[]>
    let start = Stopwatch.GetTimestamp()
    let status = Give.Generated.Arrays.RunScheduled(inputs,&output,degree,trace)
    let elapsed = Stopwatch.GetTimestamp() - start
    if status <> 0 then raise (InvalidDataException("Give transform status " + status.ToString()))
    struct(output,int64(Math.Round(float elapsed * 1e9 / float Stopwatch.Frequency)))

// The diagnostic trace records each logical neighborhood pass. Histogram
// programs have two worker phases regardless of how many scalar scans run.
let transformTraceLength () =
    let path = Path.Combine(AppContext.BaseDirectory, "api.json")
    if not (File.Exists path) then 24 // original two-phase standalone launcher
    else
        try
            use doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes path)
            let api = doc.RootElement
            let partition = api.GetProperty("partition")
            let phases = if api.GetProperty("keys").GetInt32()=0 then partition.GetProperty("phases").GetArrayLength() else 2
            if phases<1 || phases>8 || partition.GetProperty("maximumWorkers").GetInt32()<>4 then
                raise (InvalidDataException("Unexpected byte transform trace dimensions."))
            12 * max 2 phases
        with
        | :? System.Text.Json.JsonException | :? Collections.Generic.KeyNotFoundException
        | :? InvalidOperationException | :? FormatException ->
            raise (InvalidDataException("Invalid byte transform metadata."))

let compareTransforms inputs =
    let traceLength = transformTraceLength()
    let struct(reference,first) = transform inputs 0 null
    let rows = ResizeArray<struct(string*int*int*int64)>()
    rows.Add(struct("auto",0,0,first))
    let sample kind round degree =
        let struct(output,elapsed) = transform inputs degree null
        if not (output.AsSpan().SequenceEqual(reference.AsSpan())) then
            raise (InvalidDataException("Different output across worker counts."))
        rows.Add(struct(kind,round,degree,elapsed))
    for i in 1..51 do sample "auto" i 0
    let order = [|0;1;2;3;4|]
    let random = Random 379
    for i in 0..23 do
        random.Shuffle(order)
        for degree in order do sample "call" i degree
    for struct(kind,i,w,ns) in rows do
        Console.WriteLine(String.Join(",",[|kind;i.ToString();w.ToString();ns.ToString()|]))
    for i in 1..4 do
        let trace = Array.zeroCreate<int64> traceLength
        let struct(output,_) = transform inputs 0 trace
        if not (output.AsSpan().SequenceEqual(reference.AsSpan())) then
            raise (InvalidDataException("Tracing changed the output."))
        Console.WriteLine("trace,"+i.ToString()+",0,"+String.Join(",",trace))
    reference

[<EntryPoint>]
let main (args:string[]) =
    try
        let compare = args.Length=3 && args.[0]="--compare-ranges"
        if not compare && args.Length<>2 then
            raise (ArgumentException("Expected [--compare-ranges] INPUT NEW_OUTPUT."))
        let inputs = [|readBuffer args.[args.Length-2]|]
        let result =
            if compare then compareTransforms inputs
            else
                let struct(data,_) = transform inputs 0 null
                data
        use file = File.Open(args.[args.Length-1],FileMode.CreateNew,FileAccess.Write)
        file.Write(result,0,result.Length)
        0
    with
    | :? ArgumentException | :? IOException | :? UnauthorizedAccessException | :? InvalidDataException as error ->
        Console.Error.WriteLine(error.Message)
        2
#else

let sample (inputs: byte[][]) =
    let mutable result = 0
    let before = GC.GetAllocatedBytesForCurrentThread()
    let start = Stopwatch.GetTimestamp()
    let status = Give.Generated.Arrays.Run(inputs, &result)
    let finish = Stopwatch.GetTimestamp()
    let allocated = GC.GetAllocatedBytesForCurrentThread() - before
    let ns = int64 (Math.Round(float (finish-start) * 1e9 / float Stopwatch.Frequency))
    struct (status, result, ns, allocated)

#if ARRAY_RANGES
// Diagnostic mode. All decisions, work and merging are in the emitted DLL.
// Collect overlap separately so timestamp stores stay out of the timer.
let compareRanges (inputs: byte[][]) =
    let mutable value = 0
    let trace = Array.zeroCreate<int64> 12
    let modes = [| 1; 2; 3; 4; 0 |]
    let warm = Array.init 52 (fun _ -> sample inputs)
    let rows = Array.zeroCreate<struct(int * int * int * int * int64 * int64)> (modes.Length * 48)
    let order = Random 379
    for round in 0..47 do
        order.Shuffle(modes)
        for i in 0..modes.Length-1 do
            let workers = modes.[i]
            let before = GC.GetAllocatedBytesForCurrentThread()
            let start = Stopwatch.GetTimestamp()
            let status =
                if workers=0 then Give.Generated.Arrays.Run(inputs,&value)
                else Give.Generated.Arrays.RunScheduled(inputs,&value,workers,null)
            let stop = Stopwatch.GetTimestamp()
            let allocated = GC.GetAllocatedBytesForCurrentThread() - before
            let ns = int64 (Math.Round(float (stop-start) * 1e9 / float Stopwatch.Frequency))
            rows.[round*modes.Length+i] <- struct(round,workers,status,value,ns,allocated)
    warm |> Array.iteri (fun i struct(status,result,ns,allocated) ->
        Console.WriteLine(String.Join(",", [|"auto"; i.ToString(); "0"; status.ToString();
                                             result.ToString(); ns.ToString(); allocated.ToString()|])))
    for struct(round,workers,status,result,ns,allocated) in rows do
        Console.WriteLine(String.Join(",", [|"call"; round.ToString(); workers.ToString(); status.ToString();
                                            result.ToString(); ns.ToString(); allocated.ToString()|]))
    for workers in modes do
        for probe in 1..4 do
            let status = Give.Generated.Arrays.RunScheduled(inputs,&value,workers,trace)
            Console.WriteLine(String.Join(",", [|"trace"; probe.ToString(); workers.ToString(); status.ToString();
                                                value.ToString(); String.Join(",",trace)|]))
#endif

[<EntryPoint>]
let main (args: string[]) =
    let measure = args.Length > 0 && args.[0] = "--measure"
#if ARRAY_RANGES
    let compare = args.Length > 0 && args.[0] = "--compare-ranges"
#else
    let compare = false
#endif
    let files = if measure || compare then args.[1..] else args
    try
        if files.Length < 1 || files.Length > 8 then
            raise (ArgumentException("Expected [--measure] FILE ... in entry parameter order."))
        if measure then
            // Compile the method on empty buffers without reading the payload.
            sample (Array.create files.Length [||]) |> ignore
        let inputs = Array.map readBuffer files
#if ARRAY_RANGES
        if compare then compareRanges inputs
#endif
        if measure then
            let samples = Array.init 5 (fun _ -> sample inputs)
            for struct (status, result, ns, allocated) in samples do
                Console.WriteLine(String.Join(",", [|status.ToString();result.ToString();ns.ToString();allocated.ToString()|]))
        elif not compare then
            let mutable result = 0
            let status = Give.Generated.Arrays.Run(inputs, &result)
            Console.WriteLine(String.Concat(status.ToString(), ",", result.ToString()))
        0
    with
    | :? ArgumentException | :? IOException | :? InvalidDataException | :? UnauthorizedAccessException as error ->
        Console.Error.WriteLine(error.Message)
        2
#endif
