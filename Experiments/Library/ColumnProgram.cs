// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Linq.Expressions;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using E = System.Linq.Expressions.Expression;

namespace Monad.Library;

// Experimental in-process CIL target. Revalidate the closed package first.
// No external bytes, host bindings, dynamic method names or array results.
internal sealed class ColumnProgram
{
    public static int Run(string[] args)
    {
        bool reference = args is ["--interpret", ..];
        bool immutable = args is ["--immutable", ..];
        if (reference || immutable) args = args[1..];
        if (args is not [var path, .. var arguments])
            throw new InvalidDataException("Expected a package file.");
        using var file = File.OpenRead(path);
        if (file.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Package too large.");
        byte[] document = new byte[file.Length];
        file.ReadExactly(document);
        if (file.ReadByte() != -1) throw new InvalidDataException("Package changed while reading.");
        var package = EntryPackage.Read(document);
        if (package.Library != null || package.Exports is not [var entry])
            throw Unsupported("expected one closed entry");
        var root = package.Analyze(entry);
        if (!root.Requirements.IsEmpty) throw Unsupported("host requirements");
        if (root.Inputs.Length != arguments.Length)
            throw new InvalidDataException($"Expected {root.Inputs.Length} integer arguments.");
        if (reference || immutable)
        {
            if (!Integral.Integer(root.Output) || !root.Inputs.All(Integral.Integer))
                throw Unsupported("expected integer inputs and one integer result");
        }
        else
        {
            foreach (string port in root.Inputs) Number(port);
            Number(root.Output);
        }
        var values = root.Inputs.Select((type, i) => Integral.Read(type, arguments[i])).ToArray();
        Func<object[], object> execute;
        if (reference)
        {
            var runner = new EntryRunner(package.Link(package.Exports, [])[entry],
                (_, _) => throw new InvalidOperationException("Unexpected host call."));
            execute = inputs => runner.RunChecked(inputs);
        }
        else if (immutable)
        {
            var kernel = CompiledColumns.Compile(package);
            execute = inputs => kernel.RunIntegers(inputs);
        }
        else execute = new ColumnProgram(package).Compile(root);
        try
        {
            Console.WriteLine(Integral.Format(execute(values)));
            return 0;
        }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
    }

    private readonly Dictionary<string, Plan> plans;
    private readonly List<ParameterExpression> locals = [];
    // Bound expansion even for an acyclic graph with exponential call paths.
    private int remaining = 8192;
    private int depth;
    private int arrays = 32;

    private ColumnProgram(EntryPackage package) =>
        plans = package.Definitions.ToDictionary(d => d.Name, d => d.Plan);

    private static NotSupportedException Unsupported(string what) =>
        new($"Unsupported run-columns plan ({what}).");

    private static Type Number(string port) => port switch
    {
        "int" => typeof(int),
        "ulong" => typeof(ulong),
        _ => throw Unsupported(port)
    };

    private ParameterExpression Local(Type type)
    {
        var variable = E.Variable(type);
        locals.Add(variable);
        return variable;
    }

    private Func<object[], object> Compile(EntrySummary entry)
    {
        var input = E.Parameter(typeof(object[]));
        var top = new Scope(null);
        var args = entry.Inputs.Select((type, i) =>
            new Slot(top, _ => E.Convert(E.ArrayIndex(input, E.Constant(i)), Number(type)))).ToArray();
        var result = Call(entry.Name, args, top);
        if (result.Type != Number(entry.Output)) throw Unsupported("result type");
        return E.Lambda<Func<object[], object>>(
            E.Block(locals, top.Code(E.Convert(result, typeof(object)))), input).Compile();
    }

    // Each loop visit gets its own initializers. A capture first used inside
    // a nested loop belongs to the caller, but must stay lazy on zero visits.
    private sealed class Scope(Scope? parent, bool visit = false)
    {
        public readonly bool InsideLoop = visit || parent?.InsideLoop == true;
        public readonly List<E> Init = [], Body = [];
        public readonly HashSet<Slot> Known = [];
        public bool Has(Slot slot) => Known.Contains(slot) || parent?.Has(slot) == true;
        public E Code(E last) => E.Block(Init.Concat(Body).Append(last));
        public void Check<T>(E error) where T : Exception, new() =>
            Body.Add(E.IfThen(error, E.Throw(E.New(typeof(T)))));
    }

    private sealed class Slot(Scope home, Func<Scope, E> generate)
    {
        private ParameterExpression? value, ready;

        public E Get(ColumnProgram compiler, Scope at)
        {
            if (at.Has(this)) return value!;
            if (--compiler.remaining < 0 || ++compiler.depth > 128)
                throw Unsupported("expansion limit");
            if (at != home && ready == null)
            {
                ready = compiler.Local(typeof(bool));
                home.Init.Add(E.Assign(ready, E.Constant(false)));
            }
            var block = ready == null ? at : new Scope(at);
            var expr = generate(block);
            compiler.depth--;
            value ??= compiler.Local(expr.Type);
            block.Body.Add(E.Assign(value, expr));
            if (ready != null)
            {
                block.Body.Add(E.Assign(ready, E.Constant(true)));
                at.Body.Add(E.IfThen(E.Not(ready), block.Code(E.Empty())));
            }
            at.Known.Add(this);
            return value;
        }
    }

    private static Activity Node(Plan plan, int id) => plan.Steps[id - 1].Activity;

    private Slot[] Frame(Plan plan, Slot[] args, Scope home)
    {
        if (plan.Roots is not [var root] || root != plan.Result) throw Unsupported("additional roots");
        var slots = new Slot[plan.Steps.Length + 1];
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (a.Effect != Effect.Pure || !a.Guards.IsEmpty || step.Previous != null ||
                !step.Predecessors.IsDefaultOrEmpty || a.Form == Form.Select)
                throw Unsupported("conditional or ordered operation");
            // Alias the caller's slot. An ignored argument must remain unevaluated.
            slots[a.Id] = a.Form == Form.Argument ? args[a.Literal!.Value] :
                new Slot(home, at => Emit(plan, a, slots, at));
        }
        return slots;
    }

    private E Call(string name, Slot[] args, Scope at)
    {
        var plan = plans[name];
        return Frame(plan, args, at)[plan.Result].Get(this, at);
    }

    private E Emit(Plan plan, Activity a, Slot[] slots, Scope at)
    {
        E Get(int id) => slots[id].Get(this, at);
        foreach (int prior in a.After) Get(prior);
        if (a.Form == Form.Constant && a.Type is "int" or "ulong")
            return E.Constant(Integral.Constant(a));
        if (a.Form != Form.Apply) throw Unsupported(a.Name);
        if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            return Call(a.Name[5..], [.. a.Inputs.Select(i => slots[i])], at);
        if (a.Name.StartsWith("Iterate.", StringComparison.Ordinal))
            return Loop(plan, a, slots, at);

        if (a.Inputs.Length is < 1 or > 2) throw Unsupported(a.Name);
        var x = Get(a.Inputs[0]);
        if (a.Name == "Require")
        {
            at.Check<ContractException>(E.Equal(x, E.Constant(0)));
            return Get(a.Inputs[1]);
        }
        if (a.Name is "Record" or "Field.0")
        {
            // Only transparent, one-field column wrappers can be projected.
            if (a.Inputs.Length != 1 || !x.Type.IsArray ||
                (a.Name == "Record" ? Node(plan, a.Inputs[0]).Type : a.Type) != "bytes")
                throw Unsupported("product");
            return x;
        }
        if (a.Name == "Copy") return x;
        if (ColumnOperation.TryParse(a.Name, out string op, out string port))
        {
            if (x.Type != Number(port).MakeArrayType()) throw Unsupported("column type");
            var length = E.ArrayLength(x);
            if (op == "ColumnCount") return length;
            if (op != "ColumnGet") throw Unsupported(op);
            var index = Get(a.Inputs[1]);
            Bounds(at, index, length);
            return E.ArrayIndex(x, index);
        }

        var y = a.Inputs.Length == 2 ? Get(a.Inputs[1]) : null;
        if (a.Name is "Shl" or "Ushr" or "BitAt")
        {
            if (x.Type != typeof(ulong) || y?.Type != typeof(int)) throw Unsupported("shift type");
            Bounds(at, y, E.Constant(64));
            if (a.Name == "Shl") return E.LeftShift(x, y);
            var shifted = E.RightShift(x, y);
            return a.Name == "Ushr" ? shifted : E.Convert(E.And(shifted, E.Constant(1UL)), typeof(int));
        }
        static E Half(E half) => E.Convert(E.Convert(half, typeof(uint)), typeof(ulong));
        return a.Name switch
        {
            "ConstU64" => E.Or(E.LeftShift(Half(x), E.Constant(32)), Half(y!)),
            "Add" => E.AddChecked(x, y!),
            "Sub" => E.SubtractChecked(x, y!),
            "Mul" => E.MultiplyChecked(x, y!),
            "BitAnd" => E.And(x, y!),
            "BitOr" => E.Or(x, y!),
            "BitXor" => E.ExclusiveOr(x, y!),
            "CastChecked" => E.ConvertChecked(x, Number(a.Type)),
            "Same" when !x.Type.IsArray => E.Equal(x, y!),
            "Truth" => E.NotEqual(x, E.Constant(0)),
            "Flag" => E.Condition(x, E.Constant(1), E.Constant(0)),
            _ => throw Unsupported(a.Name)
        };
    }

    private static void Bounds(Scope at, E index, E length) => at.Check<ArgumentOutOfRangeException>(
        E.GreaterThanOrEqual(E.Convert(index, typeof(uint)), E.Convert(length, typeof(uint))));

    // Strip only identities with no completion obligations on the private
    // append spine. Everything else goes through normal demand emission.
    private static Activity Unwrap(Plan plan, int id)
    {
        while (true)
        {
            var a = Node(plan, id);
            if (!a.After.IsEmpty) throw Unsupported("ordered column state");
            if (a.Name == "Copy") { id = a.Inputs[0]; continue; }
            if (a.Name != "Field.0") return a;
            var owner = Node(plan, a.Inputs[0]);
            if (owner.Name != "Record" || !owner.After.IsEmpty || owner.Inputs.Length != 1)
                throw Unsupported("opaque column state");
            id = owner.Inputs[0];
        }
    }

    private E Loop(Plan parent, Activity loop, Slot[] inputs, Scope at)
    {
        var step = plans[loop.Name[8..]];
        var end = Node(step, step.Result);
        if (!end.After.IsEmpty || end.Inputs is not [var stop, var next] ||
            Node(step, stop) is not { Name: "Truth", After: [], Inputs: [var flag] } ||
            Node(step, flag) is not { Form: Form.Constant, After: [], Literal: 0 })
            throw Unsupported("early stop");
        var count = inputs[loop.Inputs[0]].Get(this, at);
        var visit = new Scope(at, visit: true);
        var index = Local(typeof(int));
        var scalar = loop.Type == "bytes" ? null : Local(Number(loop.Type));
        // A builder has no readable state slot. Only the unique next-state
        // append below may use it, never its element or a nested capture.
        Slot[] args = [new(visit, _ => scalar ?? throw Unsupported("exposed builder")),
            new(visit, _ => index), .. loop.Inputs.Skip(2).Select(i => inputs[i])];
        var slots = Frame(step, args, visit);
        ParameterExpression state;
        if (scalar == null)
        {
            var append = Unwrap(step, next);
            if (at.InsideLoop || --arrays < 0 ||
                !ColumnOperation.TryParse(append.Name, out var op, out var port) || op != "ColumnAppend" ||
                Unwrap(step, append.Inputs[0]) is not { Form: Form.Argument, Literal: 0 } ||
                Unwrap(parent, loop.Inputs[1]).Bytes is not { } seed ||
                !seed.ToArray().AsSpan().SequenceEqual(OwnedColumn.Empty(port)))
                throw Unsupported("expected a fresh typed append loop");
            var type = Number(port);
            state = Local(type.MakeArrayType());
            int capacity = ColumnOperation.Capacity(port);
            var length = E.Condition(E.LessThan(count, E.Constant(0)), E.Constant(0),
                E.Condition(E.GreaterThan(count, E.Constant(capacity)), E.Constant(capacity), count));
            at.Body.Add(E.Assign(state, E.NewArrayBounds(type, length)));
            // Demand the element before reporting an over-capacity append.
            var item = slots[append.Inputs[1]].Get(this, visit);
            visit.Check<InvalidDataException>(E.GreaterThanOrEqual(index, E.Constant(capacity)));
            visit.Body.Add(E.Assign(E.ArrayAccess(state, index), item));
        }
        else
        {
            state = scalar;
            at.Body.Add(E.Assign(state, inputs[loop.Inputs[1]].Get(this, at)));
            visit.Body.Add(E.Assign(state, slots[next].Get(this, visit)));
        }
        at.Body.Add(E.Assign(index, E.Constant(0)));
        var done = E.Label();
        at.Body.Add(E.Loop(E.Block(
            E.IfThen(E.GreaterThanOrEqual(index, count), E.Break(done)),
            visit.Code(E.PostIncrementAssign(index)), E.Empty()), done));
        return state;
    }
}
