// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;

namespace Monad.RecoveryPilot;

internal sealed record Item(Guid Key, byte[] Bytes, Guid? Receipt = null)
{
    public bool Matches(Item other) => Key == other.Key && Bytes.AsSpan().SequenceEqual(other.Bytes);
}

// Each published directory is immutable. The receiver's payload and receipt
// share a single publication point. A .pending directory has no authority.
internal sealed class Store(string home, string name)
{
    private sealed record Record(Item Item, string Checksum);

    public string Root { get; } = Directory.CreateDirectory(Path.Combine(home, name)).FullName;
    private string DirectoryFor(Guid key) => Path.Combine(Root, $"{key:N}.record");

    private static string Hash(Item item) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(item)));

    public Item? Read(Guid key)
    {
        var directory = DirectoryFor(key);
        byte[] bytes;
        try { bytes = File.ReadAllBytes(Path.Combine(directory, "entry.json")); }
        catch (DirectoryNotFoundException) when (Directory.Exists(Root)) { return null; }

        var record = JsonSerializer.Deserialize<Record>(bytes);
        if (record?.Item is not { Bytes: not null } item || item.Key != key ||
            record.Checksum != Hash(item) || (name == "outbox") != (item.Receipt == null))
            throw new InvalidDataException($"Invalid {name} record for {key}.");
        return item;
    }

    public IEnumerable<Item> Records()
    {
        foreach (string path in Directory.EnumerateDirectories(Root, "*.record").Order(StringComparer.Ordinal))
        {
            Guid key = Guid.ParseExact(Path.GetFileNameWithoutExtension(path), "N");
            yield return Read(key) ?? throw new InvalidDataException($"Disappeared {name} record {key}.");
        }
    }

    public Reply Publish(Item item, Action<string> checkpoint)
    {
        string stage = Path.Combine(Root, $"{Guid.NewGuid():N}.pending");
        Directory.CreateDirectory(stage);
        string file = Path.Combine(stage, "entry.json");
        bool owned = false;
        try
        {
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                JsonSerializer.Serialize(stream, new Record(item, Hash(item)));
                stream.Flush(flushToDisk: true);
            }
            checkpoint(name + ".prepared");
            try
            {
                Directory.Move(stage, DirectoryFor(item.Key));
                owned = false;
            }
            catch (IOException)
            {
                var existing = Read(item.Key);
                if (existing == null) throw;
                // A second receiver attempt returns the winner's receipt. Two
                // sender confirmations for that key must agree on the receipt.
                if (!existing.Matches(item) || (name == "acks" && existing.Receipt != item.Receipt))
                    return new("Conflict");
                return new("Replay", existing);
            }
            checkpoint(name + ".published");
            return new("Committed", item);
        }
        finally
        {
            if (owned)
            {
                File.Delete(file);
                Directory.Delete(stage);
            }
        }
    }
}
