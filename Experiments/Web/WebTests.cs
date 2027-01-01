// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Json;
using System.Text;
using Monad.Apps;

namespace Monad.Web;

internal static class WebTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name + ".msf");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task Test()
    {
        Require(Program.Parse(["serve", "a.msf"]) == ("a.msf", 0, 256), "Unexpected defaults");
        Require(Program.Parse(["serve", "a.msf", "--max-reads", "1", "--port", "65535"]) ==
            ("a.msf", 65535, 1), "Unexpected explicit settings");
        foreach (string args in new[] { "--port -1", "--port 65536", "--port 1 --port 2", "--max-reads 0",
            "--max-reads 257", "--max-reads", "--urls http://localhost" })
        {
            try { Program.Parse(["serve", "a.msf", .. args.Split(' ')]); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException($"Unexpectedly accepted {args}");
        }
        await GiveRequests();
        await Calculator();
        await Cancellation();
        Console.WriteLine("PASS Kestrel loopback, strict inputs, arithmetic, concurrency, abort and graph cancellation");
    }

    private static HttpClient Connect(WebApplication server)
    {
        var address = new Uri(server.Urls.Single());
        Require(address.Host == "127.0.0.1" && address.Port > 0 && address.Scheme == "http", "Wrong listener");
        return new(new HttpClientHandler { UseProxy = false }) { BaseAddress = address, Timeout = Watchdog };
    }

    private static async Task<Report> ReportFrom(HttpResponseMessage response, int status, int? expected)
    {
        Require((int)response.StatusCode == status, $"Expected {status}, got {response.StatusCode}");
        var report = await response.Content.ReadFromJsonAsync<Report>() ?? throw new InvalidDataException();
        Require(report.Result == expected && report.Success == (status == 200) && report.Events[^1].Kind == "drain",
            "Invalid result or missing drain");
        return report;
    }

    private static async Task GiveRequests()
    {
        Require(GiveEndpoint.Port([]) == 0 && GiveEndpoint.Port(["--port", "65535"]) == 65535, "Give port");
        foreach (string args in new[] { "--port", "--port 65536", "--port -1", "--port 0 --port 1", "caller.gv" })
        {
            try { GiveEndpoint.Port(args.Split(' ')); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException($"Unexpectedly accepted {args}");
        }

        int calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int Count(long[] input, out long result)
        {
            Interlocked.Increment(ref calls);
            Require(input.Length == 1, "Wrong kernel shape");
            if (input[0] == 17)
            {
                started.SetResult();
                Require(release.Wait(Watchdog), "Held kernel was not released");
            }
            // A failed call can never contribute a result, even when its
            // output cell contains a nonzero value.
            result = input[0];
            return input[0] is >= 1 and <= 5 ? (int)input[0] : 0;
        }

        await using var server = GiveEndpoint.Create(0, Count);
        await server.StartAsync();
        try
        {
            using var client = Connect(server);
            foreach (string body in new[] { "", "{}", "null", "[]", "1", "{", """{"other":0}""",
                         """{"input":0,"input":1}""", """{"input":1.0}""", """{"input":1e0}""",
                         """{"input":"1"}""", """{"input":false}""", """{"input":2147483648}""",
                         """{"input":-2147483649}""", """{"input":1,"source":3}""" })
            {
                using var message = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await client.PostAsync("/run", message);
                Require(response.StatusCode == HttpStatusCode.BadRequest, $"Expected invalid input for {body}");
            }
            foreach (var (route, media, status) in new[]
            {
                ("/run?input=2", "application/json", 400), ("/run", "text/plain", 415),
                ("/run", "application/json", 413)
            })
            {
                const string valid = """{"input":1}""";
                using var message = new StringContent(status == 413 ? valid.PadRight(65537) : valid, Encoding.UTF8, media);
                using var response = await client.PostAsync(route, message);
                Require((int)response.StatusCode == status, $"Expected {status} before invocation");
            }
            Require(Volatile.Read(ref calls) == 0, "Malformed request reached Give");

            string[] failures = ["Overflow", "DivisionByZero", "Bounds", "Contract", "InvalidValue"];
            for (int i = 0; i < failures.Length; i++)
            {
                using var response = await client.PostAsJsonAsync("/run", new { input = i + 1 });
                Require((int)response.StatusCode == 422 && await response.Content.ReadAsStringAsync() ==
                    $$"""{"success":false,"failure":"{{failures[i]}}"}""", $"Failure status {i + 1}");
            }

            // Hold one real HTTP request inside the synchronous kernel.
            // Another must finish with its own input before the first drains.
            var held = client.PostAsJsonAsync("/run", new { input = 17 });
            await started.Task.WaitAsync(Watchdog);
            using var other = await client.PostAsJsonAsync("/run", new { input = int.MinValue });
            Require(other.IsSuccessStatusCode &&
                await other.Content.ReadAsStringAsync() == """{"success":true,"result":-2147483648}""", "Peer result");
            var stopped = server.StopAsync();
            Require(!held.IsCompleted && !stopped.IsCompleted, "Shutdown skipped an active kernel");
            release.Set();
            using var done = await held;
            Require(done.IsSuccessStatusCode &&
                await done.Content.ReadAsStringAsync() == """{"success":true,"result":17}""", "Drained result");
            await stopped.WaitAsync(Watchdog);
            Require(calls == failures.Length + 2, "Duplicated kernel call");
        }
        finally
        {
            release.Set();
            await server.StopAsync();
        }
        Console.WriteLine("PASS Give HTTP validation before dispatch, overlap, separate inputs and graceful drain");
    }

    private static async Task Calculator()
    {
        await using var server = Server.Create(Sample("calculator"), 0, 256);
        await server.StartAsync();
        try
        {
            using var client = Connect(server);
            var health = await client.GetFromJsonAsync<Dictionary<string,string>>("/health");
            Require(health?["status"] == "ok", "Health failed");
            using var get = await client.GetAsync("/run");
            using var missing = await client.GetAsync("/source");
            Require(get.StatusCode == HttpStatusCode.MethodNotAllowed && missing.StatusCode == HttpStatusCode.NotFound,
                "Wrong method or unknown endpoint");

            async Task Reject(string json, int status = 400, string type = "application/json", string route = "/run")
            {
                using var content = new StringContent(json, Encoding.UTF8, type);
                using var response = await client.PostAsync(route, content);
                Require((int)response.StatusCode == status, $"Expected {status}, got {response.StatusCode} for {json.Length} bytes");
            }
            const string valid = """{"left":6,"op":3,"right":7}""";
            foreach (string invalid in new[]
            {
                "", "null", "[]", "{", "{}", valid + "{}", valid.Replace("left", "Left"),
                valid.Replace("left", "source"), valid.Replace("6", "2147483648"), valid.Replace("6", "-2147483649"),
                valid.Replace("6", "6.0"), valid.Replace("6", "6e0"), valid.Replace("6", "\"6\""),
                valid.Replace("6", "true"), valid.Replace("6", "null"), valid.Replace("6", "{}"),
                valid.Replace("3", "0"), valid.Replace("3", "6"), valid.Replace("6", "6,\"left\":1"),
                valid.Replace("6", "6,\"\\u006ceft\":2"), valid.Replace("6", "6,\"source\":0"),
                valid.Replace("left", "\\ud800")
            }) await Reject(invalid);
            await Reject(valid, 415, "text/plain");
            await Reject(valid, route: "/run?source=other");
            await Reject(valid.PadRight(65537), 413);
            using var chunked = new HttpRequestMessage(HttpMethod.Post, "/run")
            {
                Content = new StringContent(valid.PadRight(65537), Encoding.UTF8, "application/json")
            };
            chunked.Headers.TransferEncodingChunked = true;
            using var large = await client.SendAsync(chunked);
            Require((int)large.StatusCode == 413, "Chunked request bypassed limit");
            using var boundary = await client.PostAsync("/run",
                new StringContent(valid.PadRight(65536), Encoding.UTF8, "application/json"));
            await ReportFrom(boundary, 200, 42);
            using var failed = await client.PostAsJsonAsync("/run", new { left = 9, op = 4, right = 0 });
            var failure = await ReportFrom(failed, 422, null);
            Require(failure.Events.Any(e => e.Kind == "failed" && e.Error == "division by zero"), "Lost graph fault");
            await Task.WhenAll(Enumerable.Range(0, 16).Select(async i =>
            {
                using var response = await client.PostAsJsonAsync("/run", new { left = int.MaxValue, op = 1, right = i });
                await ReportFrom(response, 200, unchecked(int.MaxValue + i));
            }));
        }
        finally { await server.StopAsync(); }
    }

    private static async Task Cancellation()
    {
        static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Gate();
        var second = Gate();
        var release = Gate();
        var aborted = Gate();
        int calls = 0;
        async Task Hold(int milliseconds, CancellationToken token)
        {
            int id = Interlocked.Increment(ref calls);
            if (id == 1) first.SetResult();
            if (id == 2) second.SetResult();
            try { await release.Task.WaitAsync(Watchdog, token); }
            catch (OperationCanceledException) when (id == 1) { aborted.SetResult(); throw; }
        }

        await using var server = Server.Create(Sample("quote"), 0, 1, Hold);
        await server.StartAsync();
        try
        {
            using var client = Connect(server);
            using var stop = new CancellationTokenSource();
            var dropped = client.PostAsJsonAsync("/run", new { number = 10, remote = 8 }, stop.Token);
            await first.Task.WaitAsync(Watchdog);
            var kept = client.PostAsJsonAsync("/run", new { number = 11, remote = 9 });
            await second.Task.WaitAsync(Watchdog);
            using var retail = await client.PostAsJsonAsync("/run", new { number = 4, remote = 5 });
            var report = await ReportFrom(retail, 200, 48);
            Require(report.Events.Where(e => e.Resource == "remote").Select(e => e.Kind)
                .SequenceEqual(["start", "cancel-request", "canceled"]), "Graph cancellation lost token identity");

            stop.Cancel();
            try { using var unexpected = await dropped; throw new InvalidOperationException("Disconnect ignored"); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            await aborted.Task.WaitAsync(Watchdog);
            Require(!kept.IsCompleted, "Disconnected request affected another invocation");
            release.SetResult();
            using var success = await kept;
            await ReportFrom(success, 200, 110);
        }
        finally
        {
            release.TrySetResult();
            await server.StopAsync();
        }
    }
}
