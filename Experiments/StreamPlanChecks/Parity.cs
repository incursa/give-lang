// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.Runtime;
using Monad.StreamExecution;

namespace StreamPlanChecks;

internal static class Parity
{
    // Deliberately different manifest and stage order. The scalar method uses
    // normal array snapshots, async effects and one invocation per item.
    private delegate Task<int> Scalar(byte[] input, Func<byte[], byte[]> project,
        Func<byte[], byte[]> transform, Func<byte[], CancellationToken, Task<int>> decide,
        Func<int, byte[], CancellationToken, Task<int>> commit, CancellationToken token);
    private delegate StreamReport Owned(IEnumerable<StreamInput> input, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform,
        BufferCommit commit, CancellationToken token);
    private delegate StreamReport Stream(IEnumerable<byte[]> input, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform,
        BufferCommit commit, CancellationToken token);

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Stream execution parity failed.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid binding or export accepted.");
    }

    internal static void Verify(LibraryProject project, Plan direct)
    {
        var analysis = DataCompiler.AnalyzeLibrary(project.Tree, project.Exports, project.ClrImports);
        var exports = analysis.Functions;
        byte[] Emit(string name) => Cil.Emit("StreamProbe", "Example.Probe", exports, name);
        Reject(() => Emit("Unknown"));
        foreach (string suffix in new[] { "Stream", "Decisions", "Owned" })
        {
            string name = "Encode" + suffix;
            var extra = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(
                $"int {name}(int v) {{ return v; }}"), [name]);
            Check(extra.Diagnostics.IsEmpty);
            Reject(() => Cil.Emit("Overlap", "Example.Probe", exports.Add(extra.Functions.Single()), "Encode"));
        }
        var image = Emit("Encode");
        Check(image.SequenceEqual(Emit("Encode")));
        var api = Assembly.Load(image).GetType("Example.Probe", true)!;
        var scalar = api.GetMethod("Encode")!.CreateDelegate<Scalar>();
        var stream = api.GetMethod("EncodeStream")!.CreateDelegate<Stream>();
        var data = Enumerable.Range(0, 259).Select(i => new byte[] { (byte)(i % 11), (byte)i }).ToArray();
        var options = new StreamOptions(2, 7, 512, 16, 1024, 1);
        var keys = new HashSet<byte>();
        var log = new List<(int, string)>();
        int Remember(ReadOnlySpan<byte> bytes) => keys.Add(bytes[0]) ? 0 : int.MinValue;
        int Commit(int tag, ReadOnlySpan<byte> bytes)
        {
            log.Add((tag, Convert.ToHexString(bytes)));
            return log.Count * 3;
        }
        int receipt = 0;
        foreach (var row in data)
            receipt = scalar(row, b => [b[0]], b => [b[1], b[0]],
                (b, _) => Task.FromResult(Remember(b)), (tag, b, _) => Task.FromResult(Commit(tag, b)),
                default).GetAwaiter().GetResult();
        var expected = log.ToArray();
        Check(expected.Length == data.Length && expected.Count(x => x.Item1 == 1) == 11);
        var projection = new BufferOperation(1, 0, 1, (b, dst) => { dst[0] = b[0]; return 1; });
        var transform = new BufferOperation(2, 0, 1, (b, dst) => { dst[0] = b[1]; dst[1] = b[0]; return 2; });
        void VerifyResult(StreamReport result)
        {
            Check(result.LastReceipt == receipt && result.Count == data.Length && result.Transformed == 11 &&
                log.SequenceEqual(expected));
            keys.Clear();
            log.Clear();
        }
        keys.Clear();
        log.Clear();
        VerifyResult(stream(data, options, projection, Remember, transform, Commit, default));
        VerifyResult(stream(data, options with { Rolling = true }, projection, Remember, transform, Commit, default));
        var owned = api.GetMethod("EncodeOwned")!.CreateDelegate<Owned>();
        VerifyResult(owned(data.Select(d => StreamInput.Copy(d)), options, projection, Remember, transform, Commit, default));
        Check(stream([], options, projection, Remember, transform, Commit, default).LastReceipt == null);

        // This independently authored body uses nonzero for a new key.
        var wire = PlanDocument.Write([new("Direct", direct)]);
        var plan = PlanDocument.Read(Encoding.UTF8.GetBytes(wire)).Single().Plan;
        var kernels = new Dictionary<string, BufferOperation>
            { ["host.Key"] = projection, ["host.Filter"] = transform };
        var mark = new OrderedProvider<BufferDecision>("host.Mark", "state", keys,
            b => Remember(b) == 0 ? -7 : 0);
        var send = new OrderedProvider<BufferCommit>("host.Send", "sink", log, Commit);
        VerifyResult(StreamBinding.Run(plan, data, options, kernels, mark, send));
        VerifyResult(StreamBinding.Run(plan, data, options with { Rolling = true }, kernels, mark, send));
        VerifyResult(StreamBinding.RunOwned(plan, data.Select(d => StreamInput.Copy(d)), options, kernels, mark, send));
        Reject(() => StreamBinding.Run(plan, data, options, kernels, mark, send with { Owner = keys }));
        Reject(() => StreamBinding.Run(plan, data, options, kernels, mark with { Resource = "other" }, send));
        VerifyResult(StreamBinding.Run(plan, data, options with { Rolling = true }, kernels, mark, send));
        VerifyResult(StreamBinding.RunOwned(plan, data.Select(d => StreamInput.Copy(d)), options, kernels, mark, send));
        Reject(() => StreamBinding.Run(plan, data, options, kernels, mark, send with { Name = "other" }));
        kernels.Remove("host.Filter");
        Reject(() => StreamBinding.Run(plan, data, options, kernels, mark, send));
        Check(log.Count == 0 && keys.Count == 0);
        Console.WriteLine("PASS scalar CIL, generated stream and independent plan matched 259 payloads and the final receipt.");
    }
}
