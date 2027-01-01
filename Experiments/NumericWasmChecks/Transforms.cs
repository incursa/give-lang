// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    private delegate int Transform(byte[][] buffers, out byte[]? result);

    internal static void Transforms()
    {
        var random = new Random(827);
        byte[] Data(int n)
        {
            byte[] data = new byte[n];
            random.NextBytes(data);
            return data;
        }

        byte[][] samples = [[], [0], [1], [2, 0], [0, 2], [1, 1, 1], [3, 3, 3, 255], [255, 0, 128, 1],
            Data(15), Data(32), Data(65), Data(131), Data(271), [3], []];
        var rare = Example("Rare");
        var channels = Example("Channels");
        var contrast = Example("Contrast");
        var curve = Example("Curve");
        CheckTransform("rare", Package(rare, "Suppress.main"), samples, 255);
        CheckTransform("faults", Package(rare.Replace("if (bins[value] < 3) { 0 } else { value }",
            "if (value == 2) { 300 } else { bins[value] / value }"), "Suppress.main"), samples);
        CheckTransform("intermediate", Package(rare.Replace("Byte(adjusted)",
            "Byte((adjusted * 10000000) & 255)"), "Suppress.main"), [.. samples, [255, 255, 255]]);
        CheckTransform("channels", Package(channels, "Events.main"), samples, 0);
        CheckTransform("contrast", Package(contrast, "Photo.main"), samples);
        CheckTransform("curve", Package(curve, "Levels.main"), samples, 48);
        CheckTransform("pulse", Package(Example("Pulse"), "Signal.main"), samples);
        CheckTransform("smooth", Package(Example("Smooth"), "Sensors.main"), samples);
        CheckTransform("edges", Package(Example("Edges").Replace("Width = 1024", "Width = 19"),
            "Camera.main"), samples);

        var orders = Example("Orders");
        var telemetry = Example("Telemetry");
        CheckTransform("orders", Package(orders, "Warehouse.main"),
            [[], [0, 3, 2, 7, 0, 3, 4, 5], [255, 255, 255, 255], [2], Data(35), Data(64), []]);
        byte[][] readings = [[], [36, 0, 255, 0, 36, 251], [1, 1, 2], [1, 2], Data(66), Data(131), []];
        CheckTransform("telemetry", Package(telemetry, "Monitoring.main"), readings);
        CheckTransform("minimum", Package(telemetry.Replace("old.highest >", "old.highest <"),
            "Monitoring.main"), readings);

        foreach (var invalid in new[]
        {
            Package(channels.Replace("1 + eventCode / 16", "2048"), "Events.main"),
            Package(channels.Replace("eventCode & 15", "eventCode + 1"), "Events.main"),
            Package(rare.Replace("bins[level] + 1", "bins[0] + 1"), "Suppress.main"),
            Package(contrast.Replace("total + bins[i]", "total + bins[i] * 10000000"), "Photo.main"),
            Package(curve.Replace("samples[i]", "samples[i + 1]"), "Levels.main"),
            Package(orders.Replace("& 31", "& 63"), "Warehouse.main"),
            Package(orders.Replace("start + 3", "start + 4"), "Warehouse.main"),
            Package(orders.Replace("prior.revenue + cost", "prior.items + cost"), "Warehouse.main"),
            Package(orders.Replace("j < ByteCount(data) / 4", "j < ByteCount(data) / 3"), "Warehouse.main")
        })
        {
            Refuse(() => NumericWasm.EmitArrays(invalid));
            Refuse(() => Cil.EmitArrays(invalid));
        }
    }

    private static void CheckTransform(string name, EntryPackage original, byte[][] samples, byte? limit = null)
    {
        var package = EntryPackage.Read(original.Write());
        var runner = new EntryRunner(package.Link(package.Exports, [])[package.Exports.Single()],
            (_, _) => throw new Exception("Unexpected host operation."));
        byte[] wasm = NumericWasm.EmitArrays(package);
        if (!wasm.SequenceEqual(NumericWasm.EmitArrays(original))) throw new Exception($"Unstable {name} image.");
        var transform = Assembly.Load(Cil.EmitArrays(package)).GetType("Give.Generated.Arrays")!
            .GetMethod("Run")!.CreateDelegate<Transform>();
        var vectors = new List<object>();
        foreach (var input in samples)
        {
            int status = 0;
            byte[]? expected = null;
            try { expected = (byte[])runner.RunChecked([input]); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { status = (int)failure + 1; }
            int actual = transform([input], out var result);
            if (actual != status || (expected == null ? result != null : result == null || !expected.SequenceEqual(result)))
                throw new Exception($"{name} CIL output differs from checked execution for {input.Length} bytes.");
            vectors.Add(new { input, status, expected });
        }
        // A full-size input and destination exactly fill the caller memory.
        // Use constant inputs and independent answers at this size.
        if (limit.HasValue)
        {
            byte[] input = new byte[Monad.Runtime.Library.MaxUnits];
            Array.Fill(input, byte.MaxValue);
            if (transform([input], out var result) != 0 || result?.Length != input.Length ||
                result.Any(b => b != limit.Value)) throw new Exception($"{name} CIL limit failed.");
        }
        Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, vectors, limit }));
    }
}
