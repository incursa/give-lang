using Monad.Computation;

partial class Program
{
    // No counter reads in either correctness mode. Keep all buffer setup
    // and JSON rendering outside the invocation windows.
    static void Sample(string route, byte[] wire, int n, bool prepared, bool candidate, bool collect)
    {
        object original = Argument(route, n);
        object[] input = [original];
        int answer = Answer(route, n);
        int count = !Identity(route) && n == 512 ? 1 : 8;
        bool identity = Identity(route);
        bool aliases = !candidate && route is CharId or BitId;
        long[] batches = new long[12];
        long start = collect ? GC.GetAllocatedBytesForCurrentThread() : 0;
        var package = EntryPackage.Read(wire);
        long read = collect ? GC.GetAllocatedBytesForCurrentThread() : 0;
        var runner = Bind(package, route);
        long bound = collect ? GC.GetAllocatedBytesForCurrentThread() : 0;
        void One()
        {
            object value = prepared ? runner.Run(input) : runner.RunChecked(input);
            Require(Number(route, value) == answer && ReferenceEquals(input[0], original), "wrong result");
            if (identity) Require(ReferenceEquals(value, original) == aliases, "wrong snapshot");
        }
        One();
        long first = collect ? GC.GetAllocatedBytesForCurrentThread() : 0;
        for (int b = 0; b < batches.Length; b++)
        {
            long before = collect ? GC.GetAllocatedBytesForCurrentThread() : 0;
            for (int i = 0; i < count; i++) One();
            if (collect) batches[b] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        var work = new { route, n, answer, prepared, count, calls = 1 + 12 * count, aliases };
        if (collect)
            Emit(new { work, read = read - start, bind = bound - read, first = first - bound, batches });
        else Emit(work);
    }

    static void Exercise(string folder, bool candidate, bool collect)
    {
        foreach (string route in Routes)
        {
            var data = File.ReadAllBytes(Path.Combine(folder, route + ".json"));
            int[] values = route switch
            {
                CharId => [Train], BitId => [1], IntId => [17], _ => [17, 512]
            };
            foreach (int n in values)
                foreach (bool prepared in new[] { true, false }) Sample(route, data, n, prepared, candidate, collect);
        }
    }
}
