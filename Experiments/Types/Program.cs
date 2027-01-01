// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Types;

try
{
    if (args is ["--lower", var pricing, var facade, _, ..])
    {
        var custom = TypeBridge.Compile(File.ReadAllText(pricing), File.ReadAllText(facade), [.. args.Skip(3)],
            pricing, facade);
        Console.Write(custom.Primitive);
        return 0;
    }

    if (args is not ([] or ["--lower"]))
        throw new ArgumentException("Expected no arguments or --lower [DOMAIN.msf BATCH.msf EXPORT ...].");

    var domain = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Pricing.msf"));
    var batch = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Batch.msf"));
    ImmutableArray<string> exports = ["ParcelCents", "TransferCents"];
    var product = TypeBridge.Compile(domain, batch, exports);
    if (args.Length == 1) Console.Write(product.Primitive);
    else Checks.Run(product, domain, batch, exports);
    return 0;
}
catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
