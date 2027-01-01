using System.Runtime.CompilerServices;
using System.Text;
using Ripgrep;

if (args is ["--runtime"])
{
    Console.WriteLine($"{Environment.Version} {Environment.ProcessorCount} {RuntimeFeature.IsDynamicCodeSupported}");
    return 0;
}

if (args.Length is < 2 or > 4 || args[0].Length == 0 || args[0].Any(c => c is < ' ' or > '~') ||
    args.Skip(2).Any(x => x is not ("--audit" or "--direct")))
    return 2;

try
{
    var scanner = new Scanner(Encoding.ASCII.GetBytes(args[0]));
    using var output = Console.OpenStandardOutput();
    bool direct = args.Contains("--direct");
    int hits = 0;
    foreach (string path in Directory.EnumerateFiles(args[1], "*", SearchOption.AllDirectories))
    {
        if (!scanner.Matches(path, direct)) continue;
        output.Write(Encoding.UTF8.GetBytes(path));
        output.WriteByte(0);
        hits++;
    }
    if (args.Contains("--audit"))
        Console.Error.WriteLine($"{scanner.Files} {scanner.First} {scanner.Second} {scanner.Bytes} {hits}");
    return hits == 0 ? 1 : 0;
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

// Sequential, fixed-size log fixture. Each file has one private ordered cursor.
internal sealed class Scanner(byte[] needle)
{
    private const int Half = 32768;
    private readonly byte[] buffer = new byte[Half];
    internal int Files { get; private set; }
    internal int First { get; private set; }
    internal int Second { get; private set; }
    internal long Bytes { get; private set; }

    internal bool Matches(string path, bool direct)
    {
        using var input = File.OpenRead(path);
        if (input.Length != 2 * Half) throw new InvalidDataException("Expected a 64 KiB log.");
        int id = ++Files;

        Task<int> Find(int file, int half, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (id != file || half is < 0 or > 1 || input.Position != half * Half)
                throw new InvalidDataException("Invalid cursor admission.");
            input.ReadExactly(buffer);
            if (buffer[^1] != '\n') throw new InvalidDataException("Expected LF-aligned halves.");
            if (half == 0) First++; else Second++;
            Bytes += buffer.Length;
            return Task.FromResult(buffer.AsSpan().IndexOf(needle));
        }

        if (direct)
            return Find(id, 0, default).GetAwaiter().GetResult() >= 0 ||
                   Find(id, 1, default).GetAwaiter().GetResult() >= 0;

        int flag = Rules.Exists(id, Find, default).GetAwaiter().GetResult();
        return flag switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Bad rule result.") };
    }
}
