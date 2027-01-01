// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Test vocabulary only. A declaration requests one exact binding. The trusted
// caller supplies its own pins and captured values, independently of the request.
internal sealed record Pin(string Key, string Identity, string Type, string Origin, string Sha256)
{
    public string Scope { get; init; } = "build";
    public string Dependency() => Digest(JsonSerializer.SerializeToUtf8Bytes(this));
    public static string Digest(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));
}

internal abstract record Capture(Pin Pin);

internal sealed record Countries : Capture
{
    public string Hex { get; }

    public Countries(Pin pin, ReadOnlySpan<byte> bytes) : base(pin)
    {
        if (bytes.Length > 1024) throw new InvalidDataException("oversize");
        Hex = Convert.ToHexStringLower(bytes);
    }
}

internal sealed record Clock(Pin Pin, long Ticks) : Capture(Pin)
{
    public string Decimal => Ticks.ToString(CultureInfo.InvariantCulture);
}

internal sealed class Snapshot
{
    public Countries Countries { get; }
    public Clock Clock { get; }

    private Snapshot(Countries countries, Clock clock) => (Countries, Clock) = (countries, clock);

    // No resolver or lazy enumeration. Finish all checks before invoking the compiler,
    // including when the caller already has a previous package for the same sources.
    public static Snapshot Bind(Pin trustedCountries, Pin trustedClock, Pin[] requests, Capture[] supplied)
    {
        var allowed = new Dictionary<string, Pin>(StringComparer.Ordinal)
        {
            ["countries"] = trustedCountries,
            ["clock"] = trustedClock
        };
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            if (!allowed.TryGetValue(request.Key, out var trusted) || trusted != request)
                throw new InvalidDataException("unapproved declaration");
            if (!declared.Add(request.Key)) throw new InvalidDataException("duplicate declaration");
        }

        Countries? countries = null;
        Clock? clock = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in supplied)
        {
            string key = input.Pin.Key;
            if (!declared.Contains(key)) throw new InvalidDataException("undeclared input");
            if (!seen.Add(key)) throw new InvalidDataException("duplicate input");
            if (allowed[key] != input.Pin) throw new InvalidDataException("pin mismatch");
            string actual;
            switch (input)
            {
                case Countries data when key == "countries":
                    actual = Pin.Digest(Convert.FromHexString(data.Hex));
                    countries = data;
                    break;
                case Clock time when key == "clock":
                    actual = Pin.Digest(Encoding.ASCII.GetBytes(time.Decimal));
                    clock = time;
                    break;
                default: throw new InvalidDataException("wrong type");
            }
            if (actual != input.Pin.Sha256) throw new InvalidDataException("stale value");
        }
        if (countries == null || clock == null) throw new InvalidDataException("missing input");
        return new(countries, clock);
    }
}
