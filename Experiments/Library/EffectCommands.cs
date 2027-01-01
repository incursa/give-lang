// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Computation;

namespace Monad.Library;

internal static class EffectCommands
{
    internal static int Run(string[] args)
    {
        bool onlyContract = args is ["inspect-effects", _, _, "--contract"]
            or ["inspect-effects", _, _, "--ceiling", _, "--contract"];
        if (onlyContract) args = args[..^1];
        if (args is not (["inspect-effects", _, _] or ["inspect-effects", _, _, "--ceiling", _]))
            throw new InvalidDataException("Expected inspect-effects PACKAGE.json ENTRY [--ceiling PREVIOUS_CONTRACT.json] [--contract].");

        var package = EntryPackage.Read(Read(args[1], "Entry package"));
        var report = EntryEffects.Infer(package, args[2]);
        if (args.Length == 5) EntryEffectContract.Read(Read(args[4], "Effect ceiling", EntryEffectContract.MaxBytes)).Check(report);

        if (onlyContract)
        {
            Console.OpenStandardOutput().Write(report.Write());
            return 0;
        }

        // Stage the complete result before writing anything to stdout. Keep
        // package-local sites outside the reusable contract and its digest.
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "give.inspect-effects.v1",
            packageSha256 = report.PackageSha256,
            contractSha256 = report.ContractSha256,
            contract = JsonElement.Parse(report.Write()),
            evidence = report.Operations.Select(op => new { name = op.Requirement.Name, sites = op.Sites })
        }, JsonSerializerOptions.Web);
        var stdout = Console.OpenStandardOutput();
        stdout.Write(json);
        stdout.WriteByte((byte)'\n');
        return 0;
    }

    private static byte[] Read(string path, string kind, int? limit = null)
    {
        using var file = File.OpenRead(path);
        long size = file.Length;
        if (size > (limit ?? EntryPackage.MaxBytes)) throw new InvalidDataException($"{kind} exceeds {limit ?? EntryPackage.MaxBytes} bytes.");
        var bytes = new byte[size];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException($"{kind} changed while reading.");
        return bytes;
    }
}
