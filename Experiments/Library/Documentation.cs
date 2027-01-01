// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Xml;
using System.Xml.Linq;
using Monad.Compiler;

namespace Monad.Library;

/// <summary>Translate adjacent plain-text /// comments to CLR XML documentation.
/// The member IDs use the public CLR signature, independent of lowering details.</summary>
internal static class Documentation
{
    internal static string? Summary(LibraryProject project, FunctionSyntax declaration)
    {
        var token = declaration.SerialKeyword ?? declaration.ReturnType ?? declaration.Name;
        var comments = new Stack<string>();
        int fileStart = token.Span.Start - project.Locate(token.Span).Start;
        bool newline = false;
        foreach (var part in token.LeadingTrivia.Reverse())
        {
            if (part.Span.Start < fileStart) break;
            if (part.Kind == TriviaKind.Whitespace) continue;
            if (part.Kind == TriviaKind.LineBreak && !newline)
            {
                newline = true;
                continue;
            }
            if (part.Kind != TriviaKind.LineComment || !part.Text.StartsWith("///", StringComparison.Ordinal)) break;
            comments.Push(part.Text[3..].Trim());
            newline = false;
        }
        return comments.Count == 0 ? null : string.Join(" ", comments);
    }

    internal static byte[]? Create(LibraryProject project, ImmutableArray<LibraryFunction> functions)
    {
        var declarations = project.Tree.Root.Functions.ToDictionary(f => f.Name.Text, StringComparer.Ordinal);
        var members = new XElement("members");
        foreach (var f in functions)
        {
            var summary = Summary(project, declarations[f.Name]);
            var claims = f.ClrImports.Where(i => !i.Groups.IsDefault).ToArray();
            if (summary == null && claims.Length == 0) continue;
            string id = $"M:{project.Type}.{f.Name}";
            var parameters = f.ParameterKinds.Select(Clr).Concat(f.ClrImports.Select(Callback)).ToList();
            if (f.IsAsync) parameters.Add("System.Threading.CancellationToken");
            if (parameters.Count != 0) id += $"({string.Join(",", parameters)})";
            // An ill-formed XML control in a source comment must not corrupt the sidecar.
            var member = new XElement("member", new XAttribute("name", id));
            if (summary != null)
            {
                try { XmlConvert.VerifyXmlChars(summary); }
                catch (XmlException) { throw new InvalidDataException($"Invalid XML character in documentation for {f.Name}."); }
                member.Add(new XElement("summary", summary));
            }
            if (claims.Length != 0)
            {
                member.Add(new XElement("remarks",
                    "Use the same provider scope for each method on a given receiver and distinct scopes for different receivers. " +
                    "Conflicting methods run in order. Each claim lasts through callback completion. The export has no rollback."));
                foreach (var import in claims)
                    member.Add(new XElement("param", new XAttribute("name", import.Name),
                        $"Receiver {import.Resource} requires exclusive access to {string.Join(", ", import.Groups)}."));
            }
            members.Add(member);
        }
        if (!members.HasElements) return null;
        var document = new XDocument(new XElement("doc",
            new XElement("assembly", new XElement("name", project.Assembly)), members));
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new() { Indent = true, NewLineChars = "\n" }))
            document.Save(writer);
        return stream.ToArray();
    }

    private static string Callback(ClrImport import)
    {
        var input = Clr(import.Input);
        if (import.SecondInput is { } second) input += "," + Clr(second);
        var output = Clr(import.Output);
        string signature = import.Effect == ClrEffect.Pure
            ? $"System.Func{{{input},{output}}}"
            : $"System.Func{{{input},System.Threading.CancellationToken,System.Threading.Tasks.Task{{{output}}}}}";
        return import.Groups.IsDefault ? signature : $"Monad.Runtime.ResourceMethod{{{signature}}}";
    }

    private static string Clr(TextKind kind) => kind switch
    {
        TextKind.Int => "System.Int32",
        TextKind.Text => "System.String",
        TextKind.Bytes => "System.Byte[]",
        TextKind.Lines => "System.String[]",
        _ => throw new InvalidDataException("Unsupported public type.")
    };
}
