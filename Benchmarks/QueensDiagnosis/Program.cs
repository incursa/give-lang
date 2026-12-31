using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.Runtime;

if (args.Length != 3 || args[0] is not ("Attacks" or "Offset" or "Repeated") ||
    !int.TryParse(args[1], out int n) || n < 1 || n > (args[0] == "Repeated" ? 9 : 12) ||
    !int.TryParse(args[2], out int rounds) || rounds is < 1 or > 30)
    return 2;

string variant = args[0];
string source = File.ReadAllText("Benchmarks/Queens/Rules/Queens.msf") + "\n" +
    File.ReadAllText("Benchmarks/QueensDiagnosis/Variants.msf");
var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source), [variant, "Decide"]);
if (!analysis.Diagnostics.IsEmpty) throw new InvalidDataException(string.Join("\n", analysis.Diagnostics));
var plan = new PrefixSearchPlan(LibraryPlanning.Create(analysis.Functions[0]),
                                LibraryPlanning.Create(analysis.Functions[1]));
var bytes = Cil.EmitSearch(plan);
var api = Assembly.Load(bytes).GetType("Monad.Generated.PrefixSearch", true)!;
var direct = api.GetMethod("Run")!.CreateDelegate<Run>();
const BindingFlags local = BindingFlags.Static | BindingFlags.NonPublic;
var pair = api.GetMethod("Pair", local)!.CreateDelegate<Func<int,int,int,int>>();
int[] limits = [int.MinValue, int.MinValue + 1, -12, -2, -1, 0, 1, 2, 12, int.MaxValue - 1, int.MaxValue];
int checks = 0;
void Check(int left, int right, int distance)
{
    // Use 64-bit arithmetic then reduce modulo 2^32 for the wrapping contract.
    long delta = (long)left - right;
    static bool Zero(long x) => (x & 0xffffffffL) == 0;
    bool expected = Zero(delta) || variant != "Repeated" && (Zero(delta - distance) || Zero(delta + distance));
    if (pair(left, right, distance) != (expected ? 1 : 0))
        throw new InvalidDataException($"Predicate mismatch at {left},{right},{distance}");
    checks++;
}
foreach (int left in limits)
    foreach (int right in limits)
        foreach (int d in limits) Check(left, right, d);
for (int a = 0; a < 12; a++)
    for (int b = 0; b < 12; b++)
        for (int d = 1; d < 12; d++) Check(a, b, d);

using var budget = CpuExecution.Limit(1);
Run Managed<TLoop>() where TLoop : struct
{
    PrefixVisit host = variant switch
    {
        "Attacks" => Control.Visit<Delta, TLoop>,
        "Offset" => Control.Visit<Offset, TLoop>,
        _ => Control.Visit<Repeat, TLoop>
    };
    return (alphabet, depth, split, workers, token) =>
        PrefixExecution.Run(alphabet, depth, split, workers, token, host);
}

Run[] variants = [direct, Managed<Bottom>(), Managed<Guard>(), Managed<Hoist>(), Managed<Batch>()];
string[] labels = ["cil", "bottom", "guard", "hoist", "batch"];
var samples = new List<object>();
PrefixReport? reference = null;
for (int trial = 0; trial <= rounds; trial++)
{
    for (int position = 0; position < variants.Length; position++)
    {
        int index = (trial + position) % variants.Length;
        Run invoke = variants[index];
        long start = Stopwatch.GetTimestamp();
        var result = invoke(n, n, 3, 1, default);
        long ticks = Stopwatch.GetTimestamp() - start;
        reference ??= result;
        if (result != reference) throw new InvalidDataException("Traversal reports disagree");
        samples.Add(new { trial, position, engine = labels[index], ticks });
    }
}
Console.WriteLine(JsonSerializer.Serialize(new
{
    variant, n, checks, runtime = Environment.Version.ToString(), frequency = Stopwatch.Frequency,
    sha256 = Convert.ToHexString(SHA256.HashData(bytes)), result = reference, samples,
    pairIl = Convert.ToHexString(api.GetMethod("Pair", local)!.GetMethodBody()!.GetILAsByteArray()!),
    visitIl = api.GetMethod("Visit", local)!.GetMethodBody()!.GetILAsByteArray()!.Length,
    hostIl = typeof(Control).GetMethod("Visit")!.GetMethodBody()!.GetILAsByteArray()!.Length
}));
return 0;

delegate PrefixReport Run(int alphabet, int depth, int split, int workers, CancellationToken token);
interface IRule { static abstract bool Match(int a, int b, int d); }
readonly struct Delta : IRule
{
    public static bool Match(int a, int b, int d)
    {
        int diff = a - b;
        if (diff == 0) return true;
        if (diff - d == 0) return true;
        return diff + d == 0;
    }
}
readonly struct Offset : IRule
{
    public static bool Match(int a, int b, int d) => a == b || a == b + d || a == b - d;
}
readonly struct Repeat : IRule
{
    public static bool Match(int a, int b, int d) => a == b;
}

readonly struct Bottom;
readonly struct Guard;
readonly struct Hoist;
readonly struct Batch;

static class Control
{
    // Keep the emitter's state, checks, local comparison counter and recursion.
    public static void Visit<T, TLoop>(byte[] board, int row, int alphabet, int split, PrefixState state)
        where T : struct, IRule where TLoop : struct
    {
        state.Check();
        for (int col = 0; col < alphabet; col++)
        {
            board[row] = (byte)col;
            checked { state.Candidates++; }
            int tested = 0;
            bool found = false;
            for (int i = 0; i < row; ++i)
            {
                int j = i + 1;
                // Logically redundant. Lets the JIT see a bounded loop entry.
                if (typeof(TLoop) != typeof(Bottom) && j > row) continue;
                bool cache = typeof(TLoop) == typeof(Hoist) || typeof(TLoop) == typeof(Batch);
                int left = cache ? board[i] : 0;
                do
                {
                    if (typeof(TLoop) != typeof(Batch)) tested++;
                    if (T.Match(cache ? left : board[i], board[j], j - i))
                    {
                        if (typeof(TLoop) == typeof(Batch)) tested += j - i;
                        found = true;
                        goto Choose;
                    }
                    j++;
                } while (j <= row);
                if (typeof(TLoop) == typeof(Batch)) tested += row - i;
            }
        Choose:
            checked { state.Pairs += tested; }
            int placed = row + 1;
            int action = found ? 0 : placed == board.Length ? 1 : placed == split ? 2 : 3;
            switch (action)
            {
                case 0: checked { state.Rejected++; } break;
                case 1: checked { state.Solutions++; } break;
                case 2: state.Enqueue(board, placed, split); break;
                case 3:
                    if (placed >= board.Length) PrefixState.Invalid();
                    Visit<T, TLoop>(board, placed, alphabet, split, state);
                    break;
                default: PrefixState.Invalid(); break;
            }
        }
    }
}
