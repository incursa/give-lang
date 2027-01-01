// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace Pilot;

public sealed record Shipment(string Zone, int Parcels, int? OverrideCents = null);
public sealed record Quote(Shipment Shipment, int UnitCents, int TotalCents);
public enum Rejection { MissingShipment, InvalidZone, InvalidQuantity, InvalidOverride, OverLimit }

public abstract record Decision
{
    private Decision() { }
    public sealed record Approved(Quote Quote) : Decision;
    public sealed record Rejected(Rejection Reason, Quote? Quote = null) : Decision;
}

public static class Delivery
{
    // These limits keep the generated signed 32-bit multiplication in range.
    private const int MaxParcels = 10_000;
    private const int MaxUnitCents = 100_000;

    public static async Task<Decision> OfferAsync(Shipment? shipment,
        Func<string, CancellationToken, Task<int>> lookupRate, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(lookupRate);
        token.ThrowIfCancellationRequested();
        if (shipment is null) return new Decision.Rejected(Rejection.MissingShipment);
        if (shipment.Zone is not { Length: >= 1 and <= 32 } zone ||
            !zone.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            return new Decision.Rejected(Rejection.InvalidZone);
        if (shipment.Parcels is < 1 or > MaxParcels) return new Decision.Rejected(Rejection.InvalidQuantity);
        if (shipment.OverrideCents is < 0 or > MaxUnitCents) return new Decision.Rejected(Rejection.InvalidOverride);

        var cells = await DeliveryRules.Offer(zone, shipment.Parcels, shipment.OverrideCents.HasValue ? 1 : 0,
            shipment.OverrideCents.GetValueOrDefault(), CheckedLookup, token).ConfigureAwait(false);
        return Decode(shipment, cells);

        async Task<int> CheckedLookup(string key, CancellationToken cancellation)
        {
            var pending = lookupRate(key, cancellation) ?? throw new InvalidDataException("Rate lookup returned no task.");
            int rate = await pending.ConfigureAwait(false);
            if (rate is < 0 or > MaxUnitCents) throw new InvalidDataException("Supplier rate outside supported range.");
            return rate;
        }
    }

    // Decode the actual returned values. A mismatched receipt is an execution
    // error even when the status cell would otherwise indicate rejection.
    internal static Decision Decode(Shipment original, string[] cells)
    {
        if (cells is not [var status, var zone, var count, "0" or "1", var unit, var total])
            throw new InvalidDataException("Invalid receipt layout or override flag.");

        int rate = Number(unit);
        var shipment = new Shipment(zone, Number(count), cells[3] == "1" ? rate : null);
        int amount = Number(total);
        if (shipment != original || rate > MaxUnitCents || (long)shipment.Parcels * rate != amount)
            throw new InvalidDataException("Receipt disagrees with the request or its stated price.");

        var quote = new Quote(shipment, rate, amount);
        return status switch
        {
            "0" => new Decision.Approved(quote),
            "1" => new Decision.Rejected(Rejection.OverLimit, quote),
            _ => throw new InvalidDataException("Unknown receipt decision.")
        };
    }

    private static int Number(string field) =>
        int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out int value) &&
        field == value.ToString(CultureInfo.InvariantCulture)
            ? value : throw new InvalidDataException("Expected a canonical nonnegative receipt integer.");
}
