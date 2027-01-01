// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Compiler;

namespace Monad;

public static partial class GeneratedChecks
{
    // This printer gets a validated v0 Source. Record offsets as we write, without
    // consulting the compiler's token stream, syntax nodes or location map.
    private sealed class TextPrinter(bool trivia)
    {
        private readonly StringBuilder text = new();
        public Dictionary<string, TextSpan> Locations { get; } = new(StringComparer.Ordinal);
        private int line;

        private void Break(int depth)
        {
            if (trivia)
            {
                if (line % 3 == 0) text.Append(" // } else {");
                text.Append((line++ % 3) switch { 0 => "\r\n", 1 => "\r", _ => "\n" });
                text.Append('\t', depth);
            }
            else text.Append('\n').Append(' ', depth * 2);
        }

        private void Mark(string path, int start) => Locations.Add(path, TextSpan.FromBounds(start, text.Length));

        // v0 admits these spellings in every identifier position. Text has no
        // identifier escape. Never rename a resource or skip the generated case.
        private void Name(string name, string path)
        {
            if (name is "fn" or "let" or "call" or "serial" or "par" or "if" or "else" or "return")
                throw new InvalidDataException($"{path} cannot represent reserved name '{name}' in .msf.");
            text.Append(name);
        }

        private void Identifier(string name, string path)
        {
            int start = text.Length;
            Name(name, path);
            Mark(path, start);
        }

        private void WriteReference(string reference, string path)
        {
            int start = text.Length;
            int dot = reference.IndexOf('.');
            if (dot < 0) Name(reference, path);
            else
            {
                Name(reference[..dot], path);
                text.Append(trivia ? "/*📍*/ .\t" : ".");
                Name(reference[(dot + 1)..], path);
            }
            Mark(path, start);
        }

        public string Print(Source source)
        {
            if (trivia) text.Append("/* 📍 */ ");
            for (int i = 0; i < source.Functions.Length; i++)
            {
                if (i > 0) Break(0);
                var function = source.Functions[i];
                string path = $"/functions/{i}";
                int start = text.Length;
                text.Append(trivia ? "fn/**/" : "fn ");
                Identifier(function.Name, path + "/name");
                text.Append('(');
                for (int j = 0; j < function.Parameters.Length; j++)
                {
                    if (j > 0) text.Append(", ");
                    Identifier(function.Parameters[j], $"{path}/parameters/{j}");
                }
                text.Append(") {");
                Body(function.Body, path + "/body", 1);
                Break(1);
                text.Append("return {");
                bool first = true;
                foreach (var (port, value) in function.Returns)
                {
                    if (!first) text.Append(", ");
                    first = false;
                    string field = $"{path}/returns/{port}";
                    Name(port, field);
                    text.Append(" = ");
                    WriteReference(value, field);
                }
                text.Append("};");
                Break(0);
                text.Append('}');
                Mark(path, start);
                Mark(path + "/body", start);
            }
            if (trivia) text.Append(" // end 📍");
            Mark("/functions", 0);
            return text.ToString();
        }

        private void Body(Step[] steps, string path, int depth)
        {
            for (int i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                string at = $"{path}/{i}";
                Break(depth);
                int start = text.Length;
                text.Append(step.Body == null ? "let" : step.Op);
                text.Append(trivia ? "/*📍*/" : " ");
                Identifier(step.Id, at + "/id");
                if (step.Body == null)
                {
                    text.Append(" = ");
                    Expression(step, at);
                    text.Append(';');
                }
                else
                {
                    if (step.Op == "if")
                    {
                        text.Append(" (");
                        WriteReference(step.Args![0], at + "/args/0");
                        text.Append(')');
                    }
                    Block(step.Body, at + "/body");
                    if (step.Else != null)
                    {
                        text.Append(" else");
                        Block(step.Else, at + "/else");
                        Mark(at + "/else", start);
                    }
                    Mark(at + "/body", start);
                }
                Mark(at, start);
            }

            void Block(Step[] children, string pointer)
            {
                text.Append(" {");
                Body(children, pointer, depth + 1);
                if (children.Length > 0) Break(depth);
                text.Append('}');
            }
        }

        private void Expression(Step step, string path)
        {
            if (step.Value is int value)
            {
                int start = text.Length;
                if (value < 0) text.Append(trivia ? "-/* sign */" : "-");
                text.Append(Math.Abs((long)value).ToString(CultureInfo.InvariantCulture));
                Mark(path + "/value", start);
                return;
            }
            if (step.Function != null)
            {
                text.Append("call ");
                Identifier(step.Function, path + "/function");
            }
            else Identifier(step.Op, path + "/op");
            text.Append('(');
            if (step.Resource != null) Identifier(step.Resource, path + "/resource");
            var args = step.Args ?? [];
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0 || step.Resource != null) text.Append(", ");
                WriteReference(args[i], $"{path}/args/{i}");
            }
            text.Append(')');
        }
    }
}
