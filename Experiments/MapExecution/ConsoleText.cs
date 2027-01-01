// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace Monad.MapExecution;

/// <summary>Unicode 17 extended graphemes and Give's deterministic single-line
/// terminal cell estimate. No dependency on a machine's globalization mode.</summary>
public static class ConsoleText
{
    public static int GraphemeCount(string text) => ConsoleUnicode.GraphemeCount(text);
    public static int DisplayWidth(string text) => ConsoleUnicode.DisplayWidth(text);
    public static string GraphemeAt(string text, int index) => ConsoleUnicode.GraphemeAt(text, index);
}
