// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (Path.DirectorySeparatorChar != '/') throw new PlatformNotSupportedException("Requires Unix path semantics.");

int id = 0;
void Emit(string route, object[] args, object value)
{
    var request = new { id = (++id).ToString(), entry = "Catalog." + route, args };
    Console.WriteLine(JsonSerializer.Serialize(new { request, value }));
}

var root = Oracle.Normalize(" /  assets // 2026 / ");
Emit("Built", [], root);
string[] paths =
[
    "", " ", "\t\u00a0\u3000", "/", "  / / ", "a", "a/", "// a //", "a/b", "a¦b",
    "a/ b c / d ", "a/b/c", "a//b /c/", "a.b/c", ".", "..", "...", "../././file.",
    ".profile", "dir/.hidden", "archive.tar.gz", "a.b/..c", "c..", "d.e/f.g.", "a\\b.txt",
    "A", "é", "e\u0301", "\u200b", "\ufeff", "🎸", "\ue000", "\U0010ffff",
    " a\r\nb / x\u0000y ", "🦊/ 🎸.音 ", "dir/🎵.a.b", " \u0085\u2007x\u2029/\u00a0y ",
    " \u1680\u2000\u2028\u202f\u205f", "a\u2002\u2003b/ c ", " /  assets // 2026 / "
];
string[] extensions = ["", ".", "txt", ".tar.gz", "音", "x/y", ".  "];
char[] separators = ['/', '\\', '¦', ' ', '中'];
for (int i = 0; i < paths.Length; i++)
{
    var input = paths[i];
    for (int j = 0; j < extensions.Length; j++)
    {
        var ext = extensions[j];
        var sep = separators[(i + j) % separators.Length];
        Emit("Describe", [input, ext, sep], new { type = "Summary", fields = Oracle.Describe(input, ext, sep) });
    }
    Emit("Choose", [false, input], root);
    Emit("Choose", [true, input], Oracle.Combine(root, input));
    var next = paths[(i + 1) % paths.Length];
    Emit("FoldPaths", [input, next], Oracle.Combine(Oracle.Combine(root, input), next));
    foreach (var other in paths)
        Emit("Join", [input, other], new { type = "Pair", fields = Oracle.Join(input, other) });
}
