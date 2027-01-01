// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

// A closed question about the compiled FastId Digit entry. No production
// summaries, solver hooks, execution limits or assumptions on input data.
public static class FrozenLookupStudy
{
    private const string Entry = "Incursa.FastDigits.Digit";
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private sealed class Unknown : Exception;
    private static void Need(bool ok) { if (!ok) throw new Unknown(); }
    private sealed record Part(SafetyRange Input, int Result, int Reads);
    private static SafetyRange Point(int n) => new(n,n);
    private static int Exact(object value) => value is SafetyRange r && r.Low == r.High ? r.Low : throw new Unknown();
    private static int Normalize(int x) => x switch { 'O' => '0', 'I' or 'L' => '1', _ => x };
    private static int Expected(int x) => x < '0' || x > 'Z' ? -1 : Alphabet.IndexOf((char)Normalize(x));

    // Outside the entire possible alphabet only three ranges remain. No
    // surrogate code point is an inhabitant of Give char.
    private static IEnumerable<SafetyRange> Domain()
    {
        yield return new(0,'0'-1);
        for (int n = '0'; n <= 'Z'; n++) yield return Point(n);
        yield return new('Z'+1,0xd7ff);
        yield return new(0xe000,0x10ffff);
    }

    private static (ByteConstant Keys, ByteConstant Values, ByteConstant Offsets) Columns(EntryPackage package)
    {
        var body = package.Definitions.SingleOrDefault(d => d.Name == "Incursa.FastDigits.Positions")?.Plan
            ?? throw new Unknown();
        Activity Slot(int id) => body.Steps[id-1].Activity;
        ByteConstant Bytes(int field) => Slot(field) is { Name: "Record", Inputs: [var slot] } &&
            Slot(slot) is { Name: "Bytes", Bytes: { } bytes } ? bytes : throw new Unknown();
        return Slot(body.Result) is { Name: "Record", Inputs: [var keys,var values,var offsets,_,_] }
            ? (Bytes(keys),Bytes(values),Bytes(offsets)) : throw new Unknown();
    }

    private static ImmutableArray<Part> Prove(EntryPackage package, int steps = 50000, int bytes = 1 << 20)
    {
        try
        {
            var root = package.Analyze(Entry);
            Need(package.Library == null && root.Inputs is ["char"] && root.Output == "int" &&
                root.Requirements.IsEmpty && package.Definitions.Length <= 8);
            var work = new CheckedWorkMeter(new(steps,0,bytes));
            var bodies = package.Definitions.ToDictionary(d => d.Name,d => d.Plan);
            foreach (var body in bodies.Values)
            {
                Need(body.Roots is [var only] && only == body.Result && body.Steps.Length <= 69);
                foreach (var step in body.Steps)
                {
                    var a = step.Activity;
                    work.Charge(new(1+a.Guards.Length+a.Inputs.Length,0,0));
                    Need(step.Previous == null && step.Predecessors.IsDefault && a.After.IsEmpty &&
                        a.Effect == Effect.Pure && (a.Inputs.Length <= 5 ||
                            a.Inputs.Length <= 7 && a.Name.StartsWith("Iterate.", StringComparison.Ordinal)));
                }
            }
            var columns = Columns(package);
            var cover = ImmutableArray.CreateBuilder<Part>();
            foreach (var input in Domain())
            {
                int count = 0, reads = 0;
                Need(input.Low == input.High || input.High < '0' || input.Low > 'Z');
                int expected = Expected(input.Low);
                int result = Exact(Call(root.Plan,[new Lazy<object>(() => input)],0));
                Need(result == expected && count == 1 &&
                    reads == (input.Low != input.High ? 0 : expected < 0 ? 1 : 2));
                cover.Add(new(input,result,reads));

                // A frame shares each caller cell with the corresponding
                // parameter. Constructing a record never demands its fields.
                object Call(Plan body, Lazy<object>[] arguments, int depth)
                {
                    Need(depth < 6);
                    work.Charge(new(body.Steps.Length,0,0));
                    var cells = new Lazy<object>[body.Steps.Length+1];
                    foreach (var step in body.Steps)
                    {
                        var a = step.Activity;
                        cells[a.Id] = a.Form == Form.Argument ? arguments[a.Id-1] : new(() => Visit(a));
                    }
                    return cells[body.Result].Value;

                    object Visit(Activity a)
                    {
                        work.Charge(new(1+a.Guards.Length+a.Inputs.Length,0,0));
                        foreach (int guard in a.Guards)
                            Need((Exact(cells[Math.Abs(guard)].Value) != 0) == (guard > 0));
                        var args = a.Inputs.Select(i => cells[i]).ToArray();
                        if (a.Name.StartsWith("call.", StringComparison.Ordinal))
                            return Call(bodies[a.Name[5..]],args,depth+1);
                        switch (a.Name)
                        {
                            case "Const" when a.Type is "char" or "int": return Point(a.Literal!.Value);
                            case "Bytes":
                                // A key materialization itself would invalidate this claim.
                                Need(a.Bytes != null && !ReferenceEquals(a.Bytes,columns.Keys) &&
                                    (ReferenceEquals(a.Bytes,columns.Offsets) || ReferenceEquals(a.Bytes,columns.Values)));
                                return a.Bytes!;
                            case "Record": return args;
                            case "Field.0": case "Field.1": case "Field.2": case "Field.3": case "Field.4":
                                return ((Lazy<object>[])args[0].Value)[a.Name[^1]-'0'].Value;
                            case "Select": return args[Exact(args[0].Value) == 0 ? 2 : 1].Value;
                            case "Flag": case "Truth": return Point(Exact(args[0].Value) == 0 ? 0 : 1);
                            case "CastChecked" when a.Type == "int" && body.Steps[a.Inputs[0]-1].Activity.Type == "char":
                                return args[0].Value;
                            case "ColumnCount.int": case "ColumnGet.int":
                                var literal = (ByteConstant)args[0].Value;
                                void Debit(long n) => work.Charge(new(1,0,n));
                                Debit(literal.Length);
                                if (a.Name == "ColumnCount.int")
                                {
                                    Need(++count == 1 && ReferenceEquals(literal,columns.Offsets));
                                    int size = OwnedColumn.Count("int",literal.ToArray(),Debit);
                                    Need(size == 43);
                                    return Point(size);
                                }
                                int address = Exact(args[1].Value);
                                Need(input.Low == input.High && count == 1);
                                if (++reads == 1)
                                    Need(ReferenceEquals(literal,columns.Offsets) && address == Normalize(input.Low)-'0');
                                else Need(reads == 2 && ReferenceEquals(literal,columns.Values) && address == expected);
                                int item = (int)OwnedColumn.Get("int",literal.ToArray(),address,Debit);
                                if (reads == 1) Need(item == expected + 1);
                                return Point(item);
                            case "Sub" when a.Type == "int":
                                return Point(checked(Exact(args[0].Value)-Exact(args[1].Value)));
                            case "Same": case "Greater": case "Less": case "AtMost":
                                var left = (SafetyRange)args[0].Value;
                                var right = (SafetyRange)args[1].Value;
                                int order = left.High < right.Low ? -1 : left.Low > right.High ? 1 :
                                    left.Low == left.High && right.Low == right.High ? 0 : throw new Unknown();
                                bool yes = a.Name switch
                                {
                                    "Same" => order == 0,
                                    "Less" => order < 0,
                                    "Greater" => order > 0,
                                    "AtMost" => order <= 0,
                                    _ => throw new Unknown()
                                };
                                return Point(yes ? 1 : 0);
                            default:
                                // No rule for sparse traversal, char columns or recovery.
                                throw new Unknown();
                        }
                    }
                }
            }
            return cover.ToImmutable();
        }
        catch (Exception e) when (e is Unknown or InvalidDataException or CheckedWorkLimitException or
            OverflowException or ArgumentOutOfRangeException)
        {
            return [];
        }
    }

    private static SourceText Load(string path)
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName,path))) return new(File.ReadAllText(Path.Combine(dir.FullName,path)),path);
        throw new FileNotFoundException(path);
    }

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }

        var library = Load("examples/collections/FrozenDictionary.gv");
        var encoding = Load("examples/fastid/dictionary/Encoding.gv");
        var digit = Load("examples/fastid/frozen/Alphabet.gv");
        SourceText Edit(SourceText file, string from, string to)
        {
            Check(file.Text.Contains(from,StringComparison.Ordinal), "missing control target");
            return new(file.Text.Replace(from,to,StringComparison.Ordinal),file.Path);
        }
        static EntryPackage Build(SourceText library, SourceText encoding, SourceText digit) =>
            EntryPackage.Read(new GivePackage([library,encoding,digit],entries:[Entry]).Model.Write());
        static EntryRunner Runner(EntryPackage p) =>
            new(p.Link([Entry],[])[Entry], (_,_) => throw new Exception("unexpected provider"));
        var package = Build(library,encoding,digit);
        var original = package.Write();
        var cover = Prove(package);
        Check(cover.Length == 46 && cover.Count(p => p.Reads == 0) == 3 &&
            cover.Count(p => p.Reads == 1) == 8 && cover.Count(p => p.Reads == 2) == 35, "incomplete proof");
        int next = 0, total = 0;
        foreach (var part in cover)
        {
            if (next == 0xd800) next = 0xe000;
            var box = part.Input;
            Check(box.Low == next && box.High >= box.Low && (box.High < 0xd800 || box.Low >= 0xe000),
                "gap, overlap or surrogate");
            total += box.High-box.Low+1;
            next = box.High + 1;
        }
        Check(total == 1112064 && next == 0x110000, "wrong scalar coverage");
        var runner = Runner(package);
        var points = cover.SelectMany(p => new[] { p.Input.Low,p.Input.High }).Concat(
            Enumerable.Range(0,128)).Append(0x1f686).Distinct().ToArray();
        foreach (int code in points)
        {
            var part = cover.Single(p => code >= p.Input.Low && code <= p.Input.High);
            int observed = 0;
            var policy = new IterationOptions(0, _ => observed++);
            var meter = new CheckedWorkMeter(new(256,0,4096));
            object[] args = [new Rune(code)];
            var value = runner.RunChecked(args,default,policy,meter);
            var prepared = runner.Run(args,default,policy);
            // Charge each first literal materialization and each checked
            // operation on it, including the full logical integer lengths.
            long debit = part.Reads switch { 0 => 432, 1 => 648, _ => 992 };
            Check(value.Equals(Expected(code)) && prepared.Equals(value) && value.Equals(part.Result) &&
                observed == 0 && meter.Used.Iterations == 0 && meter.Used.DataBytes == debit, "runner mismatch");
        }
        Check(Prove(package,steps:1).IsEmpty && Prove(package,bytes:1024).IsEmpty, "quota leaked a partial cover");

        // Retain the 43-slot constant but force selection of the sparse path.
        bool legacy = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(library.Text))) == "8c4c08a0953feaba184953101257b3e8221b4bfa6639c20df7059e581ef3c501";
        var width = legacy ? "Count(d.offsets)" : "width";
        var sparse = Build(Edit(library,width+" > 0",width+" > 43"),encoding,digit);
        Check(Columns(sparse).Offsets.Equals(Columns(package).Offsets) && Prove(sparse).IsEmpty,
            "accepted a key scan with the same index");
        var scan = Runner(sparse);
        try { scan.RunChecked([new Rune('Z')], default, new(0)); throw new Exception("missed scan"); }
        catch (IterationLimitException) { checks++; }
        var visits = new CheckedWorkMeter(new(4096,32,1<<20));
        Check(scan.RunChecked([new Rune('Z')],default,new(32),visits).Equals(31) && visits.Used.Iterations == 32,
            "wrong sparse control");

        if (!legacy)
        {
            // Isolate equality and the reversed ordering without changing a single offset.
            var equal = Build(Edit(library,"d.low <= d.high","d.low <= d.low"),encoding,digit);
            Check(Prove(equal).SequenceEqual(cover), "lost equality case");
            var hash = Build(Edit(library,"d.low <= d.high","d.high <= d.low"),encoding,digit);
            Check(Columns(hash).Equals(Columns(package)) && Prove(hash).IsEmpty, "accepted forced hash traversal");
            try { Runner(hash).RunChecked([new Rune('Z')],default,new(0)); throw new Exception("missed probe"); }
            catch (IterationLimitException) { checks++; }
        }

        // A change strictly inside a broad range defeats endpoint sampling.
        var rare = Build(library,encoding,Edit(digit,"c == 'O'", "c == 'O' || c == '🚆'"));
        var changed = Runner(rare);
        Check(Prove(rare).IsEmpty && changed.RunChecked([new Rune(0xe000)]).Equals(-1) &&
            changed.RunChecked([new Rune(0x10ffff)]).Equals(-1) &&
            changed.RunChecked([new Rune(0x1f686)]).Equals(0), "accepted interior exception");

        var columns = Columns(package);
        EntryPackage Substitute(ByteConstant literal, ByteConstant replacement)
        {
            var bodies = package.Definitions.Select(d => d.Name != "Incursa.FastDigits.Positions" ? d :
                new NamedPlan(d.Name,Plan.Create([.. d.Plan.Steps.Select(s =>
                    ReferenceEquals(s.Activity.Bytes,literal) ? s.Activity with { Bytes = replacement } : s.Activity)],
                    d.Plan.Result)));
            var edited = new EntryPackage([.. bodies], package.Exports);
            Check(!edited.Write().SequenceEqual(original), "ineffective substitution");
            return EntryPackage.Read(edited.Write());
        }
        var bad = new ByteConstant([..columns.Offsets.ToArray(),0]);
        var damaged = Substitute(columns.Offsets,bad);
        Check(Prove(damaged).IsEmpty, "accepted trailing data");
        try { Runner(damaged).RunChecked([new Rune(0)]); throw new Exception("accepted bad count"); }
        catch (InvalidDataException) { checks++; }
        var swapped = Substitute(columns.Offsets,new(OwnedColumn.Set("int",columns.Offsets.ToArray(),0,2)));
        Check(Prove(swapped).IsEmpty && Runner(swapped).RunChecked([new Rune('0')]).Equals(1),
            "accepted a valid encoding with the wrong row");
        // A negative offset can mimic a miss. The result alone does
        // not certify that a hole used the promised zero sentinel.
        var falseGap = Substitute(columns.Offsets,new(OwnedColumn.Set("int",columns.Offsets.ToArray(),'U'-'0',-2)));
        Check(Prove(falseGap).IsEmpty && Runner(falseGap).RunChecked([new Rune('U')]).Equals(-1),
            "accepted a negative sentinel");
        var unused = Substitute(columns.Keys,bad);
        Check(Prove(unused).SequenceEqual(cover) &&
            Runner(unused).RunChecked([new Rune('Z')],default,new(0)).Equals(31), "forced unused keys");
        Check(package.Write().SequenceEqual(original), "modified original package");
        Console.WriteLine($"PASS frozen Digit, {total} scalar values in {cover.Length} parts, {points.Length} replay points");
        return checks;
    }
}
