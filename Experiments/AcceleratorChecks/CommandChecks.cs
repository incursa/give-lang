// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Monad.AcceleratorHost;

internal static partial class Checks
{
    private static void ClosedPipe(string model, string first, string second)
    {
        // A line larger than a pipe buffer cannot finish before we close the reader.
        File.WriteAllBytes(first, new byte[262144]);
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { typeof(Program).Assembly.Location, "cpu", "--model", model, first, second, first, second }
        };
        using var child = Process.Start(start)!;
        child.StandardOutput.Close();
        string trace = child.StandardError.ReadToEnd();
        child.WaitForExit();
        var lines = trace.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Check(child.ExitCode == 1 && lines is [var report, "Console write failed."] && report.StartsWith('{'),
            $"Unexpected output after a closed pipe (exit {child.ExitCode}): {trace}");
    }

    private sealed class FailedTrace : StringWriter
    {
        internal int Attempts;
        public override void WriteLine(string? value)
        {
            Attempts++;
            throw new IOException("trace unavailable");
        }
    }

    private static void Commands(bool physical)
    {
        var directory = Directory.CreateTempSubdirectory("give-graph-");
        string PathFor(string name) => Path.Combine(directory.FullName, name);
        string source = PathFor("Samples.gv"), saved = PathFor("samples.json");
        string first = PathFor("first"), second = PathFor("second");
        string text = "0," + string.Join(',', Expected().Select(x => Convert.ToBase64String(x))) + "\n";
        var package = Bind();
        var plan = new GraphPlan(package);
        try
        {
            File.WriteAllText(source, Source);
            File.WriteAllBytes(saved, package.Write());
            File.WriteAllBytes(first, Sample()[0]);
            File.WriteAllBytes(second, Sample()[1]);
            string Call(string[] args, out string log)
            {
                using var output = new MemoryStream();
                using var trace = new StringWriter();
                Program.Run(args, output, trace, default);
                log = trace.ToString();
                return Encoding.UTF8.GetString(output.ToArray());
            }

            string[] fromSource = ["--graph", "Samples.Process", source];
            string[] fromModel = ["--model", saved];
            var description = Call(["explain", .. fromSource], out var empty);
            using (var doc = JsonDocument.Parse(description))
            {
                var nodes = doc.RootElement.GetProperty("nodes");
                Check(empty == "" && nodes.GetArrayLength() == 4 && !nodes[2].GetProperty("eligible").GetBoolean()
                    && doc.RootElement.GetProperty("model").GetString() == plan.ModelId, "Incorrect eligibility report.");
            }
            Check(Call(["cpu", .. fromSource, first, second], out _) == text, "Source command output.");
            File.Delete(source);
            foreach (var mode in physical ? new[] { "cpu", "auto", "gpu", "compare" } : new[] { "cpu", "auto" })
            {
                var actual = Call([mode, .. fromModel, first, second, first, second], out string log);
                Check(actual == text + text, "Reopened model output.");
                string[] lines = log.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Check(lines.Length == 2, "Expected one report per invocation.");
                for (int i = 0; i < lines.Length; i++)
                {
                    using var doc = JsonDocument.Parse(lines[i]);
                    var report = doc.RootElement;
                    Check(report.GetProperty("model").GetString() == plan.ModelId &&
                        report.GetProperty("mode").GetString() == mode && report.GetProperty("call").GetInt32() == i + 1 &&
                        report.GetProperty("remaining").GetInt32() == 1 - i &&
                        report.GetProperty("visits").GetArrayLength() == 4, "Model identity or trace changed.");
                    Check(report.GetProperty("outage").ValueKind == JsonValueKind.Null &&
                        report.GetProperty("rejectedJoin").ValueKind == JsonValueKind.Null, "Reported a spurious failure.");
                    Check((report.GetProperty("device").ValueKind == JsonValueKind.Null) == (mode is "auto" or "cpu"),
                        "Unexpected device initialization.");
                }

                // Looking ahead for a cost estimate must not make a later
                // unreadable input replace this call or its output error.
                string[] laterMissing = [mode, .. fromModel, first, second, first, PathFor("missing")];
                using var committed = new MemoryStream();
                using var reports = new StringWriter();
                Throws<FileNotFoundException>(() => Program.Run(laterMissing, committed, reports, default));
                Check(Encoding.UTF8.GetString(committed.ToArray()) == text,
                    $"A later input failure suppressed or repeated an earlier {mode} result.");
                using var priorReport = JsonDocument.Parse(reports.ToString());
                Check(priorReport.RootElement.GetProperty("call").GetInt32() == 1 &&
                    priorReport.RootElement.GetProperty("remaining").GetInt32() == 0,
                    "An unreadable input contributed to a future cost estimate.");
                using var failedOutput = new BrokenStream();
                Throws<IOException>(() => Program.Run(laterMissing, failedOutput, TextWriter.Null, default),
                    "partial write");
                Check(failedOutput.Writes == 1, "A later input masked a failed publication.");
            }
            Throws<InvalidDataException>(() => Call(["cpu", .. fromModel, first], out _), "groups of 2");
            Throws<InvalidDataException>(() => Call(["other", .. fromModel, first, second], out _));
            using var broken = new BrokenStream();
            using var trace = new StringWriter();
            Throws<IOException>(() => Program.Run(["auto", .. fromModel, first, second, first, second],
                broken, trace, default), "partial write");
            Check(broken.Writes == 1 && trace.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1,
                "A broken stream started another graph.");
            using var failedTrace = new FailedTrace();
            using var untouched = new MemoryStream();
            Throws<IOException>(() => Program.Run(["cpu", .. fromModel, first, second, first, second],
                untouched, failedTrace, default), "trace unavailable");
            Check(failedTrace.Attempts == 1 && untouched.Length == 0, "A failed trace caused publication or replay.");
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Throws<OperationCanceledException>(() => Program.Run(["gpu", "--model", source, first, second],
                untouched, failedTrace, stop.Token));
            Check(failedTrace.Attempts == 1 && untouched.Length == 0, "Canceled command produced output.");
            ClosedPipe(saved, first, second);
            File.WriteAllText(saved, "{}");
            Throws<InvalidDataException>(() => Call(["cpu", .. fromModel, first, second], out _));
        }
        finally
        {
            foreach (var path in new[] { first, second, saved, source }) File.Delete(path);
            directory.Delete();
        }
    }
}
