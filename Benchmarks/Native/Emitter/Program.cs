using System.Text;
using System.Text.Json;
using Monad.Computation;

namespace Native;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args is not (["emit", _, _] or ["emit", _, _, "--spin-xorshift32"]))
                throw new ArgumentException("Expected emit PLAN.json OUTPUT.ll [--spin-xorshift32].");
            var plans = PlanDocument.Read(File.ReadAllBytes(args[1]));
            var ir = new StringBuilder();
            if (args.Length == 4) ir.AppendLine(Spin);
            foreach (var export in plans) Emit(export, args.Length == 4, ir);
            File.WriteAllText(args[2], ir.ToString());
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void Emit(NamedPlan export, bool spin, StringBuilder ir)
    {
        var (name, plan) = export;
        if (name.Length > 200 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new InvalidDataException("Expected an ASCII export identifier.");
        Activity At(int id) => plan.Steps[id - 1].Activity;
        bool IsLeaf(int id) => At(id).Form is Form.Argument or Form.Constant;
        // Validate even dead steps. No implicit fallback for faults, serial edges,
        // capabilities, or choices that would require speculative evaluation.
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            bool supported = a.Form switch
            {
                Form.Argument => a.Name == "Parameter" && a.Id <= 32,
                Form.Constant => a.Name == "Const",
                Form.Select => a.Name == "Select" && IsLeaf(a.Inputs[1]) && IsLeaf(a.Inputs[2]),
                Form.Apply when a.Name == "Copy" => a.Inputs.Length == 1,
                Form.Apply => a.Inputs.Length == 2 && (a.Name is "Add" or "Sub" or "Mul" or "Less" ||
                                                       (spin && a.Name == "host.Spin")),
                _ => false
            };
            if (!supported || a.Effect != Effect.Pure || a.Type != "int" || !a.After.IsEmpty || !a.Guards.IsEmpty)
                throw new InvalidDataException($"Unsupported step {name}.{a.Id} ({a.Name}).");
        }

        var live = new bool[plan.Steps.Length + 1];
        live[plan.Result] = true;
        for (int i = plan.Steps.Length; i > 0; i--)
            if (live[i]) foreach (int input in At(i).Inputs) live[input] = true;
        var args = plan.Steps.Select(s => s.Activity).Where(a => a.Form == Form.Argument);
        string signature = string.Join(", ", args.Select(a => $"i32 %v{a.Id}"));
        static string V(int id) => $"%v{id}";

        // A fork is legal only at a sum of two independent kernel occurrences.
        // Operands must be leaves. Sharing the same kernel slot never duplicates work.
        var result = At(plan.Result);
        bool IsIndependentSpin(int id) => At(id).Name == "host.Spin" && At(id).Inputs.All(IsLeaf);
        bool forkable = result.Name == "Add" && result.Inputs[0] != result.Inputs[1] &&
                        result.Inputs.All(IsIndependentSpin);
        Body(false);
        if (forkable) Body(true);

        void Body(bool fork)
        {
            ir.AppendLine($"define i32 @{(fork ? "fork" : "ms")}_{name}({signature}) {{");
            int first = fork ? result.Inputs.Min() : 0;
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                if (!live[a.Id] || a.Form == Form.Argument) continue;
                string v = V(a.Id);
                string Arg(int n) => V(a.Inputs[n]);
                if (a.Id == first)
                {
                    ir.AppendLine($"  call void @bench_submit(ptr @kernel_spin, i32 {Arg(0)}, i32 {Arg(1)})");
                    continue;
                }
                if (fork && a.Id == plan.Result)
                    ir.AppendLine($"  {V(first)} = call i32 @bench_join()");
                if (a.Name == "Less") ir.AppendLine($"  %test{a.Id} = icmp slt i32 {Arg(0)}, {Arg(1)}");
                if (a.Name == "Select") ir.AppendLine($"  %test{a.Id} = icmp ne i32 {Arg(0)}, 0");
                string value = a.Name switch
                {
                    "Const" => $"add i32 0, {a.Literal}",
                    "Copy" => $"add i32 0, {Arg(0)}",
                    "Add" or "Sub" or "Mul" => $"{a.Name.ToLowerInvariant()} i32 {Arg(0)}, {Arg(1)}",
                    "Less" => $"zext i1 %test{a.Id} to i32",
                    "Select" => $"select i1 %test{a.Id}, i32 {Arg(1)}, i32 {Arg(2)}",
                    "host.Spin" => $"call i32 @kernel_spin(i32 {Arg(0)}, i32 {Arg(1)})",
                    _ => throw new InvalidDataException("Missing lowering.")
                };
                ir.AppendLine($"  {v} = {value}");
            }
            ir.AppendLine($"  ret i32 {V(plan.Result)}\n}}");
        }
    }

    // Explicit benchmark binding. The language currently lacks shifts and loops.
    private const string Spin = """
        declare void @bench_submit(ptr, i32, i32)
        declare i32 @bench_join()

        define internal i32 @kernel_spin(i32 %seed, i32 %rounds) noinline {
        entry:
          br label %test
        test:
          %x = phi i32 [%seed, %entry], [%next, %body]
          %i = phi i32 [0, %entry], [%j, %body]
          %more = icmp slt i32 %i, %rounds
          br i1 %more, label %body, label %exit
        body:
          %a = shl i32 %x, 13
          %b = xor i32 %x, %a
          %c = lshr i32 %b, 17
          %d = xor i32 %b, %c
          %e = shl i32 %d, 5
          %next = xor i32 %d, %e
          %j = add i32 %i, 1
          br label %test
        exit:
          ret i32 %x
        }
        """;
}
