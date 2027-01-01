// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    private static IEnumerable<Probe> Optionals()
    {
        // Absent, present zero, and present nonzero are three distinct results.
        var presence = Good("optional/presence", Body(
            "var o=Optional(n>0,n-1);return o.hasValue*100+o.value;"),
            [new(int.MinValue, 0), new(0, 0), new(1, 100), new(4, 103)]);
        yield return presence;
        yield return Bad(presence, "result-field", "o.hasValue", "o.@error@", "MS5100");
        yield return Bad(presence, "arity", "Optional(n>0,n-1)", "@Optional@(n>0,n-1,n)", "MS5107");
        yield return Bad(presence, "condition", "Optional(n>0,n-1)", "Optional(@int[]()@,n-1)", "MS5108");
        yield return Bad(presence, "array", "Optional(n>0,n-1)", "Optional(n>0,@int[]()@)", "MS5108");
        yield return Bad(presence, "constructor", "Optional(n>0,n-1)", "@IntOption(n>0,n-1)@", "GV2004");

        Sample[] quotients = [new(-2, -18), new(0, 0), new(1, 36), new(4, 9)];
        yield return Good("optional/value", Return("Optional(n!=0,36/n).value"), quotients);
        yield return Good("optional/grouped", Return("((Optional((n!=0),(36/n)))).value"), quotients);
        yield return Good("optional/integer-test", Return("Optional(n,36/n).value"), quotients);
        yield return Good("optional/generic", Id + Return("Id(Optional(n!=0,36/n).value)"), quotients,
            new Substitution("Id(Optional(n!=0,36/n).value)", "int"));
        yield return Good("optional/scoped", Body(
            "var o=Optional(n!=0,36/n);var read=()=>o.value;return read();"), quotients);
        yield return Good("optional/body", Body(
            "var read=(int x)=>Optional(x!=0,36/x).value;return read(n);"), quotients);
        yield return Good("optional/bool", Id + Return("if(Id(Optional(n!=0,n<0).value)){5}else{2}"),
            [new(-2, 5), new(0, 2), new(1, 2)], new Substitution("Id(Optional(n!=0,n<0).value)", "bool"));

        const string use = "private int Use(IntOption o){return if(o.hasValue!=0){o.value}else{9};} ";
        var passed = Good("optional/parameter", use + Return("Use(Optional(n!=0,12/n))"),
            [new(-3, -4), new(0, 9), new(2, 6), new(20, 0)]);
        yield return passed;
        yield return Bad(passed, "payload", "Use(Optional(n!=0,12/n))", "Use(@Optional(n!=0,n>0)@)", "MS3058");

        const string handlers = "private int Present(int x){return x+1;} private int Absent(){return -7;} ";
        const string resolve = "Resolve(Optional(n>=0,n),Present,Absent)";
        var choose = Good("optional/resolve", handlers + Return(resolve),
            [new(-1, -7), new(0, 1), new(6, 7), new(int.MaxValue, 0, 1)]);
        yield return choose;
        yield return Bad(choose, "missing-argument", resolve, "@Resolve(Optional(n>=0,n),Absent,Absent)@", "GV2013");
        yield return Bad(choose, "extra-argument", resolve, "@Resolve(Optional(n>=0,n),Present,Present)@", "GV2013");
        yield return Good("optional/resolve-inferred", handlers + Id + Return("Id(" + resolve + ")"),
            choose.Samples, new Substitution("Id(" + resolve + ")", "int"));
        yield return Good("optional/handler-fault",
            "private int Echo(int x){return x;} private int Empty(){return 1/0;} " +
            Return("Resolve(Optional(n!=0,12/n),Echo,Empty)"), [new(-3, -4), new(0, 0, 2), new(4, 3)]);

        // Absence suppresses a payload fault. Presence must not turn one into absence.
        yield return Good("optional/fault", Return("Optional(n>=0,12/n).value"),
            [new(-1, 0), new(0, 0, 2), new(3, 4)]);
        yield return Good("optional/recovered", Return("Attempt(Optional(n>=0,12/n).value).error"),
            [new(-1, 0), new(0, 2), new(3, 0)]);
        yield return Good("optional/loop", Body(
            "var s=0;for(var i=0;i<3;i++){s=s+Optional(i<n,10/(n-i)).value;}return s;"),
            [new(-1, 0), new(0, 0), new(1, 10), new(2, 15), new(3, 18), new(4, 10)]);
        yield return Good("optional/index", Body(
            "var xs=Append(int[](),-7);return Optional(n>=0,xs[n]).value;"),
            [new(-1, 0), new(0, -7), new(1, 0, 3)]);
    }
}
