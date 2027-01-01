// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Library;

/// <summary>Shared instruction selection for compiled Console programs. The
/// program chooses which expressions to demand. The caller chooses the target.
/// Each retained call gets its own locals but shares its caller's producers.</summary>
internal abstract class ConsoleTarget
{
    internal sealed record Cell(int Id, Activity Op, int[] Inputs, int[] Previous, int[] Guards, int[] After, int Depth)
    {
        internal int[]? Fields { get; init; }
        internal Loop? Visit { get; init; }
        internal bool Text => Op.Type == "text";
        internal string Name => Op.Name.StartsWith("call.", StringComparison.Ordinal) ? "Copy" :
            Op.Name.StartsWith("host.", StringComparison.Ordinal) ? Op.Name[(Op.Name.LastIndexOf('.') + 1)..] : Op.Name;
    }

    internal sealed record Loop(int Start, int End, int Seed, int State, int Index,
        int Last, int Stop, int Next, int[] Roots);

    internal sealed class Program
    {
        private readonly List<Cell> cells = [];
        private int edges, bodies;
        internal IReadOnlyList<Cell> Cells => cells;
        internal readonly int[] Roots;
        internal readonly int Result;
        internal readonly bool Argument, Reads, TextArgument;

        internal Program(EntryPackage package, bool allowText = false)
        {
            if (package is not { Library: null, RecordResults.Count: 0 }) throw Unsupported("an open package");
            var console = ConsoleHost.Link(package);
            var entry = console.Linked.Entry;
            TextArgument = entry.Inputs is ["text"];
            if (!(allowText && TextArgument) && entry.Inputs is not ([] or ["int"])) throw Unsupported("this entry signature");
            Argument = !entry.Inputs.IsEmpty;
            Reads = console.ReadsInput;
            int[] slots = Expand(entry, [], 0);
            Roots = [..entry.Plan.Roots.Select(i => slots[i])];
            Result = slots[entry.Plan.Result];
        }

        // The wire is already verified. Separately bound static expansion
        // and the longest possible chain of calls in the emitted image.
        private int[] Expand(EntrySummary entry, int[] args, int depth)
        {
            if (depth > 64 || ++bodies > 4096) throw Unsupported("more than 4096 bodies or 64 nested calls");
            int[] slots = new int[entry.Plan.Steps.Length + 1];
            foreach (var step in entry.Plan.Steps)
            {
                var op = step.Activity;
                if (op.Form == Form.Argument && depth != 0)
                {
                    slots[op.Id] = args[op.Id - 1];
                    continue;
                }
                if (op.Type is not ("int" or "bool" or "text" or "iteration.int" or "iteration.bool" or "iteration.text")
                    && !op.Type.StartsWith("record.", StringComparison.Ordinal))
                    throw Unsupported($"type '{op.Type}'");
                int[] inputs = [..op.Inputs.Select(i => slots[i])];
                Loop? loop = null;
                if (Iteration.StepName(op.Name) is { } target)
                {
                    if (op.Type is not ("int" or "bool" or "text") ||
                        !(Iteration.IsRange(op.Name) || op.Name.StartsWith("Iterate.", StringComparison.Ordinal)))
                        throw Unsupported($"iteration '{op.Name}' on {op.Type}");
                    var body = entry.Dependencies.Single(d => d.Name == target);
                    // The first two step parameters change each visit. Captures
                    // still point at their original, potentially dormant cells.
                    int state = Add(Internal("Local", op.Type), []);
                    int index = Add(Internal("Local", "int"), []);
                    int[] inner = Expand(body, [state, index, ..inputs.Skip(2)], depth + 1);
                    var answer = cells[inner[body.Plan.Result] - 1];
                    if (answer.Op.Name is not ("IterationResult" or "BlockResult")) throw Unsupported($"loop result '{answer.Op.Name}'");
                    bool range = Iteration.IsRange(op.Name);
                    loop = new Loop(range ? inputs[0] : 0, inputs[range ? 2 : 0], inputs[1], state, index,
                        cells.Count, answer.Inputs[0], answer.Inputs[1], [..body.Plan.Roots.Select(i => inner[i])]);
                    // Include the step in the static depth/edge accounting.
                    inputs = [..inputs, ..loop.Roots];
                }
                else if (op.Name.StartsWith("call.", StringComparison.Ordinal))
                {
                    var callee = entry.Dependencies.Single(d => d.Name == op.Name[5..]);
                    int[] inner = Expand(callee, inputs, depth + 1);
                    inputs = [inner[callee.Plan.Result]];
                }
                int[] previous = step.Previous is int prior ? [slots[prior]] : [];
                if (!step.Predecessors.IsDefaultOrEmpty)
                    previous = [..previous, ..step.Predecessors.Select(i => slots[i])];
                int[] guards = [..op.Guards.Select(i => Math.Sign(i) * slots[Math.Abs(i)])];
                int[] after = [..op.After.Select(i => Whole(slots[i]))];
                slots[op.Id] = Add(op, inputs, previous, guards, after);
                if (loop != null) cells[^1] = cells[^1] with { Visit = loop };
            }
            return slots;
        }

        // A product is ready once its guard and validator pass. Keep its
        // field producers separate, including across calls. Completing it
        // (for example at a serial boundary) is a different, shared demand.
        private readonly Dictionary<int, int> completions = [];

        private int Whole(int id)
        {
            if (cells[id - 1].Fields is not { } fields) return id;
            if (completions.TryGetValue(id, out int found)) return found;
            int[] inputs = [id, ..fields.Select(Whole)];
            return completions[id] = Add(Internal("Complete", "int"), inputs);
        }

        private static Activity Internal(string name, string type) =>
            new(0, name == "Select" ? Form.Select : Form.Apply, name, type, [], [], []);

        private int[] Choice(int test, int yes, int no)
        {
            var left = cells[yes - 1].Fields!;
            var right = cells[no - 1].Fields!;
            var fields = new int[left.Length];
            for (int i = 0; i < fields.Length; i++)
                fields[i] = left[i] == right[i] ? left[i] :
                    Add(Internal("Select", cells[left[i] - 1].Op.Type), [test, left[i], right[i]]);
            return fields;
        }

        private int Add(Activity op, int[] inputs, int[]? previous = null, int[]? guards = null, int[]? after = null)
        {
            previous ??= [];
            guards ??= [];
            after ??= [];
            if (op.Name.StartsWith("Field.", StringComparison.Ordinal))
            {
                var parent = cells[inputs[0] - 1];
                int offset = int.Parse(op.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);
                // The wire offset counts leaves, the record stores immediate fields.
                var layout = RecordLayout.Ports(parent.Op.Type).First().Layout;
                int index = layout.Fields.IndexOf(layout.Fields.Single(field => field.Offset == offset));
                inputs = [parent.Id, parent.Fields![index]];
                op = op with { Name = "Project" };
            }
            int[]? fields = null;
            if (op.Type.StartsWith("record.", StringComparison.Ordinal))
            {
                fields = op.Name switch
                {
                    "Record" => inputs,
                    "Project" or "Require" => cells[inputs[1] - 1].Fields,
                    "Select" => Choice(inputs[0], inputs[1], inputs[2]),
                    "Recover" => Choice(Add(Internal("FailureCode", "int"), [inputs[0]]), inputs[1], inputs[0]),
                    "Copy" => cells[inputs[0] - 1].Fields,
                    _ when op.Name.StartsWith("call.", StringComparison.Ordinal) => cells[inputs[0] - 1].Fields,
                    _ => throw Unsupported($"record operation '{op.Name}'")
                };
            }
            edges += inputs.Length + previous.Length + guards.Length + after.Length;
            if (edges > 65536 || cells.Count >= 4096) throw Unsupported("more than 4096 values or 65536 dependencies");
            int height = 1;
            foreach (int i in inputs.Concat(previous).Concat(guards).Concat(after))
                height = Math.Max(height, 1 + cells[Math.Abs(i) - 1].Depth);
            if (height > 512) throw Unsupported("a dependency chain longer than 512 values");
            var cell = new Cell(cells.Count + 1, op, inputs, previous, guards, after, height) { Fields = fields };
            cells.Add(cell);
            return cell.Id;
        }
    }

    protected static InvalidDataException Unsupported(string what) =>
        new($"Compiled Console does not support {what}. No image was published.");

    protected abstract void Begin(Cell value);
    protected abstract void Finish();
    protected abstract void Join(int input);
    protected abstract void Check();
    protected abstract void Guard(int input);
    protected abstract void Choose(int input);
    protected abstract void Observe(bool code);
    protected abstract void ChooseSuccess();
    protected abstract void Otherwise();
    protected abstract void End();
    protected abstract void Fail(int code);
    protected abstract void OpenLoop(Loop loop);
    protected abstract void CloseLoop(Loop loop);
    protected abstract void Present();
    protected abstract void Copy(int input);
    protected abstract void Operation(Cell value);

    // All required operands settle in the verified order. Recover, Require
    // and Select have their own demand rules and cannot be eager calls.
    protected void Emit(Program program)
    {
        foreach (Cell cell in program.Cells)
        {
            Begin(cell);
            NeedAll(cell.Previous);
            foreach (int guard in cell.Guards)
            {
                Need(Math.Abs(guard));
                Guard(guard);
            }
            NeedAll(cell.After);
            int[] args = cell.Inputs;
            if (cell.Visit is { } loop)
            {
                if (loop.Start != 0) Need(loop.Start);
                Need(loop.End);
                Need(loop.Seed);
                OpenLoop(loop);
                NeedAll(loop.Roots);
                CloseLoop(loop);
                Copy(loop.State);
                Finish();
                continue;
            }
            switch (cell.Name)
            {
                case "Local":
                    break;
                case "IterationResult": case "BlockResult":
                    // Both operands settle before accepting the state,
                    // including on the last visit and a taken break.
                    NeedAll(args);
                    break;
                case "Record":
                    Present();
                    break;
                case "Complete":
                    Need(args[0]);
                    Choose(args[0]); // a skipped product has no fields to settle
                    NeedAll(args[1..]);
                    End();
                    break;
                case "Project":
                    Need(args[0]);
                    Take(args[1]);
                    break;
                case "Require":
                    Need(args[0]);
                    Choose(args[0]);
                    Take(args[1]);
                    Otherwise();
                    Fail(4);
                    End();
                    break;
                case "Recover": case "ValueOrDefault": case "FailureCode":
                    Join(args[0]);
                    bool code = cell.Name == "FailureCode";
                    Observe(code);
                    if (!code)
                    {
                        ChooseSuccess();
                        Copy(args[0]);
                        Otherwise();
                        Fail(0);
                        if (cell.Name == "Recover") Take(args[1]);
                        else if (cell.Text) throw Unsupported("a text default");
                        End();
                    }
                    break;
                case "OptionalValue":
                    Need(args[0]);
                    Choose(args[0]);
                    Take(args[1]);
                    End();
                    break;
                case "Copy":
                    Take(args[0]);
                    break;
                case "Select":
                    Need(args[0]);
                    Choose(args[0]);
                    Take(args[1]);
                    Otherwise();
                    Take(args[2]);
                    End();
                    break;
                default:
                    NeedAll(args);
                    Operation(cell);
                    break;
            }
            Finish();
        }
    }

    private void NeedAll(int[] args)
    {
        if (args.Length == 0) return;
        foreach (int i in args) Join(i);
        Check();
    }

    private void Need(int i) { Join(i); Check(); }
    private void Take(int i) { Need(i); Copy(i); }
}
