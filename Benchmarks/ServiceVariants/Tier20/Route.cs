using Monad.Runtime;
using System.Runtime.CompilerServices;
using System.Diagnostics;

namespace ContextBoundaryChecks;

internal static class Route
{
    private static int active, traced;
    internal static Task<int> Run<T>(T chain, string export, CancellationToken ct)
        where T : struct, IAsyncSequence, IUntracedSequence
    {
        var observation = AsyncSequence.CurrentTrace;
        if (observation.IsEnabled)
        {
            traced++;
            return AsyncSequence.RunTraced(chain, export, ct, observation);
        }
        active++;
        return AsyncSequence.RunUntraced(chain, ct);
    }

    internal static void Verify()
    {
        Console.WriteLine($"DynamicCodeCompiled={RuntimeFeature.IsDynamicCodeCompiled}");
        string Gate = "", Lookup = "", Publish = "", Binary = "";
        static string Stack() => new StackTrace(false).ToString();
        var q = Quoting.Service.Quote(5,
            (x, t) => { Gate = Stack(); return Task.FromResult(1); },
            (x, t) => { Lookup = Stack(); return Task.FromResult(16); },
            (x, t) => { Publish = Stack(); return Task.FromResult(x); }, default);
        var two = AsyncSequence.InvokeTwoUntraced((x,y,t) => { Binary = Stack(); return Task.FromResult(x+y); }, 2, 3, default);
        if (!q.IsCompletedSuccessfully || q.Result != 755 || !two.IsCompletedSuccessfully || two.Result != 5)
            throw new InvalidDataException("Unexpected reply");
        foreach (var stack in new[] { Gate, Lookup, Publish, Binary }) Console.WriteLine(stack);
    }
    internal static void Validate()
    {
        if (traced <= 0 || active <= 0) throw new InvalidDataException("Missing path");
        Console.WriteLine($"PASS untraced={active}, traced={traced}");
    }
}
