// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.PlanRunner;

// A reference host can support a subset of a producer's operations. Validate
// the entire export before admitting the first effect, including inactive arms.
internal sealed record Binding(string[] Inputs, string Output, Effect Effect, string? Resource,
    Func<object[], CancellationToken, Task<object>> Invoke);

internal static class Interpreter
{
    public static async Task<object> Run(Plan plan, object[] arguments,
        IReadOnlyDictionary<string, Binding> bindings, CancellationToken token = default)
    {
        string TypeOf(int id) => plan.Steps[id - 1].Activity.Type;
        var bound = new Binding?[plan.Steps.Length];
        var cells = new Lazy<Task<object?>>[plan.Steps.Length];
        int parameters = 0;
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (!a.Groups.IsDefault)
                throw new InvalidDataException("This terminal host has no grouped provider bindings.");
            if (a.Type is not ("int" or "text") || a.Guards.Any(id => TypeOf(Math.Abs(id)) != "int"))
                throw Invalid(a);
            switch (a.Form)
            {
                case Form.Argument:
                    if (parameters == arguments.Length || !Matches(a, arguments[parameters++])) throw Invalid(a);
                    break;
                case Form.Constant:
                    if (a.Type != "int" && a.Text == null) throw Invalid(a);
                    break;
                case Form.Select:
                    if (TypeOf(a.Inputs[0]) != "int") throw Invalid(a);
                    break;
                case Form.Apply:
                    if (!bindings.TryGetValue(a.Name, out var binding) || binding.Effect != a.Effect ||
                        binding.Resource != a.Resource || binding.Output != a.Type ||
                        !binding.Inputs.SequenceEqual(a.Inputs.Select(TypeOf))) throw Invalid(a);
                    bound[a.Id - 1] = binding;
                    break;
            }
            cells[a.Id - 1] = new(() => Execute(step));
        }

        if (parameters != arguments.Length) throw new InvalidDataException("Wrong argument count.");
        await Task.WhenAll(plan.Roots.Select(Get)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return (await Get(plan.Result).ConfigureAwait(false))!;

        Task<object?> Get(int id) => cells[id - 1].Value;
        async Task<object?> Execute(Step step)
        {
            var a = step.Activity;
            if (step.Previous is int previous) await Get(previous).ConfigureAwait(false);
            foreach (int guard in a.Guards)
                if (((int)(await Get(Math.Abs(guard)).ConfigureAwait(false))! != 0) != (guard > 0)) return null;
            await Task.WhenAll(a.After.Select(Get)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            switch (a.Form)
            {
                case Form.Argument: return arguments[a.Literal!.Value];
                case Form.Constant: return a.Text is { } text ? text : a.Literal!.Value;
                case Form.Select:
                    int flag = (int)(await Get(a.Inputs[0]).ConfigureAwait(false))!;
                    return await Get(a.Inputs[flag == 0 ? 2 : 1]).ConfigureAwait(false);
                default:
                    var inputs = await Task.WhenAll(a.Inputs.Select(Get)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var result = await bound[a.Id - 1]!.Invoke(inputs!, token).ConfigureAwait(false);
                    return Matches(a, result) ? result : throw Invalid(a);
            }
        }

        static bool Matches(Activity a, object? value) => a.Type == "int" ? value is int : value is string;
        static InvalidDataException Invalid(Activity a) => new($"Unsupported contract or value at {a.Id} ({a.Name}).");
    }
}
