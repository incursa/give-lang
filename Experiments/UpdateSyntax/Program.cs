// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

int checks=0;
void Check(bool ok,string why){if(!ok)throw new Exception(why);checks++;}
SyntaxTree Parse(string body)=>SyntaxTree.ParseGiveText(new SourceText("namespace Update; "+body,"Update.gv"));
SyntaxTree Good(string body){var tree=Parse(body);if(!tree.Diagnostics.IsEmpty)throw new Exception(string.Join(";",tree.Diagnostics.Select(d=>tree.SourceText.Format(d))));checks++;return tree;}
void Bad(string body){var tree=Parse(body);Check(tree.Diagnostics.Any(),"Expected parse diagnostic: "+body);}
var tree=Good("""
record Counter {
    int x;
    mut operation void Bump(int n) { self = Counter(self.x+n); }
    operation void CopyTo(mut Counter dst) { dst = Counter(self.x); }
}
private void Add(mut Counter c,int n) { c = Counter(c.x+n); }
private void AddTo(int n,mut Counter c) { Add(mut c,n); }
public int main(int n) {
    var c=Counter(n);
    var old=c;
    Add(mut c,1);
    AddTo(2,mut c);
    mut c.Bump(3);
    old.CopyTo(mut c);
    return c.x+old.x;
}
""");
Check(tree.Root.UsesUpdates,"feature predicate");
var add=tree.Root.Functions.Single(f=>f.Name.Text=="Add");
var addTo=tree.Root.Functions.Single(f=>f.Name.Text=="AddTo");
var bump=tree.Root.Types[0].Members.Single(f=>f.Name.Text=="Bump");
var copy=tree.Root.Types[0].Members.Single(f=>f.Name.Text=="CopyTo");
Check(add.MutParameter==0 && add.MutKeyword?.Text=="mut" &&
    add.ReturnType?.Text=="void" && add.Body is [BlockSyntax],"marked function body");
Check(addTo.MutParameter==1 && bump.MutParameter==0 && copy.MutParameter==1 &&
    bump.Body is [BlockSyntax] && copy.Body is [BlockSyntax],"receiver offset");
var hiddenMethod=Good("record C{int x; private mut operation void Step(int n){self=C(self.x+n);}} public int main(int n){var c=C(n);mut c.Step(1);return c.x;}");
Check(hiddenMethod.Root.Types[0].Members.Single().AccessKeyword?.Text=="private" &&
    hiddenMethod.Root.Types[0].Members.Single().MutParameter==0,"private receiver modifier order");
var statements=((BlockSyntax)tree.Root.Functions.Single(f=>f.Name.Text=="main").Body[0]).Statements;
var updates=statements.OfType<AssignmentSyntax>().Where(s=>s.Expression is InvocationSyntax {MutKeyword:not null}).ToArray();
Check(updates.Length==4 && updates.All(s=>s.Name.Text=="c"),"marked statements become assignments");
Check(updates.Select(s=>((InvocationSyntax)s.Expression).MutParameter).SequenceEqual([0,1,0,1]),"call positions");
Check(updates[2].Expression is InvocationSyntax {IsMember:true,MutKeyword:{Text:"mut"}},
    "marked receiver");
Check(updates.All(s=>tree.SourceText.Text.AsSpan(s.Span.Start,s.Span.Length).TrimEnd().EndsWith(";")),
    "full statement spans");
Check(tree.Root.DescendantNodes().OfType<InvocationSyntax>().Count(i=>i.MutKeyword!=null)==5,
    "navigation preserves markers");

var contextual=Good("private int mut(int void){return void;} public int main(int n){return mut(n);}");
Check(!contextual.Root.UsesUpdates && contextual.Root.Functions[0].Name.Text=="mut" &&
    contextual.Root.Functions[0].Parameters[0].Text=="void","contextual names");
Check(Good("record C{int x;} private void Dormant(mut C c){c=C(1);} public int main(int n){return n;}")
    .Root.UsesUpdates,"dormant source feature");
Good("private int Plus(int a,int b){return a>>b;} public int main(int n){return Plus(n,1);}");
var spaced=Good("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);Add(mut /* note */ c,n);return c.x;}");
var invocation=(InvocationSyntax)((BlockSyntax)spaced.Root.Functions.Single(f=>f.Name.Text=="main").Body[0])
    .Statements.OfType<AssignmentSyntax>().Single().Expression;
Check(invocation.MutKeyword?.Span.Start==spaced.SourceText.Text.IndexOf("mut /* note */",StringComparison.Ordinal) &&
    invocation.Arguments[0] is ReferenceSyntax {Name.Text:"c",Port:null},"trivia and bare target");
var named=Good("record mut{int x;} private int Use(mut item){return item.x;} public int main(int n){return Use(mut(n));}");
Check(!named.Root.UsesUpdates,"mut type and invocation remain contextual");
var generic=Good("private void Update<T>(mut T x,T value){x=value;} public int main(int n){var x=n;Update<int>(mut x,n);return x;}");
Check(generic.Root.Functions[0].MutParameter==0 &&
    generic.Root.DescendantNodes().OfType<InvocationSyntax>().Any(c=>c.TypeArgument?.Text=="int" && c.MutParameter==0),
    "generic call disambiguation");
var repeated=Good("record C{int x;} private void Copy(mut C c,C old){c=old;} public int main(int n){var c=C(n);Copy(mut c,c);return c.x;}");
var copyCall=repeated.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c=>c.MutParameter!=null);
Check(copyCall.Arguments is [ReferenceSyntax {Name.Text:"c"},ReferenceSyntax {Name.Text:"c"}],
    "repeated actual remains a separate ordinary reference");
Good("private int Identity(int n){return n;} public int main(int n){var mut=n;return Identity(mut);}");
var nonvoid=Good("record C{int x;} private int Wrong(mut C c){c=C(1);return c.x;} public int main(int n){return n;}");
Check(nonvoid.Root.Functions[0].MutParameter==0 && nonvoid.Root.Functions[0].ReturnType?.Text=="int",
    "nonvoid marked header is retained for binder diagnosis");
var empty=Good("record C{int x;} private void Empty(mut C c){} public int main(int n){return n;}");
Check(empty.Root.Functions[0].Body is [BlockSyntax {Statements.IsEmpty:true}],"empty marked body");
Bad("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);return Add(mut c,n);}");
Bad("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);Add(mut c,Add(mut c,n));return n;}");
Bad("record C{int x;mut operation void Bump(int n){self=C(n);}} public int main(int n){var c=C(n);mut c.Bump(mut n);return n;}");
Bad("record C{int x;mut operation void Write(int n){self=C(n);}} private void Inc(mut int b){b=b+1;} public int main(int n){var c=C(n);var b=n;mut c.Write(Inc(mut b));return c.x;}");
var dormantNested=Parse("record C{int x;mut operation void Write(int n){self=C(n);}} private void Inc(mut int b){b=b+1;} public int main(int n){var c=C(n);var b=n;if(false){mut c.Write(Inc(mut b));}return c.x;}");
Check(dormantNested.Diagnostics.Any(d=>d.Code=="GV2100"),"nested writable call rejected even in an unselected branch");
Bad("private void Both(mut int a,mut int b){a=b;} public int main(int n){return n;}");
Bad("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);var x=Add(mut c,n);return n;}");
Bad("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);Add(mut c.x,n);return n;}");
Bad("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);Add(mut (c),n);return n;}");
Bad("record C{int x;} private void Add(mut C c,int n){c=C(n);} public int main(int n){var c=C(n);Add(mut ,n);return n;}");
Bad("record C{int x;operation mut void Bump(int n){self=C(n);}} public int main(int n){return n;}");
Bad("record C{int x;} private void Add(mut C a,mut C b){a=b;} public int main(int n){return n;}");
Bad("record C{int x;mut operation void Bump(mut int n){self=C(n);}} public int main(int n){return n;}");
Console.WriteLine("PASS "+checks+" update syntax checks");
