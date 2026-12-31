using Monad.Runtime;

namespace RollingChecks;

internal static partial class Program
{
    private static void Ownership()
    {
        using var policy = CpuExecution.Limit(3);
        var options = new StreamOptions(3, 4, 80, 17, 384, 0);
        static bool Released(StreamInput item)
        {
            try { _ = item.Span.Length; return false; }
            catch (ObjectDisposedException) { return true; }
        }

        static StreamReport Run(IEnumerable<StreamInput> input, StreamOptions settings,
            CancellationToken token = default) =>
            OrderedStream.ExecuteOwned(input, settings, Copy, _ => 1, Copy, (_, value) => value.Length,
                value => value, token);

        foreach (var stage in new[] { "ok", "pull", "cancel", "observer", "oversize" })
        {
            using var token = new CancellationTokenSource();
            var items = new List<StreamInput>();
            int receipts = 0;
            bool closed = false;
            IEnumerable<StreamInput> Source()
            {
                try
                {
                    for (int i = 0; i < 33; i++)
                    {
                        if (i == 5 && stage == "pull") throw new IOException("pull");
                        int n = i == 5 && stage == "oversize" ? 18 : i % 3 == 0 ? 0 : 17;
                        var item = StreamInput.Copy(new byte[n]);
                        items.Add(item);
                        if (i == 5 && stage == "cancel") token.Cancel();
                        yield return item;
                    }
                }
                finally { closed = true; }
            }
            var test = options with
            {
                Observe = (length, tag, _) =>
                {
                    var current = items[receipts++];
                    Check(!Released(current) && current.Length == length && tag == 1, "Early release.");
                    if (receipts == 2 && stage == "observer") throw new IOException("observer");
                }
            };
            try
            {
                var report = Run(Source(), test, token.Token);
                Check(stage == "ok" && receipts == 33 && report.Count == receipts, "Missing stop.");
            }
            catch (IOException e) when (e.Message == stage) { }
            catch (InvalidDataException) when (stage == "oversize") { }
            catch (OperationCanceledException e) when (stage == "cancel" && e.CancellationToken == token.Token) { }
            Check(closed && items.TrueForAll(Released), $"Input leaked on {stage}.");
        }

        using var shared = StreamInput.Copy([1, 2]);
        try
        {
            Run([shared, shared], options);
            throw new InvalidOperationException("Accepted a second transfer of the same lease.");
        }
        catch (InvalidDataException) { }
        Check(Released(shared), "Repeated transfer leaked.");
        using var single = StreamInput.Copy(new byte[17]);
        try
        {
            Run([single], options with { ByteLimit = 95 });
            throw new InvalidOperationException("Reserved raw length instead of bucket capacity.");
        }
        catch (InvalidDataException) { }
        Check(!Released(single), "Preflight took ownership.");
        var small = Run([single], options with { ByteLimit = 96, Adaptive = true, GrainBytes = 1024 });
        Check(Released(single) && small is { PeakReservedBytes: 96, InlineKernels: 2, Queued: 0 },
            "Cold adaptive input should stay on the caller.");
    }
}
