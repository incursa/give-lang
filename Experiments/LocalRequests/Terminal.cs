// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;
using Monad.MapExecution;

using Fulfillment;

namespace LocalRequests;

// A dedicated in-memory supplier. Only the fixed local host has these
// capabilities. Neither the generic service nor a compiled quote gets them.
internal static class Terminal
{
    internal static async Task Run(string file, string? mode, Commands input)
    {
        using var source = File.OpenRead(file);
        if (source.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Application too large.");
        byte[] bytes = new byte[source.Length];
        await source.ReadExactlyAsync(bytes);
        if (source.ReadByte() != -1) throw new InvalidDataException("Application changed during load.");
        var package = EntryPackage.Read(bytes);
        var receipts = new Dictionary<long, Receipt>();
        long next = 100;
        var service = new OrderService(package,
            (sku, _) => Task.FromResult(sku switch { 7 => 5, 8 => 100, 9 => 65535, _ => 0 }),
            (sku, _) => Task.FromResult(sku switch { 7 => 9, 9 => int.MaxValue, _ => 0 }),
            (order, _) =>
            {
                string? failure = mode;
                mode = null;
                if (failure != "--drop-write") receipts.Add(order.Id, new(order, ++next));
                if (failure != null) throw new IOException("Acknowledgement lost.");
                return Task.FromResult(receipts[order.Id].Number);
            },
            (id, _) => Task.FromResult(receipts.TryGetValue(id, out var found) ? (Receipt?)found : null));
        while (await input.Read(96) is { } line) Commands.Reply(await Respond(service, line));
    }

    private static async Task<object> Respond(OrderService service, string line)
    {
        try
        {
            if (line.Split(' ') is [var command, var argument])
            {
                if (command == "submit" && argument.Length == 16)
                {
                    var bytes = Convert.FromBase64String(argument);
                    if (bytes.Length == 12 && Convert.ToBase64String(bytes) == argument)
                    {
                        long value = await service.SubmitAsync(bytes);
                        return new { result = value.ToString(CultureInfo.InvariantCulture) };
                    }
                }
                else if (command is "status" or "reconcile" && !argument.StartsWith('0') &&
                    long.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0)
                {
                    var status = command == "status" ? service.Status(id) : await service.ReconcileAsync(id);
                    return new { id = argument, state = status.State.ToString(), sku = status.Attempt?.Sku,
                        units = status.Attempt?.Units, charge = status.Attempt?.Charge,
                        receipt = status.Receipt?.ToString(CultureInfo.InvariantCulture) };
                }
            }
        }
        catch (FormatException) { }
        catch (ContractException) { return new { error = "Contract" }; }
        catch (OverflowException) { return new { error = "Overflow" }; }
        catch (IOException) { return new { error = "OutcomeUnknown" }; }
        catch (OrderBlockedException error) { return new { error = error.Reason.ToString() }; }
        return new { error = "InvalidCommand" };
    }
}
