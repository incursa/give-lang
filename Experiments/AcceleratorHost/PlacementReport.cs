// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace Monad.AcceleratorHost;

internal static class PlacementReport
{
    // Report the chosen path as well as the original decision. Keep driver
    // logs, input data and exception messages out of the structured record.
    internal static string Format(string model, string mode, int call, string? device, GraphResult result,
        int? remaining = null) =>
        JsonSerializer.Serialize(new
        {
            model, mode, call, remaining, device, status = result.Status,
            rejectedJoin = result.Rejection is { } join ? new
            {
                slot = join.Slot, bytes = join.Bytes, limit = join.Limit
            } : null,
            outage = result.Outage is { } outage ? new
            {
                slot = outage.Slot, failure = outage.Failure.ToString(), stage = outage.Stage?.ToString(),
                nativeStatus = outage.NativeStatus, detectedThisCall = result.Visits.Any(v => v.Failure != null)
            } : null,
            planningUs = result.Planning.TotalMicroseconds, totalUs = result.Elapsed.TotalMicroseconds,
            visits = result.Visits.Select(v => new
            {
                slot = v.Slot, bytes = v.Bytes, plannedRoute = v.Planned.Route.ToString(), plannedReason = v.Planned.Reason,
                route = v.Route.ToString(), reason = v.Reason, failure = v.Failure?.ToString(), recovery = v.Recovery,
                cost = v.Planned.Cost is { } cost ? new
                {
                    cpuMedianUs = (decimal)cost.CpuTicks / TimeSpan.TicksPerMicrosecond,
                    deviceMedianUs = (decimal?)cost.DeviceTicks / TimeSpan.TicksPerMicrosecond,
                    wins = cost.Wins, uses = cost.Uses, reviewIn = v.Planned.ReviewIn,
                    probesUs = cost.ProbeTicks / TimeSpan.TicksPerMicrosecond,
                    savingsUs = cost.SavingsTicks / TimeSpan.TicksPerMicrosecond
                } : null,
                startUs = v.Start.TotalMicroseconds, endUs = v.End.TotalMicroseconds,
                cpuUs = v.Cpu.TotalMicroseconds, deviceUs = v.Device.TotalMicroseconds,
                uploaded = v.Uploaded, downloaded = v.Downloaded, uploadUs = v.Transfer?.Upload.TotalMicroseconds,
                computeUs = v.Transfer?.Compute.TotalMicroseconds, readbackUs = v.Transfer?.Readback.TotalMicroseconds
            })
        });
}
