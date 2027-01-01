// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Hosting;
global using Microsoft.AspNetCore.Http;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
using System.Text.Json;
using Monad.Compiler;
using Monad.MapExecution;
using Monad.Web;
using static Monad.Library.ReplayFiles;

namespace Give.HttpDebug;

// This executable belongs to one editor session. The two file arguments
// come from its trusted selection. The only control channel is the private
// pipe. No endpoint accepts a path, a plan or debugger commands.
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args is not [var caller, var helper])
                throw new InvalidDataException("Select a caller and a different saved library.");
            var pair = BindFolder(caller, helper);
            var link = pair.Link;
            var plan = link.Plan;
            ScalarRunner.ValidateDebugBody(plan);
            var ready = new
            {
                kind = "ready", schema = "give.http-debug.v1", link.Entry, pair.PlanSha256,
                pair.SourceSha256, pair.ManifestSha256, pair.LibrarySha256, pair.LibraryManifestSha256,
                moduleSha256 = (string?)null,
                sources = link.Sources.Select(s => Hash(Utf8.GetBytes(s.Text))),
                resultSlot = plan.Body.Result,
                operations = plan.Body.Steps.Select((step, i) => new
                {
                    slot = step.Activity.Id, operation = step.Activity.Name, step.Activity.Type,
                    step.Activity.Inputs,
                    path = link.Origins[i].Select(site => Locate(link.Sources, site))
                })
            };
            var owner = new Control();
            owner.Send(ready);
            // Wait for source validation and DAP configuration before opening
            // even a loopback socket. EOF at any point ends this session.
            if (Console.ReadLine() != "listen") return 0;
            return Serve(link, owner).GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static async Task<int> Serve(GiveLinkedScalar link, Control owner)
    {
        using var shutdown = new CancellationTokenSource();
        var requests = new Requests(link, owner, shutdown.Token);
        await using var app = Loopback.Create(0, 1, requests.Run);
        using var signal = app.Lifetime.ApplicationStopping.Register(owner.Stop);
        await app.StartAsync();
        owner.Send(new { kind = "listening", url = app.Urls.Single() });
        var reader = new Thread(owner.Read) { IsBackground = true, Name = "Give editor commands" };
        reader.Start();
        await owner.Stopped;
        shutdown.Cancel();
        // Do not let an unrelated client holding a partial body own the host.
        await app.StopAsync(TimeSpan.FromSeconds(2));
        return owner.Failed ? 1 : 0;
    }
}
