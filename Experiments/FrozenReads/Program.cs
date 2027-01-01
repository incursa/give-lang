// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text.Json;
using FrozenReads;
using FrozenResources;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;
using Bcl = Monad.Runtime.Library;

static partial class Program
{
    private static int comparisons, rejections;
    private const int MiB = 1 << 20;
    private static readonly ReadBudget Default = new(new());
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action run, string part = "") where T : Exception
    {
        try { run(); }
        catch (T e) when (e.Message.Contains(part, StringComparison.Ordinal)) { rejections++; return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} {part}");
    }

    private static ScalarPlan Compile(string input, string body, string output = "int")
    {
        string source = input == "bytes" ? $"{output} main(bytes q){{{body}}}" :
            $"record Query{{{input}}} {output} main(Query q){{{body}}}";
        var bound = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(source, "Table.gv")));
        return bound.Scalar ?? throw new InvalidOperationException(source + " " + string.Join(" ", bound.Diagnostics));
    }

    private static (FrozenManifest Manifest, FrozenRef[] Refs) Freeze(byte[] value, Window[] windows,
        Stream payload, string? identity = null)
    {
        var store = FrozenStore.Freeze([value], windows, new());
        return FrozenManifest.Build(store, Enumerable.Repeat(identity ?? ExternalBytes.TypeId, windows.Length).ToArray(), payload);
    }

    private static ExternalBytes Read(byte[] document) => ExternalBytes.Read(document, ExternalBytes.Hash(document));

    private sealed record Result(object? Value, Type? Error = null, string? Message = null, ScalarFailure? Failure = null);

    private static Result Observe(Func<object> run)
    {
        try { return new(run()); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure)
        {
            return new(null, e.GetType(), e.Message, failure);
        }
    }

    private static void Same(Result expected, Func<object> run, string label)
    {
        var actual = Observe(run);
        Check(expected == actual, $"{label} expected {expected}, got {actual}");
        comparisons++;
    }

    private static void Differential()
    {
        const string fields = "bytes data; int i; int j;";
        var cases = new (string Expression, Func<ByteWindow, int, int, int> Read)[]
        {
            ("ByteCount(q.data)", (v,i,j) => v.Count),
            ("ByteAt(q.data,q.i)", (v,i,j) => v.ByteAt(i)),
            ("q.data[q.i]", (v,i,j) => v.Index(new(i))),
            ("q.data[^q.i]", (v,i,j) => v.Index(new(i,true))),
            ("ByteCount(Slice(q.data,q.i,q.j))", (v,i,j) => v.Slice(i,j).Count),
            ("ByteCount(q.data[q.i..q.j])", (v,i,j) => v.Range(new(i),new(j)).Count),
            ("ByteCount(q.data[^q.i..q.j])", (v,i,j) => v.Range(new(i,true),new(j)).Count),
            ("ByteCount(q.data[q.i..^q.j])", (v,i,j) => v.Range(new(i),new(j,true)).Count),
            ("ByteCount(q.data[^q.i..^q.j])", (v,i,j) => v.Range(new(i,true),new(j,true)).Count),
            ("ByteCount(q.data[..^q.i])", (v,i,j) => v.Range(last:new(i,true)).Count),
            ("ByteCount(q.data[q.i..])", (v,i,j) => v.Range(new(i)).Count),
            ("q.data[q.i..q.j][^1]", (v,i,j) => v.Range(new(i),new(j)).Index(new(1,true))),
            ("ByteAt(q.data[q.i..q.j],0)", (v,i,j) => v.Range(new(i),new(j)).ByteAt(0)),
            ("if(q.j==0){7}else{q.data[q.i]}", (v,i,j) => j == 0 ? 7 : v.Index(new(i)))
        };
        foreach (var (expr, read) in cases)
        {
            var plan = Compile(fields, $"return {expr};");
            foreach (int n in new[] { 0, 1, 7, 256 })
            {
                var bytes = Enumerable.Range(0, n).Select(i => (byte)(255 - i)).ToArray();
                using var payload = new MemoryStream();
                var (model, uses) = Freeze([9, ..bytes, 17], [new(0, 1, n)], payload);
                var info = Read(ExternalBytes.Bind(plan, model, uses));
                payload.Position = 0;
                var linked = info.Load(payload, Default);
                var view = linked.Table(0).Bytes;
                int[] distances = [int.MinValue, -1, 0, 1, 2, n-1, n, n+1, int.MaxValue];
                foreach (int i in distances.Distinct())
                foreach (int j in distances.Distinct())
                {
                    var request = new PublishedRecord("Query", new Dictionary<string, object>
                        { ["data"] = bytes, ["i"] = i, ["j"] = j });
                    var expected = Observe(() => ScalarRunner.RunChecked(plan, request));
                    string label = $"{expr} for {n},{i},{j}";
                    Same(expected, () => ScalarRunner.Run(plan, request), "ordinary " + label);
                    Same(expected, () => linked.RunChecked([i,j]), "checked " + label);
                    Same(expected, () => linked.Run([i,j]), "guided " + label);
                    Same(expected, () => read(view, i, j), "handle " + label);
                }
            }
        }
        // Check recoverable error codes and demand order with the actual plan engine.
        foreach (var (expression, code) in new (string, int)[]
        {
            ("ByteAt(q.data,q.i)",5), ("q.data[q.i]",3), ("q.data[^0]",3),
            ("q.data[q.i..q.j][0]",3), ("q.data[q.i]+1/q.j",3),
            ("1/q.j+q.data[q.i]",2), ("q.data[q.i+2147483647]",1),
            ("Require(0,q.data[q.i])",4), ("if(q.j==0){9}else{q.data[q.i]}",0)
        })
        {
            var plan = Compile(fields, $"return Attempt({expression});", "IntResult");
            using var payload = new MemoryStream();
            var (manifest, uses) = Freeze([23], [new(0,0,1)], payload);
            var doc = ExternalBytes.Bind(plan, manifest, uses);
            payload.Position = 0;
            var linked = Read(doc).Load(payload, Default);
            var request = new PublishedRecord("Query", new Dictionary<string, object>
                { ["data"] = new byte[]{23}, ["i"] = 1, ["j"] = 0 });
            var expected = Observe(() => ScalarRunner.RunChecked(plan, request));
            Check(expected.Value is PublishedResult outcome && outcome.Error == code, $"{expression} {expected}");
            Same(expected, () => linked.RunChecked([1,0]), expression);
            Same(expected, () => linked.Run([1,0]), expression);
        }
    }

    private static void Integrity()
    {
        var plan = Compile("bytes first; bytes second;", "return q.first[0]*256+q.second[0];");
        using var payload = new MemoryStream();
        var (manifest, uses) = Freeze([11,22], [new(0,0,1),new(0,1,1)], payload);
        var doc = ExternalBytes.Bind(plan, manifest, uses);
        string pin = ExternalBytes.Hash(doc);
        var info = ExternalBytes.Read(doc, pin);
        Reject<InvalidDataException>(() => ScalarPlan.Read(doc));
        try { _ = PlanDocument.Read(doc); throw new InvalidOperationException("Plan reader accepted resource binding"); }
        catch (Exception e) when (e is JsonException or InvalidDataException) { rejections++; }
        Reject<InvalidDataException>(() => EntryPackage.Read(doc));
        foreach (var profile in Enum.GetValues<ModelProfile>())
        {
            Reject<InvalidDataException>(() => ModelText.Read(doc, profile));
            Reject<InvalidDataException>(() => CompactModel.Read(doc, profile));
        }
        Reject<InvalidDataException>(() => FrozenManifest.Read(new MemoryStream(doc),pin));
        Reject<InvalidDataException>(() => ExternalBytes.Read(doc, ""));
        Reject<InvalidDataException>(() => Read(doc[..^1]), "length");
        Reject<InvalidDataException>(() => Read([..doc,0]), "length");
        foreach (int n in new[] { 0, -1, ExternalBytes.MaxBindings+1, int.MaxValue })
        {
            var bad = doc.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(bad,n);
            Reject<InvalidDataException>(() => Read(bad), "bindings");
        }
        foreach (int offset in new[] { 4, 8 })
        {
            var bad = doc.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(offset),int.MaxValue);
            Reject<InvalidDataException>(() => Read(bad), "extent");
        }
        foreach (var (fromEnd, diagnostic) in new[] { (1,"identity"), (64,"missing"), (129,"identity") })
        {
            var bad = doc.ToArray();
            bad[^fromEnd] ^= 1;
            Reject<InvalidDataException>(() => ExternalBytes.Read(bad,pin), "digest");
            Reject<InvalidDataException>(() => Read(bad), diagnostic);
        }
        var other = Freeze([11,22], [new(0,0,1),new(0,1,1)], Stream.Null, new string('a',64));
        Reject<InvalidDataException>(() => ExternalBytes.Bind(plan,other.Manifest,other.Refs), "identity");
        Reject<InvalidDataException>(() => ExternalBytes.Bind(plan,manifest,[uses[0],uses[0]]), "Unbound");
        Reject<InvalidDataException>(() => ExternalBytes.Bind(plan,manifest,[uses[0]]), "needs 2");
        var changedQuery = Compile("bytes first; bytes second;", "return q.first[0]*256-q.second[0];");
        var changedDoc = ExternalBytes.Bind(changedQuery,manifest,uses);
        Reject<InvalidDataException>(() => ExternalBytes.Read(changedDoc,pin), "digest");
        var revised = Read(changedDoc).Load(new MemoryStream(payload.ToArray()),Default);
        Check((int)revised.RunChecked([]) == 11*256-22, "newly pinned reader");
        var swapped = ExternalBytes.Bind(plan,manifest,[uses[1],uses[0]]);
        Reject<InvalidDataException>(() => ExternalBytes.Read(swapped,pin), "digest");
        var replacement = Read(swapped);
        var raw = payload.ToArray();
        var linked = info.Load(new MemoryStream(raw),Default);
        doc.AsSpan().Clear();
        raw[1] ^= 1;
        Reject<InvalidDataException>(() => info.Verify(new MemoryStream(raw)), "digest");
        Reject<InvalidDataException>(() => info.Load(new MemoryStream(raw),Default), "digest");
        Check((int)linked.Run([]) == 11*256+22, "mutable aliases");
        Check((int)replacement.Load(new MemoryStream(payload.ToArray()),Default).RunChecked([]) == 22*256+11, "new pin");
        using var update = new MemoryStream();
        var next = Freeze([11,23], [new(0,0,1),new(0,1,1)], update);
        var edited = ExternalBytes.Bind(plan,next.Manifest,next.Refs);
        Reject<InvalidDataException>(() => ExternalBytes.Read(edited,pin),"digest");
        Reject<InvalidDataException>(() => Read(edited).Load(new MemoryStream(payload.ToArray()),Default),"digest");
        update.Position=0;
        Check((int)Read(edited).Load(update,Default).Run([]) == 11*256+23, "independent replacement");
        Reject<OperationCanceledException>(() => linked.Run([], new(true)));
        Reject<OperationCanceledException>(() => info.Load(payload,Default,new(true)));
        Reject<ArgumentException>(() => linked.RunChecked([1]), "Expected 0");
        Check((int)linked.RunChecked([]) == 11*256+22, "retry after cancellation");

        var (one, keys) = Freeze([1],[new(0,0,1)], Stream.Null);
        foreach (string expr in new[] {"Length(Hex(q))", "ByteCount(Retain(q[..]))",
                     "ByteCount(ReplaceByte(q,0,3))", "if(ByteCount(q)==1){7}else{Length(Hex(q))}"})
        {
            var unsupported = Compile("bytes", $"return {expr};");
            Reject<InvalidDataException>(() => ExternalBytes.Bind(unsupported,one,keys), "slot");
            // A reader must enforce the same restrictions on a hand-assembled,
            // correctly pinned document, even when the offending value is dormant.
            byte[] good = ExternalBytes.Bind(Compile("bytes","return ByteCount(q);"),one,keys);
            int oldLength = BinaryPrimitives.ReadInt32LittleEndian(good.AsSpan(4));
            var bytes = System.Text.Encoding.UTF8.GetBytes(unsupported.Write());
            byte[] replaced = [..good[..12],..bytes,..good[(12+oldLength)..]];
            BinaryPrimitives.WriteInt32LittleEndian(replaced.AsSpan(4),bytes.Length);
            Reject<InvalidDataException>(() => Read(replaced), "slot");
        }
        var escape = Compile("bytes","return q;","bytes");
        Reject<InvalidDataException>(() => ExternalBytes.Bind(escape,one,keys), "output");
    }

    private static byte Octet(int i) => (byte)((i * 73) ^ (i >> 13) ^ 251);

    private static long Scan(ByteWindow view, int iterations)
    {
        long sum = 0;
        for (int i = 0; i < iterations; i++)
        {
            int offset = (int)((long)i * 65537 % view.Count);
            int value = view.Slice(offset, 1).Index(new(1, true));
            if (value != Octet(offset)) throw new InvalidOperationException("Window value");
            sum += value;
        }
        return sum;
    }

    private static long Invoke(ExternalBytes.Linked reader, int iterations, int length)
    {
        long sum = 0;
        for (int i = 0; i < iterations; i++)
        {
            int offset = (int)((long)i * 65537 % length);
            int value = (int)((i & 1) == 0 ? reader.Run([offset,0,1]) : reader.RunChecked([offset,0,1]));
            if (value != Octet(offset)) throw new InvalidOperationException("Checked lookup value");
            sum += value;
        }
        return sum;
    }

    private static void Limits()
    {
        var accepted = new byte[MiB];
        var excess = new byte[MiB+1];
        var ordinary = Compile("bytes","return ByteCount(q);");
        Check(Bcl.MaxUnits == MiB && TextConstants.MaxBodyBytes == MiB &&
            TextConstants.MaxPackageBytes == 8*MiB, "unexpected base limits");
        Check(Bcl.ByteCount(accepted) == MiB && new ByteConstant(accepted).Length == MiB &&
            !ReferenceEquals(accepted, Bcl.Validate(accepted)), "ordinary ownership");
        Check((int)ScalarRunner.RunChecked(ordinary,accepted) == MiB, "ordinary exact boundary");
        const string error = "Value exceeds 1048576 units.";
        Reject<InvalidDataException>(() => Bcl.Validate(excess), error);
        Reject<InvalidDataException>(() => Bcl.ByteCount(excess), error);
        Reject<InvalidDataException>(() => Bcl.ConcatBytes(accepted,[1]), error);
        Reject<InvalidDataException>(() => ScalarRunner.Run(ordinary,excess), error);
        Reject<InvalidDataException>(() => ScalarRunner.RunChecked(ordinary,excess), error);
        Reject<InvalidDataException>(() => new ByteConstant(excess), "Byte constant exceeds");
        var literal = new ScalarPlan(Plan.Create([new Activity(1, Form.Constant, "Bytes", "bytes",
            [], [], []) { Bytes = new ByteConstant([255, 7]) }], 1));
        string original = literal.Write();
        var replay = ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(original));
        Check(replay.Version == ScalarPlan.BytesSchema && original == replay.Write(), "literal reader drift");
        var published = (byte[])ScalarRunner.RunChecked(replay);
        published[0] = 2;
        Check(((byte[])ScalarRunner.Run(replay))[0] == 255, "inline publication");
        Reject<InvalidDataException>(() => ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(
            original.Replace(ScalarPlan.BytesSchema, ScalarPlan.CharacterSchema))), "version");
        using var payload = new MemoryStream();
        var (model, refs) = Freeze(excess, [new(0,0,excess.Length)], payload);
        var document = ExternalBytes.Bind(ordinary,model,refs);
        payload.Position=0;
        var table = Read(document).Load(payload,Default);
        Check((int)table.RunChecked([]) == MiB+1 && (int)table.Run([]) == MiB+1, "read-only byte parameter");
        Reject<InvalidDataException>(() => table.Table(0).Bytes.Retain(), error);
        Reject<InvalidDataException>(() => ScalarRunner.RunChecked(ordinary,excess), error);
    }

    private static void Large(int length)
    {
        const string inputs = "bytes data; int i; bytes alias; int j; int op;";
        var plan = Compile(inputs, """
            var src=if(q.op==1){q.data}else{q.alias};
            return if(q.op==0){ByteCount(src)}
              else{if(q.op==1){ByteAt(src,q.i)}
              else{if(q.op==2){src[q.i]}
              else{if(q.op==3){src[^q.i]}
              else{if(q.op==4){ByteCount(src[q.i..q.j])}
              else{if(q.op==5){src[q.i..^q.j][^1]}else{7}}}}}};
            """);
        byte[] input = new byte[length];
        for (int i = 0; i < length; i++) input[i] = Octet(i);
        using var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.DeleteOnClose);
        var (model, uses) = Freeze(input,[new(0,0,length),new(0,0,length)],file);
        Array.Clear(input);
        var document = ExternalBytes.Bind(plan,model,uses);
        string pin = ExternalBytes.Hash(document);
        var info = ExternalBytes.Read(document,pin);
        Check(file.Length == length && model.ReferenceCount == 1 &&
            info.StoredBytes == length && info.ReferencedBytes == 2L*length &&
            info.IntegerCount == 3 && info.BindingCount == 2 && document.Length < 65536, "unexpected storage");
        file.Position=0;
        info.Verify(file);
        file.Position=0;
        var exact = new ReadBudget(new(length, 1, length), 2, length*2L);
        foreach (var budget in new[] { exact with { MaxBindings=1 }, exact with { MaxReferencedBytes=length*2L-1 },
            exact with { Storage = new(length-1) }, exact with { Storage = new(length,1,length-1) },
            exact with { Storage = new(length,0) } })
        {
            Reject<ResidencyException>(() => info.Load(file,budget), "Host permits");
            Check(file.Position == 0, "quota touched payload");
        }
        long start = GC.GetAllocatedBytesForCurrentThread();
        var linked = info.Load(file,exact);
        long loadBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(loadBytes < length + MiB && ReferenceEquals(linked.Table(0), linked.Table(1)), "duplicate table");
        var table = linked.Table(0).Bytes;
        Check(table.Count == length && linked.Table(1).Identity == uses[0], "binding");
        var selected = table.Range(new(1),new(MiB+1)).Retain();
        Check(selected.Length == MiB && selected[0] == Octet(1), "exact publication");
        selected[0] ^= 1;
        Check(table.ByteAt(1) == Octet(1), "mutable output");
        Reject<InvalidDataException>(() => table.Retain(), "Value exceeds 1048576 units.");
        Reject<InvalidDataException>(() => table.Slice(0,MiB+1).Retain(), "Value exceeds 1048576 units.");
        Reject<ArgumentOutOfRangeException>(() => table.Slice(length,1).Retain());

        foreach (var (i,j,op) in new (int,int,int)[]
        {
            (-1,0,0),(int.MaxValue,int.MinValue,6),(0,0,1),(length-1,0,1),
            (length,0,1),(-1,0,1),(length,0,2),(int.MinValue,0,2),(MiB+1,0,2),
            (0,0,3),(1,0,3),(int.MinValue,0,3),(length,0,3),
            (0,length,4),(length,length,4),(MiB,length,4),(length,0,4),
            (0,0,5),(length,0,5),(length-1,1,5),(1,int.MinValue,5)
        })
        {
            Result expected = Observe(() => op switch
            {
                0 => length,
                1 when (uint)i >= length => throw new InvalidDataException("Byte index out of range."),
                1 => Octet(i),
                2 when (uint)i >= length => throw new ArgumentOutOfRangeException("start"),
                2 => Octet(i),
                3 when i <= 0 || i > length => throw new ArgumentOutOfRangeException("start"),
                3 => Octet(length-i),
                4 when i < 0 || i > j || j > length => throw new ArgumentOutOfRangeException("start"),
                4 => j-i,
                5 when i < 0 || j < 0 || j > length || i >= length-j => throw new ArgumentOutOfRangeException("start"),
                5 => Octet(length-j-1),
                _ => 7
            });
            Same(expected, () => linked.Run([i,j,op]), "large guided");
            Same(expected, () => linked.RunChecked([i,j,op]), "large checked");
        }
        if (length == 16 * MiB)
        {
            ScalarPlan Wide(int count) => Compile(string.Concat(Enumerable.Range(0,count).Select(n => $"bytes f{n};")),
                "return ByteCount(q.f0);");
            var repeated = Enumerable.Repeat(uses[0],64).ToArray();
            var full = Read(ExternalBytes.Bind(Wide(64),model,repeated));
            Check(full.ReferencedBytes == ExternalBytes.MaxReferencedBytes, "exact structural cap");
            file.Position = 0;
            Reject<ResidencyException>(() => full.Load(file, Default), "referenced bytes");
            var all = full.Load(file, new(new(),64,1L<<30));
            Check((int)all.RunChecked([]) == length && Enumerable.Range(1,63).All(i =>
                ReferenceEquals(all.Table(i),all.Table(0))), "64 aliases");
            Reject<InvalidDataException>(() => ExternalBytes.Bind(Wide(65),model,[..repeated,uses[0]]), "Binding 64");
        }

        file.SetLength(0);
        Scan(table,1024);
        start = GC.GetAllocatedBytesForCurrentThread();
        long sum = Scan(table,1<<20);
        long scanBytes = GC.GetAllocatedBytesForCurrentThread()-start;
        Invoke(linked,128,length);
        start = GC.GetAllocatedBytesForCurrentThread();
        long dynamicSum = Invoke(linked,8192,length);
        long invokeBytes = GC.GetAllocatedBytesForCurrentThread()-start;
        Check(scanBytes < 4096 && invokeBytes < 8192L*8192, "per-lookup copy");
        Parallel.For(0,4096,new ParallelOptions { MaxDegreeOfParallelism=4 }, i =>
        {
            int pos = length-1-i;
            if ((int)linked.Run([pos,0,2]) != Octet(pos) || (int)linked.RunChecked([i+1,0,3]) != Octet(pos))
                throw new InvalidOperationException("concurrent frame mismatch");
        });
        Console.WriteLine(JsonSerializer.Serialize(new { length, documentBytes=document.Length, pin,
            modelPin=model.Pin, tableId=uses[0].Id, info.ReferencedBytes, loadBytes, scanBytes, sum,
            reads=8192, invokeBytes, dynamicSum, parallelReads=8192 }));
    }

    public static void Main(string[] args)
    {
        if (args is ["--pool"]) { PoolChecks(); return; }
        Differential();
        Integrity();
        Limits();
        Large(4*MiB+257);
        Large(16*MiB);
        Console.WriteLine($"PASS {comparisons} comparisons and {rejections} refusals");
    }
}
