// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using static Monad.Library.ReplayFiles;

namespace Monad.Library;

internal static class BuildTraceCommand
{
    internal static int Linked(string library, string? pin, string caller)
    {
        var source = Saved(caller, true, out string sourceSha256, out string? manifestSha256);
        string? librarySha256 = null, libraryManifestSha256 = null;
        var trace = pin == null
            ? GivePackage.TraceBuild(source, Saved(library, false, out librarySha256, out libraryManifestSha256))
            : GivePackage.TraceBuild(source, GiveModule.Read(ModuleCommands.ReadBytes(library), pin));

        object? Site(GiveLinkSite? site) => site is { } s ? Locate(trace.Sources, s) : null;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            schema = "give.linked-build.v1", stage = "compiler", trace.Success, trace.Truncated,
            sourceSha256, manifestSha256, librarySha256, libraryManifestSha256, moduleSha256 = pin,
            sources = trace.Sources.Select(s => Hash(Utf8.GetBytes(s.Text))),
            diagnostic = trace.Diagnostic is { } issue
                ? new { issue.Code, issue.Line, issue.Column, site = Site(trace.DiagnosticSite) } : null,
            events = trace.Events.Select(observation =>
            {
                var e = observation.Event;
                return new { e.Function, e.Iteration, e.Slot, e.Operation, e.Phase, e.Value, e.Line, e.Column,
                    e.Initializer, e.Evaluator, e.Origin, e.Operands,
                    site = Site(observation.Site), initializerSite = Site(observation.InitializerSite) };
            })
        }, JsonSerializerOptions.Web));
        return 0;
    }

    internal static int Run(string path)
    {
        // Recording can succeed even when binding failed. Never emit an executable.
        var trace = DataCompiler.TraceBuild(ModuleCommands.Load(path));
        Console.WriteLine(JsonSerializer.Serialize(trace, JsonSerializerOptions.Web));
        return 0;
    }
}
