// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.AcceleratorHost;

internal static partial class Checks
{
    private static void Diagnostics()
    {
        var model = Bind();
        var saved = model.Write();
        var plan = new GraphPlan(model);
        JsonDocument Report(GraphResult result, int call)
        {
            string json = PlacementReport.Format(plan.ModelId, "auto", call, "test device", result);
            Check(!json.Contains("private build log", StringComparison.Ordinal) && !json.Contains('\n'),
                "Driver text escaped into the report.");
            var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            Check(root.GetProperty("model").GetString() == plan.ModelId &&
                root.GetProperty("mode").GetString() == "auto" && root.GetProperty("call").GetInt32() == call &&
                root.GetProperty("status").GetInt32() == result.Status, "Lost model, mode or call.");
            return doc;
        }

        foreach (bool probe in new[] { false, true })
        {
            var failure = new DeviceUnavailableException(DeviceFailure.Allocation, "private build log\nmore",
                stage: DeviceStage.Upload, nativeStatus: Cl.Allocation);
            var mock = new TestDevice { Error = failure, FailAt = 2 };
            var runner = new GraphRunner(plan, mock);
            var requested = probe ? Route.Compare : Route.Device;
            var answer = runner.Run(Sample(), Mode.Automatic, maxIterations: 16,
                choose: (_, _) => new(requested, "cost decision"));
            Equal(answer, Expected());
            Order(plan.Graph, answer);
            using var first = Report(answer, 1);
            var outage = first.RootElement.GetProperty("outage");
            Check(outage.GetProperty("detectedThisCall").GetBoolean() && outage.GetProperty("slot").GetInt32() == 3 &&
                outage.GetProperty("failure").GetString() == "Allocation" &&
                outage.GetProperty("stage").GetString() == "Upload" &&
                outage.GetProperty("nativeStatus").GetInt32() == Cl.Allocation, "Lost outage evidence.");
            var visits = first.RootElement.GetProperty("visits");
            var failed = visits[1];
            Check(failed.GetProperty("plannedRoute").GetString() == requested.ToString() &&
                failed.GetProperty("plannedReason").GetString() == "cost decision" &&
                failed.GetProperty("route").GetString() == "Cpu" &&
                failed.GetProperty("recovery").GetString() == (probe ? "UseReference" : "Recompute") &&
                failed.GetProperty("failure").GetString() == "Allocation", "Lost original or recovered placement.");
            // Result.second demands the three-byte right argument first.
            Check(visits[0].GetProperty("uploaded").GetInt32() == 3 &&
                visits[0].GetProperty("downloaded").GetInt32() == 3 &&
                failed.GetProperty("bytes").GetInt32() == 5 && failed.GetProperty("uploaded").GetInt32() == 0 &&
                failed.GetProperty("downloaded").GetInt32() == 0 &&
                failed.GetProperty("readbackUs").ValueKind == JsonValueKind.Null, "Counted an unconfirmed transfer.");
            Check(visits[2].GetProperty("recovery").ValueKind == JsonValueKind.Null &&
                visits[3].GetProperty("plannedRoute").GetString() == requested.ToString() &&
                visits[3].GetProperty("recovery").GetString() == "Bypass" &&
                visits[3].GetProperty("failure").ValueKind == JsonValueKind.Null, "A bypass appeared as a new outage.");

            var later = runner.Run(Sample(), Mode.Automatic, choose: (_, _) => throw new Exception("Reprobed."));
            Equal(later, Expected());
            using var next = Report(later, 2);
            var prior = next.RootElement.GetProperty("outage");
            Check(!prior.GetProperty("detectedThisCall").GetBoolean() && prior.GetProperty("slot").GetInt32() == 3 &&
                later.Visits.All(v => v.Planned.Route == Route.Cpu && v.Recovery == null && v.Failure == null),
                "Offline history appeared as another attempt.");
            var denied = Throws<DeviceUnavailableException>(() => runner.Run(Sample(), Mode.Device), "slot 3");
            Check(denied.NativeStatus == Cl.Allocation && denied.Stage == DeviceStage.Upload &&
                mock.Attempts == 2 && mock.Drains == 1, "A forced call lost the cause or reopened the queue.");
        }

        var offline = new GraphRunner(plan);
        var cpu = offline.Run(Sample(), Mode.Automatic);
        using var absent = Report(cpu, 1);
        Check(absent.RootElement.GetProperty("outage").ValueKind == JsonValueKind.Null &&
            cpu.Visits.All(v => v.Recovery == null), "Reported a failed submission without a device.");
        var refused = offline.Run([new byte[524288], new byte[524289]], Mode.Automatic);
        using var report = Report(refused, 2);
        var join = report.RootElement.GetProperty("rejectedJoin");
        Check(join.GetProperty("slot").GetInt32() == 4 && join.GetProperty("bytes").GetInt32() == 1048577 &&
            join.GetProperty("limit").GetInt32() == 1048576 && refused.Visits.Length == 0, "Missing join refusal.");
        using var output = new MemoryStream();
        refused.Publish(output);
        Check(Encoding.ASCII.GetString(output.ToArray()) == "5,,,\n", "Join diagnostics changed status output.");
        Check(model.Write().SequenceEqual(saved), "Diagnostics entered the package.");
    }
}
