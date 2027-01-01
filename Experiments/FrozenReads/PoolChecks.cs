// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using FrozenReads;
using FrozenResources;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

static partial class Program
{
    // Trusted producer simulates a sequence of bounded checked outputs.
    // No large owned byte value is passed into the language.
    private static byte[] Chunk(int value)
    {
        var source = "bytes main(int n){var x=ConcatBytes(Byte(n),Byte(n+10));" +
            string.Concat(Enumerable.Repeat("x=ConcatBytes(x,x);",15)) + "return x;}";
        var plan = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(source,"Chunk.gv"))).Scalar!;
        var chunk = (byte[])ScalarRunner.RunChecked(plan,value);
        Check(chunk.Length == 65536 && chunk.Select((x,i) => x == value + (i%2)*10).All(ok=>ok), "checked chunk");
        return chunk;
    }

    private static Blob CommitChunk(byte[] chunk, int length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int offset = 0; offset < length; offset += chunk.Length)
            hash.AppendData(chunk, 0, Math.Min(chunk.Length, length - offset));
        return new(length, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private sealed class Chunks(byte[] chunk, long length, Action? afterRead = null) : Stream
    {
        private long position;
        public byte[]? Exposed;
        public bool Closed;
        public override int Read(byte[] buffer, int offset, int count)
        {
            Check(count <= 65536, "bounded transfer");
            Exposed = buffer;
            int start = (int)(position % chunk.Length);
            int n = (int)Math.Min(length - position, Math.Min(12345, Math.Min(chunk.Length - start,count)));
            chunk.AsSpan(start,n).CopyTo(buffer.AsSpan(offset));
            position += n;
            afterRead?.Invoke();
            return n;
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void SetLength(long length) => throw new NotSupportedException();
        public override void Flush() { }
    }

    private static ExternalBytes Reader(ScalarPlan plan, Blob blob, int start = 0, int? count = null)
    {
        var (manifest, key) = FrozenManifest.DescribeBlob(blob, ExternalBytes.TypeId, start, count ?? blob.Length);
        var wire = ExternalBytes.Bind(plan, manifest, [key]);
        return Read(wire);
    }

    private static void PoolChecks()
    {
        var first = Chunk(65);
        var second = Chunk(66);
        var changed = Chunk(67);
        var a = CommitChunk(first, 4*MiB);
        var b = CommitChunk(second, 16*MiB);
        var c = CommitChunk(changed, 4*MiB);
        var index = Compile("bytes t; int i;", "return q.t[q.i];");
        var count = Compile("bytes", "return ByteCount(q);");
        var alternate = Compile("bytes", "return q[^1];");
        ExternalBytes[] Readers(Blob small) => [Reader(index,small), Reader(count,small),
            Reader(index,b), Reader(count,b), Reader(alternate,b,16*MiB-1,1)];
        var readers = Readers(a);
        string pin = SharedPool.Commitment(readers);
        const long referenced = 40L*MiB+1;
        var exact = new PoolBudget(5,5,2,referenced,16*MiB,20*MiB,20*MiB,20*MiB,0,0);
        static Stream Never(Blob _) => throw new Exception("unexpected stream request");
        Reject<InvalidDataException>(() => SharedPool.Build([..readers.Reverse()],pin,Never,exact));
        Reject<InvalidDataException>(() => Reader(count,b,1,16*MiB));
        foreach (var lower in new[] { exact with {Plans=4}, exact with {Bindings=4}, exact with {Blobs=1},
            exact with {Referenced=referenced-1}, exact with {PerBlob=16*MiB-1},
            exact with {Stored=20*MiB-1}, exact with {BuildBytes=20*MiB-1}, exact with {Overlap=20*MiB-1} })
            Reject<ResidencyException>(() => SharedPool.Build(readers,pin,Never,lower));
        var opens = new List<Chunks>();
        Stream Open(Blob blob)
        {
            var stream = new Chunks(blob == a ? first : blob == b ? second :
                blob == c ? changed : throw new Exception("unknown"),blob.Length);
            opens.Add(stream);
            return stream;
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        var pool = SharedPool.Build(readers,pin,Open,exact);
        long allocated = GC.GetAllocatedBytesForCurrentThread()-before;
        Check(allocated < 21*MiB && opens.Count == 2 && opens.All(s => s.Closed), "one backing per blob");
        Check(pool.Cost == new PoolCost(5,5,2,referenced,20*MiB,20*MiB,20*MiB,0,0),"initial cost");
        foreach (var opened in opens) Array.Clear(opened.Exposed!);
        Array.Clear(first);
        Array.Clear(second);
        foreach (int site in new[]{0,2})
        {
            int n = (int)(site == 0 ? a.Length : b.Length);
            var table = pool[site].Table(0);
            Check(ReferenceEquals(table,pool[site+1].Table(0)), "same handle");
            Check((int)pool[site+1].Run([]) == n && (int)pool[site+1].RunChecked([]) == n, "count");
            Check((int)pool[site].Run([n-1]) == 75+site/2 && (int)pool[site].RunChecked([0]) == 65+site/2, "ends");
            Reject<ArgumentOutOfRangeException>(() => pool[site].RunChecked([n]));
            Reject<ArgumentOutOfRangeException>(() => pool[site].Run([n]));
            Reject<InvalidDataException>(() => table.Bytes.Retain());
            var owned = table.Bytes.Slice(0,MiB).Retain();
            owned[0]=0;
            Check(table.Bytes.ByteAt(0)==65+site/2, "detached");
        }
        Check((int)pool[4].RunChecked([])==76,"last byte window");
        var empty = new[]{Reader(count, b, 16*MiB, 0)};
        var emptyBudget = new PoolBudget(Referenced:0,BuildBytes:0,Stored:16*MiB);
        Reject<ResidencyException>(() => SharedPool.Build(empty,SharedPool.Commitment(empty),Never,
            emptyBudget with {Stored=16*MiB-1},pool));
        var emptyWindow = SharedPool.Build(empty,SharedPool.Commitment(empty),Never,emptyBudget,pool);
        Check((int)emptyWindow[0].Run([])==0 && emptyWindow.Cost.Stored==16*MiB,"empty view backing");
        var same = SharedPool.Build(readers,pin,Never,exact with {BuildBytes=0},pool);
        Check(ReferenceEquals(same[0],pool[0]) && same.Cost.BuildBytes==0,"no-op rebuild");
        var edited = Readers(c);
        string nextPin = SharedPool.Commitment(edited);
        var transition = exact with {BuildBytes=4*MiB, Overlap=24*MiB, RetiredBytes=4*MiB, Invalidations=2};
        Reject<InvalidDataException>(() => SharedPool.Build(edited,pin,Never,transition,pool));
        foreach (var lower in new[] {transition with {BuildBytes=4*MiB-1}, transition with {Overlap=24*MiB-1},
            transition with {RetiredBytes=4*MiB-1},transition with {Invalidations=1}})
            Reject<ResidencyException>(() => SharedPool.Build(edited,nextPin,Never,lower,pool));
        foreach (int extra in new[]{-1,0,1})
            Reject<InvalidDataException>(() => SharedPool.Build(edited,nextPin,
                blob => new Chunks(extra==0 ? first : changed,blob.Length+extra),transition,pool));
        using var cancel = new CancellationTokenSource();
        var interrupted = new Chunks(changed,c.Length,cancel.Cancel);
        Reject<OperationCanceledException>(() => SharedPool.Build(edited,nextPin,_=>interrupted,
            transition,pool,cancel.Token));
        Check(interrupted.Closed, "cancel closes provider");
        var next = SharedPool.Build(edited,nextPin,Open,transition,pool);
        Check(opens.Count==3 && next.Cost == new PoolCost(5,5,2,referenced,20*MiB,4*MiB,24*MiB,4*MiB,2)
            && ReferenceEquals(next[2],pool[2]) && !ReferenceEquals(next[0],pool[0]),"edit");
        var codeEdit = (ExternalBytes[])edited.Clone();
        codeEdit[3] = Reader(alternate,b);
        var revised = SharedPool.Build(codeEdit,SharedPool.Commitment(codeEdit),Never,
            exact with {BuildBytes=0,Invalidations=1},next);
        Check(ReferenceEquals(revised[3].Table(0),next[2].Table(0)) &&
            (int)revised[3].Run([])==76 && (int)next[3].Run([])==16*MiB,"reader-only edit");
        var last = new[]{codeEdit[0]};
        Reject<ResidencyException>(()=>SharedPool.Build(last,SharedPool.Commitment(last),Never,
            exact with {BuildBytes=0,RetiredBytes=16*MiB,Invalidations=3},revised));
        var trimmed = SharedPool.Build(last,SharedPool.Commitment(last),Never,
            exact with {BuildBytes=0,RetiredBytes=16*MiB,Invalidations=4},revised);
        Check(trimmed.Cost.Stored==4*MiB && trimmed.Cost.RetiredBytes==16*MiB,"removal");
        Parallel.For(0,2048,new ParallelOptions {MaxDegreeOfParallelism=4},i=>{
            int delta = (i%2)*10;
            Check((int)pool[0].RunChecked([i])==65+delta && (int)next[0].Run([i])==67+delta &&
                (int)revised[2].RunChecked([i])==66+delta && (int)trimmed[0].Run([i])==67+delta,"active generation");
        });
        Console.WriteLine(JsonSerializer.Serialize(new {a,b,c,pin,nextPin,
            readers=readers.Select(r=>r.Pin),edited=edited.Select(r=>r.Pin),allocated,
            initial=pool.Cost,update=next.Cost,parallelReads=8192,rejections}));
        Console.WriteLine("PASS shared frozen bytes");
    }
}
