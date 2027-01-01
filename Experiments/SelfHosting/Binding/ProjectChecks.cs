// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.MapExecution;

namespace SelfHosting.Binding;

[GiveRecord("Frontend.Binding.ProjectState")]
public sealed record ProjectState(Analysis Facts, int NextFile, int FirstSymbol, bool Valid);
[GiveRecord("Frontend.Binding.FileBatch")]
public sealed record FileBatch(Document[] Files, ProjectState State, int File);

internal static partial class BinderChecks
{
    // The component boundary packs a nested array into one inline column.
    // Send all headers but only one file's tape per request. Give owns the
    // traversal order, symbol offsets, diagnostics and accumulated facts.
    static class Staged
    {
        internal static readonly GiveComponent<Document[], ProjectState> Start =
            GivePackage.BindComponent<Document[], ProjectState>("Frontend.Binding.StartProject", BinderModules);
        internal static readonly GiveComponent<FileBatch, ProjectState> Next =
            GivePackage.BindComponent<FileBatch, ProjectState>("Frontend.Binding.BindNext", BinderModules);

        internal static Document[] Headers(Document[] files) =>
            files.Select(file => file with { Syntax = file.Syntax with { Bodies = [] } }).ToArray();

        internal static Analysis Bind(Document[] files, bool check = false)
        {
            var headers = Headers(files);
            var state = check ? Start.RunChecked(headers) : Start.RunPrepared(headers);
            Equal(true, state.Valid, "start project");
            while (state.NextFile < files.Length)
            {
                int file = state.NextFile;
                headers[file] = files[file];
                var batch = new FileBatch(headers, state, file);
                state = check ? Next.RunChecked(batch) : Next.RunPrepared(batch);
                headers[file] = files[file] with { Syntax = files[file].Syntax with { Bodies = [] } };
                Equal(true, state.Valid && state.NextFile > file, "accepted file " + file);
            }
            Equal(files.Length, state.NextFile, "end of project");
            if (state.Facts.Diagnostics.Length == 0)
                Equal(state.Facts.Symbols.Length, state.FirstSymbol, "visited declarations");
            return state.Facts;
        }
    }

    static void CompareStages(Document[] inputs, Analysis expected, bool check = false)
    {
        var result = Staged.Bind(inputs, check);
        Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(result), "whole and staged facts");
    }

    // File-local requests have independent execution sessions. Populate the
    // cache on one thread, then use the original source order for binding.
    static readonly ParallelOptions ParseOptions = new() { MaxDegreeOfParallelism = 4 };
    static void ParseComponents(SourceText[] sources)
    {
        var files = sources.Where(s => !Parsed.ContainsKey(s.Text)).DistinctBy(s => s.Text)
            .OrderByDescending(s => s.Text.Length).ToArray();
        var parsed = new ParsedFile[files.Length];
        Parallel.For(0, files.Length, ParseOptions, i =>
            parsed[i] = parser.RunPrepared(new(files[i].Text, [])));
        for (int i = 0; i < files.Length; i++)
            Parsed.Add(files[i].Text, parsed[i]);
    }

    static void ProjectControls()
    {
        Check("project batches", () =>
        {
            foreach (var stage in new object[] { Staged.Start, Staged.Next })
            {
                int width = StateFields(stage).Max(loop => loop.Width);
                Equal(true, width > 0, "stage loop state");
            }
            const string app = "namespace App; import Lib; public int Run(int x){return Inc(x);}";
            const string lib = "namespace Lib; public int Inc(int x){return x+1;}";
            var docs = ParseProject([new(app, "App.gv"), new(lib, "Lib.gv")], pinned: true);
            var expected = binder.RunPrepared(docs);
            Equal(1, expected.Calls.Length, "cross-file call");
            CompareStages(docs, expected);
            CompareStages(docs, expected, check: true);
            var headers = Staged.Headers(docs);
            var state = Staged.Start.RunPrepared(headers);
            Equal(0, state.NextFile, "first file");
            void Reject(FileBatch batch, string label)
            {
                var bad = Staged.Next.RunPrepared(batch);
                Equal(false, bad.Valid, label);
                Equal((0, 0, 0, 0, 0), (bad.Facts.Symbols.Length, bad.Facts.Types.Length,
                    bad.Facts.Calls.Length, bad.Facts.Diagnostics.Length, bad.Facts.UnsupportedBodies.Length),
                    label + " published facts");
            }
            Reject(new(headers, state, 0), "missing tape");
            Reject(new(docs, state, 1), "skipped file");
            var next = Staged.Next.RunPrepared(new(docs, state, 0));
            Equal(true, next.Valid, "first transition");
            Reject(new(docs, next, 0), "replayed file");
            var final = Staged.Next.RunPrepared(new(docs, next, 1));
            Equal(2, final.NextFile, "completed project");
            Reject(new(docs, final, 2), "extra file");
            var missing = ParseProject([new(app.Replace("Inc(x)", "Missing(x)"), "App.gv"), new(lib, "Lib.gv")]);
            var error = binder.RunPrepared(missing);
            Equal("MS5106", error.Diagnostics.Single().Problem.CodeName, "body error");
            CompareStages(missing, error);
            var aborted = Staged.Next.RunPrepared(new(missing, Staged.Start.RunPrepared(Staged.Headers(missing)), 0));
            Reject(new(missing, aborted, 1), "resume after refusal");
            SourceText[] sources = [new(lib, "A.gv"), new(lib, "B.gv")];
            var duplicate = ParseProject(sources);
            var duplicateError = binder.RunPrepared(duplicate);
            var reference = new GiveCompilation([.. sources.Select(SyntaxTree.ParseGiveText)], []);
            CheckDiagnostics(sources, reference, duplicateError, "MS5103");
            CompareStages(duplicate, duplicateError);
            var stopped = Staged.Start.RunPrepared(Staged.Headers(duplicate));
            Reject(new(duplicate, stopped, 0), "resume after invalid signature");
            Console.WriteLine("PASS staged project facts, checked execution and invalid file batches");
        });
    }
}
