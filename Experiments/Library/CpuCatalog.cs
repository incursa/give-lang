// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Library;

internal enum CpuProfile { Portable, Arm64, Arm64AdvSimd, X64, X64Ssse3 }

// Targets describe possible machines. A build machine's feature bits cannot
// authorize instructions on a deployment machine.
internal sealed record CpuCatalog(string Schema, CpuCatalog.Target[] Targets)
{
    internal sealed record Target(string Architecture, string[] Features,
        int MinimumBytes, int WordVectors, int MaxElementNodes)
    {
        // Resolve the guard and its legal operations from the same feature set.
        // Feature order is immaterial. Target order still controls dispatch.
        internal CpuProfile Profile => (Architecture, Features) switch
        {
            ("any", ["vector128"]) => CpuProfile.Portable,
            ("arm64", ["vector128"]) => CpuProfile.Arm64,
            ("arm64", ["vector128", "advsimd"] or ["advsimd", "vector128"]) => CpuProfile.Arm64AdvSimd,
            ("x64", ["vector128"]) => CpuProfile.X64,
            ("x64", ["vector128", "ssse3"] or ["ssse3", "vector128"]) => CpuProfile.X64Ssse3,
            _ => throw new InvalidDataException("Unsupported CPU architecture or vector feature combination.")
        };
    }

    private const string Version = "give.cpu.v1";
    internal static (CpuCatalog Value, string? Hash) Read(string? path)
    {
        bool optional = path == null;
        path ??= Path.Combine(AppContext.BaseDirectory, "give.cpu.json");
        if (optional && !File.Exists(path)) return (new(Version, []), null);
        using var input = File.OpenRead(path);
        if (input.Length > 16384) throw new InvalidDataException("CPU catalog exceeds 16 KiB.");
        byte[] bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        var doc = JsonSerializer.Deserialize<CpuCatalog>(bytes, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
            RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 6
        });
        if (doc is not { Schema: Version, Targets.Length: <= 3 })
            throw new InvalidDataException($"Expected {Version} with at most three targets.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in doc.Targets)
        {
            if (t == null || !seen.Add(t.Architecture) ||
                t is not { MinimumBytes: >= 16 and <= 1048576, WordVectors: 1 or 2 or 4 or 8, MaxElementNodes: >= 1 and <= 32 }
                || t.MinimumBytes % 16 != 0 || t.MinimumBytes < 16 * t.WordVectors)
                throw new InvalidDataException("Invalid or duplicate CPU target or vector budget.");
            _ = t.Profile;
        }
        return (doc, ReplayFiles.Hash(bytes));
    }
}
