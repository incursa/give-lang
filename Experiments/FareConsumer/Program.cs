// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
using Give.Generated.Values;

var booking = new Booking(route: 1, centsPerMile: 12);
int status = Records.Run(booking, out Fare fare);
if (status != 0 || fare.trip.segments != 2 || fare.trip.miles != 17 || fare.cents != 204)
    throw new InvalidOperationException("Unexpected fare for the two-segment route.");
Console.WriteLine($"{fare.trip.segments} segments, {fare.trip.miles} miles, {fare.cents} cents");

foreach (var (input, expected) in new[] {
    (new Booking(1, int.MaxValue), 1), (new Booking(2, 0), 3), (new Booking(-1, -1), 4)
})
{
    fare = new Fare(new Trip(2, 17), 204);
    status = Records.Run(input, out fare);
    if (status != expected || fare.trip.segments != 0 || fare.trip.miles != 0 || fare.cents != 0)
        throw new InvalidOperationException("Expected a checked failure and an empty result.");
}

if (Records.Run(new Booking(0, 3), out fare) != 0 || fare.trip.segments != 1 ||
    fare.trip.miles != 7 || fare.cents != 21)
    throw new InvalidOperationException("Expected an independent result after a failed call.");
Console.WriteLine($"{fare.trip.segments} segment, {fare.trip.miles} miles, {fare.cents} cents");
