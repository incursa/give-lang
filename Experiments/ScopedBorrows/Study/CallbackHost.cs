// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.ScopedTrial;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

namespace ScopedStudy;

// The only state transferred through suspension is a separately verified
// residual plan, value parameters and the completed result of the first stage.
internal sealed class Pending(EntryRunner runner, object[] inputs)
{
    internal async Task<object> Resume(bool guided, CancellationToken token = default)
    {
        await Task.Yield();
        return guided ? runner.Run(inputs, token) : runner.RunChecked(inputs, token);
    }
}

internal static class CallbackHost
{
    internal static EntryRunner Runner(EntryPackage package)
    {
        var name = package.Exports.Single();
        return new(package.Link([name], [])[name], (_, _) => throw new InvalidOperationException("Unexpected provider."));
    }

    internal static object Run(ScopeModule.Callback callback, ReadOnlySpan<byte> buffer, object[] args,
        Action released, Action<string>? trace = null, CancellationToken token = default)
    {
        Exception? primary = null;
        try
        {
            args = (object[])args.Clone();
            Validate(callback, buffer.Length, args);
            return BorrowedBytes.With(buffer, view => new Activation(callback.Complete, view, args, trace, token).Run());
        }
        catch (Exception error) { primary = error; throw; }
        finally { Release(released, primary); }
    }

    internal static Pending Suspend(ScopeModule.Callback callback, ReadOnlySpan<byte> buffer, object[] args,
        int? materialize, Action released, Action<string>? trace = null, CancellationToken token = default)
    {
        Exception? primary = null;
        try
        {
            args = (object[])args.Clone();
            Validate(callback, buffer.Length, args);
            var (before, after) = callback.Split(materialize);
            token.ThrowIfCancellationRequested();
            object? saved = before == null ? null :
                BorrowedBytes.With(buffer, view => new Activation(before, view, args, trace, token).Run());
            token.ThrowIfCancellationRequested();
            var values = new object[after.Sources.Length];
            for (int i = 0; i < after.Sources.Length; i++)
                values[i] = after.Sources[i] switch
                {
                    0 => saved ?? throw new InvalidDataException("No completed snapshot."),
                    1 => throw new InvalidDataException("Borrow at resume."),
                    int k => args[k - 2]
                };
            return new(Runner(after.Package()), values);
        }
        catch (Exception error) { primary = error; throw; }
        finally { Release(released, primary); }
    }

    // Preserve the primary error if the owner also fails while reclaiming
    // storage. Cleanup failure alone must still prevent handing off a result.
    private static void Release(Action released, Exception? primary)
    {
        try { released(); }
        catch (Exception cleanup) when (primary != null)
        {
            throw new AggregateException(primary, cleanup);
        }
    }

    private static void Validate(ScopeModule.Callback callback, int length, object[] args)
    {
        if (length > Library.MaxUnits)
            throw new InvalidDataException($"Value exceeds {Library.MaxUnits} units.");
        if (callback.Parameters.Length != args.Length + 1 || callback.Parameters[0] != "view")
            throw new InvalidDataException("Supply one borrowed window and its value arguments.");
        for (int i = 0; i < args.Length; i++)
            if ((callback.Parameters[i + 1], args[i]) is not (("int", int) or ("bool", bool)))
                throw new InvalidDataException("Expected an int or bool after the window.");
    }

    // The stack owns the sole reference to the borrowed storage. A cached
    // scalar view holds coordinates, never a pointer, delegate or Memory.
    private sealed record Window(int Offset, int Count, byte[]? Owned = null);

    private ref struct Activation(Stage stage, BorrowedBytes view, object[] args, Action<string>? trace, CancellationToken token)
    {
        private readonly BorrowedBytes source = view;
        private readonly object?[] cache = new object?[stage.Body.Plan.Steps.Length + 1];

        internal object Run()
        {
            var result = Read(stage.Body.Plan.Result);
            token.ThrowIfCancellationRequested();
            if (result is not (int or bool or byte[])) throw new InvalidDataException("Borrowed result.");
            return result;
        }

        private object Read(int id)
        {
            token.ThrowIfCancellationRequested();
            if (cache[id] is { } prior) return prior;
            var a = stage.Body.Plan.Steps[id - 1].Activity;
            object value = Compute(a);
            trace?.Invoke(a.Name);
            token.ThrowIfCancellationRequested();
            return cache[id] = value;
        }

        private object Compute(Activity a)
        {
            if (!a.After.IsEmpty || !a.Guards.IsEmpty || a.Effect != Effect.Pure)
                throw new InvalidDataException("This reference callback accepts pure value demand only.");
            if (a.Form == Form.Argument)
            {
                int origin = stage.Sources[a.Literal!.Value];
                return origin == 1 ? new Window(0, source.Length) : args[origin - 2];
            }
            if (a.Form == Form.Constant) return a.Literal!.Value;
            var ids = a.Inputs;
            object x = Read(ids[0]);
            if (a.Name == "Require") return (int)x != 0 ? Read(ids[1]) : throw new ContractException();
            if (a.Form == Form.Select) return Read(ids[(int)x != 0 ? 1 : 2]);
            if (a.Name == "Truth") return (int)x != 0;
            if (a.Name == "Flag") return (bool)x ? 1 : 0;
            if (x is Window or byte[])
            {
                var part = x is byte[] array ? new Window(0, array.Length, array) : (Window)x;
                if (a.Name == "ByteCount") return part.Count;
                if (a.Name == "Retain")
                {
                    var copy = new byte[part.Count];
                    for (int i = 0; i < copy.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        copy[i] = Byte(part, i);
                    }
                    return copy;
                }
                int start = (int)Read(ids[1]);
                if (a.Name == "ByteAt")
                    return (uint)start < (uint)part.Count ? (int)Byte(part, start) :
                        throw new InvalidDataException("Byte index out of range.");
                if (a.Name != "Slice") throw new InvalidDataException(a.Name);
                int count = (int)Read(ids[2]);
                if ((uint)start > (uint)part.Count || (uint)count > (uint)(part.Count - start))
                    throw new ArgumentOutOfRangeException(nameof(count));
                return new Window(part.Offset + start, count, part.Owned);
            }
            int left = (int)x, right = (int)Read(ids[1]);
            return a.Name switch
            {
                "Add" => checked(left + right), "Sub" => checked(left - right), "Mul" => checked(left * right),
                "Div" => left / right, "Less" => left < right ? 1 : 0, "Greater" => left > right, "Same" => left == right,
                _ => throw new InvalidDataException(a.Name)
            };
        }

        private byte Byte(Window part, int index) => part.Owned == null
            ? source[part.Offset + index] : part.Owned[part.Offset + index];
    }
}
