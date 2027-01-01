// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

// Independent evidence only. Never attach these facts to an executable plan.
public static class DenseIndexChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static string Int(int n) => n == int.MinValue ? "(-2147483647-1)" : n.ToString(CultureInfo.InvariantCulture);

    private static int Arithmetic()
    {
        // Project the scalar obligations separately. The retained proof does
        // not handle records, arrays or the builder loops.
        const string code = """
            namespace Dense;
            public int Span(int low,int high){return high-low;}
            public int PlusOne(int n){return n+1;}
            public int Twice(int n){return n+n;}
            public int Row(int stored){return stored-1;}
            """;
        var model = new GivePackage([new(code,"Arithmetic.gv")]).Model;
        static SafetyRange At(int x) => new(x,x);
        int checks = 0;
        void Bound(string name, SafetyRange wanted, params SafetyRange[] domain)
        {
            var report = GiveCallSafety.Analyze(model, "Dense." + name, [.. domain]);
            Check(report.Verdict == SafetyVerdict.Proved && report.Cover is [var part] &&
                report.Cases[part.RootCase].Result == wanted, name + " bound");
            checks++;
        }
        var negative = new SafetyRange(int.MinValue,-1);
        var positive = new SafetyRange(0,int.MaxValue);
        Bound("Span", new(-int.MaxValue,int.MaxValue), negative, negative);
        Bound("Span", new(-int.MaxValue,int.MaxValue), positive, positive);
        Bound("Span", new(1,510), new(-255,-1), new(0,255));
        Bound("PlusOne", new(1,256), new SafetyRange(0,255));
        Bound("Twice", new(2,1<<21), new SafetyRange(1,1<<20));
        Bound("Row", new(-1,255), new SafetyRange(0,256));

        void Overflow(string name, params int[] inputs)
        {
            var entry = "Dense." + name;
            var report = GiveCallSafety.Analyze(model, entry, [.. inputs.Select(At)]);
            var runner = new EntryRunner(model.Link([entry], [])[entry], (_,_) => throw new Exception("host"));
            var replay = runner.CheckFailure([.. inputs.Cast<object>()], new(new(64,0,0)));
            Check(report.Verdict == SafetyVerdict.Witness && report.Cover is [{ Witness: { } w } p] &&
                w.Inputs.SequenceEqual(inputs) && w.Failure == ScalarFailure.Overflow &&
                replay?.Failure == w.Failure && replay.Path is [var origin] && origin.Method == entry &&
                report.Cases[p.RootCase].Fault?.Slot == origin.Slot, name + " unguarded overflow");
            checks++;
        }
        Overflow("Span", int.MinValue, 0);
        Overflow("Span", int.MinValue, int.MaxValue);
        Overflow("Span", int.MaxValue, int.MinValue);
        Overflow("PlusOne", int.MaxValue);
        Overflow("Row", int.MinValue);

        // Full input domains for fixed snapshots, including 256-wide windows.
        foreach (var (low,high) in new (int,int)[] {
            (int.MinValue,int.MinValue), (int.MinValue,int.MinValue+255), (-255,0), (-127,128),
            (0,255), (int.MaxValue-255,int.MaxValue), (int.MaxValue,int.MaxValue) })
        {
            string expression = $"if(code<{Int(low)} || code>{Int(high)}){{return -1;}}return code-({Int(low)});";
            var app = new GivePackage([new("namespace Dense;public int Address(int code){" + expression + "}","Address.gv")]);
            var result = GiveCallSafety.AdviseSource(app, "Dense.Address");
            Check(result.Verdict == SafetyVerdict.Proved, result.UnknownReason ?? "address");
            if (!result.TryGetAdvice(app, out var advice)) throw new Exception("missing proof");
            long next = int.MinValue;
            foreach (var leaf in advice.Actual.Cover.OrderBy(p => p.Box[0].Low))
            {
                var box = leaf.Box.Single();
                Check(next == box.Low && box.High >= box.Low, "incomplete key partition");
                next = (long)box.High + 1;
                var output = advice.Actual.Cases[leaf.RootCase].Result;
                if (box.High < low || box.Low > high) Check(output == At(-1), "not a miss");
                else Check(box.Low >= low && box.High <= high &&
                    output == new SafetyRange(checked(box.Low-low),checked(box.High-low)) &&
                    output.Value.High < 256, "unsafe dense index");
            }
            Check(next == (long)int.MaxValue + 1, "omitted signed limit");
            checks++;
        }
        return checks;
    }

    // Test fixture certificate, never an ingress invariant. Only immutable,
    // exact-type literals are accepted. All encoding reads use the codec.
    private static bool Dense(string port, int low, int high, ByteConstant keys, ByteConstant values,
        ByteConstant offsets, long bytes = 2 << 20)
    {
        long width = (long)high - low + 1;
        if (width is < 1 or > 256 || port is not ("int" or "char")) return false;
        var meter = new CheckedWorkMeter(new(1024,0,bytes));
        void Debit(long size) => meter.Charge(new(1,0,size));
        try
        {
            Debit((long)keys.Length + values.Length + offsets.Length);
            var k = keys.ToArray();
            var o = offsets.ToArray();
            int n = OwnedColumn.Count(port,k,Debit);
            if (n is < 1 or > 256 || width > 2*n || OwnedColumn.Count("int",values.ToArray(),Debit) != n ||
                OwnedColumn.Count("int",o,Debit) != width) return false;
            var codes = new int[n];
            for (int row = 0; row < n; row++)
            {
                object key = OwnedColumn.Get(port,k,row,Debit);
                codes[row] = key is Rune r ? r.Value : (int)key;
            }
            if (codes.Min() != low || codes.Max() != high) return false;
            var seen = new bool[n];
            for (int slot = 0; slot < width; slot++)
            {
                int stored = (int)OwnedColumn.Get("int",o,slot,Debit);
                if (stored == 0) continue;
                if (stored < 1 || stored > n || seen[stored-1] || (long)codes[stored-1] - low != slot) return false;
                seen[stored-1] = true;
            }
            return seen.All(x => x);
        }
        catch (Exception e) when (e is InvalidDataException or CheckedWorkLimitException) { return false; }
    }

    private static ByteConstant Column(params int[] items)
    {
        var bytes = OwnedColumn.Empty("int");
        foreach (var value in items) bytes = OwnedColumn.Append("int",bytes,value);
        return new(bytes);
    }

    private static int Literals()
    {
        var keys = Column(2,-1,0);
        var values = Column(0,-1,99);
        var offsets = Column(2,3,0,1);
        Check(Dense("int",-1,2,keys,values,offsets), "insertion order and zero gap");
        Check(!Dense("int",-1,2,keys,values,offsets,1), "budget");
        Check(!Dense("int",-1,2,keys,Column(0,-1),offsets), "short values");
        Check(!Dense("int",-1,2,Column(2,-1,2),values,offsets), "duplicate key");
        Check(!Dense("int",int.MinValue,int.MaxValue,keys,values,offsets), "span overflow");
        Check(!Dense("int",0,6,Column(0,1,6),values,Column(1,2,0,0,0,0,3)), "sparse span");
        int checks = 6;
        foreach (var bad in new[] { Column(), Column(2,3,1), Column(2,3,0,1,0), Column(2,3,0,0),
            Column(2,3,1,1), Column(2,3,0,-1), Column(2,3,0,int.MinValue), Column(2,3,0,4),
            Column(1,3,0,2), new ByteConstant([..offsets.ToArray(),0]), new ByteConstant(OwnedColumn.Empty("bool")) })
        {
            Check(!Dense("int",-1,2,keys,values,bad), "unverified dense offsets");
            checks++;
        }
        return checks;
    }

    // Bind the arithmetic question to the actual dense branch. Preserve
    // slot numbers and signed guards. Project the required address as a
    // completion edge, so a false guard skips the subtraction legitimately.
    private static void Address(EntryPackage model, int low, int high, int width)
    {
        var call = model.Analyze("Evidence.Find").Plan;
        var invoke = call.Steps[call.Result-1].Activity;
        Check(invoke.Inputs is [var receiver,1] && call.Steps[receiver-1].Activity is
            { Name: "call.Evidence.Saved", Inputs.IsEmpty: true } &&
            invoke.Name.StartsWith("call.",StringComparison.Ordinal), "unexpected Find shape");
        var body = model.Definitions.Single(d => d.Name == invoke.Name[5..]).Plan;
        Activity Slot(int id) => body.Steps[id-1].Activity;
        bool OffsetBytes(int id) => Slot(id) is { Name: "Field.0", Inputs: [var field] } &&
            Slot(field) is { Name: "Field.2", Inputs: [1] };
        var read = body.Steps.Single(s => s.Activity.Name == "ColumnGet.int").Activity;
        var address = Slot(read.Inputs[1]);
        Check(OffsetBytes(read.Inputs[0]) && address is { Name: "Sub", Inputs: [2,var rhs] } &&
            Slot(rhs) is { Name: "Field.3", Inputs: [1] } && address.Guards.SequenceEqual(read.Guards) &&
            read.After.IsEmpty, "unexpected offset read");
        Check(body.Steps.Take(address.Id).All(s => s.Activity.Inputs.All(i =>
            Slot(i).Name switch
            {
                "Parameter" when i == 1 => s.Activity.Name is "Field.2" or "Field.3" or "Field.4",
                "Field.2" => s.Activity.Name == "Field.0",
                "Field.0" => s.Activity.Name == "ColumnCount.int",
                _ => true
            })), "unexpected use of record scaffolding");
        var prefix = ImmutableArray.CreateBuilder<Activity>();
        foreach (var step in body.Steps.Take(address.Id))
        {
            var a = step.Activity;
            Check(a.After.IsEmpty && a.Effect == Effect.Pure && step.Previous == null &&
                step.Predecessors.IsDefault, "cannot remove prerequisite");
            Activity Literal(int n) => new(a.Id,Form.Constant,"Const","int",[],a.Guards,[],Literal:n);
            prefix.Add(a.Name switch
            {
                "Parameter" when a.Id == 1 => new(1,Form.Argument,"Parameter","int",[],[],[],Literal:0),
                "Parameter" when a.Id == 2 && a.Type == "int" => new(2,Form.Apply,"Copy","int",[1],[],[]),
                "Field.3" when a.Inputs is [1] => Literal(low),
                "Field.4" when a.Inputs is [1] => Literal(high),
                // Pure record scaffolding is unused after substituting the
                // validated count. It contributes no arithmetic assumptions.
                "Field.2" when a.Inputs is [1] => Literal(0),
                "Field.0" when OffsetBytes(a.Id) => Literal(0),
                "ColumnCount.int" when OffsetBytes(a.Inputs[0]) => Literal(width),
                "Less" or "Greater" or "AtMost" or "Select" or "Truth" or "Flag" or "Const" or "Sub" => a,
                _ => throw new Exception("unsupported dense prefix " + a.Name)
            });
        }
        prefix.Add(new(prefix.Count+1,Form.Apply,"Copy","int",[1],[],[address.Id]));
        var projected = new EntryPackage([new("Proof.Address",Plan.Create(prefix.ToImmutable(),prefix.Count))],
            ["Proof.Address"]);
        var result = GiveCallSafety.Analyze(projected,"Proof.Address",[new(int.MinValue,int.MaxValue)]);
        Check(result.Verdict == SafetyVerdict.Proved, result.UnknownReason ?? "unsafe address");
        long next = int.MinValue;
        foreach (var leaf in result.Cover.OrderBy(p => p.Box[0].Low))
        {
            var box = leaf.Box.Single();
            Check(next == box.Low && box.High >= box.Low, "incomplete key partition");
            next = (long)box.High+1;
            var subtraction = result.Cases[leaf.RootCase].Checks.SingleOrDefault(c =>
                c.Slot == address.Id && c.Operation == "Sub");
            if (box.High < low || box.Low > high) Check(subtraction == null, "subtracted outside guard");
            else Check(box.Low >= low && box.High <= high && subtraction?.Left == box &&
                subtraction.Right == new SafetyRange(low,low) && (long)box.High-low < width, "unsafe address");
        }
        Check(next == (long)int.MaxValue+1, "missing signed endpoint");
    }

    private static int Library(SourceText library)
    {
        byte[] moduleBytes = GiveModule.Create("FrozenCollections", [library]).Write();
        string pin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(moduleBytes));
        var module = GiveModule.Read(moduleBytes, pin);
        Console.WriteLine($"FrozenCollections pin {pin}");
        int checks = 0;
        EntryPackage Build(string keyType, string expression)
        {
            var client = new SourceText($$"""
                namespace Evidence;import FrozenCollections;
                private const FrozenDictionary<{{keyType}},int> Saved={{expression}};
                public int Find({{keyType}} k){return FrozenFind<{{keyType}},int>(Saved,k);}
                public int Lookup({{keyType}} k){return FrozenGetOr<{{keyType}},int>(Saved,k,31);}
                public int Lazy({{keyType}} k){return FrozenGetOr<{{keyType}},int>(Saved,k,1/0);}
                public int Blocked({{keyType}} k){return Require(false,FrozenGetOr<{{keyType}},int>(Saved,k,31));}
                ""","Client.gv");
            var source = new GivePackage([library,client]).Model.Write();
            var linked = new GivePackage([client],modules:[module]).Model.Write();
            Check(source.SequenceEqual(linked), "sealed discrepancy");
            checks++;
            return EntryPackage.Read(linked);
        }

        void Expect(EntryPackage model, string method, object key, object expected, int visits, long? data = null)
        {
            string entry = "Evidence." + method;
            var runner = new EntryRunner(model.Link([entry],[])[entry], (_,_) => throw new Exception("host"));
            foreach (bool strict in new[] { true, false })
            {
                var meter = new CheckedWorkMeter(new(10000,visits,1<<20));
                int seen = 0;
                var policy = new IterationOptions(visits, ev => { if (ev.Phase == IterationPhase.Visit) seen++; });
                object actual;
                try { actual = strict ? runner.RunChecked([key], default, policy, meter) : runner.Run([key], default, policy); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { actual = kind; }
                Check(actual.Equals(expected) && seen == visits &&
                    (!strict || data == null || data == meter.Used.DataBytes),
                    $"{entry}({key}) expected {expected}/{visits}/{data}, got {actual}/{seen}/{meter.Used.DataBytes}");
                checks++;
            }
        }

        // Take each field from the verified constant producer, not an
        // arbitrary literal with the expected length or a matching name.
        static (Activity Keys, Activity Values, Activity Offsets, int Low, int High) Fields(EntryPackage model)
        {
            var plan = model.Definitions.Single(d => d.Name == "Evidence.Saved").Plan;
            Activity Slot(int id) => plan.Steps[id-1].Activity;
            Activity Bytes(int id) => Slot(id) is { Name: "Record", Inputs: [var data] } &&
                Slot(data) is { Name: "Bytes", Bytes: not null } bytes ? bytes : throw new Exception("array shape");
            if (plan.Steps.Any(s => !s.Activity.After.IsEmpty || !s.Activity.Guards.IsEmpty ||
                    s.Activity.Name is not ("Record" or "Bytes" or "Const")) ||
                Slot(plan.Result) is not { Name: "Record", Inputs: [var k,var v,var o,var lo,var hi] } ||
                Slot(lo).Literal is not int low || Slot(hi).Literal is not int high) throw new Exception("constant shape");
            return (Bytes(k),Bytes(v),Bytes(o),low,high);
        }

        static string Table(string port, params string[] keys)
        {
            string expr = $"StartFrozen<{port},int>()";
            for (int row = 0; row < keys.Length; row++)
                expr = $"AddFrozen<{port},int>({expr},{keys[row]},{row-1})";
            return $"Freeze<{port},int>({expr})";
        }

        void Exercise(string port, int[] keys, bool dense)
        {
            string[] literals = [.. keys.Select(k => port == "char" ? $"'{new Rune(k)}'" : Int(k))];
            var model = Build(port, Table(port, literals));
            var f = Fields(model);
            var offsets = f.Offsets.Bytes!;
            var values = f.Values.Bytes!;
            Check(dense ? Dense(port,f.Low,f.High,f.Keys.Bytes!,values,offsets)
                : OwnedColumn.Count("int", offsets.ToArray()) == 0, "wrong frozen representation");
            checks++;
            if (dense && port == "int") Address(model,f.Low,f.High,OwnedColumn.Count("int",offsets.ToArray()));
            IEnumerable<int> probes = port == "char" ? [0,0x10ffff] : [int.MinValue,0,int.MaxValue];
            foreach (int code in probes.Concat(keys).Concat(keys.SelectMany(n => new long[] { (long)n-1,(long)n+1 })
                .Where(n => n >= int.MinValue && n <= int.MaxValue).Select(n => (int)n)).Distinct())
            {
                if (port == "char" && !Rune.IsValid(code)) continue;
                object key = port == "char" ? (object)new Rune(code) : code;
                int row = Array.IndexOf(keys,code);
                int visits = dense ? 0 : row < 0 ? keys.Length : row+1;
                // Each first literal use and each codec scan is charged.
                long? find = dense ? (code < f.Low || code > f.High ? 2L : 3L) * offsets.Length : null;
                long? get = find + (row < 0 ? 0 : 2L * values.Length);
                Expect(model,"Find",key,row,visits,find);
                Expect(model,"Lookup",key,row < 0 ? 31 : row-1,visits,get);
                Expect(model,"Lazy",key,row < 0 ? ScalarFailure.DivisionByZero : row-1,visits,get);
            }
        }

        try
        {
            Build("long","StartFrozen<long,int>()");
            throw new Exception("narrowed a long key");
        }
        catch (InvalidDataException e) when (e.Message.Contains("GV2091",StringComparison.Ordinal)) { checks++; }
        Exercise("int", [int.MinValue], true); // equality must still select the dense branch
        Exercise("int", [int.MinValue+2,int.MinValue], true);
        Exercise("int", [int.MaxValue,int.MaxValue-2], true);
        Exercise("int", [2,-1], true); // width == 2*n
        Exercise("int", [3,-1], false);
        Exercise("int", [-1,16,-18,33,-35,50,-52], false); // below the hash threshold
        Exercise("int", [int.MinValue,int.MaxValue], false);
        Exercise("int", [], false);
        Exercise("char", [0x1f686,0x1f688], true);

        bool legacy = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(library.Text))) == "8c4c08a0953feaba184953101257b3e8221b4bfa6639c20df7059e581ef3c501";
        if (!legacy)
        {
            // All eight signed keys have home 16 modulo 17. Check the exact wrapped cluster,
            // then a ninth colliding lookup that must reach the first empty slot.
            int[] keys = [-1,16,-18,33,-35,50,-52,67];
            var hash = Build("int",Table("int",[.. keys.Select(Int)]));
            var h = Fields(hash);
            Check(h.Low == 1 && h.High == 0 && h.Offsets.Bytes!.Equals(
                Column(2,3,4,5,6,7,8,0,0,0,0,0,0,0,0,0,1)), "wrong hash sentinel or cluster");
            Check(!Dense("int",h.Low,h.High,h.Keys.Bytes!,h.Values.Bytes!,h.Offsets.Bytes!),
                "accepted hash table as dense");
            checks += 2;
            for (int i = 0; i < keys.Length; i++)
            {
                Expect(hash,"Find",keys[i],i,i+1);
                Expect(hash,"Lazy",keys[i],i-1,i+1);
            }
            Expect(hash,"Lookup",84,31,9);
            Expect(hash,"Lazy",-69,ScalarFailure.DivisionByZero,9);
            Expect(hash,"Blocked",-1,ScalarFailure.Contract,0,0);
            Expect(hash,"Find",int.MinValue,-1,1);
            Expect(hash,"Find",int.MaxValue,-1,1);
        }

        var seed = Table("int","2","-1","0");
        var original = Build("int",seed);
        var fields = Fields(original);
        var replacement = Build("int",$"ReplaceFrozen<int,int>({seed},2,99)");
        Check(Fields(replacement).Offsets.Bytes!.Equals(fields.Offsets.Bytes), "stale or changed index");
        Expect(replacement,"Lookup",2,99,0);
        string add = $"AddFrozen<int,int>({seed},1,50)";
        Expect(Build("int",add),"Lookup",1,50,4);
        Expect(Build("int",$"Freeze<int,int>({add})"),"Lookup",1,50,0);
        Expect(original,"Lookup",1,31,0);

        // Canonical package verification establishes typed operations only.
        // Revalidate every test mutation before exercising it. Never ascribe
        // library invariants to an arbitrary, structurally valid package.
        EntryPackage Mutate(Activity literal, ByteConstant bytes)
        {
            var definitions = original.Definitions.Select(d => d.Name != "Evidence.Saved" ? d :
                new NamedPlan(d.Name, Plan.Create([.. d.Plan.Steps.Select(s => ReferenceEquals(s.Activity,literal)
                    ? s.Activity with { Bytes = bytes } : s.Activity)], d.Plan.Result)));
            var changed = new EntryPackage([.. definitions],original.Exports);
            Check(!changed.Write().SequenceEqual(original.Write()), "ineffective mutation");
            return EntryPackage.Read(changed.Write());
        }
        var bad = new ByteConstant([.. fields.Offsets.Bytes!.ToArray(), 0]);
        var badOffset = Mutate(fields.Offsets,bad);
        Expect(badOffset,"Blocked",2,ScalarFailure.Contract,0,0);
        Expect(badOffset,"Lookup",int.MaxValue,ScalarFailure.InvalidValue,0);
        Expect(Mutate(fields.Keys,bad),"Lookup",2,-1,0);
        var badValue = Mutate(fields.Values,bad);
        Expect(badValue,"Lookup",1,31,0);
        Expect(badValue,"Find",2,0,0);
        Expect(badValue,"Lookup",2,ScalarFailure.InvalidValue,0);
        Expect(Mutate(fields.Offsets,Column(2,3,0,4)),"Lookup",2,ScalarFailure.Bounds,0);
        Expect(Mutate(fields.Offsets,Column(2,3,0,int.MinValue)),"Find",2,ScalarFailure.Overflow,0);
        var wrong = Mutate(fields.Offsets,Column(2,3,1,1));
        Expect(wrong,"Lookup",1,-1,0);
        Check(!Dense("int",-1,2,fields.Keys.Bytes!,fields.Values.Bytes!,Fields(wrong).Offsets.Bytes!),
            "accepted a false hit from a well-encoded table");
        return checks;
    }

    public static int Run()
    {
        var library = new SourceText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"FrozenDictionary.gv")),
            "FrozenDictionary.gv");
        int controls = Arithmetic() + Literals();
        int libraryChecks = Library(library);
        Console.WriteLine($"PASS {controls} dense arithmetic and literal controls, {libraryChecks} frozen dictionary checks");
        return controls + libraryChecks;
    }
}
