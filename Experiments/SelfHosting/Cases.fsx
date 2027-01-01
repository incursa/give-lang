// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

open System
open System.IO

// The original comparison used 197 checkout examples and 448 other inputs.
// Keep the latter as data, including the two pre-partition source snapshots.
let originalInputs () = seq {
    let rows = File.ReadAllLines(Path.Combine(__SOURCE_DIRECTORY__, "lexer-inputs.jsonl"))
    if rows.Length <> 448 then failwith "Incomplete original lexer corpus"
    for line in rows do
        let item = System.Text.Json.JsonSerializer.Deserialize<string[]>(line)
        yield "original-" + item[0],item[1]
}

let inputs root = seq {
    yield! originalInputs ()
    for path in Directory.GetFiles(Path.Combine(root,"examples"),"*.gv",SearchOption.AllDirectories) |> Array.sort do
        // Context and the corpus counters use repository-relative names on every host.
        yield Path.GetRelativePath(root,path).Replace(Path.DirectorySeparatorChar,'/'),File.ReadAllText(path)
    for path in Directory.GetFiles(__SOURCE_DIRECTORY__,"*.gv") |> Array.sort do
        yield Path.GetFileName(path),File.ReadAllText(path)
    yield "Positions.gv",File.ReadAllText(Path.Combine(root,"Experiments/TypesBcl/ScalarText/Positions.gv"))
    // Exercise a real six-digit closing offset on the deferred diagnostic path.
    yield "long-prefix",String.replicate 100003 " " + "$\"\\q\""
    let focused = [
        ""; "fn let call serial par if else return main if1 _if IF fn_ int public"
        "(){} ,;.= -<+*/%&|^>![]~ .. << >> >>> <= >= == != && || >>>>= .... <<<"
        "0 0x 0b 0xFa_CEuL 0B12f 034 12__ 1..9 1U_ 2ULx 1uL2 12LuLu 4L.z"
        " \t\u000b\u000c\r\n\n\r // 🎸\r/*a\r\n/* b */x/**/ //"; "\u0000@#é🎸\u0301:\u00a0"; "/*/"; "abc /*🎸"
        """'🎸' 'a' ';' ';}' '\n' '\\' '\'' '\u0041' '\U0001F3B8' '\U0010ffff'"""
        """'' 'ab' '\q' '\uD800' '\U00110000' '\u12' 'x; }"""
        "\"a🎸\" \"a\\\"b\" \"escaped; }\" \"\\x\" \"unclosed; }"; "\"x\r\n'a\n\"y\\\nlet z"
        "$\"a {{x}} {x + y} 🎸 {f(a,b)}\""; "$\"outer {f($\"nested {i}\", a[2])}!\""
        "$\"{if (x) { \"}\" } else { /* } */ y }}\""; "\"\"\"he said \"ok\" \"\"\""
        "$$\"\"\"a {x} {{{n}}} end\"\"\""; "$$\"\"\"  \r\n  {x}\r\n  {{n}}\r\n  \"\"\""
        "\"\"\"\"a\"\"\"b\"\"\"\""; "$\"{{{x}}}\""; "\"\"\"x\"\"\"\""; "$\"\""; "\"\"\"\n  \"\"\""
        "$ $$ $$$a $$\"bad\""; "$\"{i:02} {x,3}\""; "$\"x }\""; "$$\"\"\"{{x}\"\"\""; "$\"text\nlet x"
        "$\"a {abc"; "$\"a {abc; }"; "$$\"\"\"{{{{ foo }}}}\"\"\""; String.replicate 17 "$\"{" + "x" + String.replicate 17 "}\""
        "\"\"\"\n  a\n b\n  \"\"\""; "$\"\"\"\n {x}\n  \"\"\""
        "$\"\\q\" @ $\"\\q\""; "$\"\\q{a}x\\z\" $\"bad\\u{{\""
        "$\"hi {{}} \\u0041 \\uD83D\\uDCA1 \\n \\t \\r \\\\ \\\" \\/ \\b \\f\""
        "$\"\"\"\r\n  {x}\n  🎸\r\n  {y}\n  \"\"\""; "$\"\\q{$\"\\z\"}\""
        "$\"start {a; } $\"good\""; "\"\"\"\r\n\tgood\r\n\t\r\n\tend\r\n\t\"\"\""
        "@ string A(){return $$\"\"\"text; }int B(){return 1;}"
        "$\"before {f($\"nested\n)} after\""; "$\"a {$\"b {x; } tail\""
        "$\"\"\"{n}💡\"\"; }int Later(){return 1;}"; "$\"\"\"{n}; }Call()"
        "$\"\\u12{{{x}}}\""; "$\"\\u12\\nx\\n\""; "$$\"\"\"\n  ok\n 🎸 {{x}}\n  end\n  \"\"\""
        "$\"\"\"{n}; }int B()\"\"\""; "\"\t\u0000\" $\"\t\u0000\""
        "namespace Invalid; import Give.Console; public int main(int n {return n + ;}"
        "int main(int n) { return (n * 2 + 1; }"; "namespace X; public int main(){return 2 + 3 * 4;}"
    ]
    for i,s in List.indexed focused do yield $"focused-{i}",s
    for operand in ["n"; "42"; "';'"; "\";\""; "$\"{n}\""; "n[0]"; "if(true){1}else{2}"] do
        yield "broken-"+operand,"$\"💡{" + operand + "\";}int Later(){return 1;}"
    for head in ["\"\"\"text"; "$$\"\"\"text"; "$$\"\"\"{{1}}text"; "$\"\"\"{1}text"] do
        yield "raw-"+head,head+"; }int Later(){return 1;}"
    for escape in ["\\q";"\\💡";"\\u";"\\u01";"\\u00💡";"\\u123z";"\\uD800";"\\uDFFF";"\t"] do
        yield "escape-"+escape,"$\"{{\\uD83D\\uDCA1}}{alias}💡"+escape+"\""
    let edits = ["$\"x {{a}} {foo(1,2)} y\""; "$$\"\"\"\n  a {{x}} b\n  \"\"\""; "$\"{f($\"inner {x}\")}\""; "/*x*/ \"a\\\"b\" 0x1_2UL"]
    for i,s in List.indexed edits do
        for j in 0..s.Length-1 do yield $"edit-{i}-{j}",s.Remove(j,1)
    for i in 0..127 do yield $"ascii-{i}",string(char i)
    let random = Random(6401)
    for i in 0..159 do
        let chars = if i < 60 then "ab12X_0uL><=;{}[]()|&!/*.-'\\ \t\r\n" else "ab12\"$;{}() ,/\\\r\n"
        yield $"mix-{i}",String.concat "" [for _ in 1..(if i < 60 then 50 else 38) do
                                            let k = random.Next(chars.Length+1)
                                            yield if k=chars.Length then "🎸" else string chars[k]]
}
