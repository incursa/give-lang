// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static partial class SemanticAuditChecks
{
    private static void Blocks()
    {
        const string header = "private T Last<T>(T[] xs,T seed){";
        const string values = "Append(Append(int[](),1),n)";
        const string rows = "Append(Append(Row[](),Row(1)),Row(n))";
        const string main = "Last(" + values + ",0)";
        const string tail = "return r;}";
        const string copy = "private T[] Copy<T>(T[] values){return values;}";
        foreach (string array in new[] { "xs", "Copy(xs)", "((Copy(((xs)))))" })
        foreach (string context in new[] { "@", "{@}", "if(true){@}", "for(var i=0;i<Count(xs);i++){@}",
            "foreach(var element in xs){@}" })
        {
            string body = context.Replace("@", $"var items={array};answer=Count(((items)));");
            Run(copy + Row + "private int Size<T>(T[] xs){var answer=0;" + body + "return answer;}" +
                Return("Size(" + rows + ")"), 2);
            Run(copy + Row + Main + "{var xs=" + rows + ";var answer=0;" + body + "return answer;}", 2);
        }
        var compact = Parse(header + "var r=seed;foreach(T x in xs){r=x;}" + tail + Return(main));
        var nested = Parse(header + "var r=seed;foreach(T x in xs){{r=x;}}" + tail + Return(main));
        Check(!compact.Root.UsesGenericStatements && nested.Root.UsesGenericStatements,
            "A new block changed the compact helper's source requirement");
        foreach (var update in new[]
        {
            "r=x;", "{r=x;}", "var next=x;r=next;", "T next=x;{r=next;}",
            "if(true){r=x;}", "if(1){if(true){r=x;}}", "if(false){continue;}r=x;",
            "if(true){r=x;continue;}return seed;", "{var q=x;if(true){r=q;}else{r=seed;}}"
        })
        {
            string loop = $"foreach(T x in ((xs))){{{update}}}";
            var source = header + "var r=seed;" + loop + tail;
            Run(source + Return(main));
            Run(Row + source + Return("Last(" + rows + ",Row(0)).Get()"));
            Run(source + Return("Last(int[](),n)"));
            Run(header + "var unused=seed;{T r=seed;" + loop + "var saved=r;return saved;}}" + Return(main));
        }
        Run(header + "var r=seed;var a=xs;T[] b=a;foreach(T x in b){r=x;}" + tail + Return(main));
        Run(header + "var r=seed;foreach(var x in if(true){xs}else{T[]()}){r=x;}" + tail + Return(main));
        Run(header + "foreach(T x in xs){var first=x;{if(true){return first;}}}return seed;}" + Return(main), 1);
        Run(header + "var r=seed;foreach(T x in xs){r=x;if(true){break;}}" + tail + Return(main), 1);
        Run(header + "var r=seed;foreach(T x in xs){if(false){return xs[100];}r=x;}" + tail + Return(main));
        Run(header + "var r=seed;foreach(T x in xs){var v=seed;v=x;r=v;}" + tail + Return(main));
        Run(header + "if(true){T r=seed;foreach(T x in xs){r=x;}return r;}else{return seed;}}" + Return(main));
        Run(header + "var r=seed;foreach(T x in xs){r=x;}if(true){var saved=r;return saved;}else{return seed;}}" +
            Return(main));
        Run("private bool Any<T>(T[] xs){var size=Count(xs);return size>0;}" +
            Return("if(Any(" + values + ")){n}else{0}"));
        Run("private bool Any<T>(T[] xs){var size=Count(xs);foreach(var x in xs){if(size>0){return true;}}return false;}" +
            Return("if(Any(" + values + ")){n}else{0}"));
        foreach (string body in new[] { "if(n){return x;}return y;", "return if(n){x}else{y};",
            "var unused=0;if(n){{return x;}}return y;" })
            Run("private T Pick<T>(int n,T x,T y){" + body + "}" + Return("Pick(n,n,0)"));

        const string unused = "public int main(int n){return n;}";
        foreach (var (body, token) in new[]
        {
            ("var r=seed;foreach(T x in xs){{r=y;}}" + tail, "y"),
            ("var r=seed;foreach(T x in xs){if(false){r=xs;}}" + tail, "xs"),
            ("var r=seed;foreach(T x in xs){var y=x;{x=y;}}" + tail, "x"),
            ("var r=seed;foreach(T x in xs){var r=x;}" + tail, "r"),
            ("var r=seed;foreach(T x in xs){if(x){r=x;}}" + tail, "x"),
            ("var r=seed;foreach(T x in xs){{var q=x;}r=q;}" + tail, "q"),
            ("var r=seed;foreach(T x in xs){T q=x;r=q;}return q;}", "q"),
            ("var r=seed;foreach(T x in xs){if(true){r=x;}}return x;}", "x"),
            ("foreach(T x in xs){{return x;}}}", "Last"),
            ("var r=seed;foreach(T x in xs){r=x;continue;r=x;}" + tail, "r=x;"),
            ("var r=seed;foreach(T x in xs){if(true){seed=x;}}" + tail, "seed"),
            ("var r=seed;var a=xs;foreach(T x in a){if(false){a=xs;}r=x;}" + tail, "a")
        }) Refuse(header + body + unused, "GV2082", token);
        Refuse(header + "var r=seed;var old=r;foreach(T x in xs){{r=x;}}return old;}" + unused, "GV2082");
        Refuse(header + "var r=seed;foreach(T x in xs){r=x;}r=seed;return r;}" + unused, "GV2082");
        Refuse(header + "var r=seed;foreach(T x in xs){r=x;}" +
            "if(true){var ignore=r;return seed;}else{return seed;}}" + unused, "GV2082");
        Refuse(header + "var r=seed;var s=seed;foreach(T x in xs){if(true){r=x;}else{s=x;}}return r;}" + unused,
            "GV2082");
        Refuse("private T[] Copy<T>(T[] xs){var dst=T[]();var a=dst;var b=a;" +
            "foreach(T x in b){{dst=Append(dst,x);}}return dst;}" + unused, "GV2082", "b");
        Refuse("private T[] Copy<T>(T[] xs){var dst=T[]();var a=xs;var b=a;" +
            "foreach(T x in b){if(false){a=xs;}dst=Append(dst,x);}return dst;}" + unused, "GV2082");
        Refuse("private bool Any<T>(T[] xs){var k=Count(xs);return xs[0];}" + unused, "GV2082");
        Refuse(header + "var r=seed;foreach(T x in xs){{r=Last(xs,x);}}" + tail + unused, "GV2083");
    }
}
