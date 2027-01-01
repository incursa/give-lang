// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Library;

// Only the host knows about this cache. A hit can change when we measure,
// never which programs can use Metal or whether we check its results.
internal sealed class PlacementCache
{
    internal const int FullTrials = 7, ConfirmationTrials = 3;

    internal sealed record Timing(long Cpu, long Metal, long Startup, int Wins, int Trials)
    {
        internal bool Faster => (Trials == FullTrials ? Wins >= 5 : Wins == ConfirmationTrials) && Metal < 0.90 * Cpu;
        internal bool Valid => Trials is ConfirmationTrials or FullTrials && Wins >= 0 && Wins <= Trials &&
            Cost(Cpu) && Cost(Metal) && Cost(Startup);
        private static bool Cost(long ticks) => ticks > 0 && ticks <= Stopwatch.Frequency * 60;
    }

    private sealed record Sample(int Bytes, long Saved, Timing Measurement);
    private sealed record Entry(string Key, string Model, Sample[] Samples);
    private const int Capacity = 16, MaxBytes = 4096;
    private const long Lifetime = 7 * 86400;
    private readonly string directory, key;
    private readonly HashSet<int> loaded = [];
    private readonly Lazy<string?> model;

    private PlacementCache(string directory, string target, EntryPackage package)
    {
        this.directory = directory;
        key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target)));
        // Most inputs never justify a GPU trial. Only serialize the model
        // for a candidate hit or to save a completed comparison.
        model = new(() => package.TryWrite(out var bytes) ? Convert.ToHexString(SHA256.HashData(bytes)) : null);
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "sysctlbyname")]
    private static extern int ReadSystem(string name, [Out] byte[] value, ref nuint length, IntPtr set, nuint size);

    private static string SystemValue(string name)
    {
        byte[] bytes = new byte[256];
        nuint size = (nuint)bytes.Length;
        if (ReadSystem(name, bytes, ref size, IntPtr.Zero, 0) != 0 || size <= 1 || size > (nuint)bytes.Length)
            throw new IOException("Cannot identify local target.");
        return Encoding.UTF8.GetString(bytes, 0, (int)size - 1);
    }

    private static bool Unavailable(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or JsonException or DllNotFoundException
        or EntryPointNotFoundException or BadImageFormatException;

    internal static PlacementCache? Open(EntryPackage package, Guid image, string bridge)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            var root = Environment.GetEnvironmentVariable("GIVE_PLACEMENT_CACHE") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "Give");
            if (root == "off" || !Path.IsPathFullyQualified(root)) return null;

            // The Apple GPU is integrated. Identify the SoC and OS build
            // without paying for a Metal device on CPU-only decisions.
            using var stream = File.OpenRead(bridge);
            // The array emitter derives the image MVID from its deterministic PE bytes.
            var target = string.Join('\n', image, typeof(PlacementCache).Module.ModuleVersionId,
                typeof(Cil).Module.ModuleVersionId, Convert.ToHexString(SHA256.HashData(stream)),
                SystemValue("hw.model"), SystemValue("machdep.cpu.brand_string"), SystemValue("kern.osversion"),
                RuntimeInformation.ProcessArchitecture, Environment.Version, Environment.ProcessorCount,
                Stopwatch.Frequency, System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated,
                Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ??
                    Environment.GetEnvironmentVariable("COMPlus_TieredCompilation"));
            return new(Path.Combine(root, "placement-v2"), target, package);
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    // Each power-of-two interval gets a different slot for this target.
    // A lookup needs at most its own interval and the adjacent two, so
    // distant inputs need neither a JSON read nor model serialization.
    private static int Band(int bytes) => BitOperations.Log2((uint)bytes);
    private string FileName(int band)
    {
        int slot = (Convert.ToInt32(key[..2], 16) + band) & 255;
        return Path.Combine(directory, $"sample-{slot:X2}.json");
    }

    private Sample[] Read(int band)
    {
        try
        {
            var path = FileName(band);
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget != null || file.Length is <= 0 or > MaxBytes) return [];
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = input.Length;
            if (length is <= 0 or > MaxBytes) return [];
            Span<byte> bytes = stackalloc byte[(int)length];
            input.ReadExactly(bytes);
            var entry = JsonSerializer.Deserialize<Entry>(bytes);
            if (entry?.Key != key || entry.Samples is not { Length: > 0 and <= Capacity } ||
                entry.Model == null || entry.Model != model.Value) return [];
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return entry.Samples.Where(s => s is { Bytes: > 0 and <= Monad.Runtime.Library.MaxUnits,
                Measurement.Valid: true } && Band(s.Bytes) == band &&
                s.Saved >= now - Lifetime && s.Saved <= now)
                .OrderByDescending(s => s.Saved).DistinctBy(s => s.Bytes).ToArray();
        }
        catch (Exception e) when (Unavailable(e)) { return []; }
    }

    internal void Load(int size, Dictionary<int, Timing> history)
    {
        for (int band = Band((size + 1) / 2); band <= Band(Math.Min(size * 2, Monad.Runtime.Library.MaxUnits)); band++)
            if (loaded.Add(band))
                foreach (var sample in Read(band))
                    history.TryAdd(sample.Bytes, sample.Measurement);
    }

    internal void Save(Dictionary<int, Timing> measured)
    {
        foreach (var group in measured.GroupBy(pair => Band(pair.Key)))
            Save(group.Key, group);
    }

    private void Save(int band, IEnumerable<KeyValuePair<int, Timing>> measured)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            if (model.Value is not { } hash) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var samples = measured.Where(pair => pair.Value.Valid)
                .Select(pair => new Sample(pair.Key, now, pair.Value))
                .Concat(Read(band)).DistinctBy(s => s.Bytes).Take(Capacity).ToArray();
            var entry = new Entry(key, hash, samples);
            const UnixFileMode access = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Directory.CreateDirectory(directory, access | UnixFileMode.UserExecute);
            var temp = Path.Combine(directory, Path.GetRandomFileName());
            var stream = new FileStream(temp, new FileStreamOptions {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = access });
            try
            {
                using (stream) JsonSerializer.Serialize(stream, entry);
                File.Move(temp, FileName(band), true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (Unavailable(e)) { /* A cache write cannot fail a completed run. */ }
    }
}
