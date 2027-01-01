// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.EmbeddedLanguages;

namespace Monad.Editor;

internal sealed partial class Program
{
    private bool embeddedEnabled = true;
}

internal sealed partial class Document
{
    // This is the editor's registration point. Project text can name a known
    // service. It cannot load an assembly or select an external command.
    private static readonly LanguageServices Services = new([new JsonLanguage()]);
    private ImmutableDictionary<TextSpan, GiveTextArgument> textArguments = ImmutableDictionary<TextSpan, GiveTextArgument>.Empty;
    private ImmutableArray<Notice> notices = [];

    internal bool RefreshNotices(bool enabled)
    {
        ImmutableArray<Notice> next = [];
        if (enabled && IsGive && diagnostics.IsEmpty)
            next = package == null ? Services.Inspect(Tree, textArguments) :
                package.BoundEntries(uri) is { } entries ? Services.Inspect(Tree, entries) : [];
        if (next.Length > 100) next = next[..100];
        if (notices.SequenceEqual(next)) return false;
        notices = next;
        return true;
    }

    // Keep diagnostics consulted by Run independent of optional editor advice.
    internal IEnumerable<object> PublishedDiagnostics() => Diagnostics().Concat(notices.Select(Advisory));

    private object Advisory(Notice notice) => new
    {
        range = Range(notice.Span), severity = 2, notice.Code, source = "Give " + notice.Language,
        notice.Message, data = new { version }
    };

    internal object[] Fixes(JsonElement request)
    {
        if (notices.IsEmpty && diagnostics.IsEmpty) return [];
        var range = request.GetProperty("range");
        int start = Offset(range.GetProperty("start")), end = Offset(range.GetProperty("end"));
        if (start > end) return [];
        if (request.TryGetProperty("context", out var context) && context.TryGetProperty("only", out var only) &&
            !only.EnumerateArray().Any(kind => kind.GetString() == "quickfix")) return [];
        var fixes = new List<object>();
        if (ConsoleStarter(start, end) is { } console) fixes.Add(console);
        if (ForeachFix(start, end) is { } loop) fixes.Add(loop);
        if (IntegerTextFix(start, end) is { } conversion) fixes.Add(conversion);
        foreach (var note in notices)
        {
            if (!note.Delete || note.Span.End < start || note.Span.Start > end) continue;
            var deletion = new { range = Range(note.Span), newText = "" };
            var edit = new { textDocument = new { uri, version }, edits = new[] { deletion } };
            fixes.Add(new { title = note.Message, kind = "quickfix", diagnostics = new[] { Advisory(note) },
                edit = new { documentChanges = new[] { edit } } });
        }
        return [.. fixes];
    }
}
