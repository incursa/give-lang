using System.Runtime.InteropServices;

namespace AsyncBench;

internal static class Program
{
    // Checks.cs uses this identical supplier fixture from the AsyncBench program.
    internal static string Body(int units) => units switch
    {
        10 => """{"rate":13}""",
        20 => """{"rate":11}""",
        _ => throw new InvalidOperationException("Unexpected supplier request.")
    };

    static async Task Main(string[] args)
    {
        if (args.Length == 0)
        {
            await Checks.Run();
            return;
        }
        var bytes = File.ReadAllBytes(args[1]);
        var ids = MemoryMarshal.Cast<byte, int>(bytes).ToArray();
        var job = new Job(args[0] == "give", ids, args[2], true);
        Console.WriteLine(job.Query().Wire());
        Console.WriteLine(string.Join(',', job.Trace!));
    }
}
