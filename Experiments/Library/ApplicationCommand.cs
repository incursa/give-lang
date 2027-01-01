// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Library;

internal static class ApplicationCommand
{
    internal static int Run(string path)
    {
        var project = GiveProject.Load(path, out var manifest);
        if (project.Profile != "give") throw new InvalidDataException("Expected a Give v3 project.");
        var result = DataCompiler.ObserveApplication(project.Tree, out var sites);
        var source = project.Tree.SourceText;
        foreach (var issue in result.Diagnostics) Console.Error.WriteLine(source.Format(issue));
        if (!result.Diagnostics.IsEmpty) return 1;
        if ((result.Transform?.Package ?? result.Entries) is not { } app)
        {
            Program.WritePlan(result);
            return 0;
        }
        var bytes = result.Transform?.Write() ?? app.Write();
        ApplicationChannel.Send(new
        {
            schema = "give.editor.sites.v1",
            source = ApplicationChannel.Digest(Encoding.UTF8.GetBytes(source.Text)),
            manifest = ApplicationChannel.Digest(Encoding.UTF8.GetBytes(manifest)),
            plan = ApplicationChannel.Digest(bytes),
            methods = app.Definitions.Select(body => new { method = body.Name,
                slots = sites.For(body.Plan).Select(span => new[] {span.Start,span.Length}) })
        });
        if (result.Transform != null) Console.OpenStandardOutput().Write(bytes);
        else Program.WriteDocument(Encoding.UTF8.GetString(bytes), EntryPackage.MaxBytes);
        return 0;
    }
}
