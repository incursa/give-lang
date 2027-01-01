// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace Monad.MapExecution;

/// <summary>Snapshot supplied by the embedding host. Default streams are plain.</summary>
public readonly record struct ConsoleCapabilities(bool Styled, bool Color, bool Interactive)
{
    public static ConsoleCapabilities Terminal(bool outputTerminal, bool inputTerminal, string? term, string? noColor)
    {
        var style = ConsoleStyle.Terminal(outputTerminal, inputTerminal, term, noColor);
        return new(style.Styled, style.Color, style.Interactive);
    }

    internal string Render(string message, string style) =>
        new ConsoleStyle(Styled, Color, Interactive).Render(message, style);
}
