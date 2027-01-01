// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Monad.Compiler;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["source", var leaf, var cycles, var statements, var client])
{
    // Bind source snapshots directly, without reading any packed module documents.
    var gregorian = GiveModule.Create("Incursa.Gregorian", GiveProject.Load(leaf).Tree);
    var periods = GiveModule.CreateWithImports("Billing.Cycles",
        [GiveProject.Load(cycles).Tree.SourceText], [gregorian], new());
    var billing = GiveModule.CreateWithImports("Billing.Statements",
        [GiveProject.Load(statements).Tree.SourceText], [periods, gregorian], new());
    var result = billing.LinkWithImports(GiveProject.Load(client).Tree, [periods, gregorian], new()).Plan();
    if (!result.Diagnostics.IsEmpty || result.Scalar is not { } scalar)
        throw new InvalidDataException("Expected a scalar plan. " + string.Join("\n", result.Diagnostics));
    Console.WriteLine(scalar.Write());
    return;
}
if (args is not ["cases"]) throw new ArgumentException("Expected cases or source LEAF CYCLES STATEMENTS CLIENT");

void Emit(long opened)
{
    long? value = null;
    try
    {
        long next = Oracle.Apply(opened, [0, 1024, 0, 0, 0, 0, 0]);
        value = new DateTimeOffset(next, TimeSpan.Zero).AddTicks(-1).AddDays(3).UtcTicks;
    }
    catch (ArgumentOutOfRangeException) { }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        opened = opened.ToString(),
        value = value?.ToString(),
        failure = value.HasValue ? null : "Contract"
    }));
}

long last = DateTimeOffset.MaxValue.UtcTicks;
foreach (long opened in new[] { long.MinValue, -1L, 0, 1, TimeSpan.TicksPerDay * 31, last, last + 1, long.MaxValue })
    Emit(opened);
// One tick separates a grace interval ending at MaxValue from a range failure.
var boundary = new DateTimeOffset(9999, 11, 29, 0, 0, 0, TimeSpan.Zero).UtcTicks;
Emit(boundary);
Emit(boundary + 1);
for (int year = 1600; year < 2000; year++)
    for (int month = 1; month <= 12; month++)
        Emit(new DateTimeOffset(year, month, DateTime.DaysInMonth(year, month), 23, 59, 59, TimeSpan.Zero)
            .AddTicks(TimeSpan.TicksPerSecond - 1).UtcTicks);
