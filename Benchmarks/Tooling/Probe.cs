using System.Runtime.CompilerServices;
using System.Text.Json;
using Demo;
using Monad.Runtime;

// The host supplies the kernel. The generated assembly owns both call sites,
// their combination, the branch choice and the decision whether to split.
const int a = 123456789, b = 987654321;
[MethodImpl(MethodImplOptions.NoInlining)]
static int Mix(int seed, int rounds)
{
    uint x = unchecked((uint)seed);
    for (int i = 0; i < rounds; i++)
    {
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
    }
    return unchecked((int)x);
}

var runs = new List<object>();
void Observe(int workers, int rounds, uint expected)
{
    using var limit = CpuExecution.Limit(workers);
    using var trace = CpuExecution.Trace();
    uint actual = unchecked((uint)Pairs.Pair(a, b, rounds, Mix));
    if (actual != expected) throw new InvalidDataException("Pair result differs from the reference.");
    runs.Add(new { workers, rounds, expected, actual, events = trace.Snapshot() });
}

// Expected sums from independent GF(2) jump-ahead on the 32 basis vectors.
Observe(2, 0, 1111111110);
Observe(2, 1, 2963372350);
Observe(2, 1000, 1877378168);
Observe(1, 8000000, 2918781402);
for (int i = 0; i < 5; i++) Observe(2, 8000000, 2918781402);

// Throwing on the unneeded seed makes accidental speculation observable.
static Func<int, int, int> Only(int expected) => (seed, rounds) =>
    seed == expected ? Mix(seed, rounds) : throw new InvalidDataException("Undemanded branch ran.");
var selectedLeft = Pairs.Choice(1, a, b, 1000, Only(a));
var selectedRight = Pairs.Choice(0, a, b, 1000, Only(b));
var unused = Pairs.Unused(a, b, 1000, Only(a));
if (selectedLeft != 352297027 || selectedRight != 1525081141 || unused != selectedLeft)
    throw new InvalidDataException("Wrong demanded result.");
Console.WriteLine(JsonSerializer.Serialize(new { runs, selectedLeft, selectedRight, unused },
    new JsonSerializerOptions(JsonSerializerDefaults.Web)));
