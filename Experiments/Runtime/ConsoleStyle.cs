// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace Monad.Runtime;

/// <summary>Snapshot supplied by the embedding host. Default streams are plain.</summary>
internal readonly record struct ConsoleStyle(bool Styled, bool Color, bool Interactive)
{
    public static ConsoleStyle Terminal(bool outputTerminal, bool inputTerminal, string? term, string? noColor)
    {
        bool styles = outputTerminal && !string.IsNullOrEmpty(term) && !string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
        return new(styles, styles && string.IsNullOrEmpty(noColor), inputTerminal && outputTerminal);
    }

    internal string Render(string message, string style)
    {
        if (message.Any(c => char.IsControl(c)))
            throw new InvalidDataException("Styled text cannot contain controls.");
        if (style.Length is 0 or > 64)
            throw new InvalidDataException("Invalid console style.");
        if (style == "plain") return message;

        int foreground = -1, background = -1;
        bool bold = false, underline = false;
        foreach (string word in style.Split(' '))
        {
            switch (word)
            {
                case "bold" when !bold: bold = true; break;
                case "underline" when !underline: underline = true; break;
                default:
                    bool back = word.StartsWith("on-", StringComparison.Ordinal);
                    int color = (back ? word[3..] : word) switch
                    {
                        "black" => 0, "red" => 1, "green" => 2, "yellow" => 3,
                        "blue" => 4, "magenta" => 5, "cyan" => 6, "white" => 7, _ => -1
                    };
                    if (color < 0 || (back ? background : foreground) >= 0)
                        throw new InvalidDataException("Unknown or duplicate console style.");
                    if (back) background = color;
                    else foreground = color;
                    break;
            }
        }
        if (!Styled || message.Length == 0) return message;
        var codes = new List<string>(4);
        if (bold) codes.Add("1");
        if (underline) codes.Add("4");
        if (Color && foreground >= 0) codes.Add((30 + foreground).ToString(CultureInfo.InvariantCulture));
        if (Color && background >= 0) codes.Add((40 + background).ToString(CultureInfo.InvariantCulture));
        return codes.Count == 0 ? message : $"\u001b[{string.Join(';', codes)}m{message}\u001b[0m";
    }
}
