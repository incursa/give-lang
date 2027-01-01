// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Adapters;

try
{
    if (args is not (["check" or "test", _, _] or ["generate" or "verify", _, _, _]))
        throw new ArgumentException("Expected check API SCHEMA, generate API SCHEMA FILE.cs or verify API SCHEMA FILE.cs.");
    var api = Read(args[1], 64 * 1024 * 1024);
    var schema = Read(args[2], 64 * 1024);
    var c = Schema.Load(api, schema);
    if (args[0] == "test") Checks.Run(api, schema);
    var bytes = Encoding.UTF8.GetBytes(Emit.Render(c));
    if (args[0] == "generate")
    {
        string stage = args[3] + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(stage, bytes);
            File.Move(stage, args[3], overwrite: false);
        }
        finally { File.Delete(stage); }
    }
    if (args[0] == "verify" && !bytes.AsSpan().SequenceEqual(Read(args[3], 1024 * 1024)))
        throw new InvalidDataException("Generated facade is stale.");
    Console.WriteLine($"{args[0]} passed for {c.Type}.{c.Export}");
    return 0;
}
catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException
    or ArgumentException or KeyNotFoundException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static byte[] Read(string path, int limit)
{
    using var file = File.OpenRead(path);
    if (file.Length > limit) throw new InvalidDataException($"{path} exceeds {limit} bytes.");
    byte[] data = new byte[file.Length];
    file.ReadExactly(data);
    return data;
}
