using System.Runtime.InteropServices;
namespace Give.Generated;

public static unsafe class Numeric
{
#if ARRAY
    [DllImport("matched_leaf", EntryPoint = "run_array"), SuppressGCTransition]
    private static extern int ArrayRun(long* input, int count, long* value);

    public static int Run(long[] row, out long value)
    {
        fixed (long* p = row, v = &value)
            return ArrayRun(p, row.Length, v);
    }
#elif VALUES
    [StructLayout(LayoutKind.Sequential)]
    private struct Answer { public int Status; public long Value; }

    [DllImport("matched_leaf", EntryPoint = "run"), SuppressGCTransition]
    private static extern Answer ValueRun(long a, long b, long c, long d);

    public static int Run(long[] row, out long value)
    {
        if (row is not { Length: 4 }) { value = 0; return 5; }
        Answer result = ValueRun(row[0], row[1], row[2], row[3]);
        value = result.Value;
        return result.Status;
    }
#else
#error Missing transport
#endif
}
