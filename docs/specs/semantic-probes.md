# Reproduce the semantic consistency checks

[Compiler audit](semantic-audit.md) · [Composition requirements](composition.md) · [Roadmap](../../ROADMAP.md)

Each pair makes one change to a small Give program. Both variants should
parse, bind and produce the same answer for input `7`. The first 19 pairs
exercise distinct ways to lose an existing type or reject a valid operation.
The field and loop pairs already agreed in the reference run. The final
pair exercises the parser's grouping limit.

## Reference observations

On 2026-12-29, using the [compiler snapshot](semantic-audit.md#evidence-and-scope),
all 22 A programs and two B programs passed. For each pass the check serialized
and reopened the package, rejected unexpected host calls and checked the result
with both `RunChecked` and `Run`. The other 20 B programs stopped before execution.

| Pairs | Change in B | First diagnostic in B |
| --- | --- | --- |
| method, recovery, static, returned-field, call-local, fold, nested, operator | Infer the argument from the expression | GV2084 |
| contract, ensures, static-body, lambda, member | Infer inside a different scope | GV2084 |
| product | Infer from a declared `Box<Box<int>>` | GV2084 |
| open-call | Infer the outer helper's type variable at the inner call | GV2082 |
| unused | Delete an unused local before a conditional | GV2082 |
| cursor, text | Group the argument of `Count` or `Length` | GV2138 |
| tail | Group the complete conditional expression | MS5110 |
| field, loop | Infer from a field or group the loop source | Both passed |
| paren | Increase grouping from 64 to 65 pairs | MS2010 during parsing |

## Run the comparison

Use the repository root and the .NET 10 SDK with existing Release outputs
from [Monad.Compiler](../../Compiler/Monad.Compiler.csproj). The command
uses F# Interactive as a caller of the compiler API. It writes no project,
source or model files. The `@` in a pattern marks the substitution point.
Each run prints the first diagnostic or the agreed answer. A refusal is an
open case. A wrong answer or unexpected host call raises an error.

```sh
dotnet fsi --quiet --nologo --readline- <<'FS'
#r "Compiler/bin/Release/net10.0/Monad.Compiler.dll"
#r "Compiler/bin/Release/net10.0/Monad.Computation.dll"
#r "Compiler/bin/Release/net10.0/Monad.MapExecution.dll"
#r "Compiler/bin/Release/net10.0/Monad.Runtime.dll"
open System
open System.Collections.Immutable
open Monad.Compiler
open Monad.Computation
open Monad.MapExecution
let run name (source:string) (expected:int) =
    let file = SourceText("namespace Demo; " + source, "Demo.gv")
    let tree = SyntaxTree.ParseGiveText(file)
    let binding = DataCompiler.BindGive(tree)
    if not tree.Diagnostics.IsEmpty then printfn "%s syntax %s" name tree.Diagnostics.[0].Code
    elif not binding.Diagnostics.IsEmpty then
        printfn "%s refused %s" name binding.Diagnostics.[0].Code
    else
        let pkg = GivePackage(ImmutableArray.Create<SourceText>(file))
        let model = EntryPackage.Read((pkg.Model.Write()).AsSpan())
        let entries = model.Link(ImmutableArray.Create<string>("Demo.main"), ImmutableArray<HostBinding>.Empty)
        let runner = EntryRunner(entries.["Demo.main"], fun _ _ -> failwith "Unexpected host call")
        let args = [|box 7|]
        if not (runner.RunChecked(args).Equals(expected) && runner.Run(args).Equals(expected)) then
            failwithf "%s wrong result" name
        printfn "%s passed %d" name expected
let pair name (pattern:string) a b expected =
    run (name+" A") (pattern.Replace("@",a)) expected
    run (name+" B") (pattern.Replace("@",b)) expected
let id = "private T Id<T>(T x){return x;} "
let main = "public int main(int n)"
let foo = "record Foo { int v; operation int Get(){return self.v;} } "
let infer name body = pair name (id + body) "Id<int>" "Id" 7
infer "method" (foo + main + "{return @(Foo(n).Get());}")
infer "recovery" (main + "{return @(Recover(n,1));}")
infer "static" ("static class Tools{int Echo(int m){return m;}}" + main + "{return @(Tools.Echo(n));}")
infer "returned-field" (main + "{return @(Attempt(n).value);}")
infer "call-local" (main + "{var f=(int i)=>i;return @(f(n));}")
infer "fold" ("private int Step(int s,int i){return s+1;}" + main + "{return @(Fold(n,0,Step));}")
infer "nested" (foo + main + "{return @(if(n>0){Foo(n).Get()}else{0});}")
infer "contract" (main + " requires (@(n)>0){return n;}")
infer "ensures" (main + " ensures (@(result)==n){return n;}")
infer "static-body" ("static class Tools{int Echo(int m){return @(m);}}" + main + "{return Tools.Echo(n);}")
infer "lambda" (main + "{var f=(int m)=>@(m);return f(n);}")
infer "member" ("record Row{int v;operation int Get(){return @(self.v);}}" + main + "{return Row(n).Get();}")
pair "operator" (id + "record Cost{int v;public static Cost operator +(Cost a,Cost b){return Cost(a.v+b.v);}}" +
    main + "{return @(Cost(n)+Cost(0)).v;}") "Id<Cost>" "Id" 7
pair "product" (id + "private record Box<T>{T v;} " + main +
    "{Box<Box<int>> x=Box<Box<int>>(Box<int>(n));return @(x).v.v;}") "Id<Box<Box<int>>>" "Id" 7
pair "open-call" (id + "private T Pick<T>(T a){return @(a);}" + main + "{return Pick<int>(n);}") "Id<T>" "Id" 7
pair "unused" ("private T Pick<T>(T x,T y,int n){@ return if(n>0 && n<8){x}else{y};}" +
    main + "{return Pick<int>(n,0,n);}") "var extra=x;" "" 7
pair "cursor" (main + "{var xs=Append(int[](),n);var i=0;while(i<Count(@)){i++;}return i;}") "xs" "(xs)" 1
pair "text" (main + "{var s=\"abc\";var i=0;while(i<Length(@)){i++;}return i;}") "s" "(s)" 3
let choice = "if(n<=0){1}else{Walk(n-1)}"
pair "tail" ("private int Walk(int n){return @;}" + main + "{return Walk(n);}") choice ("("+choice+")") 1
pair "field" (id + foo + main + "{return @(Foo(n).v);}") "Id<int>" "Id" 7
pair "loop" (foo + "private T Last<T>(T[] xs,T z){T r=z;foreach(T a in @){r=a;}return r;}" +
    main + "{return Last<Foo>(Append(Foo[](),Foo(n)),Foo(0)).v;}") "xs" "((xs))" 7
pair "paren" (main+"{return @;}") (String.replicate 64 "("+"n"+String.replicate 64 ")") (String.replicate 65 "("+"n"+String.replicate 65 ")") 7
;;
#quit;;
FS
```

## Use in regression tests

Run both variants even when the first one fails. Graduation requires two
passes per pair and all the [separate refusal controls](semantic-audit.md#how-to-close-an-item).
A build that rejects both variants has regressed. These programs sample one
input. Expand them with empty input, wrong types, validator failures, unchosen
faults and cancellation before claiming equivalence. The comparison exercises
the retained model for successful bindings. Test source modules, pinned
dependencies, editor diagnostics and each supported code generator separately.
