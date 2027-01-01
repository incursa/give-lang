// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>In-process CIL for a closed, pure integer entry with private
/// columns. Each body compiles once. A call owns all its pending work.</summary>
public sealed partial class CompiledColumns
{
    private readonly Body entry;
    private readonly Type[] inputs;
    private readonly Type output;
    private readonly bool allInt32;

    private CompiledColumns(Body entry, EntrySummary root)
    {
        this.entry = entry;
        inputs = [.. root.Inputs.Select(Integral.HostType)];
        output = Integral.HostType(root.Output);
        allInt32 = output == typeof(int) && inputs.All(t => t == typeof(int));
    }

    private static InvalidDataException Unsupported(string reason) =>
        new($"Unsupported immutable column program ({reason}).");

    [RequiresDynamicCode("Compiling a column program emits CIL at run time.")]
    public static CompiledColumns Compile(EntryPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!RuntimeFeature.IsDynamicCodeCompiled)
            throw new PlatformNotSupportedException("Immutable column compilation needs dynamic CIL.");
        if (package.Library != null || package.Exports is not [var name])
            throw Unsupported("expected one closed entry");
        var root = package.Analyze(name);
        if (!root.Requirements.IsEmpty || !Integral.Integer(root.Output) || !root.Inputs.All(Integral.Integer))
            throw Unsupported("expected integer inputs and one integer result on a pure entry");

        // Limit generated code independently of serialized model size.
        // Validate dormant bodies too. Each emitted expression fixes its
        // operation and codec at compilation. No interpreter fallback.
        if (package.Definitions.Length > 512 ||
            package.Definitions.Sum(d => d.Plan.Steps.Length) > 8192)
            throw Unsupported("generated code limit");
        var bodies = package.Definitions.ToDictionary(d => d.Name, d => new Body(d.Plan));
        var plans = package.Definitions.ToDictionary(d => d.Name, d => d.Plan);
        foreach (var definition in package.Definitions)
            bodies[definition.Name].Emit(definition.Plan, bodies, plans);
        return new(bodies[name], root);
    }

    /// <summary>Evaluate the supplied integers on a fresh invocation.
    /// Loop and call limits apply across all helpers in this invocation.</summary>
    public int Run(ReadOnlySpan<int> arguments, CancellationToken token = default,
        IterationOptions? iterations = null, int? callLimit = null)
    {
        if (!allInt32) throw new InvalidOperationException("Use RunIntegers for a signature other than int.");
        if (entry.Arity != arguments.Length) throw new ArgumentException("Wrong number of arguments.");
        var args = new Cell[arguments.Length];
        for (int i = 0; i < args.Length; i++) args[i] = new(arguments[i]);
        return (int)Evaluate(args, token, iterations, callLimit);
    }

    /// <summary>Pass boxed integer values of the exact declared width and sign.
    /// The result has the CLR integer type declared by the program.</summary>
    public object RunIntegers(ReadOnlySpan<object> arguments, CancellationToken token = default,
        IterationOptions? iterations = null, int? callLimit = null)
    {
        if (entry.Arity != arguments.Length) throw new ArgumentException("Wrong number of arguments.");
        var args = new Cell[arguments.Length];
        for (int i = 0; i < args.Length; i++)
        {
            object value = arguments[i];
            if (value?.GetType() != inputs[i])
                throw new ArgumentException($"Expected {inputs[i].Name} at argument {i + 1}.");
            args[i] = new(value);
        }
        return Evaluate(args, token, iterations, callLimit);
    }

    private object Evaluate(Cell[] args, CancellationToken token, IterationOptions? iterations, int? callLimit)
    {
        if (callLimit < 0) throw new ArgumentOutOfRangeException(nameof(callLimit));
        var session = new Session(token, iterations, callLimit);
        token.ThrowIfCancellationRequested();
        var stack = new Stack<Cell>();
        var result = entry.Invoke(args);
        stack.Push(result);
        try
        {
            while (stack.TryPeek(out var current))
            {
                session.Check();
                if (current.Value == null && current.Resume(session) is Cell need)
                {
                    stack.Push(need);
                    continue;
                }
                stack.Pop();
            }
            session.Check();
            if (result.Value is Fault fault) fault.Error.Throw();
            if (result.Value?.GetType() != output)
                throw new InvalidOperationException("Compiled result differs from the integer signature.");
            return result.Value;
        }
        finally
        {
            foreach (var cell in stack) cell.Close();
        }
    }

    private sealed class Session(CancellationToken token, IterationOptions? iterations, int? limit)
        : IterationSession(token, iterations)
    {
        internal EntryRunner.Calls? Calls { get; init; } = limit.HasValue ? new(limit.Value) : null;
        internal void AdmitCall() => Calls?.Admit();
        internal string AsText(object value) => value is TextPieces pieces ? Resolve(pieces) : (string)value;
        internal static int Units(object value) => value is TextPieces pieces ? pieces.Length : ((string)value).Length;
        internal TextIndex Index(string value) => Text(value);
        internal static string Symbol(int scalar) => new System.Text.Rune(scalar).ToString();
    }

    private delegate object Execute(Cell[] frame, Cell destination, Session session);

    private sealed partial class Body(Plan plan)
    {
        internal readonly int Arity = plan.Steps.TakeWhile(s => s.Activity.Form == Form.Argument).Count();
        private readonly int output = plan.Result;
        private readonly int count = plan.Steps.Length;
        private Execute execute = null!;

        internal Cell Invoke(Cell[] args) => Invoke(args, out _);

        internal Cell Invoke(Cell[] args, out Cell[] frame, bool windowed = false)
        {
            frame = new Cell[count + 1];
            args.CopyTo(frame, 1);
            for (int i = Arity + 1; i <= count; i++) frame[i] = new(execute, frame, i) { Windowed = windowed };
            return frame[output];
        }
    }

    // Generated code either completes its result or returns the exact cell
    // that must finish first. A projected field may still reach a very old
    // loop visit. The explicit stack keeps that chain off the CLR stack.
    private sealed record Fault(ExceptionDispatchInfo Error)
    {
        internal int Code => ScalarRunner.ErrorCode(ScalarRunner.Classify(Error.SourceException)!.Value);
    }
    private static readonly object Skipped = new();

    private sealed class Cell
    {
        internal readonly int Id;
        internal bool Windowed { get; init; }
        internal object? Value;
        private Execute? code;
        private Cell[]? frame;
        private Product? before;
        private Cell? pending;
        private IterationCursor? cursor;
        private LoopHistory<Cell>.Walk? walk;
        private Cell[]? visit;

        internal Cell(object value) => Value = value;
        internal Cell(Execute code, Cell[] frame, int id) => (this.code, this.frame, Id) = (code, frame, id);

        internal Cell? Resume(Session session)
        {
            object answer;
            try { answer = code!(frame!, this, session); }
            catch (Exception e) when (!session.IsObserverFault(e) && !session.Token.IsCancellationRequested &&
                ScalarRunner.Classify(e) != null)
            {
                answer = new Fault(ExceptionDispatchInfo.Capture(e));
            }
            if (answer is Cell next) return next;
            Value = answer;
            code = null;
            frame = null;
            before = null;
            walk = null;
            pending = null;
            visit = null;
            Close();
            return null;
        }

        internal void Close()
        {
            var open = cursor;
            cursor = null;
            open?.Dispose();
        }

        internal object? Before(Cell[] edges) => (before ??= new Product(edges)).Complete();

        internal object Call(Body body, Cell[] args, Session session)
        {
            if (pending == null)
            {
                session.AdmitCall();
                pending = body.Invoke(args, out _, session.Replay != null);
            }
            return pending.Value ?? pending;
        }

        internal object Loop(Body step, string name, BlockUse reads, LoopCheckpoints proof, object source, int? end,
            object seed, Cell[] args, Session session)
        {
            if (cursor == null && !proof.Fields.IsDefault)
            {
                if (walk == null && proof.Begin(source, end, seed, session, reads, out var bounds))
                {
                    var windows = new EmittedHistory(step, proof, args, bounds.Seed, bounds.First, session);
                    if (proof.Root == 0) return windows.End(bounds.Last);
                    walk = windows.Start(bounds.Last);
                }
                if (walk != null)
                {
                    if (!walk.Advance(out var dependency)) return dependency;
                    return walk.Result ?? dependency.Value!;
                }
            }
            cursor ??= new IterationCursor(session, name, source, end);
            object state = seed;
            if (pending != null)
            {
                if (pending.Value is Fault failure) return failure;
                var result = (IterationResult)pending.Value!;
                if (cursor.ReleaseState(reads, visit!, static (slots, id) => slots[id].Value != null,
                        static (slots, id) => slots[id].Value, true, out object? prior)) visit![1].Value = prior;
                state = result.State;
                if (result.Stop) return state;
            }
            if (!cursor.MoveNext(out var item)) return state;
            args[0] = new(state);
            args[1] = new(item);
            return pending = step.Invoke(args, out visit, session.Replay != null);
        }
    }

    // Construction captures references. Only an explicit completion edge
    // traverses all fields. Products have bounded depth in a validated plan.
    private sealed class Product(Cell[] fields)
    {
        private int done;
        private Fault? failure;
        private Cell Field(int index) => fields[index];
        internal static Cell At(object owner, int index) => owner is BlockUse.IPrior prior
            ? new Cell(prior.Read(index)) : ((Product)owner).Field(index);

        internal object? Complete()
        {
            for (; done < fields.Length; done++)
            {
                var field = fields[done];
                if (field.Value == null) return field;
                object? completed = field.Value is Product product ? product.Complete() : field.Value;
                if (completed is Cell) return completed;
                failure ??= completed as Fault;
            }
            return failure;
        }
    }
}
