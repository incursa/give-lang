// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.PlanRunner;

try
{
    if (args is ["author"])
    {
        Console.WriteLine(PlanDocument.Write([new("Pause", Pause())]));
        return 0;
    }
    if (args is ["author-text"])
    {
        Console.WriteLine(PlanDocument.Write([new("Words", Words())]));
        return 0;
    }
    if (args is ["test"])
    {
        await Checks.Run(Pause(), Words()).WaitAsync(TimeSpan.FromSeconds(10));
        return 0;
    }
    if (args is not ["run", var file, var name, ..])
        throw new ArgumentException("Use author, author-text, test, or run PLAN.json EXPORT [text arguments].");
    var exports = PlanDocument.Read(File.ReadAllBytes(file));
    var export = exports.FirstOrDefault(f => f.Name == name) ?? throw new InvalidDataException("Unknown export.");
    var result = await Interpreter.Run(export.Plan, [.. args.Skip(3)], Terminal(Console.In, Console.Out));
    Console.Error.WriteLine($"Returned {export.Plan.Steps[export.Plan.Result - 1].Activity.Type}.");
    return 0;
}
catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException
    or System.Text.Json.JsonException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    return error is EndOfStreamException ? 2 : 1;
}

// Independent producer. No .msf, compiler, source locations or CIL emitter.
// The parameter order matches the exported Pause rule for comparison.
static Plan Pause() => Plan.Create([
    new(1, Form.Argument, "Parameter", "text", [], [], [], Literal: 0),
    new(2, Form.Argument, "Parameter", "text", [], [], [], Literal: 1),
    new(3, Form.Argument, "Parameter", "text", [], [], [], Literal: 2),
    new(4, Form.Apply, "host.WriteLine", "int", [1], [], [], Effect.Ordered, "terminal"),
    new(5, Form.Apply, "host.ReadLine", "text", [2], [], [], Effect.Ordered, "terminal"),
    new(6, Form.Apply, "host.WriteLine", "int", [3], [], [], Effect.Ordered, "terminal"),
    new(7, Form.Constant, "Const", "int", [], [], [], Literal: 1)
], 7);

// No source tree or serializer-specific escape spelling is required. The
// second value is verified but has no consumer or completion obligation.
static Plan Words() => Plan.Create([
    new(1, Form.Constant, "Text", "text", [], [], []) { Text = "💡e\u0301\0" },
    new(2, Form.Constant, "Text", "text", [], [], []) { Text = "unused" },
    new(3, Form.Apply, "host.WriteLine", "int", [1], [], [], Effect.Ordered, "terminal"),
    new(4, Form.Constant, "Text", "text", [], [], [3]) { Text = "" }
], 4);

static Dictionary<string, Binding> Terminal(TextReader input, TextWriter output) => new()
{
    ["host.WriteLine"] = new(["text"], "int", Effect.Ordered, "terminal", async (args, token) =>
    {
        await output.WriteLineAsync(((string)args[0]).AsMemory(), token);
        await output.FlushAsync(token);
        return 1;
    }),
    ["host.ReadLine"] = new(["text"], "text", Effect.Ordered, "terminal", async (args, token) =>
    {
        if ((string)args[0] != "stdin") throw new InvalidDataException("Unknown input.");
        await Task.Yield();
        return await input.ReadLineAsync(token) ?? throw new EndOfStreamException("Input ended.");
    }),
    ["host.Greeting"] = new(["text"], "text", Effect.Read, null,
        (args, _) => Task.FromResult<object>((string)args[0] == "en" ? "Hello, " :
            throw new InvalidDataException("Unknown locale."))),
    ["Concat"] = new(["text", "text"], "text", Effect.Pure, null,
        (args, _) => Task.FromResult<object>(string.Concat((string)args[0], (string)args[1])))
};
